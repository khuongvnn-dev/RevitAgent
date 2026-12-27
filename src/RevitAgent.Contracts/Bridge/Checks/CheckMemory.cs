namespace RevitAgent.Contracts.Bridge.Checks
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>What is different from the call before with the same question.</summary>
    public sealed class CheckChange
    {
        internal CheckChange(HashSet<string> added, int gone, double secondsAgo)
        {
            Added = added;
            Gone = gone;
            SecondsAgo = secondsAgo;
        }

        /// <summary>The keys of the findings that were not there.</summary>
        public HashSet<string> Added { get; }

        /// <summary>How many findings of then are not there any more.</summary>
        public int Gone { get; }

        public double SecondsAgo { get; }
    }

    /// <summary>
    /// Remembers the findings of the last calls, so that an agent can ask before and after a change and is told what is new, without sending
    /// the first answer back. Only calls that asked exactly the same are compared, and only when both looked at everything they wanted to.
    /// </summary>
    public sealed class CheckMemory
    {
        private const int Kept = 60;

        private readonly List<Entry> _entries = new List<Entry>(); // the last used at the end

        /// <param name="question">Model, check, scope and everything else that changes the findings.</param>
        /// <param name="nextPage">The caller reads on in the same answer: it is compared with what the first page was compared with.</param>
        /// <returns>Null when there is nothing to compare with.</returns>
        public CheckChange? Compare(string question, IEnumerable<string> keys, bool nextPage, double now)
        {
            var found = new HashSet<string>(keys);
            var entry = _entries.FirstOrDefault(e => e.Question == question);
            if (entry == null)
            {
                _entries.Add(new Entry(question) { Now = found, At = now });
                if (_entries.Count > Kept)
                {
                    _entries.RemoveAt(0);
                }

                return null;
            }

            _entries.Remove(entry);
            _entries.Add(entry);
            if (!nextPage)
            {
                (entry.Before, entry.BeforeAt) = (entry.Now, entry.At);
                (entry.Now, entry.At) = (found, now);
            }

            return entry.Before == null ? null : new CheckChange(new HashSet<string>(found.Where(k => !entry.Before.Contains(k))), entry.Before.Count(k => !found.Contains(k)), now - entry.BeforeAt);
        }

        private sealed class Entry
        {
            public Entry(string question) => Question = question;

            public string Question { get; }

            public HashSet<string>? Before { get; set; }

            public double BeforeAt { get; set; }

            public HashSet<string> Now { get; set; } = new HashSet<string>();

            public double At { get; set; }
        }
    }
}
