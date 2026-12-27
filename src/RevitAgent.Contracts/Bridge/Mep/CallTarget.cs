namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The document of a call that gives Revit's thread back and comes again (<see cref="QuietWork{TApp}"/>). Each time it is found anew, by its name or as
    /// the active one, and while the call waits the user can activate, close or reopen another. Then the call must end: the gateway has allowed it for the
    /// first document, and the next one may be an original.
    /// </summary>
    /// <typeparam name="TDoc">Document; another type in tests.</typeparam>
    internal sealed class CallTarget<TDoc>
        where TDoc : class
    {
        private readonly string _tool;
        private readonly Func<TDoc, TDoc, bool> _isSame;
        private readonly Func<TDoc, string> _name;
        private TDoc? _first;
        private string _firstName = string.Empty; // a closed document does not tell its name

        /// <param name="isSame">Whether the first one is still open and the second one is it.</param>
        public CallTarget(string tool, Func<TDoc, TDoc, bool> isSame, Func<TDoc, string> name) => (_tool, _isSame, _name) = (tool, isSame, name);

        /// <summary>Remembers the first document; CONFLICT when it is another one later.</summary>
        /// <param name="now">What the call would work on now; null when that cannot be told.</param>
        public void Look(TDoc? now)
        {
            if (_first == null)
            {
                (_first, _firstName) = (now, now == null ? string.Empty : _name(now));
                return;
            }

            if (now != null && _isSame(_first, now))
            {
                return;
            }

            var other = now == null ? null : _name(now);
            throw new BridgeToolException(
                GatewayErrorCodes.Conflict,
                "'" + _tool + "' did NOT run: it was asked for '" + _firstName + "' and waited for Revit's network calculation, and meanwhile "
                + (other == null ? "that document was closed, or another one with its name was opened"
                    : other == _firstName ? "that document was closed and another one with its name is in its place"
                    : "'" + other + "' became the active document")
                + ". See doc_list_open, then call again and name the 'document'.");
        }
    }
}
