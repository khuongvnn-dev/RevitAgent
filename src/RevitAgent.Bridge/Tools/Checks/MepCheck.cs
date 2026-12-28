namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check open_ends and joints: what is not connected, and what is connected but does not fit.</summary>
    internal static class MepCheck
    {
        public static CheckResult RunOpenEnds(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.OpenEnds);
            var scope = new HashSet<long>(run.Elements.Select(e => Ids.Of(e.Id)));
            var (ends, owners) = (new List<OpenEnd>(), new List<(Element Element, int Connector)>());
            var runs = new List<(long Element, string Kind, RunBody Body)>();

            // The other end may lie outside the scope, so the whole model is read; only the ends of the scope are reported.
            foreach (var e in run.MepElements)
            {
                result.Try<RevitException>("reading its ends, so they were not looked at", Ids.Of(e.Id), () => Read(e));
            }

            void Read(Element e)
            {
                var id = Ids.Of(e.Id);
                var own = scope.Contains(id);
                var all = MepReader.Ends(e);
                if (own && all.Count > 0)
                {
                    result.InScope++;
                    if (result.StopIfOver(run.Clock))
                    {
                        return;
                    }

                    result.Checked++;
                }

                foreach (var c in all.Where(c => !c.IsConnected))
                {
                    ends.Add(new OpenEnd(id, ModelSource.Of(c.Origin), c.Domain.ToString()));
                    owners.Add((e, c.Id));
                }

                if (all.Count > 0 && MepReader.IsRun(e) && MepReader.Body(e, out _) is { } body)
                {
                    runs.Add((id, all[0].Domain.ToString(), body));
                }
            }

            var nearest = OpenEnds.Nearest(ends);
            var sides = OpenEnds.AtSide(ends, runs, run.Graph.AreNeighbours);
            int near = 0, atSide = 0;
            for (var i = 0; i < ends.Count; i++)
            {
                if (!scope.Contains(ends[i].Element))
                {
                    continue;
                }

                var (end, owner, other, side) = (ends[i], owners[i].Element, nearest[i], sides.TryGetValue(i, out var s) ? s : (Run: -1, Gap: 0));
                var isNear = other.Index >= 0 && other.Distance <= OpenEnds.NearMiss;
                if (isNear && side.Run >= 0 && runs[side.Run].Element == ends[other.Index].Element)
                {
                    side = (-1, 0); // the end of that run is what is missing, not a tee in its side
                }

                near += isNear ? 1 : 0;
                atSide += side.Run >= 0 ? 1 : 0;
                result.Add(isNear ? other.Distance : side.Run >= 0 ? OpenEnds.NearMiss + 1 : 1000 + Math.Min(other.Distance, 1e9), end.Element + "/" + owners[i].Connector, () =>
                {
                    var o = run.Describe(owner);
                    if (MepReader.SizeText(owner) is { Length: > 0 } size)
                    {
                        o["size"] = size;
                    }

                    if (MepReader.SystemName(owner) is { Length: > 0 } system)
                    {
                        o["system"] = system;
                    }

                    o["at"] = run.Unit.Point(end.At);
                    if (other.Index >= 0)
                    {
                        o["nearest_open_end"] = new WireObject { { "id", ends[other.Index].Element }, { "distance", run.Unit.Length(other.Distance) }, { "near_miss", isNear } };
                    }

                    if (side.Run >= 0)
                    {
                        o["at_side_of"] = new WireObject { { "id", runs[side.Run].Element }, { "gap", run.Unit.Length(Math.Max(0, side.Gap)) }, { "missing", "a tee or a tap" } };
                    }

                    return o;
                });
            }

            result.Summary["near_misses"] = near;
            result.Summary["at_side_of_a_run"] = atSide;
            ReadCircuits(run, result);
            return result;
        }

        /// <summary>
        /// Sockets, lights and other electrical elements that no circuit with a panel feeds. Their connectors have no body and no neighbour, so
        /// they come after the open ends of the runs.
        /// </summary>
        private static void ReadCircuits(CheckRun run, CheckResult result)
        {
            int noCircuit = 0, noPanel = 0;
            var unfed = new List<long>();
            var isElectric = false;
            foreach (var e in run.Elements.Where(e => e is FamilyInstance))
            {
                result.Try<RevitException>("reading its electrical connectors, so they were not looked at", Ids.Of(e.Id), () =>
                {
                    var (ends, open) = ElectricReader.Ends(e, run.WithoutFeed);
                    if (ends == 0)
                    {
                        return;
                    }

                    isElectric = true;

                    if (MepReader.Ends(e).Count == 0)
                    {
                        result.InScope++; // the others are counted with their ends for pipes, ducts and trays
                        if (result.StopIfOver(run.Clock))
                        {
                            return;
                        }

                        result.Checked++;
                    }

                    if (open == 0)
                    {
                        return;
                    }

                    var circuits = ElectricReader.CircuitsOf(e);
                    var problem = run.WithoutFeed.Contains(Ids.Of(e.Id)) ? "no_feed" : circuits.All(c => c.BaseEquipment != null) ? "no_circuit" : "no_panel";
                    noCircuit += problem == "no_circuit" ? 1 : 0;
                    noPanel += problem == "no_panel" ? 1 : 0;
                    if (problem == "no_feed")
                    {
                        unfed.Add(Ids.Of(e.Id));
                    }

                    result.Add(2e9 + (problem == "no_feed" ? 0 : problem == "no_circuit" ? 1 : 2), Ids.Of(e.Id) + "/circuit", () =>
                    {
                        var o = run.Describe(e);
                        o["problem"] = problem;
                        o["system"] = string.Join(", ", ElectricReader.Systems(ElectricReader.Connectors(e)).Distinct());
                        if (circuits.Count > 0)
                        {
                            o["circuits"] = circuits.Select(c => Ids.Of(c.Id)).ToList();
                        }

                        return o;
                    });
                });
            }

            result.Summary["no_circuit"] = noCircuit;
            result.Summary["circuit_without_panel"] = noPanel;
            result.Summary["board_without_feed"] = unfed.Count;
            if (unfed.Count > 0)
            {
                result.Notes.Add(CircuitRules.FeedNote(run.WithoutFeed) + ".");
            }

            if (isElectric && run.UnreadBoards.Count > 0)
            {
                result.Notes.Add(CircuitRules.UnreadNote(run.UnreadBoards) + ".");
            }
        }

        public static CheckResult RunJoints(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Joints);
            var seen = new HashSet<string>();
            int joints = 0, taps = 0, sizes = 0, elbows = 0, odd = 0, falls = 0, wrongSizes = 0, bad = 0;
            foreach (var e in run.Elements.Where(e => MepReader.IsMep(e, run.Sources[0])))
            {
                result.InScope++;
                if (!result.StopIfOver(run.Clock))
                {
                    result.Try<RevitException>("reading its joints, so not all of them were looked at", Ids.Of(e.Id), () => Look(e));
                }
            }

            void Look(Element e)
            {
                result.Checked++;
                var own = JointsOf(e, out var tapped, out var unread);
                foreach (var joint in own)
                {
                    if (!seen.Add(joint.Key))
                    {
                        continue;
                    }

                    joints++;
                    if (joint.Differences.Count == 0)
                    {
                        continue;
                    }

                    bad++;
                    result.Add(0, joint.Key + string.Join(",", joint.Differences.Select(d => d.What)), () => new WireObject
                    {
                        { "problem", "joint" }, { "a", run.Describe(e) }, { "b", run.Describe(joint.Other) }, { "at", run.Unit.Point(joint.A.At) },
                        {
                            "differences", joint.Differences.Select(d => new WireObject
                            {
                                { "what", d.What }, { "a", Side(run, joint.A, d.What) }, { "b", Side(run, joint.B, d.What) }, { "by", d.What == "shape" ? null : d.IsAngle ? Math.Round(d.By, 1) : (object)run.Unit.Length(d.By) }, { "unit", d.What == "shape" ? null : d.IsAngle ? "degrees" : run.Unit.Name },
                            }).ToList()
                        },
                    });
                }

                taps += tapped;
                if (unread > 0)
                {
                    result.NotChecked("a connector of it cannot be read", Ids.Of(e.Id));
                }

                if (MepReader.IsRun(e))
                {
                    var known = run.Sizes.Has(e, out var wrong);
                    if (known == null)
                    {
                        result.NotChecked("no size table for this kind of run", Ids.Of(e.Id));
                    }
                    else
                    {
                        sizes++;
                    }

                    if (wrong.Count > 0)
                    {
                        wrongSizes++;
                        result.Add(1, "size " + Ids.Of(e.Id), () => With(run.Describe(e), ("problem", "size_not_in_table"), ("size", wrong.Select(w => run.Unit.Length(w.Size)).ToList()), ("nearest_in_table", wrong.Select(w => run.Unit.Length(w.Nearest)).ToList()), ("table", run.Sizes.NameFor(e))));
                    }
                }
                else if (IsElbow(e) && MepReader.Ends(e) is { Count: 2 } ends)
                {
                    elbows++;
                    var turn = Joints.Turn(MepReader.Out(ends[0]), MepReader.Out(ends[1]));
                    var oddBy = Joints.OddBy(MepReader.Out(ends[0]), MepReader.Out(ends[1]), out var byFall);
                    falls += byFall ? 1 : 0;
                    if (oddBy is { } by)
                    {
                        odd++;
                        result.Add(2, "elbow " + Ids.Of(e.Id), () => With(run.Describe(e), ("problem", "elbow_angle"), ("angle", Math.Round(turn, 2)), ("off_by", Math.Round(by, 2)), ("at", run.Unit.Point(Joints.Corner(ModelSource.Of(ends[0].Origin), MepReader.Out(ends[0]), ModelSource.Of(ends[1].Origin), MepReader.Out(ends[1]))))));
                    }
                }
            }

            result.Summary["joints"] = joints;
            result.Summary["bad_joints"] = bad;
            result.Summary["sizes"] = sizes;
            result.Summary["sizes_not_in_table"] = wrongSizes;
            result.Summary["elbows"] = elbows;
            result.Summary["odd_elbows"] = odd;
            if (elbows > 0)
            {
                result.Notes.Add("Usual elbow angles: " + string.Join(", ", Joints.UsualAngles.Select(a => WireValues.AsString(a))) + " degrees."
                    + (falls > 0 ? " " + falls + " elbow(s) differ from these only by the fall of a drain (up to " + WireValues.AsString(Joints.SteepestDrain * 100) + " %): they are right and not listed." : string.Empty));
            }

            if (taps > 0)
            {
                result.Notes.Add(taps + " taps on the side of a run were not compared: their size and direction differ from the run on purpose.");
            }

            return result;
        }

        /// <summary>The joints of an element with ends of others, and what does not agree there.</summary>
        public static List<Joint> JointsOf(Element e, out int taps, out int unread)
        {
            var result = new List<Joint>();
            (taps, unread) = (0, 0);
            foreach (var c in MepReader.Ends(e))
            {
                foreach (var other in MepReader.Joined(c))
                {
                    if (other.ConnectorType != ConnectorType.End)
                    {
                        taps++;
                        continue;
                    }

                    try
                    {
                        result.Add(new Joint(c, other));
                    }
                    catch (RevitException)
                    {
                        unread++;
                    }
                }
            }

            return result;
        }

        private static object? Side(CheckRun run, JointEnd end, string what)
        {
            switch (what)
            {
                case "shape":
                    return end.Shape;
                case "size":
                    return run.Unit.Size(end.Shape == "round", end.Width, end.Height);
                case "position":
                    return run.Unit.Point(end.At);
                default:
                    return null;
            }
        }

        private static bool IsElbow(Element e)
        {
            var part = (e as FamilyInstance)?.Symbol?.Family?.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
            return part is { HasValue: true } && ((PartType)part.AsInteger()).ToString().IndexOf("Elbow", StringComparison.Ordinal) >= 0;
        }

        internal static WireObject With(WireObject o, params (string Name, object? Value)[] more)
        {
            foreach (var (name, value) in more)
            {
                o[name] = value;
            }

            return o;
        }

        /// <summary>One joint, seen from one element.</summary>
        internal sealed class Joint
        {
            public Joint(Connector own, Connector other)
            {
                Other = other.Owner;
                (A, B) = (Read(own), Read(other));
                Differences = Joints.Differences(A, B);
                var (a, b) = (Ids.Of(own.Owner.Id) + "/" + own.Id, Ids.Of(other.Owner.Id) + "/" + other.Id);
                Key = string.CompareOrdinal(a, b) < 0 ? a + "-" + b : b + "-" + a;
            }

            /// <summary>The same from both sides.</summary>
            public string Key { get; }

            public Element Other { get; }

            public JointEnd A { get; }

            public JointEnd B { get; }

            public List<Difference> Differences { get; }

            private static JointEnd Read(Connector c)
            {
                var round = c.Shape == ConnectorProfileType.Round;
                var axes = c.CoordinateSystem;
                var trade = c.Owner is Autodesk.Revit.DB.Electrical.Conduit ? MepReader.Number(c.Owner, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM) : 0;
                return new JointEnd(
                    c.Shape.ToString().ToLowerInvariant(), round ? 2 * c.Radius : c.Width, round ? 0 : c.Height, ModelSource.Of(c.Origin), ModelSource.Of(axes.BasisZ), ModelSource.Of(axes.BasisX), c.Domain == Domain.DomainPiping, trade);
            }
        }
    }
}
