using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Spaces.Chat;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatSpacePage
{
    private readonly List<ChatModelInstance> _draftModels = [];
    private ModelEditor? _modelEditor;
    private bool _choosingAssistant;
    private bool EditingRosterEntry => _modelEditor is not null || _choosingAssistant;

    // The selector owns this exact ordered inventory until Apply. A
    // catalogue refresh cannot turn a held index into another route.
    private sealed class ModelEditor(ChatSpaceModelChoice[] routes, ChatModelInstance? original,
        int selected, bool lead, BulkChoice[]? batch)
    {
        internal readonly BulkChoice[]? Batch = batch;
        internal int Total;
        internal readonly ChatSpaceModelChoice[] Routes = routes;
        internal readonly string[] Labels = routes.Select(ModelLabel).ToArray();
        internal readonly ChatModelInstance? Original = original;
        internal int Selected = selected;
        internal string Copies = "1";
        internal string Name = original?.Name ?? "";
        internal string Role = original?.Role ?? "";
        internal string Instructions = original?.Instructions ?? "";
        internal int Effort = (int)(original?.Effort ?? EffortLevel.Medium);
        internal bool ToolsEnabled = original?.ToolsEnabled ?? true;
        internal int Position = lead ? 1 : 0;
    }

    private static readonly string[] EffortLabels = ["Quick", "Balanced", "Careful", "Maximum"];
    private static readonly string[] PositionLabels = ["Worker", "Coordinator"];

    private static string ModelLabel(ChatSpaceModelChoice model) =>
        $"{HavenOS.Home.HomeModelLabels.Name(model.DisplayName, model.ProviderIdentity?.ModelId ?? model.Name)} · " +
        (model.ProviderIdentity?.IsLocal == true ? "Local" : "Cloud") +
        (model.ProviderIdentity is { IsLocal: false } provider
            ? $" · {HavenOS.Home.HomeModelLabels.Provider(provider.ProviderId)}" : "");

    private static bool ExactRoute(ChatSpaceModelChoice row) =>
        row.ProviderIdentity is { } identity && row.Capabilities.Contains(ToolCapability.Text) &&
        row.Name == ProviderModelDescriptor.RequestNameFor(identity.ProviderId, identity.ModelId);

    private static ChatSpaceModelChoice? FindRoute(ChatSpaceViewState state, ChatModelInstance instance)
    {
        var matches = state.Models.Where(row => ExactRoute(row) && instance.Matches(row.ProviderIdentity, row.Name))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private bool CanEditModels => !_work.IsRetiring && !_savingCoordination && _rosterOpen && !_advancedEditorOpen &&
        _catalogueReader is not null && _catalogue is not null && _mode != ChatConversationMode.SingleModel &&
        _controller.State is { IsLoading: false, IsSafetyLocked: false, Composer.IsSending: false } state &&
        (state.Conversation is null || _coordination?.Conversation.Id == state.Conversation.Id &&
            _coordination.BranchId == state.Conversation.CurrentBranchId);

    private string? DraftName(string? id) => id is null ? null :
        _draftModels.Find(item => item.ParticipantId == id)?.Name ??
        _eligibleChoices.FirstOrDefault(item => item.Id == id && !item.Unavailable)?.DisplayName;

    private void RestoreModelDraft(AssistantTeam? team)
    {
        _modelEditor = null;
        _choosingAssistant = false;
        _draftModels.Clear();
        if (team is not null) _draftModels.AddRange(team.ModelInstances);
    }

    private sealed class BulkChoice(ChatSpaceModelChoice route, int index)
    {
        internal ChatSpaceModelChoice Route { get; } = route;
        internal int Index { get; } = index;
        internal string Copies = "0";
        internal int Count => string.IsNullOrWhiteSpace(Copies) ? 0 :
            int.TryParse(Copies.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
            count <= ChatModelInstance.MaximumCount ? count : -1;
    }

    private int RemainingModels => ChatModelInstance.MaximumCount - _draftModels.Count;

    // Never resolve a held selection against a new catalogue index. The same
    // uniqueness filter applies to the single picker and each batch row.
    private IReadOnlyList<ChatSpaceModelChoice>? _routeSource;
    private ChatSpaceModelChoice[] _availableRoutes = [];

    private ChatSpaceModelChoice[] AvailableRoutes()
    {
        var models = _controller.State.Models;
        if (ReferenceEquals(models, _routeSource)) return _availableRoutes;
        _availableRoutes = models.Where(ExactRoute)
            .GroupBy(row => row.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToArray();
        _routeSource = models;
        return _availableRoutes;
    }

    private bool OwnsChoice(BulkChoice row) => _modelEditor?.Batch is { } rows &&
        row.Index < rows.Length && ReferenceEquals(row, rows[row.Index]);

    private object? BulkChoiceValue(BulkChoice row, string path)
    {
        if (!OwnsChoice(row)) return null;
        return path switch
        {
            "Id" => row.Route.Name,
            "Model" => ModelLabel(row.Route),
            "Copies" => row.Copies,
            "QuantityLabel" => $"Copies of {ModelLabel(row.Route)}",
            "Increase" => $"Add a copy of {ModelLabel(row.Route)}",
            "Decrease" => $"Remove a copy of {ModelLabel(row.Route)}",
            "CanDecrease" => row.Count > 0,
            "CanIncrease" => BatchCount >= 0 && BatchCount < RemainingModels,
            _ => null
        };
    }

    private bool WriteBulkCopies(BulkChoice row, string text)
    {
        if (!CanEditModels || !OwnsChoice(row) || _modelEditor?.Batch is not { } choices) return false;
        if (row.Copies == text) return true;
        row.Copies = text;
        _modelEditor.Total = CountCopies(choices);
        _modeNotice = null;
        // A targeted refresh preserves focus and the caret while typing a number.
        foreach (var path in new[] { "Instance.Apply", "Instance.CanApply", "Instance.BatchSummary",
                     "Mode.SetupSummary", "CanIncrease", "CanDecrease" })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(path));
        return true;
    }

    private void AdjustCopies(BulkChoice row, int delta)
    {
        if (!OwnsChoice(row) || row.Count < 0) return;
        var count = row.Count + delta;
        if (count < 0 || delta > 0 && (BatchCount < 0 || BatchCount >= RemainingModels)) return;
        if (WriteBulkCopies(row, count.ToString(CultureInfo.InvariantCulture)))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Copies"));
    }

    private int BatchCount => _modelEditor?.Total ?? 0;

    private static int CountCopies(BulkChoice[] choices)
    {
        var total = 0;
        foreach (var row in choices)
        {
            var count = row.Count;
            if (count < 0) return -1;
            total += count;
        }
        return total;
    }

    private string BatchSummary()
    {
        var count = BatchCount;
        if (count < 0) return $"Use whole numbers from 0 to {ChatModelInstance.MaximumCount}.";
        if (count > RemainingModels) return $"Reduce the total by {count - RemainingModels}. This chat can have up to {ChatModelInstance.MaximumCount} models.";
        if (count == 0) return $"Select copies to add. {RemainingModels} model slot{(RemainingModels == 1 ? "" : "s")} available.";
        var members = count + _draftParticipantIds.Count;
        var summary = $"{members} member{(members == 1 ? "" : "s")} after adding";
        return _mode == ChatConversationMode.Swarm && _draftLeaderId is null
            ? $"{summary}. Choose a coordinator in the next step." : $"{summary}. Review before saving.";
    }

    private bool CanApplyModel => CanEditModels && _modelEditor is { } edit &&
        (edit.Batch is null || BatchCount > 0 && BatchCount <= RemainingModels);

    private void StartModelEdit(ChatModelInstance? original, bool bulk = false)
    {
        var state = _controller.State;
        var routes = AvailableRoutes();
        if (routes.Length == 0)
        {
            _modeNotice = "Choose a text model in Models and reopen the member list.";
            return;
        }
        var selected = Array.FindIndex(routes, row => original is null ? row.Name == state.Composer.SelectedModelName :
            original.Matches(row.ProviderIdentity, row.Name));
        if (original is null && routes.Length == 1) selected = 0;
        _modelEditor = new(routes, original, selected, original is not null && original.ParticipantId == _draftLeaderId,
            bulk ? routes.OrderByDescending(row => row.Name == state.Composer.SelectedModelName)
                .Select((row, index) => new BulkChoice(row, index)).ToArray() : null);
        // A new roster needs two people. With a single eligible route
        // propose that minimum for review. Never pick among providers.
        if (_draftParticipantIds.Count == 0 && _modelEditor.Batch is [var only])
        {
            _modelEditor.Total = AssistantTeam.MinimumChatMembers;
            only.Copies = _modelEditor.Total.ToString(CultureInfo.InvariantCulture);
        }
        if (original is not null && selected < 0)
            _modeNotice = "This model is unavailable. Choosing another model starts a new context.";
    }

    private void ApplyModelEdit(ModelEditor edit)
    {
        var existing = edit.Original;
        var lead = _mode == ChatConversationMode.Swarm && edit.Position == 1;
        var selected = new List<ChatSpaceModelChoice>();
        if (edit.Batch is { } choices)
        {
            if (existing is not null || lead || !CanApplyModel)
                throw new ArgumentException(BatchSummary());
            foreach (var row in choices)
                for (var i = 0; i < row.Count; i++) selected.Add(row.Route);
        }
        else
        {
            if (edit.Selected < 0 || edit.Selected >= edit.Routes.Length)
                throw new ArgumentException("Choose an available model.");
            var remaining = existing is null ? RemainingModels : 1;
            if (!int.TryParse(edit.Copies.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var copies) ||
                copies < 1 || copies > remaining)
                throw new ArgumentException(remaining == 1 ? "Only one copy is available." : $"Choose between 1 and {remaining} copies.");
            if (lead && copies != 1) throw new ArgumentException("Choose one coordinator. Add workers in a separate group.");
            for (var i = 0; i < copies; i++) selected.Add(edit.Routes[edit.Selected]);
        }
        var role = edit.Role.Trim();
        if (role.Length == 0) role = lead ? "Coordinator" : _mode == ChatConversationMode.Team ? "Peer" : "Worker";
        var stem = edit.Name.Trim();
        var automatic = stem.Length == 0;
        if (automatic) stem = lead ? "Coordinator" : _mode == ChatConversationMode.Team ? "Member" : "Worker";
        var names = _draftParticipantIds.Where(id => id != existing?.ParticipantId).Select(DraftName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<ChatModelInstance>(selected.Count);
        var nextNumber = 1;
        foreach (var route in selected)
        {
            if (route.ProviderIdentity is not { } identity)
                throw new ArgumentException("Choose an available model.");
            var name = stem;
            if (selected.Count > 1 || automatic && (!lead || names.Contains(name)))
            {
                do { name = $"{stem} {nextNumber++}"; } while (names.Contains(name));
            }
            if (!names.Add(name)) throw new ArgumentException("That name is already in the roster. Use a distinct name for @mentions.");
            var key = existing is not null && existing.Model == identity ? existing.Id : Guid.NewGuid();
            var member = new ChatModelInstance(key, identity, name, role, edit.Instructions.Trim(),
                (EffortLevel)edit.Effort, edit.ToolsEnabled).Validate();
            if (FindRoute(_controller.State, member) is null)
                throw new ArgumentException("This model changed. Cancel and choose it again.");
            added.Add(member);
        }
        // Nothing mutates until every copy has passed validation.
        if (existing is null)
        {
            _draftModels.AddRange(added);
            _draftParticipantIds.AddRange(added.Select(item => item.ParticipantId));
        }
        else
        {
            var index = _draftModels.FindIndex(item => ReferenceEquals(item, existing));
            var slot = _draftParticipantIds.IndexOf(existing.ParticipantId);
            if (index < 0 || slot < 0) throw new ArgumentException("This participant changed. Reopen the editor.");
            _draftModels[index] = added[0];
            _draftParticipantIds[slot] = added[0].ParticipantId;
            if (_draftLeaderId == existing.ParticipantId) _draftLeaderId = null;
        }
        if (lead) _draftLeaderId = added[0].ParticipantId;
        SyncDefaultRoles();
        _modelEditor = null;
        _draftDirty = true;
    }

    private void SyncDefaultRoles()
    {
        if (_mode != ChatConversationMode.Swarm) return;
        for (var i = 0; i < _draftModels.Count; i++)
        {
            var item = _draftModels[i];
            if (item.Role is not ("Worker" or "Peer" or "Coordinator")) continue;
            var role = item.ParticipantId == _draftLeaderId ? "Coordinator" : "Worker";
            if (item.Role != role) _draftModels[i] = item with { Role = role };
        }
    }

    private void EditInstance(string command, object? parameter)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (command == "chat.cancel-model")
        {
            _modelEditor = null;
            _choosingAssistant = false;
            _modeNotice = null;
            _bindings.Refresh();
            _composerView.RefreshSurface();
            return;
        }
        if (!CanEditModels) return;
        if (parameter is BulkChoice row)
        {
            if (command is "chat.increase-copies" or "chat.decrease-copies")
                AdjustCopies(row, command == "chat.increase-copies" ? 1 : -1);
            return;
        }
        if (parameter is EligibleChoiceItem choice)
        {
            if (!_eligibleChoices.Any(row => ReferenceEquals(row, choice)) || !choice.IsSelected) return;
            if (command == "chat.lead-model" && _mode == ChatConversationMode.Swarm) SelectDraftLeader(choice.Id);
            if (command == "chat.remove-model") ToggleDraftParticipant(choice.Id);
            return;
        }
        var member = parameter as ChatModelInstance;
        if (member is not null && !_draftModels.Any(current => ReferenceEquals(current, member))) return;
        _modeNotice = null;
        try
        {
            switch (command)
            {
                case "chat.add-model": StartModelEdit(null); break;
                case "chat.bulk-add": StartModelEdit(null, bulk: true); break;
                case "chat.edit-model" when member is not null: StartModelEdit(member); break;
                case "chat.pick-assistant": _choosingAssistant = true; break;
                case "chat.apply-model" when _modelEditor is { } edit: ApplyModelEdit(edit); break;
                case "chat.remove-model" when member is not null:
                    _draftModels.Remove(member);
                    _draftParticipantIds.Remove(member.ParticipantId);
                    if (_draftLeaderId == member.ParticipantId) _draftLeaderId = null;
                    _draftDirty = true;
                    break;
                case "chat.lead-model" when member is not null && _mode == ChatConversationMode.Swarm:
                    SelectDraftLeader(member.ParticipantId);
                    return;
                case "chat.discard-roster":
                    _draftDirty = false;
                    _draftParticipantIds.Clear();
                    _draftLeaderId = null;
                    RestoreModelDraft(_coordination?.Roster);
                    if (_coordination is { } saved) ApplyCoordinationSnapshot(saved, _catalogue);
                    break;
            }
        }
        catch (ArgumentException error) { _modeNotice = error.Message; }
        RebuildEligibleChoices();
        _bindings.Refresh();
        _composerView.RefreshSurface();
    }

    private bool WriteInstanceField(string path, object? value)
    {
        if (!CanEditModels || _modelEditor is not { } edit) return false;
        switch (path)
        {
            case "Instance.Route" when value is int index && index >= 0 && index < edit.Routes.Length:
                edit.Selected = index; break;
            case "Instance.Copies" when value is string count && edit.Original is null: edit.Copies = count; break;
            case "Instance.Name" when value is string name: edit.Name = name; break;
            case "Instance.Role" when value is string role: edit.Role = role; break;
            case "Instance.Instructions" when value is string instructions: edit.Instructions = instructions; break;
            case "Instance.Effort" when value is int effort && effort >= 0 && effort < EffortLabels.Length:
                edit.Effort = effort; break;
            case "Instance.ToolsEnabled" when value is bool enabled:
                edit.ToolsEnabled = enabled;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Instance.ToolLabel"));
                break;
            case "Instance.Position" when value is int position && position >= 0 && position < PositionLabels.Length:
                edit.Position = position; break;
            default: return false;
        }
        return true;
    }

    private object[] DraftMembers()
    {
        var rows = new List<object>(_draftParticipantIds.Count);
        foreach (var id in _draftParticipantIds.OrderByDescending(id => _mode == ChatConversationMode.Swarm && id == _draftLeaderId))
        {
            if (_draftModels.Find(item => item.ParticipantId == id) is { } model) rows.Add(model);
            else if (_eligibleChoices.FirstOrDefault(item => item.Id == id) is { } assistant) rows.Add(assistant);
        }
        return rows.ToArray();
    }

    private object? InstanceValue(string path) => path switch
    {
        "Instance.Visible" => _catalogueReader is not null && !_advancedEditorOpen && _mode != ChatConversationMode.SingleModel,
        "Instance.Browsing" => !EditingRosterEntry,
        "Instance.CanCancel" => EditingRosterEntry,
        "Instance.HasAssistants" => _eligibleChoices.Any(item => !item.IsSelected),
        "Instance.Bulk" => _modelEditor?.Batch is not null,
        "Instance.Individual" => _modelEditor is { Batch: null },
        "Instance.Choices" => _modelEditor?.Batch ?? [],
        "Instance.BatchSummary" => BatchSummary(),
        "Instance.CanApply" => CanApplyModel,
        "Instance.NameLabel" => _modelEditor?.Batch is null ? "Name" : "Name prefix",
        "Instance.ShowPosition" => _mode == ChatConversationMode.Swarm && _modelEditor is { Batch: null },
        "Instance.Editing" => _modelEditor is not null,
        "Instance.New" => _modelEditor is { Original: null },
        "Instance.CanRevert" => !EditingRosterEntry && _draftDirty && !_advancedEditorOpen,
        "Instance.CanAdd" => CanEditModels && RemainingModels > 0 && AvailableRoutes().Length > 0,
        "Instance.Members" => DraftMembers(),
        "Instance.Apply" => _modelEditor?.Original is not null ? "Apply changes" :
            _modelEditor?.Batch is null ? "Add to roster" : BatchCount switch
            {
                1 => "Add 1 member",
                > 1 => $"Add {BatchCount} members",
                _ => "Add members"
            },
        "Instance.Routes" => _modelEditor?.Labels ?? Array.Empty<string>(),
        "Instance.Route" => _modelEditor?.Selected ?? -1,
        "Instance.Copies" => _modelEditor?.Copies ?? "1",
        "Instance.Name" => _modelEditor?.Name ?? "",
        "Instance.Role" => _modelEditor?.Role ?? "",
        "Instance.Instructions" => _modelEditor?.Instructions ?? "",
        "Instance.Efforts" => EffortLabels,
        "Instance.Effort" => _modelEditor?.Effort ?? 1,
        "Instance.ToolsEnabled" => _modelEditor?.ToolsEnabled == true,
        "Instance.ToolLabel" => _modelEditor?.ToolsEnabled == true ? "Permitted tools" : "No tools",
        "Instance.Positions" => PositionLabels,
        "Instance.Position" => _modelEditor?.Position ?? 0,
        _ => null
    };

    private string ModelDetails(ChatModelInstance item)
    {
        var model = FindRoute(_controller.State, item);
        var title = model is null ? "Model unavailable" : ModelLabel(model);
        var role = item.Role is "Worker" or "Coordinator" or "Peer" ? "" : item.Role + " · ";
        return role + title + " · " + EffortLabels[(int)item.Effort] + (item.ToolsEnabled ? "" : " · No tools");
    }

    private object? ModelMemberValue(ChatModelInstance member, string path)
    {
        if (!_draftModels.Any(item => ReferenceEquals(item, member))) return null;
        var lead = _mode == ChatConversationMode.Swarm && _draftLeaderId == member.ParticipantId;
        return path switch
        {
            "Id" => member.ParticipantId,
            "Name" => member.Name,
            "Details" => ModelDetails(member),
            "Editable" => AvailableRoutes().Length > 0,
            "Lead" => lead,
            "CanLead" => _mode == ChatConversationMode.Swarm && !lead,
            "LeadName" => $"Make {member.Name} the coordinator",
            "Edit" => $"Edit {member.Name}",
            "Remove" => $"Remove {member.Name}",
            _ => null
        };
    }
}
