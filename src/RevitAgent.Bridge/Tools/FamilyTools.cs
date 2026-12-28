namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// family_read: the loadable families of an open document, or of a model file. The file is opened in the background, never saved
    /// and always closed, and Revit's warnings about it do not hold up the call (<see cref="BackgroundWarnings"/>); <c>export</c> writes families of it as .rfa files into <c>folder</c>. <c>values</c> adds what
    /// <see cref="FamilyDetails"/> knows, <c>ids</c> asks for these families only. Only the gateway calls it (family_search,
    /// family_load_online and the kind family of model_create_elements), and it passes a copy of the file, never an original.
    /// </summary>
    internal static class FamilyTools
    {
        /// <summary>Against an endless answer only: steel sections have hundreds of types, and the wanted one can be the last. The gateway shortens the list for the agent.</summary>
        private const int MaxTypes = 5000;
        private const int MaxWarnings = 20;

        public static object? Read(ToolContext ctx)
        {
            var file = ctx.Args.Str("file");
            if (file == null)
            {
                var result = List(ctx.Document(), ctx.Args);
                result["journal"] = ctx.App.Application.RecordingJournalFilename;
                return result;
            }

            var names = ctx.Args.List("export").Select(WireValues.AsString).OfType<string>().ToList();
            var folder = names.Count > 0 ? ctx.Args.ReqStr("folder") : null;
            using (var warnings = new BackgroundWarnings(ctx.App.Application, ctx.Runtime.Log))
            {
                var doc = Open(ctx, file);
                try
                {
                    var result = List(doc, ctx.Args);
                    if (folder != null)
                    {
                        result["exported"] = Export(doc, names, folder);
                    }

                    if (warnings.Texts.Count > 0)
                    {
                        result["warnings"] = warnings.Texts.Take(MaxWarnings).Cast<object?>().ToList();
                    }

                    return result;
                }
                finally
                {
                    doc.Close(false);
                }
            }
        }

        private static WireObject List(Document doc, ToolArgs args)
        {
            var values = args.Bool("values", false);
            var ids = new HashSet<long>(args.IdList("ids"));
            var found = Loadable(doc).Where(f => ids.Count == 0 || ids.Contains(Ids.Of(f.Id))).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var instances = values ? FamilyDetails.Instances(doc, found) : null;
            var families = found.Select(f =>
            {
                var types = f.GetFamilySymbolIds().Select(id => doc.GetElement(id)).OfType<FamilySymbol>().OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
                var shown = types.Take(MaxTypes).ToList();
                var row = new WireObject
                {
                    { "id", Ids.Of(f.Id) },
                    { "name", f.Name },
                    { "category", f.FamilyCategory?.Name },
                    { "builtin", f.FamilyCategory == null ? null : Ids.BuiltInCategoryName(f.FamilyCategory.Id) },
                    { "part", FamilyDetails.Part(f) },
                    { "types", shown.Select(t => (object?)t.Name).ToList() },
                    { "type_count", types.Count },
                };
                if (instances != null)
                {
                    FamilyDetails.Add(row, doc, f, shown, instances);
                }

                return (object?)row;
            }).ToList();
            return new WireObject { { "title", doc.Title }, { "with_values", values }, { "families", families } };
        }

        private static IEnumerable<Family> Loadable(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().Where(f => !f.IsInPlace && f.IsEditable);

        private static Document Open(ToolContext ctx, string file)
        {
            var options = new OpenOptions();
            var info = BasicFileInfo.Extract(file);
            if (info.IsSavedInLaterVersion)
            {
                throw ToolArgs.Invalid("It was saved by Revit " + info.Format + ", newer than this Revit " + ctx.Runtime.RevitVersionNumber + ".");
            }

            if (info.IsWorkshared)
            {
                options.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                options.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
            }

            return ctx.App.Application.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(file), options)
                ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not open '" + file + "'.");
        }

        private static List<object?> Export(Document doc, List<string> names, string folder)
        {
            Directory.CreateDirectory(folder);
            var families = Loadable(doc).ToList();
            return names.Select(name =>
            {
                var row = new WireObject { { "name", name } };
                var family = families.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                if (family == null)
                {
                    row["error"] = "there is no loadable family of this name";
                    return (object?)row;
                }

                Document? editor = null;
                try
                {
                    // The file name becomes the family's name, so only what a file cannot have is replaced.
                    var path = Path.Combine(folder, FileNames.Valid(family.Name) + ".rfa");
                    editor = doc.EditFamily(family);
                    editor.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1 });
                    row["path"] = path;
                }
                catch (Exception ex)
                {
                    row["error"] = ModelEdit.Reason(ex);
                }
                finally
                {
                    editor?.Close(false);
                }

                return row;
            }).ToList();
        }
    }
}
