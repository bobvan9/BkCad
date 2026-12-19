using System.Windows.Threading;

// Every scenario shares one STA dispatcher (and process-wide Loc / BKCad_DATA state), so test
// collections must not run concurrently: an async WebView scenario can resume inside another
// scenario's PumpIdle and steal keyboard focus from its dialog.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BkCad.PdfUi.Tests;

/// <summary>
/// One STA dispatcher thread shared by every UI scenario in this assembly:
/// WPF objects keep thread affinity, and static events (Loc.Changed,
/// ThemeManager.Changed) can hold subscribers that outlive a single test's form.
/// </summary>
internal static class UiHost
{
    private static readonly Lazy<Dispatcher> Host = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Dispatcher Start()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "BkCad.PdfUi.Tests.UI",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    public static void Run(Action action, TimeSpan timeout) =>
        RunAsync(() =>
        {
            action();
            return Task.CompletedTask;
        }, timeout).GetAwaiter().GetResult();

    public static async Task RunAsync(Func<Task> scenario, TimeSpan timeout)
    {
        var dispatcher = Host.Value;
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await scenario();
                tcs.TrySetResult(null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        if (finished != tcs.Task) throw new TimeoutException("UI scenario timed out");
        await tcs.Task.ConfigureAwait(false);
    }
}
