using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Development;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed class BuildOriginalRootOpenRefusalTests
{
    [Fact]
    public async Task Exact_decline_settles_without_hiding_uncertain_effects_or_cleanup()
    {
        var token = TestContext.Current.CancellationToken;
        var declined = await DeveloperSavedProjectsPage.ObserveManualOpenIntakeAsync((_, _) =>
            throw new DeveloperManualInitialReadDeclinedException(), "/private/fixture", token);
        Assert.Null(declined.Reference);
        Assert.Contains("didn’t open or register", declined.Refusal);

        var cancelled = await DeveloperSavedProjectsPage.ObserveManualOpenIntakeAsync((_, _) =>
            throw new DeveloperManualRootRegistrationDeclinedException(), "/private/fixture", token);
        Assert.Null(cancelled.Reference);
        Assert.Contains("wasn’t registered", cancelled.Refusal);

        var uncertain = new AggregateException(new DeveloperManualInitialReadDeclinedException(),
            new IOException("Independent original cleanup failed."));
        Assert.Same(uncertain, await Assert.ThrowsAsync<AggregateException>(() =>
            DeveloperSavedProjectsPage.ObserveManualOpenIntakeAsync((_, _) => throw uncertain, "/private/fixture", token)));
    }
}
