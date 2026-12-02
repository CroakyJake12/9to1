using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeUiTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Dispatcher_callback_preserves_original_context_and_restores_the_pumping_caller(
        bool callbackFails, bool completionFails)
    {
        // A close check after pumping an original command notification belongs to
        // the caller. Its ambient ownership must not become that notification's
        // active owner merely because RunJobs executed the queued callback.
        var ambientOwner = new AsyncLocal<object?>();
        var prior = ambientOwner.Value;
        var callbackOwner = new object();
        var callbackMutation = new object();
        var callerOwner = new object();
        var originalFailure = new InvalidOperationException("Retained original callback failure.");
        var completionFailure = new InvalidOperationException("Retained original completion failure.");
        object? observedOwner = null;
        object? observedCompletionOwner = null;
        try
        {
            ambientOwner.Value = callbackOwner;
            var operation = Dispatcher.UIThread.InvokeAsync(() =>
            {
                observedOwner = ambientOwner.Value;
                ambientOwner.Value = callbackMutation;
                if (callbackFails) throw originalFailure;
            }, DispatcherPriority.Send);
            operation.Completed += (_, _) =>
            {
                // Completion callbacks are part of the same operation: restoring
                // the caller before this event would lose their original lineage.
                observedCompletionOwner = ambientOwner.Value;
                if (completionFails) throw completionFailure;
            };
            var original = operation.GetTask();
            ambientOwner.Value = callerOwner;

            var escapedFailure = Record.Exception(() => Dispatcher.UIThread.RunJobs(DispatcherPriority.Send));
            Assert.True(original.IsCompleted);
            var observedFailure = original.Exception; // Observe the exact source even if a later assertion fails.
            Assert.Same(callbackOwner, observedOwner);
            Assert.Same(callbackMutation, observedCompletionOwner);
            Assert.Same(callerOwner, ambientOwner.Value);
            if (callbackFails)
                Assert.Same(originalFailure, Assert.Single(Assert.IsType<AggregateException>(observedFailure).InnerExceptions));
            else
                Assert.True(original.IsCompletedSuccessfully);
            if (completionFails)
                Assert.Same(completionFailure, escapedFailure);
            else
                Assert.Null(escapedFailure);
        }
        finally
        {
            ambientOwner.Value = prior;
        }
    }
}
