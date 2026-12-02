using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Resolves the actual qualification host's full production dependency
/// graph. No provider catalogue, model, task submission or native approval is run.</summary>
public sealed class GamesNativeProjectTaskCompositionTests
{
    [AvaloniaFact]
    public async Task Original_native_fixture_starts_and_retires_its_complete_required_graph_without_creating_a_task()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "This isolated native qualification host requires Linux.");
        var path = Path.Combine(Path.GetTempPath(), "9to1-games-native-composition-" + Guid.NewGuid().ToString("N"));
        var fixture = new GamesNativeProjectTaskComposition(path);
        var failures = new List<Exception>();
        try
        {
            var token = TestContext.Current.CancellationToken;
            await fixture.StartAsync(token);
            Assert.NotNull(fixture.Actor);
            Assert.True(fixture.Approvals.IsBoundToOriginalComposition(fixture.Home));
            Assert.Empty(await fixture.Provider.GetRequiredService<IConversationRepository>()
                .GetRecentAsync(HavenMode.Tasks, 10, token));
            Assert.Empty((await fixture.Home.Permissions.GetSnapshotAsync(cancellationToken: token)).Grants);
        }
        catch (Exception error) { failures.Add(error); }
        try { await fixture.CloseAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0)
            throw new AggregateException("Original native fixture startup/retirement failed; private evidence retained at " + path, failures);
        Directory.Delete(path, recursive: true);
    }
}
