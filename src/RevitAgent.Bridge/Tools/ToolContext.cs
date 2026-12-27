namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.UI;
    using RevitAgent.Bridge.Runtime;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>Facts about this Bridge/Revit captured once at startup (safe to read from any thread).</summary>
    internal sealed class BridgeRuntimeInfo
    {
        public BridgeRuntimeInfo(string versionNumber, string versionName, string versionBuild, string subVersion, string logFile)
        {
            var process = Process.GetCurrentProcess();
            Pid = process.Id;
            ProcessStart = SafeStart(process);
            RevitVersionNumber = versionNumber;
            RevitVersionName = versionName;
            RevitVersionBuild = versionBuild;
            RevitSubVersion = subVersion;
            LogFile = logFile;
            var asm = typeof(BridgeRuntimeInfo).Assembly;
            BridgeVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? asm.GetName().Version?.ToString() ?? "unknown";
            AssemblyPath = asm.Location;
#if NETFRAMEWORK
            Framework = ".NET Framework " + Environment.Version;
#else
            Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
#endif
        }

        public int Pid { get; }

        public DateTime? ProcessStart { get; }

        public DateTime StartedUtc { get; } = DateTime.UtcNow;

        public string RevitVersionNumber { get; }

        public string RevitVersionName { get; }

        public string RevitVersionBuild { get; }

        public string RevitSubVersion { get; }

        public string BridgeVersion { get; }

        public string AssemblyPath { get; }

        public string Framework { get; }

        public string LogFile { get; }

        /// <summary>For what an answer must not carry, such as a stack trace.</summary>
        public IBridgeLog? Log { get; set; }

        public WireObject RevitInfo() => new WireObject
        {
            { "version_number", RevitVersionNumber },
            { "version_name", RevitVersionName },
            { "version_build", RevitVersionBuild },
            { "sub_version", RevitSubVersion },
        };

        private static DateTime? SafeStart(Process p)
        {
            try
            {
                return p.StartTime;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>Validated access to a tool's JSON arguments. Errors are VALIDATION_FAILED with an actionable message.</summary>
    internal sealed class ToolArgs
    {
        public ToolArgs(WireObject raw) => Raw = raw ?? new WireObject();

        public WireObject Raw { get; }

        public bool Has(string name) => Raw[name] != null;

        public string? Str(string name)
        {
            var v = Raw[name];
            if (v == null)
            {
                return null;
            }

            if (v is WireObject || v is List<object?>)
            {
                throw Invalid("Argument '" + name + "' must be a string.");
            }

            var s = WireValues.AsString(v);
            return string.IsNullOrWhiteSpace(s) ? null : s!.Trim();
        }

        public string ReqStr(string name) => Str(name) ?? throw Invalid("Missing required argument '" + name + "' (string).");

        public long? Long(string name)
        {
            try
            {
                return WireValues.AsLong(Raw[name]);
            }
            catch (FormatException)
            {
                throw Invalid("Argument '" + name + "' must be an integer.");
            }
        }

        public bool Bool(string name, bool defaultValue)
        {
            try
            {
                return WireValues.AsBool(Raw[name]) ?? defaultValue;
            }
            catch (FormatException)
            {
                throw Invalid("Argument '" + name + "' must be true or false.");
            }
        }

        public int Limit(string name = "limit", int defaultValue = 100, int max = 1000)
        {
            var v = Long(name) ?? defaultValue;
            if (v <= 0)
            {
                throw Invalid("Argument '" + name + "' must be > 0.");
            }

            return (int)Math.Min(v, max);
        }

        public int Offset(string name = "offset")
        {
            var v = Long(name) ?? 0;
            if (v < 0)
            {
                throw Invalid("Argument '" + name + "' must be >= 0.");
            }

            return (int)Math.Min(v, int.MaxValue);
        }

        public List<object?> List(string name)
        {
            var v = Raw[name];
            if (v == null)
            {
                return new List<object?>();
            }

            if (v is List<object?> list)
            {
                return list;
            }

            return new List<object?> { v };
        }

        public List<long> IdList(string name) =>
            ToolInput.ElementIds(List(name)) ?? throw Invalid("Argument '" + name + "' must be an array of integer element ids.");

        public static BridgeToolException Invalid(string message) => new BridgeToolException(GatewayErrorCodes.ValidationFailed, message);
    }

    /// <summary>Everything a Revit-thread tool needs.</summary>
    internal sealed class ToolContext
    {
        public ToolContext(UIApplication app, ToolArgs args, BridgeRuntimeInfo runtime, DialogEventRecorder dialogs)
        {
            App = app;
            Args = args;
            Runtime = runtime;
            Dialogs = dialogs;
        }

        public UIApplication App { get; }

        public ToolArgs Args { get; }

        public BridgeRuntimeInfo Runtime { get; }

        public DialogEventRecorder Dialogs { get; }

        /// <summary>Runs from the start of the call; over before the gateway stops waiting for the answer.</summary>
        public CheckClock Clock { get; } = new CheckClock(200);

        public Document? ActiveDocument => App.ActiveUIDocument?.Document;

        /// <summary>
        /// The document named by the optional <c>document</c> argument (title or full path of an open,
        /// non-linked document), else the active document. TARGET_NOT_READY when nothing is open.
        /// </summary>
        public Document Document()
        {
            var key = Args.Str("document");
            if (key == null)
            {
                return ActiveDocument ?? throw new BridgeToolException(
                    GatewayErrorCodes.TargetNotReady,
                    "No document is open in this Revit. Open a sandbox copy with doc_open first.");
            }

            return FindOpenDocument(key);
        }

        /// <summary>The same for who only asks about it; the tool says better what is wrong with its arguments.</summary>
        public Document? DocumentOrNull()
        {
            try
            {
                return Document();
            }
            catch (BridgeToolException)
            {
                return null;
            }
        }

        /// <summary>
        /// The open, non-linked document <paramref name="key"/> names: a full path (its PathName, or for a detached copy
        /// without one, the file doc_open opened it from) or a unique title (<see cref="ToolInput.MatchDocuments"/>).
        /// NOT_FOUND or, for a shared title, CONFLICT, both listing the open documents.
        /// </summary>
        public Document FindOpenDocument(string key)
        {
            var documents = new List<Document>();
            var open = new List<(string Title, string? File)>();
            foreach (Document d in App.Application.Documents)
            {
                if (!d.IsLinked)
                {
                    documents.Add(d);
                    open.Add((d.Title, string.IsNullOrEmpty(d.PathName) ? DocumentOrigins.Of(d) : d.PathName));
                }
            }

            var matches = ToolInput.MatchDocuments(key, open);
            if (matches.Count == 1)
            {
                return documents[matches[0]];
            }

            var list = " Open documents: " + string.Join(", ", open.Select(o => "'" + o.Title + "' (" + (o.File ?? "no file") + ")")) + ".";
            throw matches.Count == 0
                ? new BridgeToolException(
                    GatewayErrorCodes.NotFound,
                    "No open document matches '" + key + "'. Pass the title or full path of an open document (doc_open opens one)." + list)
                : new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    matches.Count + " open documents are titled '" + key + "'; pass the full path instead." + list);
        }

        public bool IsActive(Document doc)
        {
            var active = ActiveDocument;
            return active != null && active.Equals(doc);
        }
    }

    /// <summary>
    /// The file each document opened by doc_open came from. A copy detached from central has no PathName until it is
    /// saved; this lets the gateway verify such a copy came from its sandbox (doc_info reports it as <c>opened_from</c>).
    /// </summary>
    internal static class DocumentOrigins
    {
        private static readonly object Gate = new object();
        private static readonly List<KeyValuePair<Document, string>> Entries = new List<KeyValuePair<Document, string>>();

        public static void Remember(Document doc, string fullPath)
        {
            lock (Gate)
            {
                Entries.RemoveAll(e => !IsValid(e.Key) || Same(e.Key, doc));
                Entries.Add(new KeyValuePair<Document, string>(doc, fullPath));
            }
        }

        /// <summary>The file doc_open opened <paramref name="doc"/> from, only while it has no PathName of its own; else null.</summary>
        public static string? Of(Document doc)
        {
            if (!string.IsNullOrEmpty(doc.PathName))
            {
                return null;
            }

            lock (Gate)
            {
                Entries.RemoveAll(e => !IsValid(e.Key));
                foreach (var e in Entries)
                {
                    if (Same(e.Key, doc))
                    {
                        return e.Value;
                    }
                }
            }

            return null;
        }

        private static bool IsValid(Document d)
        {
            try
            {
                return d.IsValidObject;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool Same(Document a, Document b)
        {
            try
            {
                return a.Equals(b);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
