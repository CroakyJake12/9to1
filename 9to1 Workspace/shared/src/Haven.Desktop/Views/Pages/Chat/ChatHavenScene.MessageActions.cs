using Haven.Core;
using Haven.UI;
using Haven.UI.Components;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private readonly Dictionary<Guid, ChatSceneMessage> _presentedMessages = [];
    private const string ReadAloudUnavailableReason = "Read aloud is not available in this chat yet.";
    private bool _compactMessageActions;
    private double _messageScale = 1;
    private HavenElement? _messagePopupAnchor;
    private int _messagePopupRows;

    private void WireMessageActions(DynamicUIItem item, Guid messageId, MessageRole role)
    {
        var row = item.GetComponent<Container>("MessageActions");
        row.Accessibility.AccessibleName = role == MessageRole.Assistant ? "Response actions" : "Your message actions";
        Wire("MessageCopy", "Copy message", ChatMessageAction.Copy);
        if (role == MessageRole.Assistant)
        {
            Wire("MessageRead", "Read aloud", ChatMessageAction.ReadAloud);
            Wire("MessageRetry", "Retry response", ChatMessageAction.Regenerate);
        }
        else Wire("MessageEdit", "Edit message", ChatMessageAction.Edit);

        var menu = item.GetComponent<HavenButton>("MessageMenu");
        menu.Accessibility.AccessibleName = "More message actions";
        menu.Accessibility.Description = role == MessageRole.Assistant ? "Response actions" : "Your message actions";
        menu.Invoked += (_, _) =>
        {
            if (!_disposed && _messageItems.TryGetValue(messageId, out var current) && ReferenceEquals(current, item))
                ShowMessageMenu(menu, messageId, role);
        };
        var root = item.GetComponent<Container>("MessageRoot");
        root.Invalidated += (_, _) => RefreshUserActionVisibility(item, role);
        foreach (var button in row.Children.OfType<HavenButton>())
            button.Invalidated += (_, _) => RefreshUserActionVisibility(item, role);
        item.GetComponent<Markdown>("Body").CodeActionRequested += (_, request) =>
            MarkdownCodeActionRequested?.Invoke(this, new ChatMarkdownCodeActionRequest(messageId, request));

        void Wire(string name, string label, ChatMessageAction action)
        {
            var button = item.GetComponent<HavenButton>(name);
            button.Accessibility.AccessibleName = label;
            button.Accessibility.Description = label;
            button.Invoked += (_, _) =>
            {
                if (_messageItems.TryGetValue(messageId, out var current) && ReferenceEquals(current, item))
                    RequestMessageAction(messageId, action);
            };
        }
    }

    private void RefreshMessageActionAvailability()
    {
        foreach (var (id, item) in _messageItems)
            if (_presentedMessages.TryGetValue(id, out var message)) RefreshMessageActionState(item, message);
    }

    private void RefreshMessageActionState(DynamicUIItem item, ChatSceneMessage message)
    {
        SetEnabled("MessageCopy", !string.IsNullOrWhiteSpace(message.Content));
        if (message.Role == MessageRole.Assistant)
        {
            SetEnabled("MessageRead", false);
            item.GetComponent<HavenButton>("MessageRead").Accessibility.Description = ReadAloudUnavailableReason;
            SetEnabled("MessageRetry", !_safetyLocked && !_isSending && !message.IsStreaming && _modelAvailable);
        }
        else SetEnabled("MessageEdit", !_safetyLocked && !_isSending);
        var size = (_compactMessageActions ? 44d : 30d) * _messageScale;
        var actions = item.GetComponent<Container>("MessageActions");
        actions.SetValue(HavenProperties.Gap, HavenLength.Px(_compactMessageActions ? 0 : 2 * _messageScale));
        // Align the painted edge of the copy glyph with the first letter.
        // Preserve native pointer targets and the larger touch target.
        var inset = size * .5 - 6.5 * _messageScale;
        var edge = HavenLength.Px(-inset);
        var zero = HavenLength.Px(0);
        actions.SetValue(HavenProperties.Margin, message.Role == MessageRole.Assistant
            ? new HavenThickness(edge, zero, zero, zero)
            : new HavenThickness(zero, zero, edge, zero));
        foreach (var button in actions.Children.OfType<HavenButton>())
        {
            button.CommandScale = 15d / 18d * _messageScale;
            button.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(size / 2)));
            button.SetValue(HavenProperties.Width, HavenLength.Px(size));
            button.SetValue(HavenProperties.Height, HavenLength.Px(size));
            button.SetValue(HavenProperties.MinHeight, HavenLength.Px(size));
        }
        RefreshUserActionVisibility(item, message.Role);

        void SetEnabled(string name, bool enabled)
        {
            var button = item.GetComponent<HavenButton>(name);
            button.SetValue(HavenProperties.Enabled, enabled);
            button.SetState(HavenElementState.Disabled, !enabled);
        }
    }

    private void RefreshUserActionVisibility(DynamicUIItem item, MessageRole role)
    {
        if (_disposed || role == MessageRole.Assistant) return;
        var root = item.GetComponent<Container>("MessageRoot");
        var row = item.GetComponent<Container>("MessageActions");
        var visible = _compactMessageActions || root.State.HasFlag(HavenElementState.Hover) ||
            row.Children.Any(button => button.State.HasFlag(HavenElementState.Focused) || button.State.HasFlag(HavenElementState.Hover));
        // Opacity preserves the row's geometry and keyboard targets. The message's hover
        // region reveals them before a pointer click; compact/touch-sized layouts keep them visible.
        row.SetValue(HavenProperties.Opacity, visible ? 1d : 0d);
    }

    private void OnMessageActionLayoutObserved(object? sender, EventArgs args)
    {
        if (_disposed) return;
        var compact = Root.Bounds.Width > 0 && Root.Bounds.Width / Math.Max(.5, ToolsView.InterfaceScale) <= 640;
        if (compact != _compactMessageActions || _messageScale != ToolsView.InterfaceScale)
        {
            _messageScale = ToolsView.InterfaceScale;
            ResolveProblems.CommandScale = _messageScale;
            var size = 36d * _messageScale;
            ResolveProblems.SetValue(HavenProperties.Width, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.Height, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.MinHeight, HavenLength.Px(size));
            ResolveProblems.SetValue(HavenProperties.Radius, HavenCornerRadius.Uniform(HavenLength.Px(size / 2)));
            _compactMessageActions = compact;
            RefreshMessageActionAvailability();
        }
        if (_activeMessagePopup is { } popup && _messagePopupAnchor is { } anchor)
            PositionMessagePopup(popup, anchor, _messagePopupRows);
    }

    private bool CanRequestMessageAction(Guid messageId, ChatMessageAction action)
    {
        if (_disposed || !_messageItems.ContainsKey(messageId) || !_presentedMessages.TryGetValue(messageId, out var message)) return false;
        return action switch
        {
            ChatMessageAction.Copy => !string.IsNullOrWhiteSpace(message.Content),
            ChatMessageAction.ReadAloud => false,
            ChatMessageAction.Regenerate => message.Role == MessageRole.Assistant && !message.IsStreaming && !_safetyLocked && !_isSending && _modelAvailable,
            ChatMessageAction.Edit or ChatMessageAction.Delete => message.Role == MessageRole.User && !_safetyLocked && !_isSending,
            ChatMessageAction.Branch => !message.IsStreaming && !_safetyLocked && !_isSending,
            ChatMessageAction.Sources => !message.IsStreaming,
            _ => false
        };
    }

    private void RequestMessageAction(Guid messageId, ChatMessageAction action)
    {
        // Recheck when invoked: an already-open menu or detached retained button cannot
        // act on a removed message or bypass a later sending/safety state.
        if (CanRequestMessageAction(messageId, action))
            MessageActionRequested?.Invoke(this, new ChatMessageActionRequest(messageId, action));
    }

    private void ShowMessageMenu(HavenElement anchor, Guid messageId, MessageRole role)
    {
        if (_disposed || !_messageItems.TryGetValue(messageId, out var issuedItem)) return;
        _activeMessagePopup?.Dismiss();
        var actions = new List<PopupMenuItem> { Item("Copy", ChatMessageAction.Copy, "copy") };
        if (role == MessageRole.Assistant)
        {
            actions.Add(Item("Read aloud", ChatMessageAction.ReadAloud, "volume"));
            actions.Add(Item("Retry", ChatMessageAction.Regenerate, "retry"));
        }
        else actions.Add(Item("Edit", ChatMessageAction.Edit, "edit"));
        actions.Add(Item("Branch chat", ChatMessageAction.Branch, "workflow"));
        actions.Add(Item("Sources", ChatMessageAction.Sources, "book"));
        if (role == MessageRole.User) actions.Add(Item("Delete message", ChatMessageAction.Delete, "delete", true));
        var popup = new PopupMenu(anchor, Root, actions, 236d, "Message actions", _messageScale);
        popup.Dismissed += (_, _) =>
        {
            if (!ReferenceEquals(_activeMessagePopup, popup)) return;
            _activeMessagePopup = null;
            _messagePopupAnchor = null;
        };
        _activeMessagePopup = popup;
        _messagePopupAnchor = anchor;
        _messagePopupRows = actions.Count;
        PositionMessagePopup(popup, anchor, actions.Count);
        Root.Add(popup);

        PopupMenuItem Item(string label, ChatMessageAction action, string icon, bool destructive = false) =>
            new(label, () =>
            {
                // A detached menu retains its callbacks after its issuing row is removed.
                // Reusing the message ID must not let it act on a replacement row.
                if (_messageItems.TryGetValue(messageId, out var current) && ReferenceEquals(current, issuedItem))
                    RequestMessageAction(messageId, action);
            }, destructive, icon, CanRequestMessageAction(messageId, action));
    }

    private void PositionMessagePopup(PopupMenu popup, HavenElement anchor, int rows)
    {
        const double edge = 8, gap = 6;
        var width = Math.Max(1, Math.Min(236 * popup.Scale, Root.Bounds.Width - edge * 2));
        var topLimit = Math.Max(edge, ConversationViewport.Bounds.Y - Root.Bounds.Y);
        var bottomLimit = Math.Max(topLimit + 1, Math.Min(ConversationViewport.Bounds.Bottom, ComposerHost.Bounds.Y - edge) - Root.Bounds.Y);
        var anchorTop = anchor.Bounds.Y - Root.Bounds.Y;
        var anchorBottom = anchor.Bounds.Bottom - Root.Bounds.Y;
        var natural = popup.NaturalHeight(rows);
        var below = Math.Max(0, bottomLimit - anchorBottom - gap);
        var above = Math.Max(0, anchorTop - topLimit - gap);
        var downward = natural <= below || below >= above;
        var height = Math.Max(1, Math.Min(natural, Math.Min(bottomLimit - topLimit, downward ? below : above)));
        var top = downward ? anchorBottom + gap : anchorTop - gap - height;
        popup.Card.SetValue(HavenProperties.Width, HavenLength.Px(width));
        popup.Card.SetValue(HavenProperties.Left, HavenLength.Px(Math.Clamp(anchor.Bounds.X - Root.Bounds.X, edge, Math.Max(edge, Root.Bounds.Width - width - edge))));
        popup.Card.SetValue(HavenProperties.Top, HavenLength.Px(Math.Clamp(top, topLimit, Math.Max(topLimit, bottomLimit - height))));
        popup.Card.SetValue(HavenProperties.MaxHeight, HavenLength.Px(height));
    }
}
