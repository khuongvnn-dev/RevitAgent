namespace RevitAgent.Core.Revit;

/// <summary>
/// The questions to the owner about dialog windows, so that nobody asks him twice at the same time about one window: a readiness wait
/// with escalate_dialogs and the watchdog can both notice it. Thread-safe.
/// </summary>
public sealed class OwnerQuestions<TAnswer>
{
    private readonly Dictionary<IntPtr, Task<TAnswer>> _asked = new();

    /// <summary>The question about this window that is still open, or null.</summary>
    public Task<TAnswer>? Open(IntPtr hwnd)
    {
        lock (_asked)
        {
            return _asked.TryGetValue(hwnd, out var question) && !question.IsCompleted ? question : null;
        }
    }

    /// <summary>
    /// For a wait that has to know the answer: asks, or joins the question that is still open. That one may be the watchdog's, whose timeout
    /// presses nothing, so when it ends without an answer (<paramref name="isAnswer"/>) or is withdrawn, the wait asks itself.
    /// </summary>
    public async Task<TAnswer> AskOrJoinAsync(IntPtr hwnd, Func<Task<TAnswer>> ask, Func<TAnswer, bool> isAnswer, CancellationToken ct)
    {
        if (Open(hwnd) is { } open)
        {
            try
            {
                var joined = await open.WaitAsync(ct).ConfigureAwait(false);
                if (isAnswer(joined))
                {
                    return joined;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // withdrawn by the one who asked
            }
        }

        return await Ask(hwnd, ask).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks and returns the new question. While a question about this window is open, that one is returned and nobody is asked; with
    /// <paramref name="onlyOnce"/> also when it is over, whatever came of it.
    /// </summary>
    public Task<TAnswer> Ask(IntPtr hwnd, Func<Task<TAnswer>> ask, bool onlyOnce = false)
    {
        lock (_asked)
        {
            if (_asked.TryGetValue(hwnd, out var earlier) && (onlyOnce || !earlier.IsCompleted))
            {
                return earlier;
            }

            return _asked[hwnd] = Task.Run(ask);
        }
    }
}
