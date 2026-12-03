using System.Text.Json;
using CakeOS.Cui.Language;
using Haven.Application;
using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 unified error presentation for the model picker: a consequential operation failure
/// becomes one shared, deduplicated notification, while successes and ordinary validation refusals do
/// not publish. Delivery is best effort and never changes the owning operation result.</summary>
public sealed class HomeModelPickerFailureNotificationTests
{
    private static HomeCoreOperationResult<object> Failure(string code, string message, bool recoverable = true) =>
        new(false, code, message, Recoverable: recoverable);

    [Fact]
    public void Consequential_save_failure_builds_one_stable_warning()
    {
        var request = new HomeModelPickerActionRequest(HomeModelPickerAction.SaveRoute,
            Scope: "User", Category: "chat", RouteId: "chat.active");

        var failure = HomeModelPickerFailureBridge.TryCreate(request,
            Failure("Conflict", "The route changed before it could be saved."), "User", "chat");

        Assert.NotNull(failure);
        Assert.Equal("Model route not saved", failure!.Title);
        Assert.Equal("The route changed before it could be saved.", failure.Message);
        Assert.True(failure.Recoverable);
        Assert.Contains("SaveRoute", failure.CoalescingKey, StringComparison.Ordinal);
        Assert.Contains("Conflict", failure.CoalescingKey, StringComparison.Ordinal);
        Assert.Contains("chat.active", failure.CoalescingKey, StringComparison.Ordinal);
        Assert.Equal(failure, HomeModelPickerFailureBridge.TryCreate(request,
            Failure("Conflict", "The route changed before it could be saved."), "User", "chat"));
    }

    [Fact]
    public void Success_and_local_validation_do_not_publish()
    {
        var saved = new HomeCoreOperationResult<object>(true, "Saved", "Saved.");

        Assert.Null(HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.SaveRoute), saved));
        Assert.Null(HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.StepFirstTimeContextTokens, StepDirection: 1),
            Failure("ContextTokensUnavailable", "No supported common context level exists in that direction.")));
        Assert.Null(HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.SetCandidateEnabled, ProviderId: "provider", ModelId: "model", Enabled: false),
            Failure("CandidateNotFound", "Choose a current catalogue candidate.")));
        Assert.Null(HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.SelectFirstTimeContextPolicy, ContextPolicy: "manual"),
            Failure("ContextPolicyUnavailable", "Choose Auto or Set Manually for the selected model.")));
    }

    [Fact]
    public void Non_recoverable_failure_requires_attention()
    {
        var failure = HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.RetryModelPreparation, ProviderId: "provider", ModelId: "model"),
            Failure("ModelLoadFailed", "Could not load the model.", recoverable: false));

        Assert.NotNull(failure);
        Assert.False(failure!.Recoverable);
        Assert.Equal("Model not loaded", failure.Title);
    }

    [Fact]
    public void Distinct_targets_keep_distinct_notifications()
    {
        var first = HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.RetryModelPreparation, ProviderId: "provider", ModelId: "model-a"),
            Failure("ModelLoadFailed", "Could not load the model."));
        var second = HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.RetryModelPreparation, ProviderId: "provider", ModelId: "model-b"),
            Failure("ModelLoadFailed", "Could not load the model."));
        var repeated = HomeModelPickerFailureBridge.TryCreate(
            new(HomeModelPickerAction.RetryModelPreparation, ProviderId: "provider", ModelId: "model-a"),
            Failure("ModelLoadFailed", "Could not load the model."));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.CoalescingKey, second!.CoalescingKey);
        Assert.Equal(first, repeated);
    }

    [Fact]
    public void Blank_message_uses_a_concrete_operation_explanation()
    {
        var failure = HomeModelPickerFailureBridge.TryCreate(new(HomeModelPickerAction.RefreshCatalogue),
            Failure("Offline", "  "));

        Assert.NotNull(failure);
        Assert.Equal("The model picker operation could not be completed.", failure!.Message);
        Assert.Equal("Model list could not refresh", failure.Title);
    }

    [Fact]
    public async Task Failed_consequential_action_publishes_once_through_the_shared_sink()
    {
        var provider = new StubProvider(Snapshot()) { FailRouteSave = true };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var sink = new RecordingSink();
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
            failureSink: sink);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue))).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.AddCatalogueCandidate,
            ProviderId: "provider-b", ModelId: "model-b"))).Succeeded);

        var result = await controller.ExecuteAsync(new(HomeModelPickerAction.SaveRoute));

        Assert.False(result.Succeeded);
        var published = Assert.Single(sink.Published);
        Assert.Equal("Model route not saved", published.Title);
        Assert.Equal("Route save unavailable.", published.Message);
        Assert.Contains("Offline", published.CoalescingKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Successful_action_does_not_publish()
    {
        var provider = new StubProvider(Snapshot());
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var sink = new RecordingSink();
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
            failureSink: sink);
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);

        var result = await controller.ExecuteAsync(new(HomeModelPickerAction.Refresh, Scope: "User", Category: "chat"));

        Assert.True(result.Succeeded);
        Assert.Empty(sink.Published);
    }

    [Fact]
    public async Task Throwing_sink_never_changes_the_owning_result()
    {
        var provider = new StubProvider(Snapshot()) { FailRouteSave = true };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider), surface,
            failureSink: new ThrowingSink());
        Assert.True((await controller.OpenAsync("User", "chat")).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.RefreshCatalogue))).Succeeded);
        Assert.True((await controller.ExecuteAsync(new(HomeModelPickerAction.AddCatalogueCandidate,
            ProviderId: "provider-b", ModelId: "model-b"))).Succeeded);

        var result = await controller.ExecuteAsync(new(HomeModelPickerAction.SaveRoute));

        Assert.False(result.Succeeded);
        Assert.Equal("Offline", result.Code);
        Assert.Equal("Route save unavailable.", result.Message);
    }

    private static HomeModelPickerSnapshot Snapshot() => new(7, "User", "chat",
        [new("chat.active", 4, "User", "chat", null, null,
            [new("provider", "existing", null, true, 0)], JsonSerializer.SerializeToElement(new { }))]);

    private static HomeModelCataloguePage Catalogue() => new(
        [new HomeModelPickerCatalogueEntry("provider-b", "model-b", null, "Friendly model B", "Provider B", true,
            new HashSet<string>(["Chat"], StringComparer.Ordinal), 32768, "Ready", "Local", null)], 0, 20, false, 8);

    private sealed class StubProvider(HomeModelPickerSnapshot snapshot) : IHomeModelPickerOriginalActorFeatureProvider
    {
        private HomeModelPickerSnapshot _snapshot = snapshot;
        public bool FailRouteSave { get; set; }

        public HomeModelCataloguePage Catalogue { get; set; } = HomeModelPickerFailureNotificationTests.Catalogue();

        public Task<HomeCoreOperationResult<object>> RetryAuditAsync(string requestId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<object>(false, "AuditNotOwned", "This host does not own the original route audit."));

        public Task<HomeCoreOperationResult<HomeModelCataloguePage>> GetCatalogueAsync(string? query = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelCataloguePage>(true, "Ready", "Current authorised provider catalogue.", Catalogue));

        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> GetSnapshotAsync(string scope, string category,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(true, "Ready", "Current personal Home route.", _snapshot));

        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteAsync(HomeModelRouteEdit edit,
            CancellationToken cancellationToken = default)
        {
            if (FailRouteSave)
                return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Offline", "Route save unavailable."));
            if (edit.ExpectedRevision != _snapshot.Revision)
                return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(false, "Conflict", "Route revision changed."));
            _snapshot = _snapshot with
            {
                Revision = edit.Route.Version,
                Routes = _snapshot.Routes.Select(route => route.RouteId == edit.Route.RouteId ? edit.Route : route).ToArray()
            };
            return Task.FromResult(new HomeCoreOperationResult<HomeModelPickerSnapshot>(true, "Saved", "Saved.", _snapshot));
        }

        public Task<HomeCoreOperationResult<HomeModelPickerSnapshot>> UpdateRouteForActorAsync(
            AuthenticatedResourceActor expectedActor, HomeModelRouteEdit edit, CancellationToken cancellationToken = default) =>
            UpdateRouteAsync(edit, cancellationToken);

        public Task<HomeCoreOperationResult<HomeModelRoutePreview>> PreviewResolutionAsync(
            HomeModelRoutePreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new HomeCoreOperationResult<HomeModelRoutePreview>(false, "PermissionDenied", "n/a"));
    }

    private sealed class RecordingSink : IHomeModelPickerFailureSink
    {
        public List<HomeModelPickerFailureNotification> Published { get; } = [];
        public Task PublishAsync(HomeModelPickerFailureNotification failure, CancellationToken cancellationToken = default)
        {
            Published.Add(failure);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingSink : IHomeModelPickerFailureSink
    {
        public Task PublishAsync(HomeModelPickerFailureNotification failure, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("notification centre unavailable");
    }
}
