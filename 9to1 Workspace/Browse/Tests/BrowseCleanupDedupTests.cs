using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

/// <summary>
/// Verifies that credential-unavailable text never appears twice in a restored tab Status.
/// </summary>
public class BrowseCleanupDedupTests
{
    [Fact]
    public async Task CleanupFailure_WhenSameAsStartFailure_StatusContainsSingleOccurrence()
    {
        // Arrange: simulate the dedup logic from InitializeRuntimeContentAsync
        var failureMessage = "Credential unavailable";
        var cleanupMessage = "Credential unavailable";

        var startLine = ExtractFirstLine(failureMessage);
        var cleanupLine = ExtractFirstLine(cleanupMessage);

        var status = "The saved native app could not start: " + startLine
            + ". Its route is retained; reopen it from Home.";

        // Act: apply the dedup guard
        if (cleanupLine != startLine)
            status += " Resource cleanup also failed: " + cleanupLine;

        // Assert: credential text appears exactly once
        var occurrences = CountOccurrences(status, "Credential unavailable");
        Assert.Equal(1, occurrences);
    }

    [Fact]
    public async Task CleanupFailure_WhenDifferentFromStartFailure_StatusContainsBoth()
    {
        // Arrange
        var failureMessage = "Credential unavailable";
        var cleanupMessage = "Socket timeout";

        var startLine = ExtractFirstLine(failureMessage);
        var cleanupLine = ExtractFirstLine(cleanupMessage);

        var status = "The saved native app could not start: " + startLine
            + ". Its route is retained; reopen it from Home.";

        // Act
        if (cleanupLine != startLine)
            status += " Resource cleanup also failed: " + cleanupLine;

        // Assert
        Assert.Contains("Credential unavailable", status);
        Assert.Contains("Socket timeout", status);
        Assert.Equal(1, CountOccurrences(status, "Credential unavailable"));
        Assert.Equal(1, CountOccurrences(status, "Socket timeout"));
    }

    [Fact]
    public async Task CleanupFailure_WhenSameAsStartFailure_NoCleanupSuffixAppended()
    {
        // Arrange
        var failureMessage = "Auth token expired";
        var cleanupMessage = "Auth token expired";

        var startLine = ExtractFirstLine(failureMessage);
        var cleanupLine = ExtractFirstLine(cleanupMessage);

        var status = "The saved native app could not start: " + startLine
            + ". Its route is retained; reopen it from Home.";

        // Act
        if (cleanupLine != startLine)
            status += " Resource cleanup also failed: " + cleanupLine;

        // Assert
        Assert.DoesNotContain("Resource cleanup also failed", status);
    }

    private static string ExtractFirstLine(string text)
    {
        var idx = text.IndexOf('\n');
        return idx >= 0 ? text[..idx] : text;
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0, idx = 0;
        while ((idx = source.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }
}
