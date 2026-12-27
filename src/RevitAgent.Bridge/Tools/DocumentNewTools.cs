namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The part of doc_new that needs Revit: makes a project from a template and saves it at the path the gateway chose in a run. The
    /// API gives a document without a window, so it is closed again; the gateway opens the file with doc_open, as any sandbox copy.
    /// </summary>
    internal static class DocumentNewTools
    {
        private const int MostTemplates = 400;

        /// <summary>Without 'path' it only chooses the template: a wrong name must not leave an empty run behind.</summary>
        public static object? New(ToolContext ctx)
        {
            var app = ctx.App.Application;
            var year = ctx.Runtime.RevitVersionNumber;
            var wanted = ctx.Args.Str("template");
            var searched = new Lazy<List<string>>(() => Templates(app.DefaultProjectTemplate, year), isThreadSafe: false);
            var known = ProjectTemplates.IsOneFile(wanted, app.DefaultProjectTemplate, File.Exists) ? new List<string>() : searched.Value;
            var template = ProjectTemplates.Choose(wanted, app.DefaultProjectTemplate, known, File.Exists, out var refusal)
                ?? throw Refused(refusal!, searched.Value);
            CheckHeader(template, year, searched);
            var path = ctx.Args.Str("path");
            if (path == null)
            {
                return new WireObject { { "template", template } };
            }

            if (SandboxSaveGuard.FromEnvironment(Environment.GetEnvironmentVariable)?.SaveRefusal(path) is { } outside)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, "No project was made: " + outside + ".");
            }

            if (File.Exists(path))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "No project was made: '" + path + "' already exists.");
            }

            var clock = Stopwatch.StartNew();
            Document doc;
            try
            {
                doc = app.NewProjectDocument(template) ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made no project from '" + template + "'.");
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException)
            {
                throw Refused("Revit made no project from '" + template + "': " + ModelEdit.Reason(ex) + " The file may be another kind of Revit file with the name of a template.", searched.Value);
            }

            SaveAndClose(doc, path);
            return new WireObject
            {
                { "created", true },
                { "path", path },
                { "template", template },
                { "bytes", new FileInfo(path).Length },
                { "elapsed_ms", clock.ElapsedMilliseconds },
            };
        }

        /// <summary>Saves a new document, which has no window, as a file and closes it in any case.</summary>
        internal static void SaveAndClose(Document doc, string path)
        {
            try
            {
                if (doc.IsWorkshared || doc.IsFamilyDocument)
                {
                    throw ToolArgs.Invalid("The new document is " + (doc.IsWorkshared ? "workshared" : "a family") + ", so it was not kept. Pass the template of a project.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                doc.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = false });
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not save the new project as '" + path + "': " + ModelEdit.Reason(ex));
            }
            finally
            {
                doc.Close(false);
            }
        }

        private static void CheckHeader(string template, string year, Lazy<List<string>> searched)
        {
            string? refusal;
            try
            {
                var info = BasicFileInfo.Extract(template);
                refusal = ProjectTemplates.HeaderRefusal(template, info.IsWorkshared, info.IsSavedInLaterVersion, info.Format, year);
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException)
            {
                throw Refused("The header of '" + template + "' cannot be read (" + ModelEdit.Reason(ex) + "), so it is no template of this Revit or of an older one.", searched.Value);
            }

            if (refusal != null)
            {
                throw Refused(refusal, searched.Value);
            }
        }

        private static BridgeToolException Refused(string message, List<string> found) => new BridgeToolException(
            GatewayErrorCodes.ValidationFailed,
            message,
            new WireObject { { "templates", ProjectTemplates.Told(found).Cast<object?>().ToList() }, { "templates_found", found.Count } });

        private static List<string> Templates(string? defaultTemplate, string year)
        {
            var files = new List<string>();
            foreach (var folder in ProjectTemplates.Folders(defaultTemplate, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), year))
            {
                Add(folder, ProjectTemplates.SearchesBelow(folder) ? 4 : 0);
            }

            return files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            void Add(string folder, int levels)
            {
                try
                {
                    if (!Directory.Exists(folder) || files.Count >= MostTemplates)
                    {
                        return;
                    }

                    files.AddRange(Directory.GetFiles(folder, "*" + ProjectTemplates.Extension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MostTemplates - files.Count));
                    foreach (var sub in levels > 0 ? Directory.GetDirectories(folder) : new string[0])
                    {
                        Add(sub, levels - 1);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A folder that this user may not read holds no template for him.
                }
            }
        }
    }
}
