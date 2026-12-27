using Haven.Core;
using HavenOS.Apps.Assistants.Core;
using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private bool _showProfile, _trash, _activeOnly;
    private string _profileTab = "chat";
    private string _profilePrompt = "";
    private bool _startingProfile;
    public bool StartingProfile => _startingProfile;
    internal bool HasProfileDraft => !string.IsNullOrWhiteSpace(_profilePrompt);
    internal void SetStartingProfile(bool value) { _startingProfile = value; Refresh(); }
    internal void AdoptProfilePrompt(string? fromChat = null)
    {
        _prompt = fromChat ?? _profilePrompt;
        _profilePrompt = "";
        _showProfile = false;
        Refresh();
    }
    private AssistantIdentity? _profileOwner;
    private IReadOnlyList<AssistantsWorkspaceController.OutputRow> _outputs = [];
    internal sealed record ProfileEntry(string Key, Guid Conversation, string Title, string Day, string Symbol, string Detail);
    public bool ProfileVisible => HasAssistantWorkRoute && _showProfile && _profileOwner == _snapshot.SelectedAssistant?.Identity;
    internal void ShowProfile()
    {
        _profileOwner = _snapshot.SelectedAssistant?.Identity;
        if (_profileOwner is null) return;
        _route = "work"; _showProfile = true; _trash = _activeOnly = false;
        _profileTab = "chat"; _outputs = [];
        _openAssistantWorkspaces.Remove(_profileOwner);
        DismissAssistantNavigationAfterOpen();
        Refresh();
    }

    internal void SelectProfileTab(string command, IReadOnlyList<AssistantsWorkspaceController.OutputRow>? outputs = null)
    {
        if (!ProfileVisible) return;
        if (command == "assistants.profile.trash") _trash = !_trash;
        else if (command == "assistants.profile.activity-filter") _activeOnly = !_activeOnly;
        else { _profileTab = command switch { "assistants.profile.outputs" => "outputs", "assistants.profile.activity" => "activity", _ => "chat" }; _trash = false; }
        if (outputs is not null) _outputs = outputs;
        RefreshProfile();
    }

    private Guid? EffectivePrimary()
    {
        var id = _snapshot.SelectedAssistant?.Configuration.PrimaryConversationId;
        return id.HasValue && _snapshot.Conversations.Any(c => c.ConversationId == id && c.IsOrdinarySecondary && !c.IsArchived)
            ? id : _snapshot.Conversations.FirstOrDefault(c => c.IsMain)?.ConversationId;
    }

    private static string DayLabel(DateTime day)
    {
        if (day == DateTime.Today) return "Today";
        if (day == DateTime.Today.AddDays(-1)) return "Yesterday";
        return day.ToString("ddd, d MMM yyyy");
    }

    private void RefreshProfile()
    {
        var visible = ProfileVisible;
        Set("ShowAssistantProfile", visible);
        Set("ShowAssistantConversation", !visible);
        if (!visible) return;
        Set("ProfileChats", _profileTab == "chat"); Set("ProfileActivitySelected", _profileTab == "activity");
        Set("ProfileOutputsSelected", _profileTab == "outputs");
        Set("TrashLabel", _trash ? "Back to chats" : "Trash");
        Set("ProfileDescriptionVisible", !string.IsNullOrWhiteSpace(_snapshot.SelectedAssistant?.Configuration.Description));
        if (_values.TryGetValue("SelectedConversations", out var items) && items is ConversationRow[] rows)
        {
            var chats = rows.Where(row => row.IsArchived == _trash).OrderByDescending(row => row.IsPrimary).ToArray();
            Set("ProfileConversations", chats); Set("ProfileNoChats", chats.Length == 0);
        }
        Set("ActivityFilterLabel", _activeOnly ? "Show all" : "In progress");
        DateTime? previous = null;
        List<ProfileEntry> activity = [];
        foreach (var entry in _snapshot.Conversations.Where(c => !c.IsArchived && c.ActivityState is not null)
            .OrderByDescending(c => c.ActivityTime))
        {
            var state = entry.ActivityState switch
            {
                TaskExecutionLifecycle.Completed => "Completed", TaskExecutionLifecycle.Cancelled => "Stopped",
                TaskExecutionLifecycle.Suspended => "Paused", TaskExecutionLifecycle.WaitingSafeBoundary => "Waiting",
                TaskExecutionLifecycle.Blocked => "Blocked", TaskExecutionLifecycle.Failed => "Failed",
                _ => "In progress"
            };
            if (_activeOnly && entry.ActivityState is TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed) continue;
            var stamp = (entry.ActivityTime ?? entry.UpdatedAt).LocalDateTime;
            activity.Add(new(entry.ConversationId.ToString("N"), entry.ConversationId,
                string.IsNullOrWhiteSpace(entry.Objective) ? entry.Title : entry.Objective,
                stamp.Date == previous ? "" : DayLabel(stamp.Date),
                entry.ActivityState == TaskExecutionLifecycle.Completed ? "check" : "clock",
                state + " · " + stamp.ToString("t")));
            previous = stamp.Date;
        }
        Set("ProfileActivity", activity.ToArray()); Set("NoProfileActivity", activity.Count == 0);
        var outputs = _outputs.Where(row => _snapshot.Conversations.Any(c => c.ConversationId == row.ConversationId && !c.IsArchived))
            .Select(row => new ProfileEntry(row.Id.ToString("N"), row.ConversationId, row.Name, "", "files",
                row.ConversationTitle + " · " + row.CreatedAt.LocalDateTime.ToString("g"))).ToArray();
        Set("ProfileOutputs", outputs); Set("NoProfileOutputs", outputs.Length == 0);
    }
}
