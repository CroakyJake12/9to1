namespace Haven.Desktop.Views.Pages.Home;

/// <summary>
/// Typed reason why a New Tab / Apps destination has no launchable native workspace.
/// Replaces the generic "This app has no available native workspace" message.
/// </summary>
public enum HomeAppUnavailableReason
{
    /// <summary>The app requires a platform runtime that is not present.</summary>
    MissingPlatformRuntime,
    /// <summary>The native workspace has not been implemented yet.</summary>
    NotYetImplemented,
    /// <summary>The app requires additional setup before it can launch.</summary>
    RequiresSetup,
    /// <summary>The app is disabled in the current user profile.</summary>
    DisabledInProfile,
    /// <summary>The destination key is not recognised in the route registry.</summary>
    UnknownDestination
}

public static class HomeAppAvailabilityReasonExtensions
{
    /// <summary>Returns a human-readable message for the typed reason.</summary>
    public static string ToMessage(this HomeAppUnavailableReason reason) => reason switch
    {
        HomeAppUnavailableReason.MissingPlatformRuntime => "This app requires a platform runtime that is not available.",
        HomeAppUnavailableReason.NotYetImplemented => "This app has not been implemented yet.",
        HomeAppUnavailableReason.RequiresSetup => "This app requires additional setup before it can launch.",
        HomeAppUnavailableReason.DisabledInProfile => "This app is disabled in the current profile.",
        HomeAppUnavailableReason.UnknownDestination => "This destination is not recognised.",
        _ => "This app has no available native workspace."
    };
}
