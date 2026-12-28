namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The answer of one check. It decides which word the result gets, and never says "clean" for something that was not looked at: an
    /// element that could not be read is counted and named, a check that ran out of time says after how many elements, and a check
    /// without anything in its scope says "nothing to check".
    /// </summary>
    internal sealed class CheckResult
    {
        public const string Problems = "problems";
        public const string Clean = "clean";
        public const string NothingToCheck = "nothing to check";
        public const string Incomplete = "incomplete";

        private const int MaxIds = 20;

        private readonly List<(double Rank, string Key, bool Problem, Func<WireObject> Item)> _found = new List<(double Rank, string Key, bool Problem, Func<WireObject> Item)>();
        private readonly List<(string Reason, List<object?> Ids)> _notChecked = new List<(string Reason, List<object?> Ids)>();
        private readonly HashSet<(string Reason, object? Id)> _told = new HashSet<(string Reason, object? Id)>();

        public CheckResult(string check) => Check = check;

        public string Check { get; }

        /// <summary>How many things the check has to look at, and what they are ("runs", "elements", "pairs").</summary>
        public int InScope { get; set; }

        public string Of { get; set; } = "elements";

        /// <summary>How many of them it did look at.</summary>
        public int Checked { get; set; }

        /// <summary>Set when time was over; the text tells the rest.</summary>
        public bool Stopped { get; private set; }

        /// <summary>Numbers of the check itself, such as how many passes have a sleeve.</summary>
        public WireObject Summary { get; } = new WireObject();

        public List<string> Notes { get; } = new List<string>();

        public int Found => _found.Count;

        public int NotCheckedCount => _notChecked.Sum(n => n.Ids.Count);

        public bool Complete => !Stopped && NotCheckedCount == 0;

        public string Result => _found.Any(f => f.Problem) ? Problems
            : Complete && InScope == 0 ? NothingToCheck
            : Complete ? Clean
            : Incomplete;

        /// <param name="rank">The lowest rank comes first in the list, whatever part of it the caller asks for.</param>
        /// <param name="key">Names the finding; the same in every call as long as it is the same finding.</param>
        /// <param name="problem">False for something that is only listed, such as a pass with a fitting sleeve.</param>
        /// <param name="item">Made only when the item is on the page that is returned.</param>
        public void Add(double rank, string key, Func<WireObject> item, bool problem = true) => _found.Add((rank, key, problem, item));

        /// <summary>The keys of the problems, to compare them with those of another call.</summary>
        public IEnumerable<string> Keys => _found.Where(f => f.Problem).Select(f => f.Key);

        /// <summary>What is different from the call before; new problems then come first and are marked.</summary>
        public CheckChange? Change { get; set; }

        /// <summary>Names something the check could not look at, once per reason. <paramref name="id"/>: an element id, or a text for something else.</summary>
        public void NotChecked(string reason, object? id)
        {
            if (!_told.Add((reason, id)))
            {
                return;
            }

            var entry = _notChecked.FirstOrDefault(n => n.Reason == reason);
            if (entry.Ids == null)
            {
                _notChecked.Add(entry = (reason, new List<object?>()));
            }

            entry.Ids.Add(id);
        }

        /// <summary>Whether <paramref name="id"/> was named as something that could not be looked at.</summary>
        public bool IsNotChecked(object id) => WhyNotChecked(id) != null;

        /// <summary>The first reason why <paramref name="id"/> could not be looked at; null when nothing was in the way.</summary>
        public string? WhyNotChecked(object id) => _told.Where(t => Equals(t.Id, id)).Select(t => t.Reason).FirstOrDefault();

        /// <summary>
        /// Does the work for one element or one pair. An error in it is told for this one only, and the check goes on with the next: a single broken
        /// element of a link must not take the answer about all others away.
        /// </summary>
        /// <typeparam name="TError">The errors of Revit; anything else is a mistake of ours and goes on up.</typeparam>
        /// <param name="doing">"Revit gave an error while ...".</param>
        public bool Try<TError>(string doing, object? id, Action work)
            where TError : Exception
        {
            try
            {
                work();
                return true;
            }
            catch (TError ex)
            {
                NotChecked("Revit gave an error while " + doing + ": " + Attempt.Why(ex), id);
                return false;
            }
        }

        /// <summary>True when the time is over; the check must then end its loop.</summary>
        public bool StopIfOver(CheckClock clock)
        {
            Stopped |= clock.IsOver;
            return Stopped;
        }

        /// <summary>A finding whose element cannot be described stays a finding.</summary>
        private static WireObject Describe(string key, Func<WireObject> item)
        {
            try
            {
                return item();
            }
            catch (Exception ex)
            {
                return new WireObject { { "finding", key }, { "error", "Revit could not describe it: " + Attempt.Why(ex) } };
            }
        }

        public WireObject ToWire(CheckClock clock, int offset, int limit)
        {
            bool IsNew((double Rank, string Key, bool Problem, Func<WireObject> Item) f) => f.Problem && Change?.Added.Contains(f.Key) == true;
            var page = _found.Select((f, i) => (f, i)).OrderBy(x => x.f.Problem ? 0 : 1).ThenBy(x => IsNew(x.f) ? 0 : 1).ThenBy(x => x.f.Rank).ThenBy(x => x.i).Skip(offset).Take(limit).Select(x =>
            {
                var item = Describe(x.f.Key, x.f.Item);
                if (IsNew(x.f))
                {
                    item["new"] = true;
                }

                return item;
            }).ToList();
            var o = new WireObject
            {
                { "check", Check },
                { "result", Result },
                { "in_scope", InScope },
                { "checked", Checked },
                { "of", Of },
                { "found", Found },
                { "complete", Complete },
            };
            if (Change != null)
            {
                o["since_last_call"] = new WireObject { { "seconds_ago", (long)Change.SecondsAgo }, { "new", Change.Added.Count }, { "gone", Change.Gone } };
            }

            if (Stopped)
            {
                o["stopped"] = "Stopped after " + Checked + " of " + InScope + " " + Of + ": the time was over (" + WireValues.AsString(clock.Seconds) + " s for the whole call). "
                    + "The rest was not looked at. Narrow the scope (categories, level, view_id, ids), ask for fewer checks, or raise max_seconds.";
            }

            if (NotCheckedCount > 0)
            {
                o["not_checked"] = new WireObject
                {
                    { "count", NotCheckedCount },
                    { "reasons", _notChecked.OrderByDescending(n => n.Ids.Count).Select(n => new WireObject { { "reason", n.Reason }, { "count", n.Ids.Count }, { "ids", n.Ids.Take(MaxIds).ToList() } }).ToList() },
                };
            }

            foreach (var entry in Summary)
            {
                o[entry.Key] = entry.Value;
            }

            if (Notes.Count > 0)
            {
                o["notes"] = Notes;
            }

            if (Found > 0)
            {
                o["offset"] = offset;
                o["returned"] = page.Count;
                o["truncated"] = offset + page.Count < Found;
                o["items"] = page;
            }

            return o;
        }
    }
}
