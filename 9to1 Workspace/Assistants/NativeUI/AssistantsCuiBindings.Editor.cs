using Haven.Application;
using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private static readonly string[] SetupModes = ["Basic", "Advanced"];
    private static readonly string[] ConnectorModes = ["Allowlist", "Blocklist"];
    private static readonly string[] ApprovalModes = ["Ask for approval", "Approve for me", "Run automatically"];

    private bool SelectEditorOption(string field, int index)
    {
        var command = (field, index) switch
        {
            ("SetupModeIndex", 0) => "assistant.setup.basic",
            ("SetupModeIndex", 1) => "assistant.setup.advanced",
            ("ConnectorModeIndex", 0) => "assistant.setup.allow",
            ("ConnectorModeIndex", 1) => "assistant.setup.block",
            ("ApprovalModeIndex", 0) => "assistant.setup.ask",
            ("ApprovalModeIndex", 1) => "assistant.setup.safe",
            ("ApprovalModeIndex", 2) => "assistant.setup.auto",
            _ => null
        };
        if (command is null || !EditorCommand(command) || _draft is null ||
            field == "ConnectorModeIndex" && _draft.Settings.Integrations == AssistantIntegrationMode.Inherit)
            return false;
        if (_values.Get(field) is int saved && saved == index) return true;
        RunEditorCommand(command);
        return true;
    }

    private static readonly string[] EditorSections =
        ["Icon", "Instructions", "Integrations", "Permissions", "Behaviour", "Identity", "Models", "Memory", "Projects"];
    private readonly HashSet<string> _sections = new(StringComparer.Ordinal) { "Instructions" };
    private AssistantConfigurationDraft? _setupDraft;
    private long _setupRevision;
    private string _proposal = "", _guideMessage = "";
    private bool _guideBusy;
    internal bool HasSetupComposer { get; set; }
    public bool ShowingConfiguration => Current && _route == "configuration" && _draft != null;

    public bool BeginSuggestion(AssistantConfigurationDraft draft)
    {
        if (!ShowingConfiguration || _guideBusy || Busy || !ReferenceEquals(draft, _draft)) return false;
        _setupDraft = draft;
        _setupRevision = draft.Revision;
        _proposal = "";
        _guideBusy = true;
        _guideMessage = "Drafting instructions on this device…";
        RefreshEditor();
        return true;
    }

    public void EndSuggestion(AssistantConfigurationDraft draft, string? suggestion, string message)
    {
        if (!Current || !ReferenceEquals(_setupDraft, draft)) return;
        _guideBusy = false;
        if (!ShowingConfiguration || !ReferenceEquals(_draft, draft)) { ResetGuide(); return; }
        _guideMessage = draft.Revision == _setupRevision ? message : "Your setup changed. Ask again to use the latest version.";
        _proposal = draft.Revision == _setupRevision ? suggestion?.Trim() ?? "" : "";
        RefreshEditor();
    }

    private void ResetGuide()
    {
        _proposal = _guideMessage = "";
        _guideBusy = false;
        _setupDraft = null;
    }

    private bool EditorCommand(string command) => ShowingConfiguration && !Busy && !_configurationCapabilities.Busy &&
        (command switch
        {
            "assistant.setup.use" => !_guideBusy && _proposal.Length > 0 && ReferenceEquals(_draft, _setupDraft) &&
                _draft?.Revision == _setupRevision,
            "assistant.setup.dismiss" => !_guideBusy,
            "assistant.setup.basic" or "assistant.setup.advanced" or
            "assistant.setup.allow" or "assistant.setup.block" or "assistant.setup.clear" or
            "assistant.setup.ask" or "assistant.setup.safe" or "assistant.setup.auto" => true,
            _ => command.StartsWith("assistant.setup.section.", StringComparison.Ordinal) &&
                EditorSections.Contains(command["assistant.setup.section.".Length..], StringComparer.Ordinal)
        });

    private void RunEditorCommand(string command)
    {
        if (!EditorCommand(command) || _draft is not { } draft) return;
        var setup = draft.Settings;
        switch (command)
        {
            case "assistant.setup.basic": draft.ShowAdvanced(false); break;
            case "assistant.setup.advanced": draft.ShowAdvanced(true); break;
            case "assistant.setup.ask": draft.SetSetup(setup with { Approval = ConversationApprovalLevel.AskForApproval }); break;
            case "assistant.setup.safe": draft.SetSetup(setup with { Approval = ConversationApprovalLevel.ApproveForMe }); break;
            case "assistant.setup.auto": draft.SetSetup(setup with { Approval = ConversationApprovalLevel.RunAutomatically }); break;
            case "assistant.setup.allow": draft.SetSetup(setup with { Integrations = AssistantIntegrationMode.Allowlist }); break;
            case "assistant.setup.block": draft.SetSetup(setup with { Integrations = AssistantIntegrationMode.Blocklist }); break;
            case "assistant.setup.clear": draft.ClearOverrides(); break;
            case "assistant.setup.use":
                draft.TrySetText("DraftInstructions", _proposal);
                _sections.Add("Instructions");
                ResetGuide();
                break;
            case "assistant.setup.dismiss": ResetGuide(); break;
            default:
                var name = command["assistant.setup.section.".Length..];
                if (!_sections.Add(name)) _sections.Remove(name);
                break;
        }
        Refresh();
    }

    private void RefreshEditor()
    {
        var edit = _draft;
        var setup = edit?.Settings;
        var advanced = edit?.Advanced == true;
        var custom = setup is not null && setup.Integrations != AssistantIntegrationMode.Inherit;
        var blacklist = setup?.Integrations == AssistantIntegrationMode.Blocklist;
        var allowCount = (edit?.Configuration.ToolIds.Count ?? 0) + (edit?.Configuration.ConnectedAppIds.Count ?? 0);
        var count = blacklist ? setup!.Exclusions.Length : allowCount;
        Set("SetupModes", SetupModes);
        Set("SetupModeIndex", advanced ? 1 : 0);
        Set("ConnectorModes", ConnectorModes);
        Set("ConnectorModeIndex", blacklist ? 1 : 0);
        Set("ApprovalModes", ApprovalModes);
        Set("ApprovalModeIndex", setup?.Approval switch
        {
            ConversationApprovalLevel.ApproveForMe => 1,
            ConversationApprovalLevel.RunAutomatically => 2,
            _ => 0
        });
        Set("BasicSetup", !advanced);
        Set("AdvancedSetup", advanced);
        Set("ResetAdvanced", edit?.ResettingAdvanced == true);
        Set("DraftProactive", edit?.Configuration.Proactive.Enabled == true);
        Set("DraftMeshAccess", setup?.AllowMesh == true);
        Set("DraftOverrideConnectors", custom);
        Set("OverrideEnabled", custom);
        Set("OverrideUnavailable", custom && edit?.Identity is null);
        Set("OverrideSaved", custom && edit?.Identity != null);
        Set("OverrideAllow", !blacklist);
        Set("OverrideBlock", blacklist);
        Set("ShowClearOverrides", custom && count > 0);
        Set("OverrideHint", !custom ? "Use the integrations available to you. Existing permissions still apply."
            : blacklist ? count == 0 ? "Nothing excluded." : $"{count} excluded."
            : count == 0 ? "Only selected integrations can be used. None selected." : $"{count} allowed by this list.");
        Set("ApprovalAsk", setup?.Approval == ConversationApprovalLevel.AskForApproval);
        Set("ApprovalSafe", setup?.Approval == ConversationApprovalLevel.ApproveForMe);
        Set("ApprovalAuto", setup?.Approval == ConversationApprovalLevel.RunAutomatically);
        Set("ApprovalHint", setup?.Approval switch
        {
            ConversationApprovalLevel.ApproveForMe => "Ask before consequential actions.",
            ConversationApprovalLevel.RunAutomatically => "Use permitted actions automatically. Sandbox and required reviews stay on.",
            _ => "Ask before using tools or the internet."
        });
        foreach (var name in EditorSections)
        {
            Set("Open" + name, _sections.Contains(name));
            Set("Mark" + name, _sections.Contains(name) ? "chevron-down" : "chevron-right");
        }
        if (!_guideBusy && _proposal.Length > 0 && edit?.Revision != _setupRevision)
        {
            _proposal = "";
            _guideMessage = "Your setup changed. Ask again to use the latest version.";
        }
        Set("SetupAssistantAvailable", HasSetupComposer);
        Set("SetupGuideStatus", _guideMessage);
        Set("HasSetupGuideStatus", _guideMessage.Length > 0);
        Set("HasSetupProposal", _proposal.Length > 0);
        Set("SetupProposal", _proposal);
        Set("SetupGuideDismiss", _guideMessage.Length > 0 && !_guideBusy && _proposal.Length == 0);
        Set("ShowSavedModelDetails", advanced && edit?.Identity != null);
        Set("HasCapabilityRows", _configurationCapabilities.HasCurrentRows(edit) && _configurationCapabilities.Rows.Any(row => row.CanChoose));
    }
}
