namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The empty project that is active while doc_close closes the last model (<see cref="ClosePlan"/>). Only in a Revit that the gateway
    /// launched: the gateway names the file, in its own folder. It closes again as soon as doc_open has made another model active.
    /// </summary>
    internal static class EmptyProject
    {
        /// <summary>One file for each Revit: two may not share one, and an older Revit cannot open the file of a newer one.</summary>
        private static string PathIn(string folder)
        {
            using var me = Process.GetCurrentProcess();
            for (var n = 1; ; n++)
            {
                var path = Path.Combine(folder, ClosePlan.HelperName(me.Id, me.StartTime, n));
                if (!File.Exists(path) || ClosePlan.IsUntouched(File.GetLastWriteTimeUtc(path)))
                {
                    return path;
                }
            }
        }

        private static string? _path;

        public static bool Is(Document doc) => _path != null && string.Equals(doc.PathName, _path, StringComparison.OrdinalIgnoreCase);

        public static Document? Activate(ToolContext ctx, string folder)
        {
            var path = PathIn(folder);
            if (SandboxSaveGuard.FromEnvironment(Environment.GetEnvironmentVariable)?.SaveRefusal(path) is { } outside)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, "The empty helper project was not made: " + outside + ".");
            }

            if (!File.Exists(path))
            {
                DocumentNewTools.SaveAndClose(ctx.App.Application.NewProjectDocument(UnitSystem.Metric), path);
                try
                {
                    File.SetLastWriteTimeUtc(path, ClosePlan.Untouched);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    ctx.Runtime.Log?.Error("The empty helper project is not marked, so its file is kept", ex);
                }
            }

            _path = path;
            var doc = ctx.App.OpenAndActivateDocument(path)?.Document;
            return doc != null && ctx.IsActive(doc) ? doc : null;
        }

        /// <summary>After another model became active. A helper that somebody has worked in stays open.</summary>
        public static void CloseWhenIdle(ToolContext ctx)
        {
            if (_path == null)
            {
                return;
            }

            try
            {
                var helper = ctx.App.Application.Documents.Cast<Document>().FirstOrDefault(d => !d.IsLinked && Is(d));
                if (helper != null && !ctx.IsActive(helper) && !helper.IsModified && helper.Close(false))
                {
                    _path = null;
                }
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException)
            {
                ctx.Runtime.Log?.Error("The empty helper project stays open", ex);
            }
        }
    }
}
