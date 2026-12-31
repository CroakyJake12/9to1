using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Browse;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    internal sealed record OriginalTeamModel(ChatSpacePage Page, ChatSpacePage.ModelPickerTarget Target,
        long RouteEpoch, AuthenticatedResourceActor Actor);

    internal OriginalTeamModel? CaptureTeamModelTarget()
    {
        Dispatcher.UIThread.VerifyAccess();
        lock (_gate)
        {
            if (_historyOriginalActor is not { } actor || !CanUseModelControls(actor) || TeamNavigationInFlight ||
                _spacesPage?.Controller.State.Selection is not { } selected ||
                ActiveTeamNavigation(selected.Id) is not { } route || route.Authority.Actor != actor ||
                !ReferenceEquals(_spacesPage.SpaceWorkspaceContent, route.Page) ||
                route.Page.ObserveHostedModel() is not { } target ||
                route.PublishedConversationId != target.Navigation.ConversationId) return null;
            return new(route.Page, target, _routeEpoch, actor);
        }
    }
}

internal sealed partial class NativeAppContentRegistry
{
    private sealed partial class RegisteredSession
    {
        private sealed class TeamModelTarget(RegisteredSession owner, SpacesBrowseAppContentSession spaces,
            AppContentAddress address, SpacesBrowseAppContentSession.OriginalTeamModel captured,
            Guid tab, string profile) : IOriginalChatModelTarget
        {
            private SpacesBrowseAppContentSession.OriginalTeamModel _original = captured;
            public IBrowseAppContentSession OriginalSession => owner;
            public Guid? ConversationId => _original.Target.Navigation.ConversationId;
            public object PickerIdentity => _original;
            public bool ReceivesPickerCommit => true;

            private bool Current(AuthenticatedResourceActor actor)
            {
                Dispatcher.UIThread.VerifyAccess();
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(owner);
                lock (owner._gate)
                    return actor == _original.Actor && actor.ProfileId == profile &&
                        owner.MatchesOriginalProfile(tab, profile) && owner.IsExactOwnerCurrent(spaces, address) &&
                        owner.WithinOriginal(spaces.CaptureTeamModelTarget) == _original &&
                        owner.IsExactOwnerCurrent(spaces, address);
            }

            private static bool IsHomeRoute(HavenModelProjectionSnapshot snapshot, AuthenticatedResourceActor actor) =>
                snapshot.Actor == actor && snapshot.AuthenticationRevision == actor.AuthenticationRevision &&
                snapshot.RouteRevision > 0 && !string.IsNullOrWhiteSpace(snapshot.RouteId) &&
                NewChatPage.HomeRequestName(snapshot) is not null;

            public HavenTopBarModelInfo? ReadPresentation(AuthenticatedResourceActor actor,
                HavenModelProjectionSnapshot? homeSnapshot = null)
            {
                if (!Current(actor) || _original.Target.Model is not { } model) return null;
                if (homeSnapshot is not null && IsHomeRoute(homeSnapshot, actor) &&
                    ChatSpacePage.MatchesPickerModel(model, homeSnapshot))
                    return homeSnapshot.ToPresentation() with { IsTeamDefault = true };
                return new(model.DisplayName, false, 0, "", model.ProviderIdentity?.IsLocal == true,
                    false, null, null, false, null, LocalityKnown: model.ProviderIdentity is not null)
                    { IsTeamDefault = true };
            }

            public void Apply(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
            {
                Dispatcher.UIThread.VerifyAccess();
                if (snapshot is not null && !IsHomeRoute(snapshot, actor)) return;
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(owner);
                lock (owner._gate)
                {
                    if (!Current(actor)) return;
                    // Refresh only the revision produced by our own synchronous
                    // selection. A stale panel cannot adopt a replacement route.
                    var before = _original;
                    if (!owner.WithinOriginal(() => before.Page.ApplyHostedModel(before.Target, snapshot))) return;
                    var after = owner.WithinOriginal(spaces.CaptureTeamModelTarget);
                    if (after is not null && after == (before with
                    {
                        Target = before.Target with { Revision = before.Target.Revision + 1, Model = after.Target.Model }
                    })) _original = after;
                }
            }

            public IHomeModelPickerConversationSource CreateConversationPickerSource(AuthenticatedResourceActor actor) =>
                new PickerSource(this, actor);

            private HomeCoreOperationResult<HomeModelPickerConversationSnapshot> Read(AuthenticatedResourceActor actor)
            {
                if (!Current(actor) || ConversationId is not { } chat)
                    return new(false, "TeamTargetUnavailable", "Open a saved chat to view its current model.");
                var target = _original.Target;
                var usage = owner.WithinOriginal(() => _original.Page.ObservePickerUsage(target));
                return new(true, "TeamModel", "Current chat model",
                    new(chat, target.Revision, target.Model?.Name, null, null, null, target.SafetyLocked, [])
                    { UsesTeamRoster = true, ObservesUsage = !target.SafetyLocked, IsReplyActive = usage.Live, Usage = usage.Usage });
            }

            // The picker may observe this conversation, but a Specialist row
            // cannot edit a roster, replace the lead or grant tool access.
            private sealed class PickerSource(TeamModelTarget target, AuthenticatedResourceActor actor)
                : IHomeModelPickerConversationSource
            {
                public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> ReadAsync(
                    CancellationToken cancellationToken = default) =>
                    Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return target.Read(actor);
                    }).GetTask();

                public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> SelectSpecialistAsync(
                    HomeModelPickerSpecialistSelection selection, CancellationToken cancellationToken = default) =>
                    Task.FromResult(new HomeCoreOperationResult<HomeModelPickerConversationSnapshot>(
                        false, "UseTeamRoster", "Choose participants in the chat roster."));
            }
        }
    }
}
