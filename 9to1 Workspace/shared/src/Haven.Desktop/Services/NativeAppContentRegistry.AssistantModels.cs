#if !ANDROID
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using Haven.Desktop.Views.Pages.Assistants;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Apps.Assistants.Contracts;
using HavenOS.Apps.Assistants.NativeUI;
using HavenOS.Apps.Browse;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

internal sealed partial class SpacesBrowseAppContentSession
{
    internal NativeAssistantsDesktopPage? CurrentAssistantWork(AuthenticatedResourceActor? expected = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_historyOriginalActor is not { } actor || expected != null && expected != actor ||
            !CanUseModelControls(actor) || _publishedAssistantRoute is not { } route ||
            !ReferenceEquals(_assistantPage, route.Page) || !ReferenceEquals(_spacesPage?.SpaceWorkspaceContent, route.Page) ||
            route.Page.OriginalSurface is not { CurrentConversationBinding: { } binding } surface ||
            !surface.IsPresentationCurrent(binding, surface.PresentationGeneration) ||
            !surface.Bindings.TryGetValue("ShowWork", out var work) || work is not true) return null;
        return route.Page;
    }
}

internal sealed partial class NativeAppContentRegistry
{
    private sealed partial class RegisteredSession
    {
        // Only the visible Assistant conversation can be a picker destination. The
        // content owner retains the identity and provider allowlist. A route commit
        // never authorises a different provider or changes an in-flight turn.
        private sealed class AssistantModelTarget(RegisteredSession owner, SpacesBrowseAppContentSession spaces,
            AppContentAddress address, NativeAssistantsDesktopPage page, AssistantConversationBinding binding,
            long generation, Guid tab, string profile, bool composingProfile) : IOriginalChatModelTarget
        {
            public IBrowseAppContentSession OriginalSession => owner;
            public Guid? ConversationId => binding.Conversation.Id;
            public bool ReceivesPickerCommit => true;

            private AssistantsCuiBindings? Current(AuthenticatedResourceActor actor)
            {
                Dispatcher.UIThread.VerifyAccess();
                using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(owner);
                lock (owner._gate)
                {
                    if (!owner.MatchesOriginalProfile(tab, profile) || actor.ProfileId != profile ||
                        !owner.IsExactOwnerCurrent(spaces, address) ||
                        !ReferenceEquals(owner.WithinOriginal(() => spaces.CurrentAssistantWork(actor)), page) ||
                        page.OriginalSurface is not { } surface || !surface.IsPresentationCurrent(binding, generation) ||
                        surface.Bindings.ProfileVisible != composingProfile) return null;
                    return surface.Bindings;
                }
            }

            private static string Key(AssistantModelChoice choice) =>
                choice.ProviderId.Equals("ollama", StringComparison.OrdinalIgnoreCase) ||
                choice.Model.Name.StartsWith(choice.ProviderId + ":", StringComparison.Ordinal)
                    ? choice.Model.Name : choice.ProviderId + ":" + choice.Model.Name;

            public HavenTopBarModelInfo? ReadPresentation(AuthenticatedResourceActor actor,
                HavenModelProjectionSnapshot? homeSnapshot = null)
            {
                if (Current(actor)?.SelectedModel is not { } choice) return null;
                if (homeSnapshot is { RouteRevision: > 0 } && homeSnapshot.Actor == actor &&
                    homeSnapshot.AuthenticationRevision == actor.AuthenticationRevision &&
                    homeSnapshot.ProviderId == choice.ProviderId && NewChatPage.HomeRequestName(homeSnapshot) == Key(choice))
                    return homeSnapshot.ToPresentation();
                var provider = choice.Model.ProviderIdentity;
                var known = provider?.ProviderId == choice.ProviderId;
                return new(choice.Model.Label, false, 0, "", known && provider!.IsLocal,
                    false, null, null, false, null, LocalityKnown: known);
            }

            public void Apply(HavenModelProjectionSnapshot? snapshot, AuthenticatedResourceActor actor)
            {
                if (snapshot is not { RouteRevision: > 0 } || snapshot.Actor != actor ||
                    snapshot.AuthenticationRevision != actor.AuthenticationRevision ||
                    NewChatPage.HomeRequestName(snapshot) is not { } name ||
                    Current(actor) is not { } bindings || bindings.IsActionAvailable("assistants.model.choose") != true) return;
                var matches = bindings.Snapshot.Models.Where(choice => choice.ProviderId == snapshot.ProviderId &&
                    Key(choice) == name).Take(2).ToArray();
                if (matches.Length == 1) bindings.SelectModel(matches[0]);
                else bindings.SetConversationStatus("This model is unavailable to the assistant. Its previous choice is unchanged.");
            }

            public IHomeModelPickerConversationSource CreateConversationPickerSource(AuthenticatedResourceActor actor) =>
                new PickerSource(this, actor);

            private sealed class PickerSource(AssistantModelTarget target, AuthenticatedResourceActor actor)
                : IHomeModelPickerConversationSource
            {
                public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> ReadAsync(
                    CancellationToken cancellationToken = default) =>
                    Dispatcher.UIThread.InvokeAsync<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>>(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (target.Current(actor) is not { } current || target.ConversationId is not { } conversationId)
                            return new(false, "AssistantTargetChanged", "Reopen the model picker in the current conversation.");
                        return new(true, "AssistantModel", "Current assistant model",
                            new(conversationId, target.Revision,
                                current.SelectedModel is { } model ? Key(model) : null,
                                null, null, null, current.IsResponding, []));
                    }).GetTask();

                public Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>> SelectSpecialistAsync(
                    HomeModelPickerSpecialistSelection selection, CancellationToken cancellationToken = default) =>
                    Task.FromResult(new HomeCoreOperationResult<HomeModelPickerConversationSnapshot>(
                        false, "AssistantOwnsSpecialists", "Manage specialists in this assistant’s settings."));
            }

            private long Revision => generation;
        }
    }
}
#endif
