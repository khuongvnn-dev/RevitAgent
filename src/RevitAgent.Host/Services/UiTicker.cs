namespace RevitAgent.Host.Services;

using System;
using System.Threading;
using System.Windows.Threading;

/// <summary>
/// A steady tick on the window's thread that does not depend on Windows timer messages, as a DispatcherTimer does. Seen once
/// (2026-12-24): those messages stopped while Revit stood at a dialog, and the dashboard showed old state for minutes, until
/// somebody clicked in it. It also keeps ticking after a tick that failed.
/// </summary>
public sealed class UiTicker : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _tick;
    private readonly TimeSpan _interval;
    private readonly Timer _timer;
    private int _queued;

    public UiTicker(Dispatcher dispatcher, TimeSpan interval, Action tick)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _tick = tick ?? throw new ArgumentNullException(nameof(tick));
        _interval = interval;
        _timer = new Timer(_ => Queue(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public void Start() => _timer.Change(_interval, _interval);

    public void Dispose() => _timer.Dispose();

    private void Queue()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1)
        {
            return; // the window is still busy with the tick before
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Normal, Run);
    }

    private void Run()
    {
        Volatile.Write(ref _queued, 0);
        _tick();
    }
}
