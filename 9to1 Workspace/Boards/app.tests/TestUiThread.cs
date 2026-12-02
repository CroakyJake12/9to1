// Shared UI thread for headless tests: with Skia registered, control trees
// are strictly thread-affine, and xUnit facts may arrive on different pool
// threads. ALL UI object creation/access across every test class in this
// assembly must funnel through TestUiThread.Run (bootstrap included).

using Avalonia;
using Avalonia.Headless;
using System.Runtime.ExceptionServices;

namespace CakeOS.Apps.Boards.App.Tests;

internal static class TestUiThread
{
    private static readonly object Gate = new();
    private static readonly System.Collections.Concurrent.BlockingCollection<WorkItem> Queue = new();
    private static readonly ManualResetEventSlim Ready = new(false);
    private static Thread? _thread;
    private static ExceptionDispatchInfo? _bootstrapFailure;

    private sealed record WorkItem(Func<object?> Work, TaskCompletionSource<object?> Completion);

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_thread is null)
            {
                _thread = new Thread(RunLoop) { IsBackground = true, Name = "BoardsTestUi" };
                if (OperatingSystem.IsWindows()) _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
            }
        }
        // Wait outside the lock: no test thread may touch Avalonia before the
        // pump owns Dispatcher.UIThread, or first-touch would bind it elsewhere.
        if (!Ready.Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("Test UI thread did not finish bootstrap.");
        _bootstrapFailure?.Throw();
    }

    private static void RunLoop()
    {
        try
        {
            // The collection fixture must reach this thread before a view model
            // or control binds Avalonia's process-wide UI dispatcher elsewhere.
            if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                throw new InvalidOperationException(
                    "The Boards UI dispatcher belongs to another thread. " +
                    "Use BoardSessionTestCollection before creating a view model or control.");
            CakeOS.Cui.Runtime.CuiNativeHost.ConfigureFonts(AppBuilder.Configure<Application>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                .UseSkia())
                .SetupWithoutStarting();

            var application = Application.Current
                ?? throw new InvalidOperationException("The Boards headless application did not initialize.");
            CakeOS.Cui.Runtime.CuiNativeHost.InitialisePrimitiveTheme(application, "Boards");
        }
        catch (Exception error)
        {
            // Preserve the actual bootstrap failure for every caller. A partial
            // platform must never accept UI work or masquerade as a ready one.
            _bootstrapFailure = ExceptionDispatchInfo.Capture(error);
            return;
        }
        finally
        {
            Ready.Set();
        }
        foreach (var item in Queue.GetConsumingEnumerable())
        {
            try
            {
                item.Completion.SetResult(item.Work());
            }
            catch (Exception error)
            {
                item.Completion.SetException(error);
            }
        }
    }
    public static T Run<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        EnsureStarted();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(new WorkItem(() => work(), completion));
        return (T)completion.Task.GetAwaiter().GetResult()!;
    }

    public static void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        EnsureStarted();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(new WorkItem(() => { work(); return null; }, completion));
        completion.Task.GetAwaiter().GetResult();
    }
}
