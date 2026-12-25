using System.Windows.Threading;

namespace RevitAgent.Tests.Host;

/// <summary>Runs a test body on an STA thread with a dispatcher: collection views only take changes from the thread that made them.</summary>
internal static class UiThread
{
    // One WPF thread at a time: the first use of WPF on several threads at once can block all of them for good.
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public static async Task RunAsync(Func<Task> body)
    {
        await OneAtATime.WaitAsync();
        try
        {
            await RunOnOwnThreadAsync(body);
        }
        finally
        {
            OneAtATime.Release();
        }
    }

    private static async Task RunOnOwnThreadAsync(Func<Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                    done.SetResult();
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }
}
