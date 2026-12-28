using CakeOS.Cui;
using CakeOS.Cui.Language;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace CakeOS.Cui.Build;

/// <summary>
/// Build-time validation for projects that ship authored CUI as embedded/content resources without
/// importing the full CUI compiler pipeline. It applies the same canonical duplicate-control-ID and
/// canonical-icon-key guard as <see cref="CompileCuiSourcesTask"/>, so every app build fails at
/// compile time instead of crashing Haven at startup.
/// </summary>
public sealed class ValidateCuiMarkupTask : Microsoft.Build.Utilities.Task
{
    /// <summary>Declared .cui/.cui-theme/.cui-prefab project items to validate.</summary>
    [Required]
    public ITaskItem[] Sources { get; set; } = [];

    /// <summary>Owning project directory; relative item paths resolve from here.</summary>
    [Required]
    public string ProjectDirectory { get; set; } = "";

    /// <summary>Canonical interface icon catalogue TSV. When empty, only duplicate IDs are checked.</summary>
    public string IconKeysFile { get; set; } = "";

    public override bool Execute()
    {
        try
        {
            IReadOnlySet<string>? iconKeys = null;
            if (!string.IsNullOrWhiteSpace(IconKeysFile))
            {
                var cataloguePath = Path.GetFullPath(IconKeysFile.Replace('\\', Path.DirectorySeparatorChar));
                if (!File.Exists(cataloguePath))
                {
                    LogError(UnreadableIconCatalogueCode, cataloguePath, 1, 1,
                        $"Canonical CUI interface icon catalogue was not found at '{cataloguePath}'.");
                    return false;
                }
                try
                {
                    iconKeys = CuiMarkupValidation.LoadIconKeys(cataloguePath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    LogError(UnreadableIconCatalogueCode, cataloguePath, 1, 1,
                        $"Canonical CUI interface icon catalogue could not be read: {error.Message}");
                    return false;
                }
            }

            var root = Path.GetFullPath(ProjectDirectory);
            var seen = new HashSet<string>(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var item in Sources)
            {
                var path = Path.GetFullPath(item.ItemSpec.Replace('\\', Path.DirectorySeparatorChar), root);
                if (!seen.Add(path)) continue;
                if (!CuiProjectItems.IsCuiSourceFamily(path)) continue;
                // Donor mirrors and test fixture markup are not shipped product surfaces.
                if (IsExcludedFixture(path)) continue;
                if (!File.Exists(path))
                {
                    LogError("CUIB024", path, 1, 1, "Declared CUI source does not exist.");
                    continue;
                }

                var text = File.ReadAllText(path, System.Text.Encoding.UTF8).TrimStart('\uFEFF');
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                var parser = new CuiRichParser();
                var document = parser.Parse(text, relative);
                // This resource-only pipeline does not otherwise invoke CuiCompiler.
                // Forward ambiguous generated identities, invalid binding syntax,
                // variable sources and local state binding constraints.
                foreach (var diagnostic in parser.Diagnostics.Diagnostics)
                {
                    if (diagnostic.Severity != CuiDiagnosticSeverity.Error ||
                        diagnostic.Code is not ("CUI029" or "CUI031" or "CUI033" or "CUI034" or "CUI035" or
                            "CUI036" or "CUI037" or "CUI056" or "CUI059" or "CUI062")) continue;
                    Log.LogError("CUI", diagnostic.Code, null, path,
                        diagnostic.Span.Start.Line, diagnostic.Span.Start.Column,
                        diagnostic.Span.End.Line, diagnostic.Span.End.Column, diagnostic.Message);
                }
                foreach (var issue in CuiMarkupValidation.Validate(document, iconKeys))
                {
                    Log.LogError("CUI", issue.Code, null, path,
                        issue.Span.Start.Line, issue.Span.Start.Column,
                        issue.Span.End.Line, issue.Span.End.Column, issue.Message);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LogError("CUIB003", ProjectDirectory, 1, 1, error.Message);
        }
        return !Log.HasLoggedErrors;
    }

    private static bool IsExcludedFixture(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/DonorMirror/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/Tests/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/Fixtures/", StringComparison.OrdinalIgnoreCase);
    }

    private void LogError(string code, string path, int line, int column, string message) =>
        Log.LogError("CUI", code, null, path, line, column, line, column, message);

    private const string UnreadableIconCatalogueCode = CuiMarkupValidation.UnreadableIconCatalogueCode;
}
