namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The runs that an item of the kinds sleeve, hanger and opening names (ids in <c>element</c> or <c>for</c>, or a category with a level or a
    /// view) and the hosts around them, read the same way as model_check does.
    /// </summary>
    internal sealed class RunScope
    {
        private const int Seconds = 200; // of the 300 of the tool; placing takes the rest

        private readonly CreateItem _item;
        private readonly CheckResult _result = new CheckResult(CheckVocabulary.Penetrations);

        /// <param name="runs">The property with the ids of the runs.</param>
        /// <param name="usual">Categories of the hosts when the caller names none; null: those of model_check.</param>
        public RunScope(CreateItem item, string runs = "element", IEnumerable<string>? usual = null)
        {
            _item = item;
            var ids = item.IdList(runs);
            if (ids.Count == 0 && !item.Has("category"))
            {
                throw ToolArgs.Invalid("Name the runs: '" + runs + "' = ids of pipes, ducts, cable trays or conduits, or 'category' (OST_PipeCurves, OST_DuctCurves, OST_CableTray, OST_Conduit), with 'level' or 'view' for a part of the model.");
            }

            var hosts = item.Key("hosts") is List<object?> list ? list : item.Has("hosts") ? new List<object?> { item.Key("hosts") } : new List<object?>();
            var named = hosts.Count > 0;
            hosts = named || usual == null ? hosts : usual.Cast<object?>().ToList();
            var args = new WireObject
            {
                { "document", item.Context.Args.Raw["document"] },
                { "units", item.Unit!.Name },
                { "against", hosts },
                { "max_seconds", (long)Seconds },
            };
            if (ids.Count > 0)
            {
                args["ids"] = ids.Select(i => (object?)i).ToList();
            }

            if (item.Has("category"))
            {
                args["categories"] = new List<object?> { item.Key("category") };
            }

            if (item.Has("level"))
            {
                args["level"] = item.Key("level");
            }

            if (item.Has("view"))
            {
                args["view_id"] = Ids.Of(Find.View(item.Doc, item.Key("view")).Id);
            }

            item.Doc.Regenerate(); // runs made by earlier items of the same call
            Check = new CheckRun(new ToolContext(item.Context.App, new ToolArgs(args), item.Context.Runtime, item.Context.Dialogs));
            var others = Check.Elements.Where(e => !MepReader.IsRun(e) && !(e is FabricationPart)).ToList();
            if (others.Count > 0 && others.Count == Check.Elements.Count)
            {
                throw ToolArgs.Invalid("Not a pipe, duct, cable tray or conduit: " + string.Join(", ", others.Take(10).Select(e => Ids.Of(e.Id) + " (" + e.Category?.Name + ")")) + ".");
            }

            if (Check.Elements.Count == 0)
            {
                item.Notes.Add("the scope holds no pipe, duct, cable tray or conduit: check category, level and view.");
            }

            HostText = !named ? "a wall, floor, roof or beam" : string.Join(" or ", hosts.Select(WireValues.AsString));
        }

        public CheckRun Check { get; }

        public CheckUnit Unit => Check.Unit;

        /// <summary>The host categories in words, for messages.</summary>
        public string HostText { get; }

        /// <summary>The hosts that the item names by their ids, in the model itself. Those without a body are told by <see cref="Places"/>.</summary>
        public List<Element> NamedHosts() => Check.AgainstElements(new CheckResult(CheckVocabulary.Penetrations));

        /// <summary>Where the runs go through hosts, with the sleeve that is there already.</summary>
        /// <param name="andUsual">Also walls, floors, roofs and beams when the caller named other hosts: what he named is for something else than going through.</param>
        public List<PenetrationCheck.Place> Places(bool andUsual = false)
        {
            var places = PenetrationCheck.Places(Check, _result, andUsual ? PenetrationCheck.UsualHosts().Union(Check.Against).ToList() : null);
            if (_result.Stopped)
            {
                StopWhenLate(always: true);
            }

            if (!andUsual && places.RemoveAll(p => p.Lying != null) is > 0 and var lying)
            {
                _item.Notes.Add(lying + " run(s) of the scope lie along inside a host (a floor build-up, a chase) and do not go through it there: left out. model_check penetrations lists them (along_inside_host).");
            }

            return places;
        }

        public Level LevelOf(long run) =>
            LevelReader.LevelOf(_item.Doc.GetElement(Ids.Make(run))) ?? CreateModelKinds.Levels(_item.Doc).FirstOrDefault()
            ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no level. Create one first (kind 'level').");

        /// <summary>Ends the call before the gateway stops waiting for it: half a row of sleeves would be worse than none.</summary>
        public void StopWhenLate(bool always = false)
        {
            if (always || Check.Clock.IsOver)
            {
                throw new BridgeToolException(GatewayErrorCodes.Timeout, "more than " + Seconds + " s for this scope. Take fewer runs per call: one 'level', one 'category', or ids in 'element'.");
            }
        }

        /// <summary>Tells which runs and links could not be looked at, so that nobody takes the list for complete.</summary>
        public void NoteNotChecked()
        {
            Check.TellUnread(_result);
            if (_result.ToWire(Check.Clock, 0, 0)["not_checked"] is WireObject missed && missed["reasons"] is IEnumerable<WireObject> reasons)
            {
                foreach (var reason in reasons)
                {
                    _item.Notes.Add("not looked at: " + WireValues.AsString(reason["count"]) + " x " + WireValues.AsString(reason["reason"]) + " (" + string.Join(", ", ((IEnumerable<object?>)reason["ids"]!).Take(10).Select(WireValues.AsString)) + ").");
                }
            }
        }
    }
}
