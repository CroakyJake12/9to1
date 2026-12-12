using CakeOS.Cui;
using CakeOS.Cui.Language;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

public sealed partial class HomeModelPickerCuiControllerTests
{
    [Fact]
    public async Task Compact_choice_publishes_real_loading_phase_before_the_operation_completes()
    {
        var runtime = new HeldRuntime();
        var (controller, provider) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");

        var operation = controller.ExecuteAsync(ChooseNext());
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        Assert.Equal("next", provider.LastEdit!.Route.Candidates.First(candidate => candidate.Enabled).ModelId);
        Assert.True(Value<bool>(controller.Surface, "CompactRuntimeBusy"));
        Assert.True(Value<bool>(controller.Surface, "CompactModelPreparing"));
        Assert.Contains("Waiting for memory", Value<string>(controller.Surface, "CompactRuntimeStatus"));
        Assert.False(Value<bool>(controller.Surface, "CanChooseCompactModel"));
        runtime.Release.TrySetResult(new("p", "next", "loaded", "Ready on this device.", false, false, true));

        Assert.True((await operation).Succeeded);
        Assert.False(Value<bool>(controller.Surface, "CompactRuntimeBusy"));
        Assert.Equal("Ready on this device.", Value<string>(controller.Surface, "CompactRuntimeStatus"));
        Assert.False(controller.Surface.State.HasUnsavedChanges);
    }

    [Fact]
    public async Task Runtime_failure_keeps_the_committed_choice_and_exposes_a_retry_with_the_real_reason()
    {
        var runtime = new HeldRuntime();
        var (controller, provider) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");
        var operation = controller.ExecuteAsync(ChooseNext());
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runtime.Release.TrySetResult(new("p", "next", "failed", "GPU allocation rejected: 2048 MiB free.", false, true));
        var result = await operation;

        Assert.False(result.Succeeded);
        Assert.Equal("ModelNotReady", result.Code);
        Assert.Equal("next", provider.LastEdit!.Route.Candidates.First(candidate => candidate.Enabled).ModelId);
        Assert.Contains("2048 MiB", Value<string>(controller.Surface, "CompactRuntimeStatus"));
        Assert.True(Value<bool>(controller.Surface, "CanRetryCompactModel"));
        Assert.Equal("Retry loading", Value<string>(controller.Surface, "CompactRuntimeActionLabel"));
        Assert.False(controller.Surface.State.HasUnsavedChanges);
        var saved = provider.LastEdit;
        Assert.False((await controller.ExecuteAsync(new(HomeModelPickerAction.RetryModelPreparation))).Succeeded);
        Assert.Equal(2, runtime.Preparations);
        Assert.Same(saved, provider.LastEdit);
    }

    [Fact]
    public async Task Stop_wait_bypasses_the_held_action_gate_and_does_not_discard_the_saved_selection()
    {
        var runtime = new HeldRuntime();
        var (controller, provider) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");
        var operation = controller.ExecuteAsync(ChooseNext());
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopped = await controller.ExecuteAsync(new(HomeModelPickerAction.StopModelPreparationWait))
            .WaitAsync(TimeSpan.FromSeconds(5));
        var result = await operation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(stopped.Succeeded);
        Assert.Equal("ObservationStopped", result.Code);
        Assert.True(runtime.ObservationWasCancelled);
        Assert.Equal("next", provider.LastEdit!.Route.Candidates.First(candidate => candidate.Enabled).ModelId);
        Assert.False(Value<bool>(controller.Surface, "CompactModelPreparing"));
        Assert.Contains("continues in the background", Value<string>(controller.Surface, "CompactStatus"));
        Assert.True(Value<bool>(controller.Surface, "CanRetryCompactModel"));
        Assert.Equal("Follow loading", Value<string>(controller.Surface, "CompactRuntimeActionLabel"));
    }

    [Fact]
    public async Task A_failed_route_save_never_admits_model_loading()
    {
        var runtime = new HeldRuntime();
        var (controller, provider) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");
        provider.FailRouteSave = true;

        var result = await controller.ExecuteAsync(ChooseNext());

        Assert.False(result.Succeeded);
        Assert.Equal(0, runtime.Preparations);
        Assert.Null(provider.LastEdit);
        Assert.False(Value<bool>(controller.Surface, "CompactModelPreparing"));
    }

    [Fact]
    public async Task Compact_model_search_filters_tiles_without_changing_the_saved_selection()
    {
        var (controller, provider) = RuntimeController(new HeldRuntime());
        await controller.OpenAsync("User", "chat");

        controller.Surface.SetModelQuery("NEXT");
        var row = Assert.Single(Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue"));
        Assert.Equal("Friendly next", Value<string>(row, "DisplayName"));
        Assert.False(Value<bool>(controller.Surface, "CompactModelsEmpty"));
        controller.Surface.SetModelQuery("missing");
        Assert.True(Value<bool>(controller.Surface, "CompactModelsEmpty"));
        Assert.Equal("No matching models.", Value<string>(controller.Surface, "CompactModelsEmptyMessage"));
        Assert.Null(provider.LastEdit);
        Assert.Equal("current", provider.Snapshot.Routes.Single().Candidates.Single().ModelId);
    }

    [Fact]
    public async Task Empty_catalogue_states_the_empty_role_once_not_in_both_message_slots()
    {
        var provider = new StubProvider(new(4, "User", "chat", [Route("chat.active")]));
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        var controller = new HomeModelPickerCuiController(
            new HomeModelPickerRouteEditor(provider), surface, runtimeSource: new HeldRuntime());
        await controller.OpenAsync("User", "chat");

        Assert.Empty(Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue"));
        Assert.True(Value<bool>(controller.Surface, "HasCompactCatalogueMessage"));
        Assert.Equal("No models are available for this role.",
            Value<string>(controller.Surface, "CompactCatalogueMessage"));
        Assert.False(Value<bool>(controller.Surface, "CompactModelsEmpty"));
    }

    [Fact]
    public async Task Reopening_a_pending_load_follows_status_without_preparing_again()
    {
        var runtime = new HeldRuntime
        {
            Observer = (model, _) => Task.FromResult<HomeModelPickerRuntimeSnapshot?>(
                new(model.ProviderId, model.ModelId, "loading", "Still loading.", true, false))
        };
        var (controller, _) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");
        Assert.True(Value<bool>(controller.Surface, "CompactRuntimeBusy"));
        runtime.Observer = (model, _) => Task.FromResult<HomeModelPickerRuntimeSnapshot?>(
            new(model.ProviderId, model.ModelId, "loaded", "Ready from service status.", false, false, true));

        await controller.ObserveRuntimeUntilSettledAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, runtime.Preparations);
        Assert.False(Value<bool>(controller.Surface, "CompactRuntimeBusy"));
        Assert.Equal("Ready from service status.", Value<string>(controller.Surface, "CompactRuntimeStatus"));
    }

    [Fact]
    public async Task A_late_reply_for_the_previous_model_cannot_replace_a_newer_ready_selection()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldReply = new TaskCompletionSource<HomeModelPickerRuntimeSnapshot?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var runtime = new HeldRuntime
        {
            Observer = (model, _) =>
            {
                if (++reads == 1)
                    return Task.FromResult<HomeModelPickerRuntimeSnapshot?>(
                        new(model.ProviderId, model.ModelId, "loading", "Old model loading.", true, false));
                readEntered.TrySetResult();
                return oldReply.Task;
            }
        };
        var (controller, _) = RuntimeController(runtime);
        await controller.OpenAsync("User", "chat");
        var observer = controller.ObserveRuntimeUntilSettledAsync(CancellationToken.None);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var selection = controller.ExecuteAsync(ChooseNext());
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runtime.Release.TrySetResult(new("p", "next", "loaded", "New selection ready.", false, false, true));
        Assert.True((await selection).Succeeded);
        oldReply.TrySetResult(new("p", "current", "failed", "Stale previous-model failure.", false, true));
        await observer.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("New selection ready.", Value<string>(controller.Surface, "CompactRuntimeStatus"));
        Assert.False(Value<bool>(controller.Surface, "CompactRuntimeBusy"));
    }

    [Fact]
    public async Task A_saved_but_unadmitted_model_remains_visible_and_read_only_with_its_runtime_status()
    {
        var runtime = new HeldRuntime
        {
            Observer = (model, _) => Task.FromResult<HomeModelPickerRuntimeSnapshot?>(
                new(model.ProviderId, model.ModelId, "suspended",
                    "A training operation currently owns this model.", false, false))
        };
        var provider = new StubProvider(new(4, "User", "chat",
            [Route("chat.active", new HomeModelRouteCandidate("p", "saved-model", null, true, 0))]));
        var controller = new HomeModelPickerCuiController(new HomeModelPickerRouteEditor(provider),
            new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>")), runtimeSource: runtime);

        await controller.OpenAsync("User", "chat");

        var row = Assert.Single(Value<HomeModelPickerCatalogueRow[]>(controller.Surface, "CompactCatalogue"));
        Assert.Equal("saved-model", Value<string>(row, "DisplayName"));
        Assert.Equal("✓", Value<string>(row, "SelectedMark"));
        Assert.False(Value<bool>(row, "CanChoose"));
        Assert.Contains("unavailable in the current catalogue", Value<string>(row, "CompactDetails"));
        Assert.Contains("currently owns this model", Value<string>(controller.Surface, "CompactRuntimeStatus"));
        Assert.False(Value<bool>(controller.Surface, "CanRetryCompactModel"));
        Assert.Equal("ModelUnavailable",
            (await controller.ExecuteAsync(new(HomeModelPickerAction.RetryModelPreparation))).Code);
        Assert.Equal(0, runtime.Preparations);
        Assert.Null(provider.LastEdit);
    }

    [Fact]
    public async Task Retiring_the_original_panel_cancels_a_pending_status_read_without_waiting_for_model_completion()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = true;
        var reads = 0;
        var runtime = new HeldRuntime
        {
            Observer = async (model, token) =>
            {
                if (++reads == 1)
                    return new(model.ProviderId, model.ModelId, "loading", "Service still loading.", true, false);
                entered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { cancelled.TrySetResult(); throw; }
                return null;
            }
        };
        var (controller, _) = RuntimeController(runtime);
        controller.PublicationGate = () => current;
        await controller.OpenAsync("User", "chat");
        var observer = controller.ObserveRuntimeUntilSettledAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latePublications = 0;
        controller.Surface.PropertyChanged += (_, _) => latePublications++;

        current = false;
        await observer.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancelled.Task.IsCompletedSuccessfully);
        Assert.Equal(0, latePublications);
        Assert.Equal(0, runtime.Preparations);
    }

    [Fact]
    public async Task Retiring_a_picker_during_explicit_loading_only_retires_its_observation()
    {
        var current = true;
        var runtime = new HeldRuntime();
        var (controller, provider) = RuntimeController(runtime);
        controller.PublicationGate = () => current;
        await controller.OpenAsync("User", "chat");
        var selection = controller.ExecuteAsync(ChooseNext());
        await runtime.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var latePublications = 0;
        controller.Surface.PropertyChanged += (_, _) => latePublications++;

        current = false;
        var result = await selection.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("ObservationStopped", result.Code);
        Assert.True(runtime.ObservationWasCancelled);
        Assert.False(runtime.Release.Task.IsCompleted);
        Assert.Equal(0, latePublications);
        Assert.Equal("next", provider.LastEdit!.Route.Candidates.First(candidate => candidate.Enabled).ModelId);
    }

    // s4.C.b.i.9: the compact picker slider is the requested 0-100 step-10
    // scale (not the advertised-level ordinal), mapped through the canonical
    // ReasoningScale to the effective level, with the requested value retained
    // per role across role switches.
    [Fact]
    public async Task Compact_picker_reasoning_slider_uses_requested_scale_with_per_role_retention()
    {
        var (controller, _) = RuntimeController(new HeldRuntime());
        await controller.OpenAsync("User", "chat");
        controller.Surface.ApplyCompactModel(new(null, null, "chat", null, "chat.active", 1, 1,
            "p", "current", false, true, ["low", "medium", "high", "xhigh"], "medium"));

        Assert.Equal(100, Value<int>(controller.Surface, "CompactReasoningMaximum"));
        Assert.True(controller.Surface.TryGetReasoningSelection(73, out var selection));
        Assert.NotNull(selection);
        Assert.Equal("high", selection!.ReasoningLevelId);
        Assert.Equal(70, Value<int>(controller.Surface, "CompactReasoningOrdinal"));

        controller.Surface.SetCompactRole("voice");
        Assert.Equal(0, Value<int>(controller.Surface, "CompactReasoningOrdinal"));
        controller.Surface.SetCompactRole("chat");
        Assert.Equal(70, Value<int>(controller.Surface, "CompactReasoningOrdinal"));
    }

    private static HomeModelPickerActionRequest ChooseNext() =>
        new(HomeModelPickerAction.ChooseCompactModel, Category: "chat", ProviderId: "p", ModelId: "next");

    private static (HomeModelPickerCuiController Controller, StubProvider Provider) RuntimeController(HeldRuntime runtime)
    {
        var provider = new StubProvider(new(4, "User", "chat",
            [Route("chat.active", new HomeModelRouteCandidate("p", "current", null, true, 0))]))
        {
            Catalogue = new([Model("current", "Text"), Model("next", "Text")], 0, 20, false, 1)
        };
        var surface = new HomeModelPickerCuiSurface(new CuiRichParser().Parse("<Cui><Page/></Cui>"));
        return (new(new HomeModelPickerRouteEditor(provider), surface, runtimeSource: runtime), provider);
    }

    private sealed class HeldRuntime : IHomeModelPickerRuntimeSource
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<HomeModelPickerRuntimeSnapshot> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Preparations { get; private set; }
        internal bool ObservationWasCancelled { get; private set; }
        internal Func<HomeModelPickerCatalogueEntry, CancellationToken, Task<HomeModelPickerRuntimeSnapshot?>>? Observer { get; set; }

        public Task<HomeModelPickerRuntimeSnapshot?> ObserveAsync(HomeModelPickerCatalogueEntry model,
            CancellationToken token) =>
            Observer?.Invoke(model, token) ?? Task.FromResult<HomeModelPickerRuntimeSnapshot?>(new(model.ProviderId, model.ModelId,
                "unloaded", "Not loaded.", false, true));

        public async Task<HomeModelPickerRuntimeSnapshot> PrepareAsync(HomeModelPickerCatalogueEntry model,
            Action<HomeModelPickerRuntimeSnapshot> progress, CancellationToken observationToken)
        {
            Preparations++;
            progress(new(model.ProviderId, model.ModelId, "waiting_for_resources",
                "Waiting for memory reported by the service.", true, false));
            Entered.TrySetResult();
            try { return await Release.Task.WaitAsync(observationToken); }
            catch (OperationCanceledException)
            {
                ObservationWasCancelled = true;
                throw;
            }
        }
    }
}
