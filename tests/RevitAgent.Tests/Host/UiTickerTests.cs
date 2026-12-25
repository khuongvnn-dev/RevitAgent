using System.Windows.Threading;
using RevitAgent.Host.Services;

namespace RevitAgent.Tests.Host;

public class UiTickerTests
{
    [Fact]
    public async Task TicksOnTheWindowThread_GoesOnAfterAFailedTick_AndStopsWhenDisposed() => await UiThread.RunAsync(async () =>
    {
        var window = Environment.CurrentManagedThreadId;
        var ticks = 0;
        var elsewhere = false;
        Dispatcher.CurrentDispatcher.UnhandledException += (_, args) => args.Handled = args.Exception.Message == "one bad tick";
        var ticker = new UiTicker(Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(20), () =>
        {
            elsewhere |= Environment.CurrentManagedThreadId != window;
            if (++ticks == 2)
            {
                throw new InvalidOperationException("one bad tick");
            }
        });

        await Task.Delay(80);
        Assert.Equal(0, ticks); // not started yet

        ticker.Start();
        for (var i = 0; i < 200 && ticks < 5; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(ticks >= 5);
        Assert.False(elsewhere);

        ticker.Dispose();
        await Task.Delay(60);
        var atStop = ticks;
        await Task.Delay(150);
        Assert.Equal(atStop, ticks);
    });

    [Fact]
    public async Task ABusyWindow_GetsOneTickAfterwards_NotAllTheMissedOnes() => await UiThread.RunAsync(async () =>
    {
        var ticks = 0;
        using var ticker = new UiTicker(Dispatcher.CurrentDispatcher, TimeSpan.FromMilliseconds(10), () => ticks++);
        ticker.Start();
        Thread.Sleep(300); // the window is busy
        Assert.Equal(0, ticks);
        await Dispatcher.Yield(DispatcherPriority.Background);
        Assert.InRange(ticks, 1, 3);
    });
}
