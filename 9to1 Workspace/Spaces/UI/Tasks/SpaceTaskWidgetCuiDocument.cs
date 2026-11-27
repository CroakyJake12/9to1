using CakeOS.Cui;

namespace HavenOS.Apps.Spaces.Tasks;

public static class SpaceTaskWidgetCuiDocument
{
    public static CuiDocument Load() =>
        HavenOS.Apps.Spaces.UI.SpacesCompiledCuiDocument.Load("UI/Tasks/SpaceTaskWidget.cui");
}
