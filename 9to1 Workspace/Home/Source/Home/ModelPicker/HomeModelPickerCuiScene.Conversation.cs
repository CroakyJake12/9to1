using CakeOS.Cui;
using HavenOS.Home.Core;

namespace HavenOS.Home;

public sealed partial class HomeModelPickerCuiSurface
{
    private HomeModelPickerConversationSnapshot? _conversation;
    private string _conversationMessage = "Open this picker from a Chat to choose its Specialist.";
    private string _specialistQuery = "";
    private bool _conversationBusy;

    public bool SetSpecialistQuery(string? query)
    {
        if (CompactRole != MainRole || _conversation is null) return false;
        _specialistQuery = query ?? "";
        NotifyChanged();
        return true;
    }

    internal void SetConversationBusy(bool busy)
    {
        _conversationBusy = busy;
        NotifyChanged();
    }

    internal void ApplyConversation(HomeCoreOperationResult<HomeModelPickerConversationSnapshot> result)
    {
        // An unavailable/stale read must never leave the old rows actionable. The user's
        // presentation-only query survives refresh, role changes and compact/settings switches.
        var previous = SessionModel;
        _conversation = result.Succeeded && result.Value is { } snapshot
            ? snapshot with { Specialists = Array.AsReadOnly(snapshot.Specialists.ToArray()) } : null;
        if (CompactIdentity is null && previous != SessionModel)
            _savedContextPolicy = null;
        _conversationMessage = result.Succeeded ? "" : result.Message;
        NotifyChanged();
    }

    private bool CanChooseSpecialist => CompactRole == MainRole && !_conversationBusy &&
        _conversation is { IsSafetyLocked: false, UsesTeamRoster: false };

    private IReadOnlyList<HomeModelPickerSpecialistRow> SpecialistRows => _conversation is { } conversation && CompactRole == MainRole
        ? conversation.Specialists.Where(item => string.IsNullOrWhiteSpace(_specialistQuery) ||
                item.Name.Contains(_specialistQuery, StringComparison.OrdinalIgnoreCase) ||
                item.Description.Contains(_specialistQuery, StringComparison.OrdinalIgnoreCase))
            .Select(item => new HomeModelPickerSpecialistRow(item, conversation)).ToArray() : [];

    private HomeModelPickerCatalogueEntry? ConversationModel
    {
        get
        {
            if (_conversation?.SelectedModelName is not { } selected || CompactRole != MainRole) return null;
            // Ollama names can themselves contain a colon. Match the real provider key;
            // never infer a provider by splitting an arbitrary model label.
            var matches = Catalogue.Where(entry => string.Equals(selected,
                global::Haven.Core.ProviderModelDescriptor.RequestNameFor(entry.ProviderId, entry.ModelId),
                StringComparison.Ordinal)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    private string ConversationContext => _savedContextPolicy is { } saved
        ? $"Next response · {saved.EffectiveTokens:N0} tokens ({(saved.Mode == HomeModelContextPolicyMode.Manual ? "User Override" : "Auto")})"
        : SessionModel?.InitialCloudBudget is > 0 and var initial ? $"Your limit · {initial:N0} tokens"
        : "No custom context limit saved for this model.";

    private string ContextChangeMessage
    {
        get
        {
            const string edit = "Change the limit in Models → Model profile.";
            var note = SessionModel?.ProviderId == "dulche-local"
                ? edit + " This leaves the engine allocation unchanged." : edit;
            if (_conversation is not { ObservesUsage: true } chat || SessionModel is not { } model ||
                !ReferenceEquals(ConversationModel, model)) return note;
            var reading = chat.Usage is { } usage
                ? (chat.IsReplyActive ? "In progress when opened" : "Last reply") + " · " + usage.Display
                : chat.IsReplyActive ? "Waiting for usage from this reply." : "No usage recorded for this model on this branch.";
            return reading + Environment.NewLine + note;
        }
    }

    private bool TryGetConversationValue(string path, out object? value)
    {
        value = path switch
        {
            "CompactParticipantName" => CompactRole != MainRole ? "Unavailable for this role"
                : _conversation is { UsesTeamRoster: true } ? "Chat roster"
                : _conversation?.SelectedSpecialistName ?? (_conversation is null ? "No Chat connection" : "None"),
            "CompactParticipantMessage" => CompactRole != MainRole
                ? "This Chat has no separate participant owner for this role."
                : _conversationBusy ? "Reading the current Chat and Specialist catalogue…"
                : _conversation is { IsSafetyLocked: true } ? "This Chat is safety locked. Specialist changes are unavailable."
                : !string.IsNullOrWhiteSpace(_conversationMessage) ? _conversationMessage
                : _conversation is { UsesTeamRoster: true } ? "Choose participants in the chat roster. Each assistant keeps its own model settings."
                : _conversation is { SelectedSpecialistId: { } selected } observation &&
                    !observation.Specialists.Any(item => item.Id == selected && item.Version == observation.SelectedSpecialistVersion)
                    ? "The selected Specialist is no longer available in this catalogue. Choose a current definition or None."
                : "Select a Specialist for future messages in this Chat. Assistant participation is unavailable here.",
            "HasCompactConversation" => CompactRole == MainRole && _conversation is { UsesTeamRoster: false },
            "CanChooseCompactSpecialist" => CanChooseSpecialist,
            "CompactSpecialistQuery" => _specialistQuery,
            "CompactSpecialists" => SpecialistRows,
            "HasCompactSpecialists" => SpecialistRows.Count != 0,
            "CompactSpecialistsEmpty" => SpecialistRows.Count == 0,
            "CompactSpecialistEmptyMessage" => _conversation is { Specialists.Count: 0 }
                ? "No enabled Specialists are available in this profile." : "No Specialists match this search.",
            "CompactSpecialistNoneSelection" => _conversation is { } current
                ? new HomeModelPickerSpecialistSelection(current.ConversationId, current.ModelSelectionRevision,
                    current.SelectedSpecialistId, current.SelectedSpecialistVersion, null, null) : null,
            "CompactSpecialistNoneAccent" => _conversation is { SelectedSpecialistId: null } ? "Secondary" : "None",
            "CompactConversationContext" => CompactRole == MainRole ? ConversationContext : "This role has no conversation context owner.",
            "CompactContextChangeMessage" => CompactRole == MainRole ? ContextChangeMessage
                : "Context changes for this role are unavailable.",
            _ => null,
        };
        return path is "CompactParticipantName" or "CompactParticipantMessage" or "HasCompactConversation" or
            "CanChooseCompactSpecialist" or "CompactSpecialistQuery" or "CompactSpecialists" or
            "HasCompactSpecialists" or "CompactSpecialistsEmpty" or "CompactSpecialistEmptyMessage" or "CompactSpecialistNoneSelection" or
            "CompactSpecialistNoneAccent" or "CompactConversationContext" or "CompactContextChangeMessage";
    }
}

public sealed class HomeModelPickerSpecialistRow(HomeModelPickerSpecialist definition,
    HomeModelPickerConversationSnapshot conversation) : ICuiBindingContext
{
    public bool TryGetValue(string path, out object? value)
    {
        value = path switch
        {
            "Identity" => definition.Id.ToString("D"),
            "Name" => definition.Name,
            "Description" => definition.Description,
            "Accent" => conversation.SelectedSpecialistId == definition.Id ? "Secondary" : "None",
            "Selection" => new HomeModelPickerSpecialistSelection(conversation.ConversationId, conversation.ModelSelectionRevision,
                conversation.SelectedSpecialistId, conversation.SelectedSpecialistVersion, definition.Id, definition.Version),
            _ => null,
        };
        return path is "Identity" or "Name" or "Description" or "Accent" or "Selection";
    }
}

public sealed partial class HomeModelPickerCuiController
{
    private async Task<HomeCoreOperationResult<object>> RefreshConversationAsync(CancellationToken token)
    {
        if (_conversationSource is null)
            return Failure<object>("ConversationUnavailable", "Open this picker from a Chat to choose its Specialist.");
        return await ReadConversationAsync(() => _conversationSource.ReadAsync(token));
    }

    private async Task<HomeCoreOperationResult<object>> ChooseSpecialistAsync(
        HomeModelPickerSpecialistSelection? selection, CancellationToken token)
    {
        if (_conversationSource is null || Surface.CompactRole != HomeModelPickerCuiSurface.MainRole || selection is null)
            return Failure<object>("ConversationUnavailable", "Choose a current Specialist row in the Main Chat role.");
        return await ReadConversationAsync(() => _conversationSource.SelectSpecialistAsync(selection, token));
    }

    private async Task<HomeCoreOperationResult<object>> ReadConversationAsync(
        Func<Task<HomeCoreOperationResult<HomeModelPickerConversationSnapshot>>> operation)
    {
        if (!CanPublish()) return Failure<object>("PickerUnavailable", "The model picker is no longer current.");
        Surface.SetConversationBusy(true);
        try
        {
            var result = await operation();
            if (CanPublish()) Surface.ApplyConversation(result);
            return Box(result);
        }
        catch (Exception error)
        {
            if (CanPublish()) Surface.ApplyConversation(new(false, "ConversationReadFailed",
                "The originating Chat or Specialist catalogue could not be read: " + error.Message));
            throw; // The original source/host keeps the genuine failure and its close obligation.
        }
        finally { if (CanPublish()) Surface.SetConversationBusy(false); }
    }
}
