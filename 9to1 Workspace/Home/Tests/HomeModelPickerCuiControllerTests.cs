using System.Text.Json;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using Dulche.Runtime;
using Haven.Application;
using Haven.Core;
using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>Actual controller/session tests for the Home model-picker CUI projection. These
/// exercise the publication fence and structured refusals on the real controller seams; the
/// typed dispatcher/row argument validation is covered by the browse-side shared-control tests
/// and the host composition tests.</summary>
public sealed partial class HomeModelPickerCuiControllerTests
{
    private sealed class StubProvider(HomeModelPickerSnapshot snapshot) : IHomeModelPickerOriginalActorFeatureProvider
    {
        public HomeModelPickerSnapshot Snapshot { get; private set; } = snapshot;
        public HomeModelCataloguePage Catalogue { get; set; } = new([], 0, 20, false, 1);
        public HomeModelRouteEdit? LastEdit { get; private set; }
        public HomeModelPickerSnapshot? VoiceSnapshot { get; init; }
        public List<string> RequestedCategories { get; } = [];
        public string? CatalogueFailure { get; set; }
        public bool FailRouteRefresh { get; set; }
        public bool FailRouteSave { get; set; }
        public Task<HomeCoreOperationResult<object>> RetryAuditAsync(string requestId, CancellationToken ct = default) =>
            Task.FromResult(new HomeCoreOperationResult<object>(false, "AuditNotOwned", "This host does not own the original route audit."));
        public Task<HomeCoreOperationResult<HomeModelCataloguePage>> GetCatalogueAsync(string? query = null, CancellationToken ct = default) =>
            Task.FromResult(CatalogueFailure is { } message
                ? new HomeCoreOperationResult<HomeModelCataloguePage>(false, "Offline", message)
                : new HomeCoreOperationResult<HomeModelCataloguePage>(true, "Ready", "Current authorised provider catalogue.", Catalogue));

        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> GetSnapshotAsync(string scope, string category, CancellationToken ct = default)
        {
            RequestedCategories.Add(category);
            if (FailRouteRefresh)
                return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Offline", "Route store offline."));
            var current = category == "voice" && VoiceSnapshot is not null ? VoiceSnapshot : Snapshot;
            return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(true, "Ready", "Current personal Home route.", current));
        }
        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteAsync(HomeModelRouteEdit edit, CancellationToken ct = default)
        {
            if (FailRouteSave)
                return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Offline", "Route save unavailable."));
            if (edit.ExpectedRevision != Snapshot.Revision)
                return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Conflict", "Route revision changed."));
            LastEdit = edit;
            Snapshot = Snapshot with
            {
                Revision = edit.Route.Version,
                Routes = Snapshot.Routes.Select(route => route.RouteId == edit.Route.RouteId ? edit.Route : route).ToArray()
            };
            return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(true, "Saved", "Saved.", Snapshot));
        }
        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteForActorAsync(
            AuthenticatedResourceActor expectedActor, HomeModelRouteEdit edit, CancellationToken cancellationToken = default) =>
            UpdateRouteAsync(edit, cancellationToken);

        public Task<HomeCoreOperationResult<HomeModelRoutePreview>> PreviewResolutionAsync(HomeModelRoutePreviewRequest request, CancellationToken ct = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelRoutePreview>(false, "PermissionDenied", "n/a"));
    }

    [Fact]
    public async Task Publication_gate_suppresses_publication_when_the_panel_is_retired()
    {
        var route = new HomeModelRouteContract("chat.active", 4, "User", "chat", null, null,
            [new("provider", "model", "rev", true, 0)], JsonSerializer.SerializeToElement(new { }));
        var snapshot = new HomeModelPickerSnapshot(7, "User", "chat", [route]);
        var editor = new HomeModelPickerRouteEditor(new StubProvider(snapshot));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(editor, surface) { PublicationGate = () => false };
        var published = 0;
        surface.PropertyChanged += (_, _) => published++;

        var result = await controller.OpenAsync("User", "chat");

        Assert.True(result.Succeeded);
        Assert.Equal(0, published);        // retired panel never publishes
        Assert.False(surface.HasSnapshot); // current valid scene preserved
        Assert.Equal("global", surface.Scope);
    }

    [Fact]
    public async Task Publication_gate_still_publishes_when_the_panel_remains_current()
    {
        var route = new HomeModelRouteContract("chat.active", 4, "User", "chat", null, null,
            [new("provider", "model", "rev", true, 0)], JsonSerializer.SerializeToElement(new { }));
        var snapshot = new HomeModelPickerSnapshot(7, "User", "chat", [route]);
        var editor = new HomeModelPickerRouteEditor(new StubProvider(snapshot));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(editor, surface) { PublicationGate = () => true };
        var published = 0;
        surface.PropertyChanged += (_, _) => published++;

        var result = await controller.OpenAsync("User", "chat");

        Assert.True(result.Succeeded);
        Assert.Equal(2, published); // One publication for the routes and one for the authorised catalogue.
        Assert.True(surface.HasSnapshot);
        Assert.Equal("chat.active", surface.State.SelectedRouteId);
    }

    [Fact]
    public async Task Returning_to_picker_keeps_the_route_draft_until_explicit_discard()
    {
        var route = new HomeModelRouteContract("chat.active", 7, "User", "chat", null, null,
            [new("provider", "model", null, true, 0)], JsonSerializer.SerializeToElement(new { }));
        var provider = new StubProvider(new HomeModelPickerSnapshot(7, "User", "chat", [route]));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);

        surface.SetSettingsOpen(true);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetCandidateEnabled,
            ProviderId: "provider", ModelId: "model", Enabled: false))).Succeeded);
        var draft = surface.State;
        surface.SetSettingsOpen(false);
        surface.SetSettingsOpen(true);
        Assert.Same(draft, surface.State);
        Assert.True(Value<bool>(surface, "CanDiscardRoute"));
        Assert.False(Assert.Single(surface.State.Candidates).Enabled);

        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.DiscardRoute))).Succeeded);
        Assert.True(Assert.Single(surface.State.Candidates).Enabled);
        Assert.False(Value<bool>(surface, "CanDiscardRoute"));
        Assert.Equal(7, provider.Snapshot.Revision);
        Assert.Null(provider.LastEdit);
    }

    [Fact]
    public async Task Malformed_route_selection_refuses_structurally_without_mutating_the_surface()
    {
        var route = new HomeModelRouteContract("chat.active", 4, "User", "chat", null, null,
            [new("provider", "model", "rev", true, 0)], JsonSerializer.SerializeToElement(new { }));
        var snapshot = new HomeModelPickerSnapshot(7, "User", "chat", [route]);
        var editor = new HomeModelPickerRouteEditor(new StubProvider(snapshot));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(editor, surface);

        // A route selection without a route ID must refuse structurally, never silently succeed.
        var result = await controller.ExecuteAsync(new HomeModelPickerActionRequest(HomeModelPickerAction.SelectRoute));

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidArgument", result.Code);
        Assert.False(surface.HasSnapshot);
    }

    [Fact]
    public async Task Candidate_toggle_requires_enabled_state_and_refuses_otherwise()
    {
        var editor = new HomeModelPickerRouteEditor(new StubProvider(new HomeModelPickerSnapshot(0, "User", "chat", [])));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(editor, surface);

        var result = await controller.ExecuteAsync(new HomeModelPickerActionRequest(
            HomeModelPickerAction.SetCandidateEnabled, ProviderId: "p", ModelId: "m", Enabled: null));

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidArgument", result.Code);
    }

    [Fact]
    public async Task Catalogue_refresh_exposes_authorised_model_and_adds_only_that_entry_to_route_draft()
    {
        var route = new HomeModelRouteContract("chat.active", 7, "User", "chat", null, null,
            [new("provider", "existing", null, true, 0)], JsonSerializer.SerializeToElement(new { }));
        var catalogueEntry = new HomeModelPickerCatalogueEntry("provider-b", "model-b", null,
            "Friendly model B", "Provider B", true, new HashSet<string>(["Chat", "Tools"], StringComparer.Ordinal),
            32768, "Ready", "Local", null);
        var provider = new StubProvider(new HomeModelPickerSnapshot(7, "User", "chat", [route]))
        {
            Catalogue = new([catalogueEntry], 0, 1, false, 8)
        };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface);
        await controller.OpenAsync("User", "chat");

        var loaded = await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue));

        Assert.True(loaded.Succeeded);
        Assert.True(Value<bool>(surface, "HasCatalogue"));
        var row = Assert.Single(surface.Projection.Catalogue);
        Assert.Equal("Friendly model B", Value<string>(row, "DisplayName"));
        Assert.Equal("Local", Value<string>(row, "Locality"));
        Assert.Equal("Chat · Tools", Value<string>(row, "Capabilities"));

        var unknown = await controller.ExecuteAsync(new(HomeModelPickerAction.AddCatalogueCandidate,
            ProviderId: "not-listed", ModelId: "model-b"));

        Assert.False(unknown.Succeeded);
        Assert.Equal("CatalogueEntryNotLoaded", unknown.Code);
        Assert.Equal(new[] { "existing" }, surface.State.Candidates.Select(candidate => candidate.ModelId));

        var added = await controller.ExecuteAsync(new(HomeModelPickerAction.AddCatalogueCandidate,
            ProviderId: "provider-b", ModelId: "model-b"));

        Assert.True(added.Succeeded);
        Assert.Equal(new[] { ("existing", 0), ("model-b", 1) },
            surface.State.Candidates.Select(candidate => (candidate.ModelId, candidate.Order)));
        Assert.True(surface.State.HasUnsavedChanges);
        Assert.Equal(7, surface.State.Snapshot!.Revision); // adding is draft-only; canonical save remains explicit

        var saved = await controller.ExecuteAsync(new(HomeModelPickerAction.SaveRoute));

        Assert.True(saved.Succeeded);
        Assert.NotNull(provider.LastEdit);
        Assert.Equal(7, provider.LastEdit!.ExpectedRevision);
        Assert.Equal(new[] { ("existing", 0), ("model-b", 1) },
            provider.LastEdit.Route.Candidates.Select(candidate => (candidate.ModelId, candidate.Order)));
        Assert.False(surface.State.HasUnsavedChanges);
    }

    [Fact]
    public async Task SetReasoningLevel_action_dispatches_to_editor_and_marks_unsaved_draft()
    {
        var route = new HomeModelRouteContract("chat.active", 4, "User", "chat", null, null,
            [new("provider", "model", "rev", true, 0)], JsonSerializer.SerializeToElement(new { }));
        var snapshot = new HomeModelPickerSnapshot(7, "User", "chat", [route]);
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(new StubProvider(snapshot)),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));
        await controller.OpenAsync("User", "chat");

        var result = await controller.ExecuteAsync(new HomeModelPickerActionRequest(
            HomeModelPickerAction.SetReasoningLevel, ProviderId: "provider", ModelId: "model",
            ArtifactRevision: "rev", ReasoningLevelId: "medium"));

        Assert.True(result.Succeeded);
        var candidate = Assert.Single(controller.Surface.State.Candidates);
        Assert.Equal("medium", candidate.ReasoningLevelId);
        Assert.True(controller.Surface.State.HasUnsavedChanges);
        Assert.Equal("UnsavedChanges", controller.Surface.State.StatusCode);
    }

    [Fact]
    public async Task ClearReasoningLevel_action_clears_the_draft_candidate_default()
    {
        var route = new HomeModelRouteContract("chat.active", 4, "User", "chat", null, null,
            [new("provider", "model", "rev", true, 0, "medium")], JsonSerializer.SerializeToElement(new { }));
        var snapshot = new HomeModelPickerSnapshot(7, "User", "chat", [route]);
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(new StubProvider(snapshot)),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));
        await controller.OpenAsync("User", "chat");

        var result = await controller.ExecuteAsync(new HomeModelPickerActionRequest(
            HomeModelPickerAction.SetReasoningLevel, ProviderId: "provider", ModelId: "model",
            ArtifactRevision: "rev", ReasoningLevelId: null));

        Assert.True(result.Succeeded);
        var candidate = Assert.Single(controller.Surface.State.Candidates);
        Assert.Null(candidate.ReasoningLevelId);
        Assert.True(controller.Surface.State.HasUnsavedChanges);
    }

    [Fact]
    public async Task SetReasoningLevel_rejects_blank_supplied_level_structurally()
    {
        var editor = new HomeModelPickerRouteEditor(new StubProvider(new HomeModelPickerSnapshot(0, "User", "chat", [])));
        var controller = new HomeModelPickerCuiController(editor,
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));

        var result = await controller.ExecuteAsync(new HomeModelPickerActionRequest(
            HomeModelPickerAction.SetReasoningLevel, ProviderId: "p", ModelId: "m", ReasoningLevelId: " "));

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidReasoningLevel", result.Code);
    }

    [Fact]
    public async Task Compact_model_choice_commits_the_exact_catalogue_identity_without_a_second_save()
    {
        var route = Route("chat.active", new("p", "current", null, true, 0),
            new("p", "desired", null, false, 1, "low"), new("p", "fallback", null, true, 2));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([Model("desired", "Text"), Model("vision-only", "Vision")], 0, 2, false, 1),
        };
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));
        await controller.OpenAsync("User", "chat");

        var rows = Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue");
        Assert.Equal(2, rows.Length);
        var saved = Assert.Single(rows, row => !Value<bool>(row, "CanChoose"));
        Assert.Equal("current", Value<string>(saved, "DisplayName"));
        var entry = Assert.Single(rows, row => Value<bool>(row, "CanChoose"));
        var choice = Value<HomeModelPickerCatalogueSelection>(entry, "Selection");
        Assert.Equal("chat", choice.CompactRole);
        var ineligible = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "vision-only"));
        Assert.Equal("CatalogueEntryUnavailable", ineligible.Code);
        var stale = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "voice", ProviderId: choice.ProviderId, ModelId: choice.ModelId));
        Assert.Equal("RouteUnavailable", stale.Code);

        var staged = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel, Category: choice.CompactRole,
            ProviderId: choice.ProviderId, ModelId: choice.ModelId, ArtifactRevision: choice.ArtifactRevision));

        Assert.True(staged.Succeeded);
        Assert.NotNull(provider.LastEdit);
        Assert.False(Value<bool>(controller.Surface, "CanSaveCompactRoute"));
        Assert.False(controller.Surface.State.HasUnsavedChanges);
        Assert.Equal("Friendly desired", Value<string>(controller.Surface, "CompactModelName"));
        Assert.Equal("Saved route preference", Value<string>(controller.Surface, "CompactModelState"));
        Assert.Equal(new[] { ("desired", true, 0), ("current", false, 1), ("fallback", false, 2) },
            provider.LastEdit.Route.Candidates.Select(candidate => (candidate.ModelId, candidate.Enabled, candidate.Order)));
        Assert.Equal("low", controller.Surface.State.Candidates[0].ReasoningLevelId);
        Assert.Equal(4, provider.LastEdit!.ExpectedRevision);
        Assert.Equal("desired", provider.LastEdit.Route.Candidates[0].ModelId);
        Assert.False(Value<bool>(controller.Surface, "CanSaveCompactRoute"));
        // Re-choosing the saved preference still invokes the canonical commit
        // bridge, because this conversation may have a different local model.
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: choice.CompactRole, ProviderId: choice.ProviderId, ModelId: choice.ModelId,
            ArtifactRevision: choice.ArtifactRevision))).Succeeded);
        Assert.Equal(5, provider.LastEdit.ExpectedRevision);
        Assert.Equal(6, provider.Snapshot.Revision);
    }

    [Fact]
    public async Task Compact_catalogue_shows_only_downloaded_and_saved_picker_visible_profiles()
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "saved", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([
                Model("local", "Text"),
                Model("remote", false, "Text"),
                Model("saved", false, "Text"),
            ], 0, 3, false, 1),
        };
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));
        await controller.OpenAsync("User", "chat");

        var rows = Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue");
        Assert.Equal(new[] { "local", "saved" }, rows.Select(row => Value<string>(row, "ModelId")));
        Assert.True(Value<bool>(Assert.Single(rows, row => Value<string>(row, "ModelId") == "saved"), "CanChoose"));
        Assert.True(Value<bool>(Assert.Single(rows, row => Value<string>(row, "ModelId") == "local"), "CanChoose"));

        var refused = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "remote"));
        Assert.False(refused.Succeeded);
        Assert.Equal("CatalogueEntryUnavailable", refused.Code);

        var saved = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "saved"));
        Assert.True(saved.Succeeded);
    }

    [Fact]
    public async Task Compact_catalogue_honours_the_saved_Show_in_picker_choice()
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "saved-hidden", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([
                Model("local-hidden", "Text"),
                Model("saved-hidden", false, "Text"),
                Model("remote-shown", false, "Text"),
                Model("plain-local", "Text"),
            ], 0, 4, false, 1),
        };
        var path = Path.Combine(Path.GetTempPath(), $"home-picker-visibility-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            foreach (var (modelId, show) in new[] { ("local-hidden", false), ("remote-shown", true) })
            {
                var modelKey = new ModelIdentity("p", modelId).StableKey;
                Assert.NotNull(await repository.SaveAsync(new(
                    HomeModelProfileRepository.ProfileKey(TestActor.ProfileId!, modelKey), TestActor.ProfileId!,
                    modelKey, modelId, "", "", ShowInPicker: show, Revision: 1), 0));
            }
            // A saved profile hiding a route candidate must not leak it into the list either.
            var savedHiddenKey = new ModelIdentity("p", "saved-hidden").StableKey;
            Assert.NotNull(await repository.SaveAsync(new(
                HomeModelProfileRepository.ProfileKey(TestActor.ProfileId!, savedHiddenKey), TestActor.ProfileId!,
                savedHiddenKey, "saved-hidden", "", "", ShowInPicker: false, Revision: 1), 0));

            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider),
                new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")),
                actor: TestActor, modelProfileRepository: repository);
            await controller.OpenAsync("User", "chat");

            var rows = Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue");
            Assert.Equal(new[] { "plain-local", "remote-shown" },
                rows.Select(row => Value<string>(row, "ModelId")).OrderBy(id => id));

            var refused = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
                Category: "chat", ProviderId: "p", ModelId: "local-hidden"));
            Assert.False(refused.Succeeded);
            Assert.Equal("CatalogueEntryUnavailable", refused.Code);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Failed_compact_model_commit_stays_pending_and_keeps_the_saved_route()
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "current", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([Model("desired", "Text")], 0, 1, false, 1),
            FailRouteSave = true,
        };
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")));
        await controller.OpenAsync("User", "chat");
        var result = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "desired"));
        Assert.False(result.Succeeded);
        Assert.Equal("Offline", result.Code);
        Assert.Null(provider.LastEdit);
        Assert.Equal("current", provider.Snapshot.Routes.Single().Candidates.Single().ModelId);
        Assert.Equal("Pending: Friendly desired", Value<string>(controller.Surface, "CompactModelName"));
        Assert.True(Value<bool>(controller.Surface, "HasCompactStatus"));
        Assert.Equal("Route save unavailable.", Value<string>(controller.Surface, "CompactStatus"));
    }

    [Fact]
    public async Task Compact_roles_keep_separate_disclosures_and_never_route_vision_to_image_generation()
    {
        var chat = Route("chat.active", new HomeModelRouteCandidate("p", "main", null, true, 0));
        var voice = Route("voice.active", new HomeModelRouteCandidate("p", "voice-pref", null, true, 0)) with { Category = "voice" };
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [chat]))
        {
            VoiceSnapshot = new(4, "User", "voice", [voice]),
            Catalogue = new([Model("main", "Text"), Model("camera", "Vision"), Model("audio", "AudioInput", "AudioOutput")],
                0, 3, false, 1),
        };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface);
        await controller.OpenAsync("User", "chat");
        await controller.ExecuteAsync(new(HomeModelPickerAction.ToggleCompactSection, FamilyKey: "context"));

        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "voice"))).Succeeded);
        Assert.False(Value<bool>(surface, "CompactContextOpen"));
        Assert.Equal("voice-pref", Value<string>(surface, "CompactModelName"));
        var savedVoice = Assert.Single(Value<HomeModelPickerCatalogueRow[]>(surface, "CompactCatalogue"));
        Assert.Equal("voice-pref", Value<string>(savedVoice, "DisplayName"));
        Assert.False(Value<bool>(savedVoice, "CanChoose"));
        await controller.ExecuteAsync(new(HomeModelPickerAction.ToggleCompactSection, FamilyKey: "model"));

        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "vision"))).Succeeded);
        Assert.Equal("Choose a model", Value<string>(surface, "CompactModelName"));
        Assert.False(Value<bool>(surface, "CompactModelOpen"));
        Assert.False(Value<bool>(surface, "CanChooseCompactModel"));
        Assert.Equal("Friendly camera", Value<string>(Assert.Single(
            Value<HomeModelPickerCatalogueRow[]>(surface, "CompactCatalogue")), "DisplayName"));
        Assert.Equal(new[] { "chat", "voice" }, provider.RequestedCategories);

        surface.SetSettingsOpen(true);
        surface.SetSettingsOpen(false);
        Assert.Equal("vision", surface.CompactRole);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "chat"))).Succeeded);
        Assert.True(Value<bool>(surface, "CompactContextOpen"));
        Assert.False(Value<bool>(surface, "CompactModelOpen"));
        Assert.Equal("Friendly main", Value<string>(surface, "CompactModelName"));
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "voice"))).Succeeded);
        Assert.True(Value<bool>(surface, "CompactModelOpen"));
        Assert.Null(provider.LastEdit);
    }

    [Fact]
    public async Task Expanded_settings_allow_role_switching_without_mutating_an_unsaved_route()
    {
        var chat = Route("chat.active", new HomeModelRouteCandidate("p", "main", null, true, 0));
        var voice = Route("voice.active", new HomeModelRouteCandidate("p", "voice-pref", null, true, 0)) with { Category = "voice" };
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [chat]))
        {
            VoiceSnapshot = new(4, "User", "voice", [voice]),
        };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface);
        await controller.OpenAsync("User", "chat");
        surface.SetSettingsOpen(true);

        Assert.Equal("chat.active", Value<string>(surface, "SettingsRouteId"));
        Assert.Equal("Active route: chat.active", Value<string>(surface, "SettingsRouteState"));
        var switched = await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "voice"));
        Assert.True(switched.Succeeded);
        Assert.Equal("voice", surface.Category);
        Assert.Equal("voice", surface.CompactRole);
        Assert.Equal("voice.active", Value<string>(surface, "SettingsRouteId"));
        Assert.Null(provider.LastEdit);

        // An unsaved route draft still gates a role switch; settings never silently
        // discards the owner's edits.
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetCandidateEnabled,
            ProviderId: "p", ModelId: "voice-pref", ArtifactRevision: null, Enabled: false))).Succeeded);
        Assert.True(Value<bool>(surface, "HasSettingsDraft"));
        var refused = await controller.ExecuteAsync(new(HomeModelPickerAction.SelectCompactRole, Category: "chat"));
        Assert.False(refused.Succeeded);
        Assert.Equal("UnsavedChanges", refused.Code);
        Assert.Equal("voice", surface.Category);
        Assert.Null(provider.LastEdit);
    }

    [Fact]
    public async Task Compact_discovery_survives_a_catalogue_failure_and_can_retry()
    {
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [Route("chat.active")]))
        {
            Catalogue = new([Model("main", "Text")], 0, 1, false, 1),
            CatalogueFailure = "Provider catalogue offline. Try again.",
        };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface);

        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);
        Assert.True(Value<bool>(surface, "HasCompactCatalogueMessage"));
        Assert.Equal(provider.CatalogueFailure, Value<string>(surface, "CompactCatalogueMessage"));
        Assert.Empty(Value<HomeModelPickerCatalogueRow[]>(surface, "CompactCatalogue"));

        provider.CatalogueFailure = null;
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue))).Succeeded);
        Assert.False(Value<bool>(surface, "HasCompactCatalogueMessage"));
        Assert.Single(Value<HomeModelPickerCatalogueRow[]>(surface, "CompactCatalogue"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reasoning_save_rebases_a_later_model_preference_to_the_canonical_route_revision(bool refreshTemporarilyUnavailable)
    {
        var actor = new AuthenticatedResourceActor("actor", "profile", null, null, "auth-1");
        var routeId = HomeModelPickerFeatureProvider.RouteId(actor.ProfileId, ModelCapabilityCategory.Chat);
        var route = Route(routeId, new HomeModelRouteCandidate("p", "current", null, true, 0)) with { ScopeId = actor.ProfileId };
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "Chat", [route]))
        {
            Catalogue = new([Model("current", "Text"), Model("next", "Text")], 0, 2, false, 1),
        };
        var source = new HomeModelSelectionSource(new ModelProviderRegistry([new ReasoningCatalogueProvider()]),
            new InMemoryModelRouteRepository(),
            (category, _) => Task.FromResult(category == ModelCapabilityCategory.Chat ? ReadCanonicalRoute() : null),
            _ => Task.FromResult<AuthenticatedResourceActor?>(actor),
            (_, _, _) => Task.FromResult<IReadOnlyList<string>?>(["low", "medium", "high"]),
            routeProvider: provider);
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface, source, actor);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);

        provider.FailRouteRefresh = refreshTemporarilyUnavailable;
        var reasoning = await controller.ExecuteAsync(new(HomeModelPickerAction.CommitReasoningLevel,
            ProviderId: "p", ModelId: "current", ReasoningLevelId: "medium"));

        Assert.True(reasoning.Succeeded);
        Assert.Equal(4, provider.LastEdit!.ExpectedRevision);
        Assert.Equal(5, provider.Snapshot.Revision);
        Assert.Equal("medium", provider.Snapshot.Routes.Single().Candidates.Single().ReasoningLevelId);

        var select = new HomeModelPickerActionRequest(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "next");
        if (refreshTemporarilyUnavailable)
        {
            Assert.Equal("ReasoningSavedRouteRefreshRequired", reasoning.Code);
            Assert.True(Value<bool>(surface, "RouteRefreshRequired"));
            Assert.Equal("RouteRefreshRequired", (await controller.ExecuteAsync(select)).Code);
            provider.FailRouteRefresh = false;
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.Refresh))).Succeeded);
        }
        Assert.Equal(5, surface.State.Snapshot!.Revision);
        Assert.False(Value<bool>(surface, "RouteRefreshRequired"));
        Assert.True((await controller.ExecuteAsync(select)).Succeeded);
        Assert.False(surface.State.HasUnsavedChanges);
        // Choosing the model revalidates the retained requested 70%, so the model save is followed
        // by the guarded reasoning alignment at the next route revision.
        Assert.Equal(6, provider.LastEdit.ExpectedRevision);
        Assert.Equal(7, provider.Snapshot.Revision);
        Assert.Equal("next", provider.LastEdit.Route.Candidates[0].ModelId);
        Assert.Equal("medium", provider.LastEdit.Route.Candidates[0].ReasoningLevelId);
        Assert.Equal("medium", provider.LastEdit.Route.Candidates[1].ReasoningLevelId);

        ConfiguredModelRoute ReadCanonicalRoute()
        {
            var current = provider.Snapshot.Routes.Single();
            return new(routeId, current.Version, ModelRouteScope.User, actor.ProfileId, ModelCapabilityCategory.Chat,
                current.Candidates.Select(candidate => new ModelRouteCandidate(
                    new ModelIdentity(candidate.ProviderId, candidate.ModelId, candidate.ArtifactRevision),
                    candidate.Enabled, candidate.Order, candidate.ReasoningLevelId)).ToArray(), new ProviderPolicy());
        }
    }

    [Fact]
    public async Task Changing_model_reapplies_the_retained_requested_reasoning_level()
    {
        var actor = new AuthenticatedResourceActor("actor", "profile", null, null, "auth-1");
        var routeId = HomeModelPickerFeatureProvider.RouteId(actor.ProfileId, ModelCapabilityCategory.Chat);
        var route = Route(routeId, new HomeModelRouteCandidate("p", "current", null, true, 0)) with { ScopeId = actor.ProfileId };
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([Model("current", "Text"), Model("next", "Text")], 0, 2, false, 1),
        };
        var source = new HomeModelSelectionSource(new ModelProviderRegistry([new ReasoningCatalogueProvider()]),
            new InMemoryModelRouteRepository(),
            (category, _) => Task.FromResult(category == ModelCapabilityCategory.Chat ? ReadCanonicalRoute() : null),
            _ => Task.FromResult<AuthenticatedResourceActor?>(actor),
            (_, _, _) => Task.FromResult<IReadOnlyList<string>?>(["low", "medium", "high"]),
            routeProvider: provider);
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface, source, actor);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);

        Assert.True(surface.TryGetRequestedReasoningSelection(90, out var requested));
        Assert.Equal("high", requested!.ReasoningLevelId);
        var save = await controller.ExecuteAsync(new(HomeModelPickerAction.CommitReasoningLevel,
            ProviderId: "p", ModelId: "current", ReasoningLevelId: requested.ReasoningLevelId));
        Assert.True(save.Succeeded);
        Assert.Equal("high", provider.Snapshot.Routes.Single().Candidates.Single().ReasoningLevelId);

        var chosen = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
            Category: "chat", ProviderId: "p", ModelId: "next"));

        Assert.True(chosen.Succeeded);
        Assert.Equal(6, provider.LastEdit!.ExpectedRevision);
        Assert.Equal(7, provider.Snapshot.Revision);
        Assert.Equal("next", provider.LastEdit.Route.Candidates[0].ModelId);
        Assert.Equal("high", provider.LastEdit.Route.Candidates[0].ReasoningLevelId);
        Assert.Equal("high", surface.EffectiveSelectedReasoningId);
        Assert.Equal("90%", Value<string>(surface, "CompactRequestedReasoning"));
        Assert.Equal("100%", Value<string>(surface, "CompactEffectiveReasoning"));

        ConfiguredModelRoute ReadCanonicalRoute()
        {
            var current = provider.Snapshot.Routes.Single();
            return new(routeId, current.Version, ModelRouteScope.User, actor.ProfileId, ModelCapabilityCategory.Chat,
                current.Candidates.Select(candidate => new ModelRouteCandidate(
                    new ModelIdentity(candidate.ProviderId, candidate.ModelId, candidate.ArtifactRevision),
                    candidate.Enabled, candidate.Order, candidate.ReasoningLevelId)).ToArray(), new ProviderPolicy());
        }
    }

    [Fact]
    public async Task First_time_context_setup_saves_auto_policy_and_never_repeats_for_a_configured_profile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-controller-{Guid.NewGuid():N}.json");
        try
        {
            var route = Route("chat.active", new HomeModelRouteCandidate("p", "model", null, true, 0));
            var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
            {
                Catalogue = new([ContextModel("model", 262_144, "Text")], 0, 1, false, 1),
            };
            var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
                contextPolicyRepository: new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)),
                actor: TestActor, modelProfileRepository: new HomeModelProfileRepository(new FileHomeCoreStateStore(path)));
            await controller.OpenAsync("User", "chat");

            Assert.True(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.False(Value<bool>(surface, "HasCompactContextPolicy"));

            var chosen = await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
                Category: "chat", ProviderId: "p", ModelId: "model"));

            Assert.True(chosen.Succeeded);
            Assert.True(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.False(Value<bool>(surface, "IsFirstTimeContextManual"));
            Assert.False(Value<bool>(surface, "CanSaveFirstTimeContextPolicy"));
            Assert.Equal("Not chosen", Value<string>(surface, "FirstTimeContextEffective"));

            var auto = await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "auto"));

            Assert.True(auto.Succeeded);
            Assert.Equal("128,000 tokens", Value<string>(surface, "FirstTimeContextEffective"));
            Assert.True(Value<bool>(surface, "CanSaveFirstTimeContextPolicy"));

            var saved = await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy));

            Assert.True(saved.Succeeded);
            Assert.False(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.True(Value<bool>(surface, "HasCompactContextPolicy"));
            Assert.Equal("Context policy: 128,000 tokens (Auto).", Value<string>(surface, "CompactContextPolicy"));
            Assert.Equal("Context policy saved to this model profile.", Value<string>(surface, "ContextPolicyStatus"));

            // V7 s13.C: the first selection creates a default profile after setup.
            var modelKey = new ModelIdentity("p", "model").StableKey;
            var defaultProfile = await new HomeModelProfileRepository(new FileHomeCoreStateStore(path))
                .GetAsync(HomeModelProfileRepository.ProfileKey(TestActor.ProfileId!, modelKey));
            Assert.NotNull(defaultProfile);
            Assert.Equal("Friendly model", defaultProfile!.DisplayName);
            Assert.True(defaultProfile.ShowInPicker);
            Assert.Equal(1, defaultProfile.Revision);

            // Reopening the picker with the durable store must not repeat first-time setup for the
            // configured profile; it shows the confirmed policy reading instead.
            var reopenedSurface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var reopened = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), reopenedSurface,
                contextPolicyRepository: new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)), actor: TestActor);
            await reopened.OpenAsync("User", "chat");

            Assert.False(Value<bool>(reopenedSurface, "HasFirstTimeContextSetup"));
            Assert.True(Value<bool>(reopenedSurface, "HasCompactContextPolicy"));
            Assert.Equal("Context policy: 128,000 tokens (Auto).", Value<string>(reopenedSurface, "CompactContextPolicy"));
            Assert.Single(await new HomeModelProfileRepository(new FileHomeCoreStateStore(path))
                .ListAsync(TestActor.ProfileId!));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task First_time_setup_never_overwrites_an_existing_saved_profile()
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "model", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([ContextModel("model", 32_768, "Text")], 0, 1, false, 1),
        };
        var path = Path.Combine(Path.GetTempPath(), $"home-context-controller-{Guid.NewGuid():N}.json");
        try
        {
            var profiles = new HomeModelProfileRepository(new FileHomeCoreStateStore(path));
            var modelKey = new ModelIdentity("p", "model").StableKey;
            var profileKey = HomeModelProfileRepository.ProfileKey(TestActor.ProfileId!, modelKey);
            Assert.NotNull(await profiles.SaveAsync(new(profileKey, TestActor.ProfileId!, modelKey,
                "Curated profile", "Kept", "review", ShowInPicker: true, Revision: 1), 0));

            var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
                contextPolicyRepository: new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)),
                actor: TestActor, modelProfileRepository: profiles);
            await controller.OpenAsync("User", "chat");
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
                Category: "chat", ProviderId: "p", ModelId: "model"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "auto"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy))).Succeeded);

            var retained = await profiles.GetAsync(profileKey);
            Assert.NotNull(retained);
            Assert.Equal("Curated profile", retained!.DisplayName);
            Assert.True(retained.ShowInPicker);
            Assert.Equal(1, retained.Revision);
            Assert.Single(Value<HomeModelPickerCatalogueRow[]>(surface, "CompactCatalogue"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task First_time_manual_context_rejects_an_unsupported_allocation_and_steps_common_levels()
    {
        var route = Route("chat.active", new HomeModelRouteCandidate("p", "model", null, true, 0));
        var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
        {
            Catalogue = new([ContextModel("model", 32_768, "Text")], 0, 1, false, 1),
        };
        var path = Path.Combine(Path.GetTempPath(), $"home-context-controller-{Guid.NewGuid():N}.json");
        try
        {
            var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
                contextPolicyRepository: new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path)), actor: TestActor);
            await controller.OpenAsync("User", "chat");
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
                Category: "chat", ProviderId: "p", ModelId: "model"))).Succeeded);

            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "manual"))).Succeeded);
            Assert.Equal(32_000, Value<int>(surface, "FirstTimeContextTokens"));
            Assert.True(Value<bool>(surface, "CanStepFirstTimeContextDown"));
            Assert.False(Value<bool>(surface, "CanStepFirstTimeContextUp"));

            var tooLarge = await controller.ExecuteAsync(new(HomeModelPickerAction.SetFirstTimeContextTokens,
                ContextTokens: 65_536));

            Assert.False(tooLarge.Succeeded);
            Assert.Equal("ContextTokensUnsupported", tooLarge.Code);
            Assert.True(Value<bool>(surface, "HasFirstTimeContextSetup"));
            Assert.False(Value<bool>(surface, "CanSaveFirstTimeContextPolicy"));
            Assert.Contains("32,768", Value<string>(surface, "FirstTimeContextExplanation"));

            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetFirstTimeContextTokens,
                ContextTokens: 12_345))).Succeeded);
            Assert.Equal("12,345 tokens", Value<string>(surface, "FirstTimeContextEffective"));

            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.StepFirstTimeContextTokens,
                StepDirection: 1))).Succeeded);
            Assert.Equal(16_000, Value<int>(surface, "FirstTimeContextTokens"));

            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy))).Succeeded);
            Assert.Equal("Context policy: 16,000 tokens (Set manually).", Value<string>(surface, "CompactContextPolicy"));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Reduced_model_capacity_reopens_context_setup_and_replaces_the_stale_policy()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-context-controller-{Guid.NewGuid():N}.json");
        try
        {
            var route = Route("chat.active", new HomeModelRouteCandidate("p", "model", null, true, 0));
            var provider = new StubProvider(new HomeModelPickerSnapshot(4, "User", "chat", [route]))
            {
                Catalogue = new([ContextModel("model", 32_768, "Text")], 0, 1, false, 1),
            };
            var store = new HomeModelContextPolicyRepository(new FileHomeCoreStateStore(path));
            var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
                contextPolicyRepository: store, actor: TestActor);
            await controller.OpenAsync("User", "chat");
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.ChooseCompactModel,
                Category: "chat", ProviderId: "p", ModelId: "model"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "manual"))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SetFirstTimeContextTokens,
                ContextTokens: 32_000))).Succeeded);
            Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy))).Succeeded);

            // Reopening after the model's reported capacity shrank must not confirm the stale
            // allocation; the setup returns with a correction and its real revision.
            provider.Catalogue = new([ContextModel("model", 16_000, "Text")], 0, 1, false, 1);
            var reducedSurface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
            var reduced = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), reducedSurface,
                contextPolicyRepository: store, actor: TestActor);
            await reduced.OpenAsync("User", "chat");

            Assert.True(Value<bool>(reducedSurface, "HasFirstTimeContextSetup"));
            Assert.False(Value<bool>(reducedSurface, "HasCompactContextPolicy"));
            Assert.Contains("exceeds", Value<string>(reducedSurface, "FirstTimeContextExplanation"));
            Assert.True(Value<bool>(reducedSurface, "CanChooseFirstTimeContextPolicy"));

            Assert.True((await reduced.ExecuteAsync(new(HomeModelPickerAction.SelectFirstTimeContextPolicy,
                ContextPolicy: "auto"))).Succeeded);
            Assert.True((await reduced.ExecuteAsync(new(HomeModelPickerAction.SaveFirstTimeContextPolicy))).Succeeded);
            Assert.Equal("Context policy: 16,000 tokens (Auto).", Value<string>(reducedSurface, "CompactContextPolicy"));
            var stored = await store.GetAsync(HomeModelContextPolicyRepository.ProfileKey("profile",
                new ModelIdentity("p", "model").StableKey));
            Assert.NotNull(stored);
            Assert.Equal(16_000, stored!.EffectiveTokens);
            Assert.Equal(2, stored.Revision);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private sealed class ReasoningCatalogueProvider : IModelProvider
    {
        public string Id => "p";
        public string DisplayName => "Provider";
        public ModelProviderKind Kind => ModelProviderKind.Ollama;
        public bool IsLocal => true;
        public bool CanManageModels => false;
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderHealthStatus(Id, true, "Ready", TimeSpan.Zero, DateTimeOffset.UnixEpoch));
        public Task<IReadOnlyList<ProviderModelDescriptor>> GetModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderModelDescriptor>>(new[] { "current", "next" }
                .Select(name => new ProviderModelDescriptor(Id, IsLocal, new ModelDescriptor(name, 0, "test", "1B", "Q8",
                    new HashSet<ToolCapability> { ToolCapability.Text }, DateTimeOffset.UnixEpoch))).ToArray());
        public IAsyncEnumerable<string> StreamChatAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Picker actions must not start inference.");
        public Task<string> CompleteAsync(OllamaChatRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Picker actions must not start inference.");
        public Task<OllamaToolResponse> ChatWithToolsAsync(OllamaToolRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Picker actions must not start inference.");
    }

    private static readonly AuthenticatedResourceActor TestActor =
        new("actor", "profile", null, null, "auth-1");

    private static HomeModelPickerCatalogueEntry Model(string id, params string[] capabilities) =>
        Model(id, true, capabilities);

    private static HomeModelPickerCatalogueEntry Model(string id, bool isLocal, params string[] capabilities) =>
        new("p", id, null, "Friendly " + id, "Provider", isLocal,
            capabilities.ToHashSet(StringComparer.Ordinal), 4096, null, null, null);

    private static HomeModelPickerCatalogueEntry ContextModel(string id, int capacity, params string[] capabilities) =>
        new("p", id, null, "Friendly " + id, "Provider", true,
            capabilities.ToHashSet(StringComparer.Ordinal), capacity, null, null, null);

    private static HomeModelRouteContract Route(string id, params HomeModelRouteCandidate[] candidates) =>
        new(id, 4, "User", "chat", null, null, candidates, JsonSerializer.SerializeToElement(new { }));

    private static T Value<T>(ICuiBindingContext context, string path)
    {
        Assert.True(context.TryGetValue(path, out var value));
        return Assert.IsType<T>(value);
    }
}
