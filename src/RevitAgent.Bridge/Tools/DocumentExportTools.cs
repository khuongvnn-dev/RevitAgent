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
    /// doc_export: views and sheets as PDF or DWG, or the model as IFC. Revit writes into a temporary folder and the files are moved
    /// from there, so an existing file is never replaced; a picture that an earlier export left there is shared (<see cref="ExportFiles"/>).
    /// The model does not change.
    /// </summary>
    internal static class DocumentExportTools
    {
        private const int MaxFileName = 100;
        private const int MinFileName = 12;
        private const int MaxErrors = 10;
        private const int MaxShown = 100;

        /// <summary>Writes one file: folder, file name without extension, views.</summary>
        private delegate bool Writer(string folder, string name, List<ElementId> views);

        public static object? Export(ToolContext ctx)
        {
            var clock = Stopwatch.StartNew();
            var doc = ctx.Document();
            var args = ctx.Args;
            var format = args.ReqStr("format").ToLowerInvariant();
            if (Array.IndexOf(EditVocabulary.ExportFormats, format) < 0)
            {
                throw ToolArgs.Invalid("Unknown format '" + format + "'. Use one of: " + string.Join(", ", EditVocabulary.ExportFormats) + ".");
            }

            var folder = Path.GetFullPath(args.Str("folder") ?? throw ToolArgs.Invalid("'folder' is required (the gateway fills it in)."));
            var views = Views(doc, args);
            var setup = args.Str("setup");
            var combine = format == "ifc" || (format == "pdf" && args.Bool("combine", true));
            var notes = new List<string>();
            var write = format switch
            {
                "pdf" => Pdf(doc, setup, views, combine, notes),
                "dwg" => Dwg(doc, setup, views, notes),
                _ => Ifc(doc, setup, views, notes),
            };
            var nameLength = ExportFiles.NameLength(folder, MaxFileName);
            if (nameLength < MinFileName)
            {
                throw ToolArgs.Invalid("The path of 'folder' has " + folder.Length + " characters, which leaves no room for a file name (Windows programs open paths of up to " + ExportFiles.LongestPath + "). Pass a shorter 'folder'.");
            }

            var plan = Plan(doc, args.Str("name"), format, views, combine, nameLength);
            RefuseTaken(plan.Select(p => Path.Combine(folder, p.Name + "." + format)), "Pass another 'name', or a new 'folder'.");

            var temp = Path.Combine(folder, ".export_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(temp);
            try
            {
                foreach (var file in plan)
                {
                    WriteFile(write, temp, file.Name, format, file.Views.Select(v => v.Id).ToList());
                }

                // Revit adds a .pcp (AutoCAD plot settings) to every DWG: left behind. Images a DWG links to come along.
                var made = Directory.GetFiles(temp).Where(f => !f.EndsWith(".pcp", StringComparison.OrdinalIgnoreCase))
                    .Select(f => new { From = f, To = Path.Combine(folder, Path.GetFileName(f)) }).ToList();
                var shared = made.Where(f => ExportFiles.IsSame(f.From, f.To)).ToList();
                var added = made.Except(shared).ToList();
                RefuseTaken(added.Select(f => f.To), "The " + format.ToUpperInvariant() + " needs its own picture under this name, whatever 'name' it gets: pass a new 'folder'.");
                foreach (var f in added)
                {
                    File.Move(f.From, f.To); // never replaces: fails when the target appeared meanwhile
                }

                if (shared.Count > 0)
                {
                    notes.Add("already there from an earlier export with the same content, left as it is: " + string.Join(", ", shared.Take(MaxErrors).Select(f => Path.GetFileName(f.To))) + ".");
                }

                var result = new WireObject
                {
                    { "format", format },
                    { "files", made.Take(MaxShown).Select(f => Shown(f.To, plan.FirstOrDefault(p => string.Equals(p.Name + "." + format, Path.GetFileName(f.To), StringComparison.OrdinalIgnoreCase)).Views)).ToList() },
                    { "count", made.Count },
                    { "elapsed_ms", clock.ElapsedMilliseconds },
                };
                if (notes.Count > 0)
                {
                    result["notes"] = notes;
                }

                return result;
            }
            finally
            {
                try
                {
                    Directory.Delete(temp, true);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>One file of the answer. A file of one sheet or view says which; one with several does not, nor does a picture next to a DWG (no <paramref name="views"/>).</summary>
        private static WireObject Shown(string file, List<View>? views)
        {
            var shown = new WireObject { { "path", file }, { "bytes", new FileInfo(file).Length } };
            if (views is { Count: 1 })
            {
                shown["view"] = Label(views[0]);
            }

            return shown;
        }

        // ---- what to export ----

        /// <summary>The views and sheets named by <c>views</c>, each once, in the given order; one error names every entry that cannot be exported.</summary>
        private static List<View> Views(Document doc, ToolArgs args)
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).ToList();
            var views = new List<View>();
            var unknown = new List<string?>();
            var errors = new List<string>();
            foreach (var key in args.List("views"))
            {
                try
                {
                    var view = Find.One(all, key, "view", v => (v as ViewSheet)?.SheetNumber, v => v.Name, Label);
                    if (!view.CanBePrinted)
                    {
                        errors.Add(Label(view) + " cannot be printed or exported.");
                    }
                    else if (views.All(v => v.Id != view.Id))
                    {
                        views.Add(view);
                    }
                }
                catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
                {
                    unknown.Add(WireValues.AsString(key));
                }
                catch (BridgeToolException ex)
                {
                    errors.Add(ex.Message);
                }
            }

            if (unknown.Count > 0)
            {
                errors.Insert(0, Find.NoMatch("view or sheet", string.Join("', '", unknown.Take(MaxErrors)), all.Where(v => v.CanBePrinted).Select(Label)).Message);
            }

            return errors.Count == 0
                ? views
                : throw new BridgeToolException(unknown.Count > 0 ? GatewayErrorCodes.NotFound : GatewayErrorCodes.ValidationFailed, "Nothing was exported. " + string.Join(" | ", errors.Take(MaxErrors)));
        }

        private static string Label(View v) => v is ViewSheet s ? "sheet " + s.SheetNumber + " '" + s.Name + "'" : ModelTools.KindOf(v.ViewType) + " '" + v.Name + "'";

        /// <summary>The files to write: one for all views, or one per view, with names that are valid and different.</summary>
        private static List<(string Name, List<View> Views)> Plan(Document doc, string? name, string format, List<View> views, bool combine, int nameLength)
        {
            if (name != null && name.EndsWith("." + format, StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - format.Length - 1);
            }

            if (combine || views.Count == 1)
            {
                name ??= views.Count == 1 ? TitleOf(views[0]) : DocumentSaveTools.TitleOf(doc);
                return new List<(string, List<View>)> { (ExportFiles.FileName(name, nameLength), views) };
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plan = new List<(string, List<View>)>();
            foreach (var view in views)
            {
                var wanted = ExportFiles.FileName(name, TitleOf(view), nameLength);
                var unique = wanted;
                for (var n = 2; !used.Add(unique); n++)
                {
                    unique = wanted + "_" + n;
                }

                plan.Add((unique, new List<View> { view }));
            }

            return plan;
        }

        private static string TitleOf(View v) => (v is ViewSheet s ? s.SheetNumber : ModelTools.KindOf(v.ViewType)) + " - " + v.Name;

        // ---- formats ----

        private static Writer Pdf(Document doc, string? setup, List<View> views, bool combine, List<string> notes)
        {
            RequireViews(views, "pdf");
            var options = setup == null
                ? new PDFExportOptions()
                : ExportPDFSettings.FindByName(doc, Named(setup, "PDF export setup", ExportPDFSettings.ListNames(doc))).GetOptions();
            var drawings = views.Where(v => !(v is ViewSheet)).ToList();
            if (options.PaperFormat == ExportPaperFormat.Default && drawings.Count > 0)
            {
                // One view that is no sheet makes Revit fit every page of the file to Letter size.
                if (combine && drawings.Count < views.Count)
                {
                    throw ToolArgs.Invalid("Sheets keep their paper size only in a PDF without other views. Pass combine:false, or export these in a call of their own: " + string.Join(", ", drawings.Take(MaxErrors).Select(Label)) + ".");
                }

                notes.Add("Views that are not sheets have no paper size: Revit fitted them to Letter paper, not to scale. Place them on a sheet for a scaled PDF.");
            }

            options.Combine = true; // each call writes one file: Revit then takes FileName, not its naming rule
#if REVIT2025_OR_GREATER
            options.SetExportInBackground(false); // a setup may turn it on; the file must be there when the call returns
#endif
            return (folder, name, ids) =>
            {
                options.FileName = name;
                return doc.Export(folder, ids, options);
            };
        }

        private static Writer Dwg(Document doc, string? setup, List<View> views, List<string> notes)
        {
            RequireViews(views, "dwg");
            var setups = doc.IsFamilyDocument ? new List<string>() : BaseExportOptions.GetPredefinedSetupNames(doc);
            if (setup == null && setups.Count > 0)
            {
                notes.Add("setup not given: used Revit's default DWG settings. Setups in this model: " + string.Join(", ", setups.Take(MaxErrors)) + ".");
            }

            var options = setup == null ? new DWGExportOptions() : DWGExportOptions.GetPredefinedOptions(doc, Named(setup, "DWG export setup", setups));
            options.MergedViews = true; // otherwise every view on a sheet becomes a file of its own, linked as xref
            return (folder, name, ids) => doc.Export(folder, name, ids, options);
        }

        private static Writer Ifc(Document doc, string? setup, List<View> views, List<string> notes)
        {
            // The gateway has checked the document; in a Revit that it launched the sandbox is known here too.
            if (TemporaryView.Refusal(doc) is { } refusal)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, "doc_export to ifc " + EditVocabulary.IfcNeeds + " and works on sandbox copies only. '" + doc.Title + "': " + refusal + ". " + EditVocabulary.IfcWayOut);
            }

            if (views.Count > 1 || views.Any(v => !(v is View3D)))
            {
                throw ToolArgs.Invalid("ifc exports the whole model, or what one 3D view shows: leave 'views' out or pass one 3D view.");
            }

            if (setup == null)
            {
                setup = IFCVersion.IFC2x3CV2.ToString();
                notes.Add("setup not given: used IFC version " + setup + ".");
            }

            var version = Named(setup.Replace(" ", string.Empty), "IFC version", Enum.GetNames(typeof(IFCVersion)));
            var options = new IFCExportOptions { FileVersion = (IFCVersion)Enum.Parse(typeof(IFCVersion), version) };
            if (views.Count == 1)
            {
                options.FilterViewId = views[0].Id;
            }

            return (folder, name, _) =>
            {
                // Revit exports IFC only inside a transaction. It is always rolled back: an export must not change the model.
                NetworkCalculation.NeedsQuiet(doc, "the transaction that an IFC export needs");
                using (var t = new Transaction(doc, "RevitAgent: doc_export"))
                {
                    t.Start();
                    t.SetFailureHandlingOptions(t.GetFailureHandlingOptions().SetClearAfterRollback(true));
                    try
                    {
                        return doc.Export(folder, name, options);
                    }
                    finally
                    {
                        ModelEdit.End(doc, t.RollBack, onlyViews: true);
                    }
                }
            };
        }

        private static void RequireViews(List<View> views, string format)
        {
            if (views.Count == 0)
            {
                throw ToolArgs.Invalid(format + " needs 'views': sheet numbers, view names or ids. List them with model_query_elements (category \"Sheets\" or \"Views\").");
            }
        }

        private static string Named(string name, string what, IEnumerable<string> names) =>
            names.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) ?? throw Find.NoMatch(what, name, names);

        // ---- files ----

        /// <summary>Runs one export and leaves its file under the planned name, whatever name Revit gave it.</summary>
        private static void WriteFile(Writer write, string folder, string name, string format, List<ElementId> views)
        {
            var file = Path.Combine(folder, name + "." + format);
            var before = Directory.GetFiles(folder);
            string? problem;
            try
            {
                problem = write(folder, name, views) ? null : "Revit reported a failure.";
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                problem = ModelEdit.Reason(ex);
            }

            if (problem == null && !File.Exists(file) && Directory.GetFiles(folder, "*." + format).Except(before).FirstOrDefault() is { } other)
            {
                File.Move(other, file);
            }

            if (problem != null || !File.Exists(file) || new FileInfo(file).Length == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.TargetNotReady, "Could not export '" + name + "' as " + format + ", so no file was written: " + (problem ?? "Revit produced no output (is the view empty?)."));
            }
        }

        private static void RefuseTaken(IEnumerable<string> files, string advice)
        {
            var taken = files.Where(File.Exists).ToList();
            if (taken.Count > 0)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "Nothing was exported: " + string.Join(", ", taken.Take(MaxErrors).Select(f => "'" + f + "'")) + " already exists; doc_export only writes new files. " + advice);
            }
        }
    }
}
