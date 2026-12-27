using HavenOS.Apps.Assistants.Contracts;

namespace HavenOS.Apps.Assistants.NativeUI;

public sealed partial class AssistantsCuiBindings
{
    private bool _configurationInitializationConfigured, _configurationInitializationBusy;
    private AssistantConfigurationDraft.Submission? _configurationInitializationSubmission;
    private AssistantOriginalCapabilityInitializationIntent? _configurationInitializationIntent;
    private string _configurationInitializationDetail = "Individual Home setup is unavailable on this host.";

    internal void ConfigureOriginalCapabilityInitializationSource(bool present)
    {
        _configurationInitializationConfigured = present;
        _configurationInitializationDetail = present
            ? "Check which built-in tools are available on this device."
            : "Individual Home setup is unavailable on this host.";
        Refresh();
    }
    private bool CanReviewOriginalCapabilityInitialization() => _configurationInitializationConfigured && !_libraryBusy &&
        CanChooseOriginalConfigurationProject() && _draft?.IsDirty == false;
    private bool CanStartOriginalCapabilityInitialization() => CanReviewOriginalCapabilityInitialization() &&
        _configurationInitializationSubmission is { } submitted &&
        AssistantConfigurationCapabilityPreferences.IsCurrent(_draft, submitted) &&
        _configurationInitializationIntent is { MissingDefinitions.Count: > 0 } intent &&
        intent.Definition.Identity == submitted.Identity && intent.Definition.Revision == submitted.ExpectedRevision;

    internal void BeginOriginalCapabilityInitializationReview(AssistantConfigurationDraft.Submission submitted)
    {
        _configurationInitializationSubmission = submitted; _configurationInitializationIntent = null;
        _configurationInitializationDetail = "Checking built-in tools…";
        Refresh();
    }
    internal bool PublishOriginalCapabilityInitializationIntent(AssistantConfigurationDraft.Submission submitted,
        AssistantOriginalCapabilityInitializationIntent intent)
    {
        if (!ReferenceEquals(submitted, _configurationInitializationSubmission) ||
            !AssistantConfigurationCapabilityPreferences.IsCurrent(_draft, submitted) ||
            intent.Definition.Identity != submitted.Identity || intent.Definition.Revision != submitted.ExpectedRevision) return false;
        _configurationInitializationIntent = intent;
        _configurationInitializationDetail = intent.MissingDefinitions.Count == 0
            ? "Built-in tools are ready. Select integrations above."
            : $"{intent.MissingDefinitions.Count} built-in tools are available to add. You still control which tools can run.";
        Refresh(); return true;
    }
    internal void ClearInitializationIntent() => _configurationInitializationIntent = null;
    internal void SetOriginalCapabilityInitializationBusy(bool busy)
    { _configurationInitializationBusy = busy; Refresh(); }
    internal void SetOriginalCapabilityInitializationStatus(string detail)
    { _configurationInitializationDetail = detail; Refresh(); }
    private void RefreshConfigurationInitialization()
    {
        Set("ShowToolSetup", _draft?.Identity != null && _configurationInitializationConfigured &&
            (_draft.Advanced || _configurationInitializationBusy || _configurationInitializationIntent != null ||
                _configurationCapabilities.HasCurrentRows(_draft) && !_configurationCapabilities.Rows.Any(r => r.CanChoose)));
        Set("CapabilityInitializationStatus", _draft?.IsDirty == true
            ? "Save your choices before checking built-in tools." : _configurationInitializationDetail);
        Set("CanReviewCapabilityInitialization", IsActionAvailable("assistants.configuration.capabilities.setup.review") == true);
        Set("CanStartCapabilityInitialization", IsActionAvailable("assistants.configuration.capabilities.setup.start") == true);
    }
}
