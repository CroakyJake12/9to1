using Android.Content;
using Android.Net.Wifi;

namespace Haven.Android;

/// <summary>
/// Android Wi-Fi multicast is filtered by default; Mesh discovery announces and listens on a
/// private-LAN multicast group. Acquire one non-reference-counted MulticastLock only when Mesh
/// discovery is actually active, and retain it for this app process so trusted-peer rediscovery
/// keeps working while the client is running.
/// </summary>
internal static class AndroidMeshLanDiscovery
{
    private static readonly object Sync = new();
    private static WifiManager.MulticastLock? _multicastLock;

    public static void EnsureMulticastLock()
    {
        lock (Sync)
        {
            if (_multicastLock is not null)
                return;

            try
            {
                var context = global::Android.App.Application.Context;
                if (context.GetSystemService(Context.WifiService) is not WifiManager wifi)
                    return;
                var multicastLock = wifi.CreateMulticastLock("haven-mesh-discovery");
                if (multicastLock is null)
                    return;
                multicastLock.SetReferenceCounted(false);
                multicastLock.Acquire();
                _multicastLock = multicastLock;
            }
            catch (Exception exception)
            {
                AndroidRuntimeDiagnostics.Record(
                    exception,
                    "Acquiring Android Wi-Fi multicast access for Mesh discovery",
                    showDialog: false);
            }
        }
    }
}
