using System.Runtime.CompilerServices;
using System.Text.Json;
using Haven.Desktop.Services;
using NineToOne.Cui.AI;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>BUI-11/BUI-13: the Build workbench hosts the SINGLE shared floating AI bar
/// scene/state. These tests prove the bridge projects typed state (not a Build copy),
/// the composer draft survives expand/collapse on the same state instance, a submit
/// streams through the coordinator with Build context, and Build typed actions execute
/// only through the delegates the page supplies.</summary>
public sealed class DeveloperSharedAiBarTests
{
    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private sealed class FakeDulche : IDulcheAppClient
    {
        public AppAiPrompt? LastPrompt { get; private set; }

        public async IAsyncEnumerable<AppAiResponseChunk> StreamAsync(
            AppAiPrompt prompt,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            LastPrompt = prompt;
            await Task.Yield();
            yield return new AppAiResponseChunk("Build ");
            yield return new AppAiResponseChunk("answer", IsFinal: true);
        }
    }

    private sealed class FakeVerifier : IAppAiApprovalVerifier
    {
        public ValueTask<bool> VerifyAsync(string appId, string actionId, string approvalToken, CancellationToken cancellationToken) =>
            ValueTask.FromResult(approvalToken == "approved");
    }

    private static AppAiContextSnapshot DevSnapshot() => new(
        "dev", "build-workbench", "UI/Main.cui", "Probe project · UI/Main.cui", null,
        new Dictionary<string, JsonElement>
        {
            ["project"] = Json("\"Probe project\""),
            ["file"] = Json("\"UI/Main.cui\"")
        },
        AppAiDataSensitivity.UserContent, DateTimeOffset.UtcNow);

    private static (FloatingAiBarState State, DeveloperSharedAiBarBinding Bridge, FakeDulche Dulche, DeveloperAppAiActions Actions) CreateBar(
        Func<string, CancellationToken, Task<AppAiActionResult>>? openFile = null)
    {
        var dulche = new FakeDulche();
        var actions = new DeveloperAppAiActions(
            openFile ?? ((path, _) => Task.FromResult(AppAiActionResult.Success("Opened " + path))),
            () => Json("""{"project":"Probe project","file":"UI/Main.cui","problems":[]}"""),
            _ => Task.FromResult(AppAiActionResult.Success("Preview refreshed.")));
        var coordinator = new AppAiCoordinator(new DeveloperAppAiContext(DevSnapshot), actions, new FakeVerifier(), dulche);
        var state = new FloatingAiBarState(coordinator);
        var bridge = new DeveloperSharedAiBarBinding(state, null, null);
        bridge.Attach();
        return (state, bridge, dulche, actions);
    }

    [Fact]
    public async Task Shared_bar_projects_state_and_streams_a_reply_with_build_context()
    {
        var (state, bridge, dulche, _) = CreateBar();
        using var stateScope = state;
        using var bridgeScope = bridge;

        Assert.True(bridge.TryGetValue("AccessModeLabel", out var mode));
        Assert.Equal("Read-only", Assert.IsType<string>(mode));
        Assert.True(bridge.TryGetValue("IsCollapsed", out var collapsed));
        Assert.True(Assert.IsType<bool>(collapsed));
        Assert.False(bridge.IsActionAvailable("Submit"));

        Assert.True(bridge.TrySetValue("Prompt", "Summarise the build"));
        Assert.True(bridge.IsActionAvailable("Submit"));

        await bridge.DispatchAsync("Expand", null, TestContext.Current.CancellationToken);
        Assert.True(bridge.TryGetValue("IsExpanded", out var expanded));
        Assert.True(Assert.IsType<bool>(expanded));
        Assert.True(bridge.TryGetValue("ContextLabel", out var contextLabel));
        Assert.Contains("Probe project", Assert.IsType<string>(contextLabel));

        await bridge.DispatchAsync("Submit", null, TestContext.Current.CancellationToken);
        Assert.True(bridge.TryGetValue("Response", out var response));
        Assert.Equal("Build answer", Assert.IsType<string>(response));
        Assert.NotNull(dulche.LastPrompt);
        Assert.Equal("dev", dulche.LastPrompt!.Context.AppId);
        Assert.Equal("UI/Main.cui", dulche.LastPrompt.Context.DocumentId);
        Assert.Contains("Probe project", dulche.LastPrompt.Context.Summary);

        // Collapsing retains the same state instance and composer draft (BUI-12/13).
        await bridge.DispatchAsync("Collapse", null, TestContext.Current.CancellationToken);
        Assert.Equal("Summarise the build", state.Prompt);
        Assert.True(bridge.TryGetValue("IsCollapsed", out var collapsedAgain));
        Assert.True(Assert.IsType<bool>(collapsedAgain));
    }

    [Fact]
    public async Task Build_typed_actions_execute_only_through_page_delegates()
    {
        string? openedPath = null;
        var (_, _, _, actions) = CreateBar((path, _) =>
        {
            openedPath = path;
            return Task.FromResult(AppAiActionResult.Success("Opened " + path));
        });

        Assert.Contains(actions.Actions, action => action.Id == "build.openFile" && action.Risk == AppAiActionRisk.ReadOnly && !action.IsMutation);
        Assert.DoesNotContain(actions.Actions, action => action.IsMutation);

        var opened = await actions.ExecuteAsync(new(
            "dev", "build.openFile", Json("""{"path":"UI/Main.cui"}"""), null, "corr-1"), TestContext.Current.CancellationToken);
        Assert.True(opened.Succeeded);
        Assert.Equal("UI/Main.cui", openedPath);

        var invalid = await actions.ExecuteAsync(new(
            "dev", "build.openFile", Json("{}"), null, "corr-2"), TestContext.Current.CancellationToken);
        Assert.False(invalid.Succeeded);

        var inspected = await actions.ExecuteAsync(new(
            "dev", "build.inspect", Json("{}"), null, "corr-3"), TestContext.Current.CancellationToken);
        Assert.True(inspected.Succeeded);
        Assert.Equal("Probe project", inspected.Value!.Value.GetProperty("project").GetString());
    }

    [Fact]
    public async Task Bridge_rejects_unavailable_and_unknown_actions()
    {
        var (state, bridge, _, _) = CreateBar();
        using var stateScope = state;
        using var bridgeScope = bridge;

        Assert.False(bridge.IsActionAvailable("NoSuchAction"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.DispatchAsync("Submit", null, TestContext.Current.CancellationToken).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.DispatchAsync("NoSuchAction", null, TestContext.Current.CancellationToken).AsTask());
    }
}
