using Haven.Browser;

namespace HavenOS.Apps.Browse;

/// <summary>Navigation admission for the Firefox (Gecko) Linux backend, matching the
/// canonical HTTP(S) policy and refusing internal/privileged routes before they
/// can reach the web renderer.</summary>
public static class GeckoNavigationPolicy
{
    public static BrowserTopLevelAssessment Assess(Uri? address)
    {
        if (address is null) return BrowserNativeRequestPolicy.AssessTopLevel(null);
        if (!address.IsAbsoluteUri)
            return BrowserTopLevelAssessment.Deny("Internal or privileged routes cannot be opened through the Firefox web backend.");
        if (address.Scheme is "file" or "9to1" or "browse" or "cui")
            return BrowserTopLevelAssessment.Deny("Internal or privileged routes cannot be opened through the Firefox web backend.");
        return BrowserNativeRequestPolicy.AssessTopLevel(address);
    }
}
