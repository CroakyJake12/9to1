using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.ViewModels;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Shell.NativePresentation;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Views.Shell;

public sealed partial class MainView
{
    private WorkspaceSessionCoordinator? _nativeOrganisationSessions;

    private bool IsNativeOrganisationSurfaceCurrent() => !IsDisposed && _edition == HavenShellEdition.New &&
        CurrentSurface == HavenSurface.Chat && NativeSidebarHost.IsVisible &&
        ReferenceEquals(NativeSidebarHost.Content, _nativeChatSidebar);

    private IReadOnlyList<object>? ObserveOriginalConversationPresentations(Guid id)
    {
        Dispatcher.UIThread.VerifyAccess();
        var hosts = _nativeOrganisationSessions?.CaptureOriginalConversationHosts(this);
        if (hosts is null) return null;
        var pages = hosts.Where(host => !host.IsDisposed || host.OriginalShellClose is not { IsCompletedSuccessfully: true })
            .SelectMany(host => host.CaptureCurrentOriginalShellChildren()
                .Concat(host.OpenTabs
                    .Concat(host._secondaryTab is { } secondary ? [secondary] : [])
                    .Distinct<WorkspaceTabViewModel>(ReferenceEqualityComparer.Instance)
                    .SelectMany(tab => tab.CaptureOriginalPageCohort())))
            .Distinct(ReferenceEqualityComparer.Instance);
        var actualPages = pages.ToArray();
        // Team Chat uses its actual controller, not the initial route label.
        // A loading owner has not yet proved which conversation it acquired.
        if (actualPages.OfType<ChatSpacePage>().Any(team => team.Controller.State.IsLoading)) return null;
        return actualPages.Where(page => page switch
        {
            NewChatPage current => current.ConversationId == id,
            ChatPage classic => classic.ConversationId == id,
            ChatSpacePage team => team.Controller.ObserveNavigation().ConversationId == id ||
                team.InitialConversationId == id || team.Controller.HasConversationWork(id),
            _ => false
        }).ToArray();
    }

    private Task<SavedConversationOrganisationResult> OrganiseNativeSidebarConversationAsync(
        NativeChatSidebarOrganisationRequest request,
        Func<CancellationToken, Task<bool>> isStillAdmitted, CancellationToken caller)
    {
        if (!IsNativeOrganisationSurfaceCurrent())
            return Task.FromResult(SavedConversationOrganisationResult.Refused("The original Chat sidebar is no longer current."));
        async Task<bool> SidebarCurrent(CancellationToken token) =>
            IsNativeOrganisationSurfaceCurrent() && await isStillAdmitted(token) && IsNativeOrganisationSurfaceCurrent();
        return OrganiseOriginalConversationAsync(request, SidebarCurrent, caller);
    }

    private async Task<SavedConversationOrganisationResult> OrganiseMountedOriginalConversationAsync(
        NewChatPage page, object? identity, Conversation expected, SavedConversationOrganisationAction action,
        string? title, CancellationToken caller)
    {
        Dispatcher.UIThread.VerifyAccess();
        var target = CaptureShellConversation();
        if (target?.New is not { } mounted || !ReferenceEquals(mounted, page) || target.Id != expected.Id ||
            !Equals(target.NewTarget, identity) || _spaceRegistry is not { } registry)
            return SavedConversationOrganisationResult.Conflict();
        if (expected.SpaceId is not { } id)
            return SavedConversationOrganisationResult.Refused("This unassigned chat's ordinary ownership cannot be confirmed. No saved data was changed.");
        var registered = await registry.ReadExistingAsync(id, caller);
        if (registered is null || registered.IsArchived || !IsCurrentShellConversation(target))
            return SavedConversationOrganisationResult.Conflict();

        async Task<bool> MountedCurrent(CancellationToken token)
        {
            if (!IsCurrentShellConversation(target)) return false;
            var now = await registry.ReadExistingAsync(id, token);
            return now is not null && !now.IsArchived && now.Revision == registered.Revision &&
                   IsCurrentShellConversation(target);
        }
        return await OrganiseOriginalConversationAsync(new(expected, action, title), MountedCurrent, caller, target);
    }

    private Task<SavedConversationOrganisationResult> OrganiseOriginalConversationAsync(
        NativeChatSidebarOrganisationRequest request,
        Func<CancellationToken, Task<bool>> isStillAdmitted, CancellationToken caller,
        ShellConversationTarget? requiredMount = null)
    {
        if (IsDisposed) return Task.FromResult(SavedConversationOrganisationResult.Refused("The original Chat host is retired."));
        return _originalShellWork.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => !IsDisposed);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            var token = cancellation.Token;
            var actual = request.Expected;
            if (actual.SpaceId is null)
                return SavedConversationOrganisationResult.Refused("This unassigned chat's ordinary ownership cannot be confirmed. No saved data was changed.");
            if (_conversations is not ISavedConversationOrganisationStore store ||
                _nativeOrganisationSessions?.TryBeginOriginalConversationOrganisation(actual.Id) is not { } reservation)
                return SavedConversationOrganisationResult.Refused("The saved-chat operation owner is unavailable or this chat is busy.");
            using (reservation)
            {
                if (!await original.AwaitAsync(isStillAdmitted(token))) return SavedConversationOrganisationResult.Conflict();
                var mounted = CaptureShellConversation();
                if (requiredMount is not null && !IsCurrentShellConversation(requiredMount))
                    return SavedConversationOrganisationResult.Conflict();
                var presentations = ObserveOriginalConversationPresentations(actual.Id);
                if (presentations is null)
                    return SavedConversationOrganisationResult.Refused("Close any other Chat pop-up or unobservable workspace before changing this saved chat.");

                if (mounted?.Id == actual.Id && mounted.New is { } page)
                {
                    if (presentations.Count != 1 || !ReferenceEquals(presentations[0], page))
                        return SavedConversationOrganisationResult.Refused("This chat is retained by another page or window. Close the other chat view before changing it.");

                    async Task<bool> MountedCurrent(CancellationToken checkToken)
                    {
                        if (!await isStillAdmitted(checkToken) || !IsCurrentShellConversation(mounted)) return false;
                        var owners = ObserveOriginalConversationPresentations(actual.Id);
                        return owners is { Count: 1 } && ReferenceEquals(owners[0], page);
                    }
                    var result = await original.AwaitAsync(AcquireOriginalShellSynchronous(original,
                        () => page.OrganiseOriginalSavedSidebarConversationAsync(
                            mounted.NewTarget, actual, request.Action, request.Title, store, MountedCurrent, token)));
                    if (result.Applied && !IsDisposed && ReferenceEquals(CurrentPage, page) &&
                        ReferenceEquals(SelectedTab, mounted.Tab) && ReferenceEquals(mounted.Tab.Page, page))
                    {
                        // The real page owns its exact new/current record. Do
                        // not navigate another current tab or reuse a deleted ID.
                        mounted.Tab.Title = page.CurrentConversation.Title;
                        QueueWorkspaceSessionSave();
                        ApplyShellVisualState();
                    }
                    return result;
                }

                // An unowned saved row needs the very same repository CAS. A
                // hidden live/retained page (including Classic or back/forward)
                // is NOT an inactive record that this sidebar can mutate blindly.
                if (requiredMount is not null) return SavedConversationOrganisationResult.Conflict();
                if (presentations.Count != 0)
                    return SavedConversationOrganisationResult.Refused("This saved chat is still retained by a chat tab. Open that exact chat or close its other view before changing it.");
                if (!await original.AwaitAsync(isStillAdmitted(token)) ||
                    ObserveOriginalConversationPresentations(actual.Id) is not { Count: 0 })
                    return SavedConversationOrganisationResult.Conflict();
                return await original.AwaitAsync(store.TryOrganiseSavedConversationAsync(
                    actual, request.Action, request.Title, token));
            }
        });
    }
}
