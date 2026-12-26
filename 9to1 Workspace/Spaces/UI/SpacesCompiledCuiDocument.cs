using CakeOS.Cui;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Spaces.UI;

public static class SpacesCompiledCuiDocument
{
    private static readonly CuiEmbeddedViews Views = CuiRuntimeCompatibility.EmbeddedViews(typeof(SpacesCompiledCuiDocument));
    public static CuiDocument Load(string source) => Views.LoadStateful(source);
}
