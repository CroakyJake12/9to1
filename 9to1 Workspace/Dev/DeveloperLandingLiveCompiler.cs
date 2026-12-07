#if HAVEN_OPERATION_LIVE
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using CakeOS.Cui.Compiler;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Dev;

/// <summary>Opt-in development build. Only the existing Build button's Background and Padding literals can change.</summary>
public static class DeveloperLandingLiveCompiler
{
    public const string ButtonId = "dev-heading-new";
    public const int MaximumSourceChars = 256_000;
    private const string Source = DeveloperLandingCuiDocument.CompiledSourceName;

    public sealed record Result(bool Applicable, string? Background, Thickness? Padding, string Diagnostic, double CompileMs);

    public static string ReadBaseline()
    {
        using var input = typeof(DeveloperLandingLiveCompiler).Assembly
            .GetManifestResourceStream("OperationLive.DeveloperLanding.cui")
            ?? throw new InvalidOperationException("Live development baseline is unavailable.");
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }

    public static Result Compile(string baseline, string source)
    {
        var started = Stopwatch.GetTimestamp();
        Result Finish(bool applicable, string? value, string diagnostic, Thickness? padding = null) =>
            new(applicable, value, padding, diagnostic, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (source.Length > MaximumSourceChars) return Finish(false, null, "LR001: source exceeds the pilot size limit.");
        try
        {
            var original = Parse(baseline);
            var candidate = Parse(source);
            var a = Button(original); var b = Button(candidate);
            if (a is null || b is null) return Finish(false, null, "LR002: cannot resolve the same native button by its stable source ID.");
            var originalValue = a.Attribute("Background")?.Value;
            var candidateValue = b.Attribute("Background")?.Value;
            var originalPadding = a.Attribute("Padding")?.Value;
            var requestedPadding = b.Attribute("Padding")?.Value;
            a.Attribute("Background")?.Remove(); b.Attribute("Background")?.Remove();
            a.Attribute("Padding")?.Remove(); b.Attribute("Padding")?.Remove();
            if (!XNode.DeepEquals(original, candidate))
                return Finish(false, null, "LR003: this revision changes properties outside the supported Background and Padding; no changes applied.");
            if (candidateValue != originalValue && (candidateValue is null || candidateValue.Length != 7
                || candidateValue[0] != '#' || !candidateValue.Skip(1).All(Uri.IsHexDigit)))
                return Finish(false, null, "LR004: Background must be an opaque #RRGGBB literal.");
            Thickness? padding = null;
            if (requestedPadding != originalPadding)
            {
                if (requestedPadding is null || !DeveloperCuiPropertyEditor.TryParsePadding(requestedPadding, out var literal))
                    return Finish(false, null, "LR010: Padding must be a finite non-negative thickness of at most 256 on each side.");
                padding = literal;
            }

            var options = new CuiCompilerOptions(new(CuiRuntimeCompatibility.LanguageVersion,
                CuiRuntimeCompatibility.RuntimeAbiVersion, CuiControlRegistry.ComponentRegistryVersion));
            var compilation = new CuiCompiler().Compile(source, Source, options);
            if (!compilation.Succeeded || compilation.Output is null)
            {
                var error = compilation.Diagnostics.FirstOrDefault(item => item.Severity == CuiDiagnosticSeverity.Error);
                return Finish(false, null, error?.ToString() ?? "LR005: compiler did not produce an applicable revision.");
            }
            return Finish(true, candidateValue == originalValue ? null : candidateValue, "", padding);
        }
        catch (XmlException error)
        {
            return Finish(false, null, $"LR006 {Source}:{error.LineNumber}:{error.LinePosition}: invalid CUI markup.");
        }
        catch (InvalidOperationException)
        {
            return Finish(false, null, "LR007: source contains a duplicate component ID or cannot safely be compiled.");
        }
    }

    private static XDocument Parse(string source)
    {
        using var text = new StringReader(source);
        using var reader = XmlReader.Create(text, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = MaximumSourceChars });
        return XDocument.Load(reader);
    }

    private static XElement? Button(XDocument source) =>
        source.Descendants().SingleOrDefault(item => (string?)item.Attribute("id") == ButtonId && item.Name == "Button");
}
#endif
