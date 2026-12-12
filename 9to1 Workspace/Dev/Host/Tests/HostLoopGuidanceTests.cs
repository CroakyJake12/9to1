using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.HostTests;

/// <summary>
/// Pure remaining-steps guidance: receipts, interrupts and renewals must name
/// the ordered steps still required for the exact retained diff, so a worker
/// that already edited is steered to test/complete instead of exploring.
/// </summary>
public sealed class HostLoopGuidanceTests
{
    private const string Diff = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void No_changes_guidance_asks_for_smallest_edit_then_test_and_complete()
    {
        var guidance = DeveloperLoopDetector.RemainingStepsGuidance([], Diff, false, false);

        Assert.Contains("smallest verifiable edit_file", guidance);
        Assert.Contains("run_tests", guidance);
        Assert.Contains("complete_task", guidance);
        Assert.True(
            guidance.IndexOf("edit_file", StringComparison.Ordinal)
            < guidance.IndexOf("run_tests", StringComparison.Ordinal));
        Assert.True(
            guidance.IndexOf("run_tests", StringComparison.Ordinal)
            < guidance.IndexOf("complete_task", StringComparison.Ordinal));
    }

    [Fact]
    public void Changed_diff_without_test_orders_test_before_run_tests_before_complete()
    {
        var guidance = DeveloperLoopDetector.RemainingStepsGuidance(
            ["src/App.cs"], Diff, hasFreshVerification: false, hasTestChange: false);

        Assert.Contains("0123456789ab", guidance);
        Assert.Contains("src/App.cs", guidance);
        Assert.Contains("edit or create a focused test file", guidance);
        Assert.True(
            guidance.IndexOf("focused test file", StringComparison.Ordinal)
            < guidance.IndexOf("run_tests", StringComparison.Ordinal));
        Assert.True(
            guidance.IndexOf("run_tests", StringComparison.Ordinal)
            < guidance.IndexOf("complete_task only after verification passes", StringComparison.Ordinal));
        Assert.DoesNotContain("already has passing verification", guidance);
    }

    [Fact]
    public void Changed_diff_with_test_file_skips_test_creation_step()
    {
        var guidance = DeveloperLoopDetector.RemainingStepsGuidance(
            ["src/App.cs", "tests/AppTests.cs"], Diff, hasFreshVerification: false, hasTestChange: true);

        Assert.Contains("a test file already changed", guidance);
        Assert.DoesNotContain("edit or create a focused test file", guidance);
        Assert.Contains("run_tests", guidance);
    }

    [Fact]
    public void Fresh_verification_on_exact_diff_asks_for_complete_now()
    {
        var guidance = DeveloperLoopDetector.RemainingStepsGuidance(
            ["src/App.cs", "tests/AppTests.cs"], Diff, hasFreshVerification: true, hasTestChange: true);

        Assert.Contains("already has passing verification on this exact diff", guidance);
        Assert.Contains("call complete_task now", guidance);
        Assert.DoesNotContain("edit or create a focused test file", guidance);
    }
}
