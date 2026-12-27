using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace RevitAgent.Core.Ui;

/// <summary>
/// An application that needs longer than the time limit of a question answers it all the same, and UI Automation takes that for the answer
/// to the next question: for a while each element gets what belongs to the one asked before (live 2026-12-28 in Revit's main window: the
/// panel "Select" held the buttons of "Build"; three seconds without a question put it right). So nothing is asked for that long after a
/// time limit, and for a while the runtime id of an answer is compared with that of the element that was asked.
/// </summary>
public sealed class LateAnswers
{
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Doubt = TimeSpan.FromSeconds(30);

    private readonly Action<TimeSpan> _wait;
    private readonly Func<TimeSpan> _clock;
    private TimeSpan _doubtUntil = TimeSpan.MinValue;

    public LateAnswers(Action<TimeSpan> wait, Func<TimeSpan> clock) => (_wait, _clock) = (wait, clock);

    /// <summary>For the whole process: the answers get mixed up between the application and this process, not in one object.</summary>
    public static LateAnswers Shared { get; } = new(Thread.Sleep, () => TimeSpan.FromMilliseconds(Environment.TickCount64));

    public IUIAutomationElement Ask(IUIAutomationElement element, IUIAutomationCacheRequest request) =>
        Ask(() => element.BuildUpdatedCache(request), () => RuntimeId(element), RuntimeId);

    /// <summary>Throws a COMException (element not available) when the answer still belongs to another element after a pause.</summary>
    public T Ask<T>(Func<T> question, Func<int[]?> asked, Func<T, int[]?> answered)
    {
        for (var again = false; ; again = true)
        {
            T answer;
            try
            {
                answer = question();
            }
            catch (Exception ex) when (ex.HResult == UiaCore.UiaTimeout)
            {
                _wait(Pause);
                _doubtUntil = _clock() + Doubt;
                throw;
            }

            if (_clock() > _doubtUntil || asked() is not { } expected || answered(answer) is not { } told || told.AsSpan().SequenceEqual(expected))
            {
                return answer;
            }

            if (again)
            {
                throw new COMException("UI Automation gave the answer to another question.", UiaCore.UiaElementNotAvailable);
            }

            _wait(Pause);
        }
    }

    private static int[]? RuntimeId(IUIAutomationElement element)
    {
        try
        {
            return element.GetCachedPropertyValue(UIA_PropertyIds.UIA_RuntimeIdPropertyId) as int[];
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            return null; // it was not asked for
        }
    }
}
