using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Shell.TopRail;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    private Func<CancellationToken, Task<IReadOnlyList<CapabilityDefinition>>>? _attachmentCatalogue;
    private ChatAttachmentMenu? _teamAttachments;
    private ChatAttachmentMenuPopup? _teamAttachmentPopup;
    private CapabilityDefinition[] _teamChoices = [];
    private sealed record ToolChoice(ChatSpaceComposer Draft, CapabilityDefinition Definition, ChatInlineAnchor Anchor,
        string Text, object? Owner);
    private sealed record TeamFileChoice(ChatInlineAnchor Anchor);
    private int _mentionCaret;
    private readonly DispatcherTimer _teamDraftTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private ChatSpaceComposer? _teamDraft;

    private void ScheduleTeamDraft()
    {
        _teamDraftTimer.Stop();
        if (_controller.State is not { IsLoading: false, IsSafetyLocked: false, Conversation: not null,
            Composer: { IsEditing: false, IsSending: false } draft }) return;
        _teamDraft = draft;
        _teamDraftTimer.Tick -= SaveTeamDraft;
        _teamDraftTimer.Tick += SaveTeamDraft;
        _teamDraftTimer.Start();
    }

    private void SaveTeamDraft(object? sender, EventArgs args)
    {
        _teamDraftTimer.Stop();
        var draft = _teamDraft;
        _teamDraft = null;
        var generation = _generation;
        if (!IsCurrent(generation) || draft is null || !ReferenceEquals(draft, _controller.State.Composer)) return;
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            var conflict = await original.AwaitAsync(InvokeOriginalSource(() =>
                _controller.CheckpointDraftAsync(draft, CancellationToken.None)));
            if (conflict is not null && original.IsPublicationCurrent && ReferenceEquals(draft, _controller.State.Composer))
                _bindings.ExplainSendRefusal(conflict.Message);
        });
    }

    internal void UseAttachmentCatalogue(Func<CancellationToken, Task<IReadOnlyList<CapabilityDefinition>>>? catalogue)
    {
        if (catalogue is null || _composerView.Source is not ChatSpaceComposerSource composer) return;
        _attachmentCatalogue = catalogue;
        var menu = _teamAttachments = new ChatAttachmentMenu(_composerView, null, null, _bindings.ExplainSendRefusal);
        _teamAttachmentPopup = new ChatAttachmentMenuPopup(menu, _composerView, menu.Hide,
            _composerView.RefreshSurface, _composerView.StopComposerMotion, () => _work.IsRetiring,
            findTopBoundaryAncestor: () => this);
        composer.Menu = menu;
        composer.OpenMenu = () =>
        {
            if (!HostedMutationAvailable() || _work.IsRetiring || _controller.State.IsSafetyLocked)
                return ValueTask.CompletedTask;
            var draft = _controller.State.Composer;
            if (draft.IsSending || _controller.State.Conversation is null || _teamChoices.Length == 0)
                return DispatchAsync("chat.attach", null);
            var identity = composer.ActionIdentity;
            var generation = _generation;
            var anchor = _composerView.Input.Insertion;
            bool Live() => IsCurrent(generation) && HostedMutationAvailable() &&
                Equals(identity, composer.ActionIdentity) && ReferenceEquals(draft, _controller.State.Composer) &&
                !_controller.State.IsSafetyLocked;
            menu.ExecuteComposerSelection = (kind, item, publish) =>
            {
                if (!Live()) { menu.Hide(); return false; }
                publish(Live);
                if (!Live()) return false;
                if (item is CapabilityDefinition capability)
                    _ = DispatchAsync("chat.attach", new ToolChoice(draft, capability, anchor, draft.Draft, identity));
                else if (kind == AddMenu.AddMenuAction.File)
                    _ = DispatchAsync("chat.attach", new TeamFileChoice(anchor));
                return true;
            };
            menu.SetCatalogue([], _teamChoices.Where(tool => draft.Tools.All(item => item.Id != tool.Id)).ToArray(), [], []);
            menu.Show();
            _teamAttachmentPopup?.OpenIfAttached(focusPopup: true);
            return ValueTask.CompletedTask;
        };
    }

    private async Task RefreshTeamChoicesAsync(DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (_attachmentCatalogue is not { } catalogue) return;
        var rows = await original.AwaitAsync(InvokeOriginalSource(() => catalogue(token)))
            .ConfigureAwait(false);
        original.DemandPublication();
        _teamChoices = rows.Where(row => row.IsEnabled && row.IsAgentUsable && row.IsAttachable &&
                (row.Platforms & CapabilityRegistryCatalog.CurrentPlatform) != 0 &&
                row.Availability is CapabilityAvailability.Available or CapabilityAvailability.PermissionRequired)
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private IEnumerable<MentionSuggestionItem> MatchingTools(string draft)
    {
        var state = _controller.State;
        if (state.IsSafetyLocked || state.Conversation is null || state.Composer.IsEditing ||
            state.Composer.IsSending || !ChatMentionQueryParser.TryParse(draft, _mentionCaret, out var query)) yield break;
        foreach (var tool in _teamChoices.Where(tool =>
            state.Composer.Tools.All(item => item.Id != tool.Id) &&
            (tool.Name.Contains(query.Query, StringComparison.OrdinalIgnoreCase) ||
             tool.Key.Contains(query.Query, StringComparison.OrdinalIgnoreCase))).Take(5))
        {
            var id = $"tool:{tool.Id:N}";
            if (_activeRoster?.Participants.Any(member => member.ParticipantId == id) == true) continue;
            yield return new(id, tool.Name, tool.Name, "Tool")
            {
                Choice = new(state.Composer, tool, new(query.Start, int.MaxValue),
                    draft.Remove(query.Start, query.Length), _composerView.Source.ActionIdentity)
            };
        }
    }

    private async Task AttachToolAsync(ToolChoice choice, DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        if (!_teamChoices.Any(item => ReferenceEquals(item, choice.Definition)) ||
            !ReferenceEquals(choice.Draft, _controller.State.Composer) ||
            !Equals(choice.Owner, _composerView.Source.ActionIdentity)) return;
        var tool = choice.Definition;
        var navigation = _controller.ObserveNavigation();
        await original.AwaitAsync(InvokeOriginalSource(() => _controller.SelectToolAsync(
            new(tool.Id, tool.Key, tool.Name, true), choice.Draft, choice.Anchor, choice.Text, token)));
        await original.AwaitAsync(Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!original.IsPublicationCurrent || !Equals(choice.Owner, _composerView.Source.ActionIdentity) ||
                _controller.ObserveNavigation() != navigation || _controller.State.Composer.Draft != choice.Text ||
                _controller.State.Composer.Tools.All(item => item.Id != tool.Id)) return;
            _composerView.RefreshSurface();
            _composerView.Input.SetSelection(choice.Anchor.Offset, choice.Anchor.Offset);
            _composerView.Input.Focus();
        }).GetTask());
    }

    private void RetireTeamAttachments()
    {
        _teamDraftTimer.Stop();
        _teamDraftTimer.Tick -= SaveTeamDraft;
        _teamDraft = null;
        _teamAttachmentPopup?.Retire();
        _teamAttachments?.Dispose();
        _teamChoices = [];
    }
}
