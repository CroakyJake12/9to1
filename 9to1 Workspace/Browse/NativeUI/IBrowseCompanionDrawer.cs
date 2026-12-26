namespace HavenOS.Apps.Browse;

/// <summary>
/// Lightweight host lifecycle contract implemented by right-hand workspace
/// companion drawers so the Browse shell enforces mutual exclusion, synchronises
/// close requests originating inside the drawer, and notifies the active drawer
/// when the selected tab or document changes.
/// </summary>
public interface IBrowseCompanionDrawer
{
    event EventHandler? CloseRequested;
    void OnDrawerOpened();
    void OnActiveContextChanged();
}

/// <summary>A document page can request the host's shared assistant without
/// owning another model picker, transcript or permission service.</summary>
public interface IBrowseDocumentAssistantEntry
{
    event EventHandler? AssistantRequested;
}
