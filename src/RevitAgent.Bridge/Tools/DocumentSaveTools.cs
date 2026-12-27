namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>doc_save: writes a sandbox copy in place or as a new file. The document's own file is the only one that is ever replaced.</summary>
    internal static class DocumentSaveTools
    {
        public static object? Save(ToolContext ctx)
        {
            var doc = ModelEdit.TargetDocument(ctx, "doc_save");
            var file = string.IsNullOrEmpty(doc.PathName) ? null : doc.PathName;
            var saveAs = ctx.Args.Str("save_as");
            if (saveAs == null && !doc.IsModified)
            {
                return new WireObject
                {
                    { "saved", false },
                    { "reason", "The document has no unsaved changes. Pass save_as to write a copy anyway." },
                    { "path", file },
                    { "title", doc.Title },
                    { "is_modified", false },
                };
            }

            if (saveAs == null && EmptyProject.Is(doc))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, ClosePlan.SaveRefusal(doc.Title));
            }

            var extension = doc.IsFamilyDocument ? ".rfa" : ".rvt";
            var inPlace = saveAs == null && file != null;
            var path = saveAs != null ? NewPath(saveAs, extension) : file ?? PathNextToOrigin(doc, extension);
            if (SandboxSaveGuard.FromEnvironment(Environment.GetEnvironmentVariable)?.SaveRefusal(path) is { } refusal)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, "'" + doc.Title + "' was not saved: " + refusal + ".");
            }

            var clock = Stopwatch.StartNew();
            try
            {
                if (inPlace)
                {
                    doc.Save();
                }
                else
                {
                    SaveAs(doc, path);
                }
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.InvalidOperationException || ex is Autodesk.Revit.Exceptions.CentralModelException)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "Revit did not save '" + path + "': " + ModelEdit.Reason(ex) + (inPlace ? " Pass save_as to write a new file instead." : string.Empty));
            }

            var result = new WireObject
            {
                { "saved", true },
                { "path", doc.PathName },
                { "title", doc.Title },
                { "bytes", new FileInfo(doc.PathName).Length },
                { "save_as", !inPlace },
                { "is_modified", doc.IsModified },
                { "elapsed_ms", clock.ElapsedMilliseconds },
            };
            if (!inPlace)
            {
                result["note"] = "The open document is this file now: pass this path as 'document' from here on.";
            }

            return result;
        }

        /// <summary>The document's title without the file extension that some Windows settings add to it.</summary>
        public static string TitleOf(Document doc)
        {
            var title = doc.Title;
            foreach (var extension in new[] { ".rvt", ".rfa" })
            {
                if (title.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    return title.Substring(0, title.Length - extension.Length);
                }
            }

            return title;
        }

        private static void SaveAs(Document doc, string path)
        {
            if (IsTaken(path))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + path + "' already exists; doc_save never replaces another file. Pass a new name as save_as, or leave save_as out to save the document in place.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var options = new SaveAsOptions { OverwriteExistingFile = false };
            if (doc.IsWorkshared)
            {
                // A detached copy can only become a new central. Revit's default for OpenWorksetsDefault asks the user at every opening.
                options.SetWorksharingOptions(new WorksharingSaveAsOptions { SaveAsCentral = true, OpenWorksetsDefault = SimpleWorksetConfiguration.LastViewed });
            }

            doc.SaveAs(path, options);
        }

        private static string NewPath(string saveAs, string extension) =>
            Path.IsPathRooted(saveAs) && string.Equals(Path.GetExtension(saveAs), extension, StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(saveAs)
                : throw ToolArgs.Invalid("'save_as' must be the absolute path of a new " + extension + " file in the sandbox (got '" + saveAs + "').");

        /// <summary>For a detached copy, which has no file yet: "&lt;title&gt;.rvt" next to the file it was opened from, with _2, _3... when taken.</summary>
        private static string PathNextToOrigin(Document doc, string extension)
        {
            var origin = DocumentOrigins.Of(doc)
                ?? throw ToolArgs.Invalid("'" + doc.Title + "' has never been saved and was not opened by doc_open. Pass save_as: the absolute path of a new " + extension + " file in the sandbox.");
            var title = TitleOf(doc);
            var stem = Path.Combine(Path.GetDirectoryName(origin)!, title.Length > 0 ? title : Path.GetFileNameWithoutExtension(origin));
            var path = stem + extension;
            for (var n = 2; IsTaken(path); n++)
            {
                path = stem + "_" + n + extension;
            }

            return path;
        }

        /// <summary>True when the file exists, or the backup folder that a central model of this name left behind (Revit would write into it).</summary>
        private static bool IsTaken(string path) =>
            File.Exists(path) || Directory.Exists(path) || Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_backup"));
    }
}
