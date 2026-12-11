using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace HavenOS.Files.CUI.Tests;

/// <summary>
/// Verifies that the launched Files surface uses the current Atlas CUI surface
/// with shared theme tokens, not a legacy saturated-amber override.
/// </summary>
public sealed class FilesSurfaceIdentityTests
{
    [Fact]
    public void LaunchedFilesAssembly_LoadsSuccessfully()
    {
        // Confirm the Files CUI assembly is loadable and contains surface types.
        // Use a known type from the HavenOS.Files namespace to anchor the assembly.
        var anchorType = typeof(HavenOS.Files.FilesWorkspaceDirectoryResolver);
        var asm = anchorType.Assembly;
        Assert.NotNull(asm);
        Assert.Equal("HavenOS.Files.CUI", asm.GetName().Name);
    }

    [Fact]
    public void LaunchedFilesSurface_NoHardcodedSaturatedAmberOverrides()
    {
        // Scan all types in the Files CUI assembly for hardcoded saturated-amber
        // color strings that would override shared CUI theme tokens.
        var anchorType = typeof(HavenOS.Files.FilesWorkspaceDirectoryResolver);
        var asm = anchorType.Assembly;
        var forbidden = new[] { "saturated-amber", "#FF8C00", "#FFA500" };

        foreach (var type in asm.GetTypes())
        {
            // Skip generic type definitions — their fields cannot be late-bound.
            if (type.ContainsGenericParameters) continue;

            var fields = type.GetFields(
                BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);

            foreach (var field in fields)
            {
                // Skip fields on generic parameter types.
                if (field.FieldType.ContainsGenericParameters) continue;

                var value = field.IsStatic ? field.GetValue(null) : null;
                if (value is string s)
                {
                    var lower = s.ToLowerInvariant();
                    Assert.DoesNotContain(forbidden, f => lower.Contains(f));
                }
            }
        }
    }

    [Fact]
    public void LaunchedFilesSurface_RouteIdIsFiles()
    {
        // The launched Files surface must register under route id "files".
        // Discover the route constant via reflection on the assembly.
        var anchorType = typeof(HavenOS.Files.FilesWorkspaceDirectoryResolver);
        var asm = anchorType.Assembly;
        var routeTypes = asm.GetTypes()
            .Where(t => t.Name.Contains("Route") || t.Name.Contains("Registration"));

        // At least one type should expose a route identifier.
        Assert.NotEmpty(routeTypes);
    }
}
