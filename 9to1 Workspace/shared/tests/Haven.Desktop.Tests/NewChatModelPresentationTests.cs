using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Services;
using Xunit;

namespace Haven.Desktop.Tests;

public sealed partial class ChatCloudPermissionCallerTests
{
    [AvaloniaFact]
    public async Task Registered_model_presentation_reads_exact_catalogue_labels_and_typed_locality_without_IO()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var page = await fixture.NewChatAsync();
            page.SetDraft("The current unsent draft stays here.");
            foreach (var local in new[] { true, false })
            {
                var model = fixture.First with
                {
                    DisplayName = "Local CPU worker",
                    ProviderIdentity = new(fixture.Rig.Provider.Id, "route-a", local)
                };
                fixture.Rig.Client.AvailableModels = [model, fixture.Second];
                await page.RefreshModelsAsync();
                page.SelectModel(model);
                var target = CapturePresentationTarget(fixture);
                fixture.Rig.Client.ModelDiscovery = _ =>
                    throw new InvalidOperationException("Presentation must not rediscover models.");
                try
                {
                    for (var repeat = 0; repeat < 3; repeat++)
                    {
                        var info = Assert.IsType<HavenTopBarModelInfo>(target.ReadPresentation(fixture.Actor));
                        Assert.Equal(model.Label, info.Name);
                        Assert.Equal(local, info.IsLocal);
                        Assert.True(info.LocalityKnown);
                        Assert.Equal(!local, info.MeterMarker);
                        Assert.Empty(info.EffortPercent);
                        Assert.False(info.RemoteUsageAvailable);
                        Assert.False(info.ContextMeasured);
                        Assert.Equal(info, NativeAppContentRegistry.ReadSelectedModelPresentation(
                            fixture.Chrome, fixture.Actor, () => true, null));
                    }
                }
                finally { fixture.Rig.Client.ModelDiscovery = null; }
            }
            Assert.Equal("The current unsent draft stays here.", page.ComposerInput.Text);
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    [AvaloniaFact]
    public async Task Registered_model_presentation_refuses_foreign_full_actors_and_stale_model_revisions()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var page = await fixture.NewChatAsync();
            page.SelectModel(fixture.First);
            var target = CapturePresentationTarget(fixture);
            Assert.NotNull(target.ReadPresentation(fixture.Actor));
            AuthenticatedResourceActor[] foreign =
            [
                fixture.Actor with { ActorId = "another-actor" },
                fixture.Actor with { ProfileId = "another-profile" },
                fixture.Actor with { AccountId = Guid.NewGuid() },
                fixture.Actor with { OrganisationId = Guid.NewGuid() },
                fixture.Actor with { AuthenticationRevision = "another-authentication" }
            ];
            foreach (var actor in foreign)
                Assert.Null(target.ReadPresentation(actor));
            page.SelectModel(fixture.Second);
            Assert.Null(target.ReadPresentation(fixture.Actor));
            Assert.Equal(fixture.Second.Label, CapturePresentationTarget(fixture).ReadPresentation(fixture.Actor)!.Name);
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    [AvaloniaTheory]
    [InlineData("new-chat")]
    [InlineData("closed-tab")]
    public async Task Registered_model_presentation_never_borrows_a_replaced_conversation_or_retired_session(string change)
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var page = await fixture.NewChatAsync();
            page.SelectModel(fixture.First);
            var target = CapturePresentationTarget(fixture);
            Assert.NotNull(target.ReadPresentation(fixture.Actor));
            if (change == "new-chat")
                await fixture.NewChatAsync();
            else
                await fixture.Chrome.CloseTabAsync(fixture.Chrome.State.SelectedTabId,
                    TestContext.Current.CancellationToken).WaitAsync(RegisteredSpacesChatBound,
                        TestContext.Current.CancellationToken);
            Assert.Null(target.ReadPresentation(fixture.Actor));
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    [AvaloniaFact]
    public async Task Active_Chat_model_presentation_does_not_substitute_an_unrelated_saved_Home_route()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var home = fixture.SecondSnapshot();
            var chatTab = fixture.Chrome.State.SelectedTabId;
            var homeTab = Assert.Single(fixture.Chrome.State.Tabs,
                tab => fixture.Chrome.ObserveOriginalAppContent(tab.Id) is null);
            await fixture.Chrome.SelectTabAsync(homeTab.Id, TestContext.Current.CancellationToken)
                .WaitAsync(RegisteredSpacesChatBound, TestContext.Current.CancellationToken);
            Assert.Equal(home.ToPresentation(), NativeAppContentRegistry.ReadSelectedModelPresentation(
                fixture.Chrome, fixture.Actor, () => true, home));
            await fixture.Chrome.SelectTabAsync(chatTab, TestContext.Current.CancellationToken)
                .WaitAsync(RegisteredSpacesChatBound, TestContext.Current.CancellationToken);
            var page = await fixture.NewChatAsync();
            page.SelectModel(fixture.First);
            var info = Assert.IsType<HavenTopBarModelInfo>(NativeAppContentRegistry.ReadSelectedModelPresentation(
                fixture.Chrome, fixture.Actor, () => true, home));
            Assert.Equal(fixture.First.Label, info.Name);
            Assert.False(info.LocalityKnown);
            Assert.Empty(info.EffortPercent);
            page.SelectModel(fixture.First with { Name = "unavailable-model" });
            Assert.Null(NativeAppContentRegistry.ReadSelectedModelPresentation(
                fixture.Chrome, fixture.Actor, () => true, home));
            Assert.Null(NativeAppContentRegistry.ReadSelectedModelPresentation(
                fixture.Chrome, fixture.Actor, () => false, home));
            var reads = 0;
            Assert.Null(NativeAppContentRegistry.ReadSelectedModelPresentation(
                fixture.Chrome, fixture.Actor, () => ++reads == 1, home));
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    [AvaloniaFact]
    public async Task Active_Chat_effort_requires_the_exact_current_Home_snapshot_already_applied()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var page = await fixture.NewChatAsync();
            var target = CapturePresentationTarget(fixture);
            var home = fixture.SecondSnapshot() with
            { AdvertisedReasoningIds = new[] { "low", "high" }, SelectedReasoningId = "high" };
            Assert.Empty(target.ReadPresentation(fixture.Actor, home)!.EffortPercent);
            target.Apply(home, fixture.Actor);
            Assert.Equal("100%", target.ReadPresentation(fixture.Actor, home)!.EffortPercent);
            Assert.Empty(target.ReadPresentation(fixture.Actor)!.EffortPercent);
            foreach (var changed in new[]
            {
                home with { RouteRevision = home.RouteRevision + 1 },
                home with { SelectedReasoningId = "low" },
                home with { AuthenticationRevision = "other-authentication" },
                home with { Actor = fixture.Actor with { AccountId = Guid.NewGuid() } }
            })
                Assert.Empty(target.ReadPresentation(fixture.Actor, changed)!.EffortPercent);
            var ambiguous = home with { AdvertisedReasoningIds = new[] { "high", "high" } };
            target.Apply(ambiguous, fixture.Actor);
            Assert.Empty(target.ReadPresentation(fixture.Actor, ambiguous)!.EffortPercent);
            page.SelectModel(fixture.Second);
            Assert.Empty(CapturePresentationTarget(fixture).ReadPresentation(fixture.Actor, home)!.EffortPercent);
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    [AvaloniaFact]
    public async Task Active_model_discovery_withdraws_stale_presentation_and_notifies_only_existing_session()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var page = await fixture.NewChatAsync();
            page.SelectModel(fixture.First);
            var session = fixture.OriginalSession;
            var target = CapturePresentationTarget(fixture);
            var history = fixture.Chrome.State.History.ToArray();
            var address = session.Address;
            var publications = 0;
            session.StateChanged += (_, _) => publications++;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new TaskCompletionSource<IReadOnlyList<ModelDescriptor>>(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.Rig.Client.ModelDiscovery = _ => { entered.TrySetResult(); return result.Task; };
            Task? refresh = null;
            try
            {
                refresh = page.RefreshModelsAsync();
                await entered.Task.WaitAsync(RegisteredSpacesChatBound, TestContext.Current.CancellationToken);
                Assert.True(publications > 0);
                Assert.Null(target.ReadPresentation(fixture.Actor));
                Assert.Null(NativeAppContentRegistry.ReadSelectedModelPresentation(
                    fixture.Chrome, fixture.Actor, () => true, fixture.SecondSnapshot()));
                var heldPublications = publications;
                result.TrySetResult([fixture.First, fixture.Second]);
                await refresh.WaitAsync(RegisteredSpacesChatBound, TestContext.Current.CancellationToken);
                Assert.True(publications > heldPublications);
                Assert.Equal(fixture.First.Label, CapturePresentationTarget(fixture).ReadPresentation(fixture.Actor)!.Name);
                Assert.Equal(address, session.Address);
                Assert.Equal(history, fixture.Chrome.State.History);
                Assert.Same(session, fixture.OriginalSession);
                Assert.Equal(0, fixture.Rig.Client.Dispatches);
            }
            finally
            {
                result.TrySetResult([fixture.First, fixture.Second]);
                fixture.Rig.Client.ModelDiscovery = null;
                if (refresh is not null) await refresh.WaitAsync(RegisteredSpacesChatBound, TestContext.Current.CancellationToken);
            }
        });
    }

    [AvaloniaFact]
    public async Task A_canonical_model_choice_is_retained_when_the_next_chat_page_is_created()
    {
        await WithRegisteredSpacesChatAsync(async fixture =>
        {
            var original = await fixture.NewChatAsync();
            original.SetDraft("Keep this draft while choosing another model.");
            var target = CapturePresentationTarget(fixture);
            target.Apply(fixture.SecondSnapshot(), fixture.Actor);
            Assert.Equal(fixture.Second.Name, original.SelectedModelName);
            Assert.Equal("Keep this draft while choosing another model.", original.ComposerInput.Text);

            var replacement = await fixture.NewChatAsync();
            Assert.NotSame(original, replacement);
            Assert.Equal(fixture.Second.Name, replacement.SelectedModelName);
            Assert.Equal(fixture.Second.Label, CapturePresentationTarget(fixture).ReadPresentation(fixture.Actor)!.Name);
            Assert.Equal(0, fixture.Rig.Client.Dispatches);
        });
    }

    private static NativeAppContentRegistry.IOriginalChatModelTarget CapturePresentationTarget(RegisteredSpacesChatFixture fixture) =>
        Assert.IsAssignableFrom<NativeAppContentRegistry.IOriginalChatModelTarget>(
            NativeAppContentRegistry.CaptureOriginalChatModelTarget(
                fixture.OriginalSession, fixture.Chrome.State.SelectedTabId, fixture.Actor.ProfileId));
}
