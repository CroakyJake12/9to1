using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Stacks.NativeUI;

/// <summary>Builds the bounded CUI registry for the Stacks surface and registers the shared
/// canonical BrowserCanonicalIcons resolver compiled identically to Files. No private vector
/// implementation or global state is installed.</summary>
internal static class StackNativeIcons
{
    internal static CuiControlRegistry CreateRegistry()
    {
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry);
        return registry;
    }
}
