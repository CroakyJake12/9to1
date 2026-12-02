using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;

namespace HavenOS.Apps.Flow;

/// <summary>The original Home process reviews each exact Flow create/save intent.
/// This policy supplies no resource observation, execution claim or save receipt.</summary>
public sealed class FlowNativeActionPolicies : IHomeActionPolicySource
{
    public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
        appId == "flow" && actionId is "flow.file.create" or "flow.file.save"
            ? new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk.High, true, false, true)
            : null;
}
