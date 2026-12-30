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
        int selected, bool lead)
    {
        internal readonly ChatSpaceModelChoice[] Routes = routes;
        internal readonly string[] Labels = routes.Select(ModelLabel).ToArray();
        internal readonly ChatModelInstance? Original = original;
        internal int Selected = selected;
        internal string Copies = "1";
        internal string Name = original?.Name ?? "";
        internal string Role = original?.Role ?? "";
        internal string Instructions = original?.Instructions ?? "";
        internal int Effort = (int)(original?.Effort ?? EffortLevel.Medium);
        internal int Tools = original?.ToolsEnabled == false ? 1 : 0;
        internal int Position = lead ? 1 : 0;
    }

    private static readonly string[] EffortLabels = ["Quick", "Balanced", "Careful", "Maximum"];
    private static readonly string[] ToolLabels = ["Permitted tools", "No tools"];
    private static readonly string[] PositionLabels = ["Worker", "Coordinator"];

    private static string ModelLabel(ChatSpaceModelChoice model) =>
        $"{HavenOS.Home.HomeModelLabels.Name(model.DisplayName, model.ProviderIdentity?.ModelId ?? model.Name)} · " +
        (model.ProviderIdentity?.IsLocal == true ? "Local" : "Cloud");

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
        _eligibleChoices.FirstOrDefault(item => item.Id == id)?.DisplayName;

    private void RestoreModelDraft(AssistantTeam? team)
    {
        _modelEditor = null;
        _choosingAssistant = false;
        _draftModels.Clear();
        if (team is not null) _draftModels.AddRange(team.ModelInstances);
    }

    private void StartModelEdit(ChatModelInstance? original)
    {
        var state = _controller.State;
        var routes = state.Models.Where(ExactRoute)
            .GroupBy(row => row.ProviderIdentity).Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToArray();
        if (routes.Length == 0)
        {
            _modeNotice = "Choose a text model in Models and reopen the roster.";
            return;
        }
        var selected = Array.FindIndex(routes, row => original is null ? row.Name == state.Composer.SelectedModelName :
            original.Matches(row.ProviderIdentity, row.Name));
        if (original is null && routes.Length == 1) selected = 0;
        _modelEditor = new(routes, original, selected, original is not null && original.ParticipantId == _draftLeaderId);
        if (original is not null && selected < 0)
            _modeNotice = "This model is unavailable. Choosing another model starts a new context.";
    }

    private void ApplyModelEdit(ModelEditor edit)
    {
        if (edit.Selected < 0 || edit.Selected >= edit.Routes.Length ||
            edit.Routes[edit.Selected].ProviderIdentity is not { } identity)
            throw new ArgumentException("Choose an available model.");
        var existing = edit.Original;
        var remaining = ChatModelInstance.MaximumCount - _draftModels.Count + (existing is null ? 0 : 1);
        if (!int.TryParse(edit.Copies.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var copies) ||
            copies < 1 || copies > remaining || existing is not null && copies != 1)
            throw new ArgumentException($"Choose between 1 and {remaining} copies.");
        var lead = _mode == ChatConversationMode.Swarm && edit.Position == 1;
        if (lead && copies != 1) throw new ArgumentException("Choose one coordinator. Add workers in a separate group.");
        var role = edit.Role.Trim();
        if (role.Length == 0) role = lead ? "Coordinator" : _mode == ChatConversationMode.Team ? "Peer" : "Worker";
        var stem = edit.Name.Trim();
        var automatic = stem.Length == 0;
        if (automatic) stem = lead ? "Coordinator" : "Worker";
        var names = _draftParticipantIds.Where(id => id != existing?.ParticipantId).Select(DraftName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<ChatModelInstance>(copies);
        var nextNumber = 1;
        for (var i = 0; i < copies; i++)
        {
            var name = stem;
            if (copies > 1 || automatic && (!lead || names.Contains(name)))
            {
                do { name = $"{stem} {nextNumber++}"; } while (names.Contains(name));
            }
            if (!names.Add(name)) throw new ArgumentException("That name is already in the roster. Use a distinct name for @mentions.");
            var key = existing is not null && existing.Model == identity ? existing.Id : Guid.NewGuid();
            var member = new ChatModelInstance(key, identity, name, role, edit.Instructions.Trim(),
                (EffortLevel)edit.Effort, edit.Tools == 0).Validate();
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
        _modelEditor = null;
        _draftDirty = true;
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
            case "Instance.Tools" when value is int tools && tools >= 0 && tools < ToolLabels.Length:
                edit.Tools = tools; break;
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
        "Instance.HasModels" => _controller.State.Models.Any(ExactRoute),
        "Instance.Editing" => _modelEditor is not null,
        "Instance.New" => _modelEditor is { Original: null },
        "Instance.CanRevert" => !EditingRosterEntry && _draftDirty && !_advancedEditorOpen,
        "Instance.CanAdd" => CanEditModels && _draftModels.Count < ChatModelInstance.MaximumCount,
        "Instance.Members" => DraftMembers(),
        "Instance.Apply" => _modelEditor?.Original is null ? "Add to roster" : "Apply changes",
        "Instance.Routes" => _modelEditor?.Labels ?? Array.Empty<string>(),
        "Instance.Route" => _modelEditor?.Selected ?? -1,
        "Instance.Copies" => _modelEditor?.Copies ?? "1",
        "Instance.Name" => _modelEditor?.Name ?? "",
        "Instance.Role" => _modelEditor?.Role ?? "",
        "Instance.Instructions" => _modelEditor?.Instructions ?? "",
        "Instance.Efforts" => EffortLabels,
        "Instance.Effort" => _modelEditor?.Effort ?? 1,
        "Instance.ToolChoices" => ToolLabels,
        "Instance.Tools" => _modelEditor?.Tools ?? 0,
        "Instance.Positions" => PositionLabels,
        "Instance.Position" => _modelEditor?.Position ?? 0,
        _ => null
    };

    private string ModelDetails(ChatModelInstance item)
    {
        var model = FindRoute(_controller.State, item);
        var title = model is null ? "Model unavailable" :
            HavenOS.Home.HomeModelLabels.Name(model.DisplayName, item.Model.ModelId);
        var role = item.Role is "Worker" or "Coordinator" or "Peer" ? "" : " · " + item.Role;
        return title + role + (item.ToolsEnabled ? "" : " · No tools");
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
            "Editable" => true,
            "Lead" => lead,
            "LeadLabel" => lead ? "Coordinator" : "Set lead",
            "LeadName" => $"Make {member.Name} the coordinator",
            "Edit" => $"Edit {member.Name}",
            "Remove" => $"Remove {member.Name}",
            _ => null
        };
    }
}
