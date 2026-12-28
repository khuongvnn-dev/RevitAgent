namespace RevitAgent.Bridge.Runtime
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.UI;
    using RevitAgent.Bridge.Tools;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// Marshals Bridge tools onto the Revit UI thread through one <see cref="ExternalEvent"/>.
    /// The pipe thread enqueues a <see cref="QuietWork{TApp}"/> and raises the event; Revit runs the
    /// handler when it is idle (never while a modal dialog or command is running). The pipe thread waits
    /// on the work item's task, never the UI thread. A call that must not run while Revit calculates a network
    /// asks, gives the thread back and comes again into the queue.
    /// </summary>
    internal sealed class RevitExecutor : IExternalEventHandler, IBridgeExecutor
    {
        private readonly ConcurrentQueue<QuietWork<UIApplication>> _queue = new ConcurrentQueue<QuietWork<UIApplication>>();
        private readonly BridgeToolRegistry _tools;
        private readonly IBridgeLog _log;
        private ExternalEvent? _event;

        public RevitExecutor(BridgeToolRegistry tools, IBridgeLog log)
        {
            _tools = tools;
            _log = log;
        }

        public IReadOnlyCollection<string> ToolNames => _tools.Names;

        /// <summary>Creates the ExternalEvent. Must be called from a valid Revit API context (OnStartup).</summary>
        public void CreateEvent() => _event = ExternalEvent.Create(this);

        public void DisposeEvent()
        {
            var ev = _event;
            _event = null;
            while (_queue.TryDequeue(out var item))
            {
                item.TryCancelIfNotStarted();
            }

            ev?.Dispose();
        }

        public BridgeToolKind GetKind(string tool) => _tools.GetKind(tool);

        public object? RunImmediate(string tool, WireObject args, BridgeServerCore server) =>
            _tools.RunImmediate(tool, new ToolArgs(args), server);

        public IBridgeWork Schedule(string tool, WireObject args, TimeSpan timeout)
        {
            if (_event == null)
            {
                throw new BridgeToolException(GatewayErrorCodes.DependencyFailed, "The Bridge is shutting down or failed to initialize; restart Revit.");
            }

            var handler = _tools.GetRevitHandler(tool);
            var toolArgs = new ToolArgs(args);
            var target = new CallTarget<Document>(tool, (first, now) => first.IsValidObject && first.Equals(now), d => d.Title);
            var item = new QuietWork<UIApplication>(
                tool,
                QuietRules.Most(timeout),
                (app, mayWait) => Run(tool, handler, Context(app), mayWait),
                app => NetworkCalculation.Calculates(Context(app)),
                again => Enqueue(tool, again),
                _log);
            Enqueue(tool, item);
            return item;

            // Each time that the call comes to Revit's thread: it stays with the document that it found first.
            ToolContext Context(UIApplication app)
            {
                var ctx = new ToolContext(app, toolArgs, _tools.Runtime, _tools.Dialogs);
                if (QuietRules.Of(tool) != QuietNeed.None)
                {
                    target.Look(ctx.DocumentOrNull());
                }

                return ctx;
            }
        }

        private void Enqueue(string tool, QuietWork<UIApplication> item)
        {
            if (!(_event is { } ev))
            {
                item.TryCancelIfNotStarted(); // Revit was closed while the call waited
                return;
            }

            _queue.Enqueue(item);
            var raised = ev.Raise();
            if (raised != ExternalEventRequest.Accepted && raised != ExternalEventRequest.Pending)
            {
                _log.Info("ExternalEvent.Raise returned " + raised + " for " + tool + "; the call waits for the next Revit idle cycle.");
            }
        }

        /// <summary>Runs a tool. A read that came to a value which it should wait for ends with <see cref="NotQuietException"/>, whatever it made of that.</summary>
        private object? Run(string tool, Func<ToolContext, object?> handler, ToolContext ctx, bool mayWait)
        {
            NetworkCalculation.BeginCall(mayWait && QuietRules.Of(tool) == QuietNeed.OnDemand ? ctx.DocumentOrNull() : null);
            try
            {
                var result = handler(ctx);
                return NetworkCalculation.WasNotQuiet ? throw new NotQuietException() : result;
            }
            catch (Exception ex) when (NetworkCalculation.WasNotQuiet && !(ex is NotQuietException))
            {
                throw new NotQuietException();
            }
            finally
            {
                if (QuietRules.Of(tool) == QuietNeed.Must && NetworkCalculation.Calculates(ctx))
                {
                    _log.Info(tool + " has ended and Revit calculates now.");
                }
            }
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Run(app);
            }
        }

        public string GetName() => "RevitAgent Bridge";

        public BridgeToolException MapException(string tool, Exception exception) => RevitErrors.Map(tool, exception, _tools.Runtime.LogFile);
    }

    /// <summary>Maps Revit/.NET exceptions to gateway error codes without leaking stack traces.</summary>
    internal static class RevitErrors
    {
        public static BridgeToolException Map(string tool, Exception ex, string logFile)
        {
            if (ex is BridgeToolException bte)
            {
                return bte;
            }

            var type = ex.GetType();
            var name = type.Name;
            var message = (ex.Message ?? string.Empty).Trim();
            if ((type.Namespace ?? string.Empty).StartsWith("Autodesk.Revit.Exceptions", StringComparison.Ordinal))
            {
                if (name.IndexOf("Argument", StringComparison.Ordinal) >= 0)
                {
                    return new BridgeToolException(GatewayErrorCodes.ValidationFailed, "Revit rejected the arguments of '" + tool + "': " + message);
                }

                if (name == "InvalidObjectException")
                {
                    return new BridgeToolException(GatewayErrorCodes.NotFound, "The Revit object no longer exists (" + message + ").");
                }

                if (name == "FileNotFoundException" || name == "DirectoryNotFoundException")
                {
                    return new BridgeToolException(GatewayErrorCodes.NotFound, message);
                }

                if (name == "OperationCanceledException")
                {
                    return new BridgeToolException(GatewayErrorCodes.Conflict, "Revit cancelled '" + tool + "' (" + message + "). A dialog may have been cancelled; check revit_list_dialogs.");
                }

                if (name.IndexOf("InvalidOperation", StringComparison.Ordinal) >= 0 || name.IndexOf("Modification", StringComparison.Ordinal) >= 0 ||
                    name.IndexOf("FileAccess", StringComparison.Ordinal) >= 0)
                {
                    return new BridgeToolException(GatewayErrorCodes.Conflict, "Revit refused '" + tool + "' in its current state: " + message);
                }

                return new BridgeToolException(GatewayErrorCodes.Internal, "Revit API error in '" + tool + "' (" + name + "): " + message);
            }

            if (ex is ArgumentException || ex is FormatException)
            {
                return new BridgeToolException(GatewayErrorCodes.ValidationFailed, message);
            }

            if (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                return new BridgeToolException(GatewayErrorCodes.NotFound, message);
            }

            return new BridgeToolException(
                GatewayErrorCodes.Internal,
                "Bridge tool '" + tool + "' failed unexpectedly (" + name + "). Details are in the Bridge log " + Path.GetFileName(logFile) + ".");
        }
    }
}
