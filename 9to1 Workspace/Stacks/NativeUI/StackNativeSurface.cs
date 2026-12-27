using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Stacks.NativeUI;

public static class StackNativeSurface
{
    public static CuiNativeScene CreateScene(StackCuiWorkspace workspace, ICuiSceneReadiness originalHomeReadiness)
        => CreateScene(workspace, originalHomeReadiness, StackCuiWorkspace.LoadDocument());

    internal static CuiNativeScene CreateScene(StackCuiWorkspace workspace, ICuiSceneReadiness originalHomeReadiness, CuiDocument document)
    {
        ArgumentNullException.ThrowIfNull(workspace); ArgumentNullException.ThrowIfNull(originalHomeReadiness);
        return new("stacks", "Stacks", "Dev", document, workspace, workspace, originalHomeReadiness)
        { IsPublicationCurrent = () => workspace.CanPublishOriginal, ControlRegistry = StackNativeIcons.CreateRegistry() };
    }
    public static int RunSetupRequired(string[] arguments)
    {
        var bindings = new CuiViewModel();
        return CuiNativeHost.Run(new("stacks", "Stacks", "Dev", StackCuiWorkspace.LoadDocument(), bindings, bindings, new RequiredHome())
        { ControlRegistry = StackNativeIcons.CreateRegistry() }, arguments);
    }
    private sealed class RequiredHome : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Unavailable, "StacksOriginalHomeProjectUnavailable",
                "Open Stacks from Home to connect your authorised source projects. Existing projects are preserved."));
        }
    }
}
