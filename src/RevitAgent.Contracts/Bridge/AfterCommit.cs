namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>The transaction was committed, but nothing is left of it in the model: the one error that a read-back may end a call with.</summary>
    internal sealed class NothingDoneException : BridgeToolException
    {
        public NothingDoneException(string code, string message)
            : base(code, message)
        {
        }
    }

    /// <summary>
    /// What a changing tool reads back after its commit. The model is changed by then, so whatever goes wrong becomes a note and never an error: an
    /// error tells the caller that nothing was changed, and it would send the call again and get everything twice. Compiled into the Bridge as
    /// linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class AfterCommit
    {
        /// <param name="readBack">The full answer.</param>
        /// <param name="least">What is known without asking Revit, such as the ids of new elements: the answer when the full one fails.</param>
        /// <param name="log">Gets the failure, for the log file: the answer has no stack trace.</param>
        public static WireObject Read(Func<WireObject> readBack, Func<WireObject>? least = null, Action<Exception>? log = null)
        {
            try
            {
                return readBack();
            }
            catch (Exception ex) when (!(ex is NothingDoneException))
            {
                log?.Invoke(ex);
                var result = least?.Invoke() ?? new WireObject();
                result["changed"] = true;
                var notes = (result["notes"] as IEnumerable ?? new object[0]).Cast<object?>().ToList();
                notes.Add("The change is made, but it could not be read back: " + ex.Message.Replace("\r", string.Empty).Replace("\n", " ").Trim().TrimEnd('.')
                    + ". Do not send the call again; look at the model with model_query_elements or view_export_image.");
                result["notes"] = notes;
                return result;
            }
        }
    }
}
