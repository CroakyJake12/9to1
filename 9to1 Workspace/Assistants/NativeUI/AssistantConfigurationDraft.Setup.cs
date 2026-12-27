using Haven.Application;
using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantConfigurationDraft
{
    public AssistantSetup Settings => Configuration.Setup ?? new AssistantSetup
    {
        // Existing explicit selections stay restricted until the user opts in.
        Integrations = AssistantIntegrationMode.Allowlist,
        Advanced = HasAdvancedValues(Configuration)
    };
    public bool Advanced => _advanced;
    private bool _advanced;
    private bool _savedAdvanced;
    public bool ResettingAdvanced => !Advanced && HasAdvancedValues(Configuration);
    public bool CanSubmit => (!Advanced || UcmlPreferenceError.Length == 0) && !string.IsNullOrWhiteSpace(Configuration.Name);
    public long Revision => _generation;

    private static bool HasAdvancedValues(AssistantConfiguration c) =>
        c.Role.Length > 0 || c.Purpose.Length > 0 || c.Model != new AssistantModelPreferences() ||
        c.Memory.Enabled || c.Memory.IncludeProjectContext || c.Memory.UcmlAccessExpiresAt != null ||
        c.Memory.UcmlCategories.Count > 0 || c.Memory.UcmlAskCategories.Count > 0 ||
        c.KnowledgeResourceIds.Count > 0 || c.ProjectReferences.Count > 0 || c.ComputerUseRequested ||
        c.MiniComputerId != null || c.VoiceId != null || c.Modalities.Count > 0 ||
        c.Proactive.AllowCheckIns ||
        c.Proactive.AllowUnsolicitedConversations || c.Proactive.NotificationChannels?.Count > 0 ||
        c.Proactive.AutomationIds?.Count > 0 || c.Proactive.EventKinds?.Count > 0;

    internal void ShowAdvanced(bool enabled)
    {
        if (_advanced == enabled) return;
        _advanced = enabled;
        _generation = checked(_generation + 1);
        if (_savedGeneration == _generation - 1 && !ResettingAdvanced) _savedGeneration = _generation;
    }

    internal void SetSetup(AssistantSetup value)
    {
        value.Validate();
        if (Settings == value) return;
        Configuration = Configuration with { Setup = value };
        _generation = checked(_generation + 1);
    }

    internal Submission ReviewForSave()
    {
        if (!CanSubmit) throw new AssistantCommandRefusedException("Review the assistant name and settings before saving.");
        var setup = Settings with { Advanced = Advanced };
        var c = Configuration with { Setup = setup };
        // Choice lists are draft-local while switching. Hidden advanced controls
        // cannot retain a cloud, computer, schedule or memory preference on save.
        if (!Advanced) c = c with
        {
            Purpose = "", Role = "", Model = new(), Memory = new(), ProjectReferences = [],
            KnowledgeResourceIds = [], ComputerUseRequested = false, MiniComputerId = null,
            VoiceId = null, Modalities = [], Proactive = new(c.Proactive.Enabled)
        };
        if (setup.Integrations != AssistantIntegrationMode.Allowlist) c = c with { ToolIds = [], ConnectedAppIds = [] };
        if (setup.Integrations != AssistantIntegrationMode.Blocklist) c = c with { Setup = setup with { Exclusions = [] } };
        return new(this, Identity, ExpectedRevision, _generation, Copy(c));
    }

    internal bool ContainsPreference(Haven.Core.CapabilityDefinition definition) =>
        Settings.Integrations == AssistantIntegrationMode.Blocklist
            ? Settings.Exclusions.Contains(definition.Id)
            : (definition.IsBuiltIn ? Configuration.ToolIds : Configuration.ConnectedAppIds)
                .Any(key => key.Equals(definition.Key, StringComparison.OrdinalIgnoreCase) ||
                    Guid.TryParse(key, out var value) && value == definition.Id);

    internal void TogglePreference(AssistantOriginalConfigurationCapabilityChoice choice)
    {
        if (Settings.Integrations == AssistantIntegrationMode.Blocklist)
        {
            var id = choice.Selected.Id;
            var blocked = Settings.Exclusions;
            SetSetup(Settings with { Exclusions = blocked.Contains(id) ? blocked.Remove(id) : blocked.Add(id) });
            return;
        }
        if (Settings.Integrations != AssistantIntegrationMode.Allowlist)
            throw new AssistantCommandRefusedException("Turn on integration overrides before selecting exceptions.");
        var selected = choice.Selected;
        var preferences = selected.IsBuiltIn ? Configuration.ToolIds : Configuration.ConnectedAppIds;
        var ids = ContainsPreference(selected)
            ? preferences.Where(item => !item.Equals(selected.Key, StringComparison.OrdinalIgnoreCase) &&
                (!Guid.TryParse(item, out var id) || id != selected.Id)).ToArray()
            : preferences.Append(choice.PreferenceId).ToArray();
        SetConfiguration(selected.IsBuiltIn
            ? Configuration with { ToolIds = ids } : Configuration with { ConnectedAppIds = ids });
    }

    internal void ClearOverrides()
    {
        SetSetup(Settings with { Exclusions = [] });
        SetConfiguration(Configuration with { ToolIds = [], ConnectedAppIds = [] });
    }
}
