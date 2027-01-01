using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application.Games;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Pages.Development;
using Haven.Infrastructure.Games;
using NineToOne.Cui.AI;
using Proposal = HavenOS.Apps.Dev.Autonomous.DeveloperWorkforcePlan.Proposal;
using Target = Haven.Desktop.Services.DeveloperWorkforceSession.Target;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed partial class GamesWorkspacePage
{
    private readonly Border _levelAssistantAnchor = new();
    private GamesLevelAssistantOwner? _levelAgent;
    private FloatingAiBarState? _levelAiState;
    private DeveloperSharedAiBarBinding? _levelAi;
    private ChatComposerCuiView? _levelComposer;
    private CuiSceneHost? _levelAiHost;
    private bool AssistantWorking => _levelAi?.Team.Busy == true || _levelAiState?.RequestState is
        AppAiRequestState.Generating or AppAiRequestState.CapturingContext or AppAiRequestState.ExecutingAction
        or AppAiRequestState.WaitingForApproval;

    internal async Task BindLevelAssistantAsync(GamesLevelAssistantOwner owner, ICuiSceneReadiness readiness,
        CuiThemePreferenceContext? theme, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        _levelAgent = owner;
        var context = new LevelContext(this, owner);
        var state = _levelAiState = owner.Factory.Create(context, context);
        var team = new DeveloperWorkforceSession(state, owner.Factory, context, CaptureLevelTarget, ApplyLevelProposalAsync,
            RunLevelTurnAsync, () => _levelAi?.NotifyTeam(), owner.Cloud,
            new(GamesSceneProposal.Assignment, GamesSceneProposal.Summary, GamesSceneProposal.Validate));
        _levelAi = new DeveloperSharedAiBarBinding(state, team);
        _levelAi.Attach();
        _levelAi.PropertyChanged += RefreshLevelAssistant;
        var registry = DeveloperBuildCuiControls.Create();
        var composer = _levelComposer = ChatComposerCuiView.CreateDeferred(new EditorAssistantComposer(state, team,
            () => (_canonicalProject?.Id, _canonicalSelectedSceneId, _canonicalSelectedEntity?.EntityId),
            () => _disposed || _retiring || !ShowNativeGame, () => LevelInteractive, () => { },
            _lifetime.Token, "scene"), "games", theme);
        registry.BindAuthoredControl("ai-shared-composer", _ => composer);
        var parser = new CuiRichParser();
        var document = parser.Parse(FloatingAiBarScene.ReadSource(), "FloatingAiBar.cui");
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The shared editor assistant could not be loaded.");
        _levelAiHost = new CuiSceneHost(registry);
        _levelAssistantAnchor.Child = _levelAiHost;
        await _levelAiHost.ShowAsync(new("games.shared-ai-bar", "Level assistant", "Games",
            document, _levelAi, _levelAi, readiness)
            { ThemePreference = theme, IsPublicationCurrent = () => !_retiring && !_disposed }, token);
        await composer.InitializeAsync(token);
        PlaceLevelAssistant();
    }

    private void PlaceLevelAssistant()
    {
        if (_levelAiHost is not { } host || _disposed) return;
        var expanded = _levelAiState?.Mode != FloatingAiBarMode.Collapsed;
        var width = Bounds.Width > 0 ? Bounds.Width : 1200;
        var height = Bounds.Height > 0 ? Bounds.Height : 720;
        host.Width = expanded ? Math.Clamp(width - 38, 248, 596) : 98;
        host.MaxHeight = expanded ? Math.Clamp(height - 95, 150, 640) : 44;
        host.Margin = new Avalonia.Thickness(0, 0, 0, expanded || width < 536 ? 72 : 19);
    }

    private void RefreshLevelAssistant(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_disposed || _retiring) return;
        PlaceLevelAssistant();
        _levelComposer?.RefreshSurface();
    }

    private void ResetLevelAssistant()
    {
        _levelAi?.Team.ResetDocument();
        _levelAiState?.Collapse();
        _levelAiState?.MarkPromoted();
    }

    internal async Task CloseLevelAssistantAsync()
    {
        if (_levelAi != null)
        {
            _levelAi.PropertyChanged -= RefreshLevelAssistant;
            _levelAi.Dispose();
        }
        try { if (_levelComposer != null) await _levelComposer.CloseAsync(); }
        finally
        {
            try { if (_levelAiHost != null) await _levelAiHost.CloseOriginalAsync(); }
            finally { _levelAiState?.Dispose(); }
        }
    }

    private static string LevelDigest(object data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    private Target? CaptureLevelTarget()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!LevelInteractive || HasLiveUe6Session || !IsEffectivelyVisible || HasDirtySource ||
            _canonicalStore is not GamesCanonicalProjectStore || _canonicalPreviewScene is not { } scene ||
            _canonicalProject is not { } project || _canonicalProjectRoot is not { } root ||
            _canonicalSceneChoices.FirstOrDefault(s => s.Id == scene.Id) is not { } choice) return null;
        var selected = _hasPicked ? _canonicalSelectedEntity?.EntityId : null;
        return new(null, project.Id, LevelDigest(new { root, project, choice.Path, scene, selected }),
            scene.Name, GamesSceneProposal.Describe(scene, selected));
    }

    private async Task RunLevelTurnAsync(Func<CancellationToken, Task> action, CancellationToken caller)
    {
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(caller, _lifetime.Token);
        await action(scope.Token);
    }

    private sealed class LevelContext(GamesWorkspacePage page, GamesLevelAssistantOwner owner)
        : IAppAiContext, IAppAiActions
    {
        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken token) =>
            new(AppAiActionResult.Rejected("Review a scene proposal in Games.", "read-only"));

        public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken token)
        {
            return await Dispatcher.UIThread.InvokeAsync<Task<AppAiContextSnapshot>>(async () =>
            {
                await page._authorize(token);
                await owner.DemandAsync(token);
                var current = page.CaptureLevelTarget() ?? throw new UnauthorizedAccessException();
                var level = page._canonicalPreviewScene!;
                var count = level.Entities.Length;
                return new("games", "games-level-editor", current.Project, current.EditablePath + " · " + level.Dimension,
                    null, new Dictionary<string, JsonElement>
                    {
                        ["entities"] = JsonSerializer.SerializeToElement(count),
                        ["dimension"] = JsonSerializer.SerializeToElement(level.Dimension)
                    }, AppAiDataSensitivity.UserContent, DateTimeOffset.UtcNow, current.Revision, [], "ReadOnly");
            }, DispatcherPriority.Normal, token).GetTask().Unwrap();
        }
    }

    private async Task<(bool Changed, string Message)> ApplyLevelProposalAsync(Target expected, Proposal proposal, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_levelAgent is not { } owner || CaptureLevelTarget() != expected ||
            _canonicalPreviewScene is not { } before || _canonicalProjectRoot is not { } root ||
            _canonicalStore is not GamesCanonicalProjectStore store ||
            _canonicalSceneChoices.FirstOrDefault(s => s.Id == before.Id) is not { } choice)
            return (false, "The level changed. Review a new proposal.");
        var after = GamesSceneProposal.Apply(before, expected, proposal, token, out var pick);
        var digest = LevelDigest(new { expected.Revision, proposal.Text, proposal.Review });
        bool saved = false, writing = false;
        try
        {
            var confirmed = await owner.ApplyAsync(digest, _canonicalProject!.Name + " · " + proposal.Review, async ct =>
            {
                await _authorize(ct);
                if (CaptureLevelTarget() != expected) throw new UnauthorizedAccessException();
                _busy = writing = true;
                PresentLevel();
                var project = await store.OpenProjectAsync(root, ct);
                if (LevelDigest(project) != LevelDigest(_canonicalProject!) ||
                    !project.Scenes.Any(s => s.Id == before.Id && s.Path == choice.Path))
                    throw new UnauthorizedAccessException();
                await owner.DemandAsync(ct);
                await store.ApplySceneRevisionAsync(root, choice.Path, before, after, ct,
                    check => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync<Task>(() => owner.DemandAsync(check)).GetTask().Unwrap());
                saved = true;
                RecordLevelChange(root, choice.Path, before, after);
            }, token);
            if (!confirmed) return (false, "No edit was authorised. The scene is unchanged.");
            await RefreshCanonicalAsync(root, _lifetime.Token);
            _canonicalSelectedEntity = _canonicalEntities.FirstOrDefault(e => e.EntityId == pick);
            _hasPicked = _canonicalSelectedEntity != null;
            _canonicalStage = await store.StageAsync(root, _lifetime.Token);
            // RefreshCanonicalAsync re-reads the project. Present() normally
            // binds these nodes later, after this action has returned.
            BindSceneViewport(_canonicalPreviewScene);
            _levelView.FitToScene();
            _canonicalNotice = "Scene saved and staged. Undo restores the previous scene.";
            return (true, _canonicalNotice);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _canonicalNotice = saved
                ? "Scene saved. Check the Home activity and stage the scene again before opening UE6."
                : "Could not confirm this edit. Reopen the level to check for other changes.";
            return (saved, _canonicalNotice);
        }
        finally
        {
            if (writing) _busy = false;
            if (!_retiring && !_disposed) Present();
        }
    }
}
