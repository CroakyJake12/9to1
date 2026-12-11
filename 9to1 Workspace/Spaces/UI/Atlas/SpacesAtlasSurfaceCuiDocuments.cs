using CakeOS.Cui;
using CakeOS.Cui.Language;

namespace HavenOS.Apps.Spaces.Atlas;

public static class SpacesAtlasSurfaceCuiDocuments
{
    public static CuiDocument LoadSubagents() => LoadResource("SpacesSubagents.cui");
    public static CuiDocument LoadSubagentDetail() => LoadResource("SpacesSubagentDetail.cui");
    // No SpacesAssumptions document: the canonical Assumptions Bank is the
    // per-task tab in SpaceTaskWidget (SpaceTaskWidgetPage.Assumptions.cs),
    // implemented 2026-12-10. A second bank surface would duplicate it.
    public static CuiDocument LoadWorkLog() => LoadResource("SpacesWorkLog.cui");
    public static CuiDocument LoadGeneratedFiles() => LoadResource("SpacesGeneratedFiles.cui");
    public static CuiDocument LoadExportRecovery() => LoadResource("SpacesExportRecovery.cui");
    public static CuiDocument LoadPresentWorking() => LoadResource("SpacesPresentWorking.cui");
    public static CuiDocument LoadCanvasWorking() => LoadResource("SpacesCanvasWorking.cui");

    private static CuiDocument LoadResource(string fileName)
    {
        var resourceName = $"HavenOS.Apps.Spaces.UI.Atlas.{fileName}";
        using var stream = typeof(SpacesAtlasSurfaceCuiDocuments).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The authored Spaces Atlas CUI resource '{resourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return new CuiRichParser().Parse(reader.ReadToEnd(), fileName);
    }
}
