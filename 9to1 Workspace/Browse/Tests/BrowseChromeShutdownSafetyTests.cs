using Haven.Browser;
using Haven.Core;
using Xunit;

namespace HavenOS.Apps.Browse.Tests;

public sealed partial class BrowseNativeOwnershipTests
{
    [Fact]
    public async Task Safe_observation_methods_never_throw_for_missing_or_disposed_tabs()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var session = new TabSessionFixture(new([
            new(first, "First", "https://first.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow),
            new(second, "Second", "https://second.example/", BrowserTabPrivacy.Standard, "", DateTimeOffset.UtcNow)
        ], first));
        var chrome = await BrowseChrome.CreateAsync(new PreservedPaths(), tabSessionPersistence: session);

        Assert.True(chrome.TryCaptureState(out var initial));
        Assert.NotNull(initial);
        Assert.Equal(2, initial!.Tabs.Count);
        Assert.True(chrome.TryObserveOriginalAppContent(first, out _));
        Assert.True(chrome.TryObserveOriginalEngine(first, out _));
        Assert.False(chrome.TryObserveOriginalAppContent(Guid.NewGuid(), out _));
        Assert.False(chrome.TryObserveOriginalEngine(Guid.NewGuid(), out _));

        using var cts = new CancellationTokenSource();
        var errors = new List<Exception>();
        var reader = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    if (chrome.TryCaptureState(out var snap) && snap is not null)
                    {
                        foreach (var tab in snap.Tabs)
                        {
                            _ = chrome.TryObserveOriginalAppContent(tab.Id, out _);
                            _ = chrome.TryObserveOriginalEngine(tab.Id, out _);
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (errors) errors.Add(ex);
                }
            }
        });

        await chrome.CloseTabAsync(second);
        Assert.False(chrome.TryObserveOriginalAppContent(second, out _));
        Assert.False(chrome.TryObserveOriginalEngine(second, out _));

        await chrome.DisposeAsync();
        await Task.Delay(25);
        cts.Cancel();
        await reader;

        Assert.Empty(errors);
        Assert.False(chrome.TryCaptureState(out _));
        Assert.False(chrome.TryObserveOriginalAppContent(first, out _));
        Assert.False(chrome.TryObserveOriginalEngine(first, out _));
    }
}
