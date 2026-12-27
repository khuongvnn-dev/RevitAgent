namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What Revit could not read of a document, written down where it happens. One broken solid must neither end a check nor be forgotten by it:
    /// the readers go on without it, and the result names it as not checked.
    /// </summary>
    internal sealed class Unread
    {
        private readonly List<(string Reason, object Id)> _all = new List<(string Reason, object Id)>();
        private readonly HashSet<(string Reason, object Id)> _known = new HashSet<(string Reason, object Id)>();

        /// <param name="id">The id of the element, with the name of its link when it is in one.</param>
        public void Add(string reason, object id)
        {
            if (_known.Add((reason, id)))
            {
                _all.Add((reason, id));
            }
        }

        /// <summary>Gives everything to <paramref name="result"/> and starts anew.</summary>
        public void Tell(CheckResult result)
        {
            foreach (var (reason, id) in Take())
            {
                result.NotChecked(reason, id);
            }
        }

        /// <summary>The same as sentences, for a tool that has no result with a list of what was not checked.</summary>
        public List<string> Notes() => Take().GroupBy(a => a.Reason).Select(g => "not looked at: " + g.Count() + " x " + g.Key + " (" + string.Join(", ", g.Take(10).Select(a => a.Id)) + ").").ToList();

        private List<(string Reason, object Id)> Take()
        {
            var all = _all.ToList();
            _all.Clear();
            _known.Clear();
            return all;
        }
    }

    /// <summary>Several ways to the same thing, for what one way cannot do with some elements.</summary>
    internal static class Attempt
    {
        private const int MaxText = 120;

        /// <summary>What the first way gives that neither fails nor gives null; null when none does, with the first error in <paramref name="why"/>.</summary>
        /// <typeparam name="TError">Only errors of this kind are a reason to try the next way.</typeparam>
        public static T? First<T, TError>(out string why, params Func<T?>[] ways)
            where T : class
            where TError : Exception
        {
            why = string.Empty;
            foreach (var way in ways)
            {
                try
                {
                    if (way() is { } found)
                    {
                        return found;
                    }
                }
                catch (TError ex)
                {
                    why = why.Length > 0 ? why : Why(ex);
                }
            }

            return null;
        }

        /// <summary>The first line of an error, short enough to group by.</summary>
        public static string Why(Exception ex)
        {
            var line = ex.Message.Split('\n')[0].Trim().TrimEnd('.');
            return line.Length > MaxText ? line.Substring(0, MaxText) + "..." : line;
        }
    }

    /// <summary>Many small findings of one kind told as one: how many, the worst, and the first ids with the worst ones in front.</summary>
    public sealed class Fold
    {
        public const int MaxIds = 20;

        private Fold(string key, List<(long Id, double Value)> all)
        {
            Key = key;
            Count = all.Count;
            Worst = all[0].Value;
            Ids = all.Take(MaxIds).Select(a => a.Id).ToList();
        }

        public string Key { get; }

        public int Count { get; }

        /// <summary>The value of the first id, with its sign.</summary>
        public double Worst { get; }

        public List<long> Ids { get; }

        /// <param name="largest">The worst is the one farthest from 0; else the one nearest to it.</param>
        public static List<Fold> By(IEnumerable<(string Key, long Id, double Value)> all, bool largest) =>
            all.GroupBy(a => a.Key, StringComparer.Ordinal)
                .Select(g => new Fold(g.Key, g.OrderBy(a => largest ? -Math.Abs(a.Value) : Math.Abs(a.Value)).ThenBy(a => a.Id).Select(a => (a.Id, a.Value)).ToList()))
                .OrderByDescending(f => f.Count).ThenBy(f => f.Key, StringComparer.Ordinal).ToList();
    }
}
