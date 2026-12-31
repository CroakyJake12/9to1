using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Core;

namespace HavenOS.Apps.Spaces.Chat;

/// <summary>
/// The Chat Space projection into CUI.
///
/// Merge stage M3: this is the CUI binding owner for <c>ChatSpace.cui</c>. It mirrors the proven
/// Assistants arrangement - markup declares structure, this type supplies values and owns
/// dispatch - so the markup can never reach the domain directly and no action in the document is
/// an unmediated method call.
///
/// Two things this deliberately does not do:
///
/// It does not resolve repeat items by reflection. CUI's repeat item path resolves against
/// whatever the host supplies, and the typed records here (<see cref="ChatSpaceMessage"/> and
/// friends) are not shapes the resolver can walk. Each supported item type is mapped explicitly,
/// which also means an item that is no longer part of the published collection is refused rather
/// than rendered from a stale reference.
///
/// It does not execute anything. Every command becomes a call to the injected dispatch delegate;
/// this type holds no store, actor or service.
/// </summary>
public sealed class ChatSpaceCuiBindings : ICuiWritableBindingContext, ICuiActionDispatcher,
    ICuiActionAvailability, ICuiRepeatItemBindingContext, INotifyPropertyChanged
{
    /// <summary>Every command the authored Chat Space document may raise.</summary>
    private static readonly IReadOnlySet<string> KnownCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "chat.new", "chat.open", "chat.select-model", "chat.switch-branch",
        "chat.branch", "chat.regenerate", "chat.attach", "chat.remove-attachment", "chat.remove-tool",
        "chat.send", "chat.stop", "chat.clear-search", "chat.update-draft",
        "chat.copy", "chat.delete", "chat.forget", "chat.edit", "chat.cancel-edit",
        "chat.set-action-mode", "chat.set-response-mode",
        "chat.toggle-dual", "chat.select-second-model", "chat.select-dual-mode", "chat.send-collaborative",
        "chat.execute-assignment", "chat.execute-procedure",
        "chat.set-mode", "chat.toggle-roster", "chat.toggle-advanced-editor", "chat.insert-mention",
        "chat.bulk-add", "chat.increase-copies", "chat.decrease-copies", "chat.manage-models",
        "chat.pick-assistant", "chat.add-model", "chat.edit-model", "chat.remove-model", "chat.cancel-model",
        "chat.apply-model", "chat.lead-model", "chat.discard-roster",
        "chat.toggle-participant", "chat.select-leader", "chat.save-coordination"
    };

    private readonly Func<string, object?, CancellationToken, ValueTask> _dispatch;
    private readonly Func<ChatSpaceViewState> _state;
    private readonly Func<ChatSpaceViewState, ChatSpaceViewState, bool> _isCurrent;
    private readonly Func<bool>? _canStop;
    private ChatSpaceViewState _snapshot = ChatSpaceViewState.Empty;
    private HashSet<ChatSpaceRecentChat> _recentItems = new(ReferenceEqualityComparer.Instance);
    private HashSet<ChatSpaceMessage> _messages = new(ReferenceEqualityComparer.Instance);
    private HashSet<MessageAttachment> _attachments = new(ReferenceEqualityComparer.Instance);
    private HashSet<ChatSpaceCitation> _citations = new(ReferenceEqualityComparer.Instance);
    private HashSet<ToolActivity> _activities = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyList<ChatSpaceRecentChat> _filteredRecentChats = [];
    private string _recentSearchQuery = string.Empty;
    private bool _narrow;
    private bool _hostedNavigation;
    private Func<string, (bool Handled, object? Value)>? _extensionValues;
    private Func<object, string, (bool Handled, object? Value)>? _extensionItemValues;
    private Func<string, bool?>? _extensionAvailability;
    private Func<string?>? _deliveryRefusal;
    private string? _sendAdvice;
    private bool _showDiagnostics;

    public void ShowComposerDiagnostics(bool show)
    {
        if (_showDiagnostics == show) return;
        _showDiagnostics = show;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private string? VisibleStatus(ChatSpaceViewState state) => _sendAdvice ??
        (!_showDiagnostics && (state.Status.IsDiagnostic ||
            state.Status.Message is "Receiving response" or "Response complete" or "Sending message" ||
            state.PermissionCard is not null && state.Status.Message == "Permission required for the next action.")
            ? null : state.Status.Message);
    public void BindDeliveryGate(Func<string?> refusal) =>
        _deliveryRefusal = refusal ?? throw new ArgumentNullException(nameof(refusal));

    // Composer guidance is transient presentation. It must not mark the
    // conversation load as failed or mask a real owner error on reactivation.
    public void ExplainSendRefusal(string reason)
    {
        if (!Current || _snapshot.IsLoading || _snapshot.Status.Tone == ChatSpaceStatusTone.Error) return;
        _sendAdvice = reason;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>Optional read-only presentation extensions owned by the desktop host
    /// (mode switcher, visual roster setup, and roster-scoped mention suggestions).</summary>
    public void BindHostExtensions(
        Func<string, (bool Handled, object? Value)> values,
        Func<object, string, (bool Handled, object? Value)> itemValues,
        Func<string, bool?> availability)
    {
        _extensionValues = values;
        _extensionItemValues = itemValues;
        _extensionAvailability = availability;
    }

    public ChatSpaceCuiBindings(
        Func<ChatSpaceViewState> state,
        Func<string, object?, CancellationToken, ValueTask> dispatch,
        Func<ChatSpaceViewState, ChatSpaceViewState, bool>? isCurrent = null,
        Func<bool>? canStop = null)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
        _isCurrent = isCurrent ?? ((expected, actual) => ReferenceEquals(expected, actual));
        _canStop = canStop;
        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The most recently published projection. Never null.</summary>
    public ChatSpaceViewState Snapshot => Current ? _snapshot : ChatSpaceViewState.Empty;

    private bool Current => _isCurrent(_state(), _snapshot);

    /// <summary>Republishes the current domain state into the CUI value tree.</summary>
    public void Refresh()
    {
        var snapshot = _state();
        if (_sendAdvice is not null && (!ReferenceEquals(snapshot, _snapshot) ||
            !string.Equals(_sendAdvice, _deliveryRefusal?.Invoke(), StringComparison.Ordinal)))
            _sendAdvice = null;
        // A published projection owns these immutable lists. Index membership
        // once, rather than scanning the transcript for every repeated field.
        // Index references rather than record hashes: attachment text, citation
        // excerpts and tool details can be large. Nested records keep their old
        // value-equality fallback for a nonidentical caller-supplied record.
        var messages = new HashSet<ChatSpaceMessage>(ReferenceEqualityComparer.Instance);
        var attachments = new HashSet<MessageAttachment>(snapshot.Composer.Attachments, ReferenceEqualityComparer.Instance);
        var citations = new HashSet<ChatSpaceCitation>(ReferenceEqualityComparer.Instance);
        var activities = new HashSet<ToolActivity>(ReferenceEqualityComparer.Instance);
        foreach (var message in snapshot.Conversation?.Messages ?? [])
        {
            messages.Add(message);
            attachments.UnionWith(message.Attachments);
            citations.UnionWith(message.Citations);
            activities.UnionWith(message.ToolActivities);
        }
        _recentItems = new HashSet<ChatSpaceRecentChat>(snapshot.RecentChats, ReferenceEqualityComparer.Instance);
        _messages = messages;
        _attachments = attachments;
        _citations = citations;
        _activities = activities;
        _filteredRecentChats = FilterRecentChats(snapshot.RecentChats);
        _snapshot = snapshot;
        // One full publication is sufficient. A synthetic Revision event also
        // walked the loader's bindings/effects despite exposing no bound value.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>The authenticated desktop host supplies the single navigation pane.
    /// Standalone/extension consumers retain their own authored navigation.</summary>
    public void UseHostedNavigation()
    {
        _hostedNavigation = true;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public void UpdateViewportWidth(double width)
    {
        var narrow = width > 0 && width < 720;
        if (_narrow == narrow) return;
        _narrow = narrow;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    /// <summary>
    /// Clears the recent-chat search box.
    ///
    /// The document's clear control carries only an action, so the host has no value to write.
    /// The projection owns the query - it is what the two-way input writes through
    /// <see cref="TrySetValue"/> - so clearing it belongs here and republishes like any other
    /// state change. Previously this command was a documented no-op.
    /// </summary>
    public void ClearRecentSearch() => SetRecentSearch(string.Empty);

    private IReadOnlyList<ChatSpaceRecentChat> FilterRecentChats(IReadOnlyList<ChatSpaceRecentChat> recent) =>
        string.IsNullOrWhiteSpace(_recentSearchQuery)
            ? recent
            : recent.Where(item => item.Title.Contains(_recentSearchQuery, StringComparison.OrdinalIgnoreCase)).ToArray();

    private void SetRecentSearch(string query)
    {
        if (StringComparer.Ordinal.Equals(_recentSearchQuery, query)) return;
        _recentSearchQuery = query;
        _filteredRecentChats = FilterRecentChats(_snapshot.RecentChats);
        // Search changes neither the transcript nor its actions. Named updates
        // let CUI reconcile only the recent-chat repeat and its input.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("RecentSearchQuery"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("RecentChats"));
    }

    /// <summary>
    /// Resolves the exact authored paths against the published snapshot.
    ///
    /// Nothing is read reflectively and nothing falls back to a partial match: an unrecognised
    /// path is refused, so a binding that names a property the view state does not have renders
    /// as absent instead of silently picking up some other field.
    /// </summary>
    public bool TryGetValue(string path, out object? value)
    {
        var snapshot = Snapshot;
        switch (path)
        {
            case "Layout.StandaloneNavigation": value = !_hostedNavigation; return true;
            case "RecentChats": value = !_hostedNavigation && ReferenceEquals(snapshot, _snapshot) ? _filteredRecentChats : Array.Empty<ChatSpaceRecentChat>(); return true;
            case "Layout.Columns": value = _narrow || _hostedNavigation ? "1fr" : "220 1fr"; return true;
            case "Layout.Rows": value = _narrow && !_hostedNavigation ? "Auto 1fr" : "1fr"; return true;
            case "Layout.ConversationColumn": value = _narrow || _hostedNavigation ? 0 : 1; return true;
            case "Layout.ConversationRow": value = _narrow && !_hostedNavigation ? 1 : 0; return true;
            case "Layout.RecentHeight": value = _narrow ? 160d : 100000d; return true;
            case "RecentSearchQuery": value = _recentSearchQuery; return true;
            case "Models": value = snapshot.Models; return true;
            case "Status.Message": value = VisibleStatus(snapshot) ?? string.Empty; return true;
            case "Status.Visible":
                var label = VisibleStatus(snapshot);
                value = !string.IsNullOrWhiteSpace(label) &&
                    !string.Equals(label, "Ready", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(label, "Chat Space ready", StringComparison.OrdinalIgnoreCase);
                return true;
            case "Conversation.Title": value = snapshot.Conversation?.Title ?? string.Empty; return true;
            case "Conversation.Messages": value = snapshot.Conversation?.Messages ?? []; return true;
            case "Conversation.Branches": value = snapshot.Conversation?.Branches ?? []; return true;
            case "Conversation.CurrentBranchId": value = snapshot.Conversation?.CurrentBranchId; return true;
            case "Conversation.CurrentBranchName":
                value = snapshot.Conversation?.Branches.FirstOrDefault(item => item.Id == snapshot.Conversation.CurrentBranchId)?.Name
                    ?? snapshot.Conversation?.Branches.FirstOrDefault(item => item.IsCurrent)?.Name
                    ?? string.Empty;
                return true;
            case "Composer.Draft": value = snapshot.Composer.Draft; return true;
            case "Composer.Attachments": value = snapshot.Composer.Attachments; return true;
            case "Composer.SelectedModelName": value = snapshot.Composer.SelectedModelName; return true;
            case "Composer.SelectedModelIndex": value = snapshot.Composer.SelectedModelIndex; return true;
            case "Composer.CanSend": value = IsActionAvailable("chat.send") == true; return true;
            case "Composer.IsSending": value = snapshot.Composer.IsSending; return true;
            case "Composer.IsEditing": value = snapshot.Composer.IsEditing; return true;
            case "IsSafetyLocked": value = snapshot.IsSafetyLocked; return true;
            case "SelectedBranchIndex": value = snapshot.SelectedBranchIndex; return true;
            case "ThreadSettings.ActionMode": value = snapshot.ThreadSettings?.ActionMode ?? ChatActionMode.AllowBasicActions; return true;
            case "ThreadSettings.ResponseMode": value = snapshot.ThreadSettings?.ResponseMode ?? GenerativeUiResponseMode.Auto; return true;
            case "DualModel.IsActive": value = snapshot.DualModel?.IsActive ?? false; return true;
            case "DualModel.SecondModelName": value = snapshot.DualModel?.SecondModelName; return true;
            case "DualModel.SecondModelIndex": value = Array.FindIndex(snapshot.Models.ToArray(), model => model.Name.Equals(snapshot.DualModel?.SecondModelName, StringComparison.OrdinalIgnoreCase)); return true;
            case "DualModel.IsRunning": value = snapshot.DualModel?.IsRunning ?? false; return true;
            case "DualModel.Mode": value = snapshot.DualModel?.Mode ?? DuoMode.Solo; return true;
            default:
                if (path == "Mode.CanSend" && (_deliveryRefusal?.Invoke() is not null || snapshot.Composer.IsEditing))
                { value = false; return true; }
                if (_extensionValues?.Invoke(path) is { Handled: true } ext)
                {
                    value = ext.Value;
                    return value is not null;
                }
                value = null;
                return false;
        }
    }

    /// <summary>
    /// Two-way write path for authored inputs. Only the paths the document actually edits are
    /// accepted; anything else is refused rather than silently absorbed, so a typo in the markup
    /// surfaces instead of writing somewhere the host never reads.
    /// </summary>
    public bool TrySetValue(string path, object? value)
    {
        if (!Current) return false;
        var snapshot = Snapshot;
        switch (path)
        {
            case "RecentSearchQuery" when !_hostedNavigation:
                SetRecentSearch(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                return true;
            case "Composer.Draft":
                PublishWrite("chat.update-draft", value);
                return true;
            case "Composer.SelectedModelName" when value is string name && snapshot.Models.Any(model => model.Name == name):
                PublishWrite("chat.select-model", name);
                return true;
            case "Composer.SelectedModelIndex" when value is int index && index >= 0 && index < snapshot.Models.Count:
                // Resolve the identity from the exact collection which populated the selector.
                PublishWrite("chat.select-model", snapshot.Models[index].Name);
                return true;
            case "DualModel.SecondModelIndex" when value is int index && index >= 0 && index < snapshot.Models.Count:
                PublishWrite("chat.select-second-model", snapshot.Models[index].Name);
                return true;
            case "SelectedBranchIndex" when value is int index && snapshot.Conversation is { } conversation && index >= 0 && index < conversation.Branches.Count:
                PublishWrite("chat.switch-branch", conversation.Branches[index].Id);
                return true;
            default: return false;
        }
    }

    public bool? IsActionAvailable(string command)
    {
        if (!KnownCommands.Contains(command))
        {
            return null;
        }

        if (!Current) return false;
        var snapshot = Snapshot;
        if (snapshot.IsLoading) return false;
        return command switch
        {
            "chat.new" or "chat.open" or "chat.clear-search" => !_hostedNavigation,
            "chat.send" => !snapshot.IsSafetyLocked && _deliveryRefusal?.Invoke() is null &&
                (snapshot.Composer.IsEditing ? !string.IsNullOrWhiteSpace(snapshot.Composer.Draft) : snapshot.Composer.CanSend),
            "chat.send-collaborative" => !snapshot.Composer.IsEditing && _deliveryRefusal?.Invoke() is null &&
                (_extensionAvailability?.Invoke(command) ?? (snapshot.Conversation is not null && !snapshot.IsSafetyLocked && snapshot.Composer.CanSend)),
            "chat.execute-assignment" => snapshot.Conversation is not null && !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending,
            "chat.execute-procedure" => snapshot.Conversation is not null && !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending,
            "chat.stop" => _canStop?.Invoke() == true,
            "chat.copy" => snapshot.Conversation is not null,
            "chat.delete" => snapshot.Conversation is not null && !snapshot.Composer.IsSending,
            "chat.forget" => snapshot.Conversation is not null && !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending,
            "chat.edit" => snapshot.Conversation is not null && !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending,
            "chat.branch" or "chat.regenerate" or "chat.switch-branch" => snapshot.Conversation is not null && !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending,
            "chat.attach" or "chat.remove-attachment" => !snapshot.IsSafetyLocked,
            "chat.remove-tool" => !snapshot.IsSafetyLocked && !snapshot.Composer.IsSending && snapshot.Conversation is not null,
            "chat.cancel-edit" => snapshot.Composer.IsEditing,
            "chat.toggle-dual" => !snapshot.Composer.IsSending && snapshot.Models.Count >= 2,
            "chat.select-second-model" => snapshot.DualModel?.IsActive == true,
            "chat.manage-models" or "chat.bulk-add" or "chat.increase-copies" or "chat.decrease-copies" or
                "chat.pick-assistant" or "chat.add-model" or "chat.edit-model" or "chat.remove-model" or "chat.cancel-model" or
                "chat.apply-model" or "chat.lead-model" or "chat.discard-roster" =>
                _extensionAvailability?.Invoke(command) == true,
            "chat.set-mode" or "chat.toggle-roster" or "chat.toggle-advanced-editor" or "chat.insert-mention" or
                "chat.toggle-participant" or "chat.select-leader" or "chat.save-coordination" =>
                _extensionAvailability?.Invoke(command) ?? true,
            _ => true
        };
    }

    public async ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
    {
        if (!KnownCommands.Contains(command))
        {
            throw new InvalidOperationException($"Chat Space CUI command '{command}' is not owned by this binding.");
        }

        await _dispatch(command, parameter, cancellationToken);
    }

    public bool TryGetItemValue(object item, string path, out object? value)
    {
        value = null;
        if (!Current) return false;

        if (item is ChatSpaceRecentChat recent && _recentItems.Contains(recent))
        {
            value = path switch
            {
                "Id" => recent.Id,
                "Title" => recent.Title,
                "UpdatedLabel" => recent.UpdatedLabel,
                "IsCurrent" => recent.IsCurrent,
                _ => null
            };
            return value is not null;
        }

        if (item is ChatSpaceMessage message && _messages.Contains(message))
        {
            var layout = new global::Haven.UI.ConversationMessageLayout(message.Role == MessageRole.User);
            value = path switch
            {
                "Id" => message.Id,
                "Role" => message.Role.ToString(),
                "IsUser" => layout.IsUser,
                "MessageAlignment" => layout.MessageAlignment,
                "ActionAlignment" => layout.ActionAlignment,
                "MessageMaximumWidth" => layout.MaximumWidth,
                "MessagePadding" => layout.Padding,
                "SpeakerLabel" => message.SpeakerLabel,
                "CreatedLabel" => message.CreatedLabel,
                "Content" => message.Content,
                "CanRegenerate" => message.CanRegenerate,
                "CanEdit" => message.CanEdit,
                "HasThinking" => message.HasThinking,
                "AvatarVisible" => message.AvatarVisible,
                "AvatarSource" => message.AvatarSource,
                "Attachments" => message.Attachments,
                "Citations" => message.Citations,
                "ToolActivities" => message.ToolActivities,
                "Thinking" => message.Thinking,
                "IsStreaming" => message.IsStreaming,
                "HasProgress" => message.HasProgress,
                "ProgressLabel" => message.ProgressLabel,
                _ => null
            };
            return value is not null;
        }

        if (item is MessageAttachment attachment && OwnsPublishedValue(_attachments, attachment))
        {
            value = path switch
            {
                "Id" => attachment.Id,
                "OriginalName" => attachment.OriginalName,
                "MediaType" => attachment.MediaType,
                _ => null
            };
            return value is not null;
        }

        if (item is ChatSpaceCitation citation && OwnsPublishedValue(_citations, citation))
        {
            value = path switch
            {
                "Number" => citation.Number,
                "Title" => citation.Title,
                "NumberLabel" => $"[{citation.Number}]",
                "Source" => citation.Source,
                _ => null
            };
            return value is not null;
        }

        if (item is ToolActivity activity && OwnsPublishedValue(_activities, activity))
        {
            value = path switch
            {
                "Id" => activity.Id,
                "Title" => activity.Title,
                "Detail" => activity.Detail,
                "HasDetail" => !string.IsNullOrWhiteSpace(activity.Detail),
                "Succeeded" => activity.Succeeded,
                "Status" => activity.Succeeded ? "Completed" : "Failed",
                "Meta" => BuildToolActivityMeta(activity),
                _ => null
            };
            return value is not null;
        }

        if (_extensionItemValues?.Invoke(item, path) is { Handled: true } extItem)
        {
            value = extItem.Value;
            return value is not null;
        }

        return false;
    }

    private static bool OwnsPublishedValue<T>(HashSet<T> published, T candidate) where T : class =>
        // Native repeats pass the exact published instance, so their hot path
        // neither scans records nor hashes payload strings. An equal clone keeps
        // the former collection Contains semantics through the slower fallback.
        published.Contains(candidate) || published.Any(actual => EqualityComparer<T>.Default.Equals(actual, candidate));

    private static string BuildToolActivityMeta(ToolActivity activity)
    {
        var parts = new List<string>();
        if (activity.Duration > TimeSpan.Zero) parts.Add($"{activity.Duration.TotalSeconds:0.#}s");
        if (activity.LinesAdded != 0 || activity.LinesRemoved != 0) parts.Add($"+{activity.LinesAdded} -{activity.LinesRemoved}");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Repeat items are published records, not editable drafts. A write is refused rather than
    /// faked; the only mutable state on this surface is the composer, which the write path above
    /// already owns.
    /// </summary>
    public bool TrySetItemValue(object item, string path, object? value) => false;

    /// <summary>
    /// A live input edit is fire-and-forget: the host republishes the authoritative state, which
    /// comes back through <see cref="Refresh"/>. This must not block the CUI write path on an
    /// async round trip, so the task is deliberately not awaited here.
    /// </summary>
    private void PublishWrite(string command, object? value)
    {
        if (IsActionAvailable(command) != true) return;
        // The owning host retains and reports command failures through its original-work lifetime.
        _ = _dispatch(command, value, CancellationToken.None);
    }
}
