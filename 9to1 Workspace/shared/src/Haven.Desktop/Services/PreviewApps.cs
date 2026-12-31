using System.Text.Json.Serialization;

namespace Haven.Desktop.Services;

/// <summary>Haven's preview choice belongs to this profile. Restoring an
/// unreadable preference cannot opt someone in. Existing open tabs keep their
/// normal save and close lifecycle. Every new admission checks the live choice.</summary>
internal sealed record PreviewApps([property: JsonRequired] bool Enabled)
{
    // Spaces, its existing Voice & Vision tab and Home's device view are
    // retained Clean Core routes. A new app is a preview until explicitly released.
    internal static bool Allows(string authority, PreviewApps? preference) =>
        authority is "spaces" or "vision" or "mesh" || preference?.Enabled == true;
}
