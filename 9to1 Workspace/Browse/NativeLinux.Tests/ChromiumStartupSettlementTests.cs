using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed class ChromiumStartupSettlementTests
{
    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Requires Linux process pipes."; }
    }

    [LinuxFact]
    public async Task Exited_child_with_no_endpoint_can_issue_a_drained_startup_receipt()
    {
        var profile = Path.Combine(Path.GetTempPath(), "browse-startup-" + Guid.NewGuid().ToString("N"));
        try
        {
            // No external network, renderer or installed browser. The real startup
            // process exits before an endpoint with both redirected pipes acquired.
            var failure = await Assert.ThrowsAsync<ChromiumPreHandshakeUnavailable>(() =>
                ChromiumConnection.StartAsync(profile, "/bin/false", CancellationToken.None));
            Assert.Contains("valid loopback DevTools endpoint", failure.InnerException!.Message);
        }
        finally { if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true); }
    }

    [LinuxFact]
    public async Task Precancelled_startup_does_not_launch_or_report_an_unavailable_engine()
    {
        var profile = Path.Combine(Path.GetTempPath(), "browse-startup-cancel-" + Guid.NewGuid().ToString("N"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ChromiumConnection.StartAsync(profile, "/bin/false", cancelled.Token));
        Assert.Equal(cancelled.Token, failure.CancellationToken);
        Assert.False(Directory.Exists(profile));
    }
}
