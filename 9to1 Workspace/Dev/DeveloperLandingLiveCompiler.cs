#if HAVEN_OPERATION_LIVE
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using CakeOS.Cui.Compiler;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Dev;

/// <summary>Opt-in development build. Reviewed existing Build buttons with fixed, per-target property boundaries.</summary>
public static class DeveloperLandingLiveCompiler
{
    public const string ButtonId = "dev-heading-new";
    public const string OpenButtonId = "dev-heading-open";
    public const string SidebarProjectsButtonId = "dev-start-projects";
    private static readonly string[] HeadingProperties = ["Background", "Padding"];
    private static readonly string[] SidebarProperties = ["Padding"];
    private sealed record Target(string Id, bool AllowsBackground)
    {
        internal IReadOnlyList<string> Properties => AllowsBackground ? HeadingProperties : SidebarProperties;
    }
    private static readonly Target[] Targets = [new(ButtonId, true), new(OpenButtonId, true), new(SidebarProjectsButtonId, false)];
    public const int MaximumSourceChars = 256_000;
    private const string Source = DeveloperLandingCuiDocument.CompiledSourceName;

    public sealed record Result(bool Applicable, string? Background, Thickness? Padding, string Diagnostic, double CompileMs)
    {
        public string? DiagnosticId { get; init; }
    }

    public static string ReadBaseline()
    {
        using var input = typeof(DeveloperLandingLiveCompiler).Assembly
            .GetManifestResourceStream("OperationLive.DeveloperLanding.cui")
            ?? throw new InvalidOperationException("Live development baseline is unavailable.");
        using var reader = new StreamReader(input);
        return reader.ReadToEnd();
    }

    public sealed record Group(string Id, Result Outcome, int Line = 0, int Column = 0)
    {
        public bool AllowsBackground => Targets.Any(target => target.Id == Id && target.AllowsBackground);
    }
    public sealed record Batch(IReadOnlyList<Group> Groups, string? DocumentDiagnostic, int Line = 0, int Column = 0);

    public static Batch CompileIndependent(string baseline, string source)
    {
        if (source.Length > MaximumSourceChars) return new([], "LR001: source exceeds the development size limit.");
        try
        {
            var basis = Parse(baseline);
            var proposed = Parse(source);
            var normalized = new XDocument(proposed);
            var normalizedBasis = new XDocument(basis);
            foreach (var target in Targets)
            {
                var id = target.Id;
                var owned = Button(normalizedBasis, id);
                var updated = Button(normalized, id);
                if (owned is null || updated is null)
                    return new([], "LR002: cannot resolve the reviewed independent buttons by stable source ID.");
                foreach (var property in target.Properties)
                {
                    updated.Attribute(property)?.Remove();
                    owned.Attribute(property)?.Remove();
                }
            }
            if (!XNode.DeepEquals(normalizedBasis, normalized))
                return new([], "LR003: cannot isolate a structural or shared edit; the document's last valid version remains active.");

            var results = new List<Group>(Targets.Length);
            foreach (var target in Targets)
            {
                var id = target.Id;
                var original = Button(basis, id)!;
                var candidate = Button(proposed, id)!;
                if (target.Properties.All(property => original.Attribute(property)?.Value == candidate.Attribute(property)?.Value))
                {
                    // This exact group has the already-compiled embedded markup; this also
                    // clears any prior instance overrides when the author restores the baseline.
                    results.Add(new(id, new(true, null, null, "", 0)));
                    continue;
                }
                var unit = new XDocument(basis);
                var unitTarget = Button(unit, id)!;
                foreach (var property in target.Properties) unitTarget.SetAttributeValue(property, candidate.Attribute(property)?.Value);
                var outcome = Compile(baseline, unit.ToString(SaveOptions.DisableFormatting), target);
                var propertyName = outcome.DiagnosticId == "LR010" ? "Padding" :
                    outcome.Diagnostic.StartsWith("LR004", StringComparison.Ordinal) ? "Background" :
                    target.Properties.First(property => original.Attribute(property)?.Value != candidate.Attribute(property)?.Value);
                var location = (IXmlLineInfo?)candidate.Attribute(propertyName) ?? (IXmlLineInfo)candidate;
                results.Add(new(id, outcome, location.LineNumber, location.LinePosition));
            }
            return new(results, null);
        }
        catch (XmlException error)
        {
            return new([], $"LR006 {Source}:{error.LineNumber}:{error.LinePosition}: invalid CUI markup; component boundaries cannot be read.", error.LineNumber, error.LinePosition);
        }
        catch (InvalidOperationException)
        {
            return new([], "LR007: source contains a duplicate identity or its component boundaries cannot be resolved safely.");
        }
    }

    private static Result Compile(string baseline, string source, Target target)
    {
        var started = Stopwatch.GetTimestamp();
        Result Finish(bool applicable, string? value, string diagnostic, Thickness? padding = null) =>
            new(applicable, value, padding, diagnostic, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (source.Length > MaximumSourceChars) return Finish(false, null, "LR001: source exceeds the pilot size limit.");
        try
        {
            var original = Parse(baseline);
            var candidate = Parse(source);
            var a = Button(original, target.Id); var b = Button(candidate, target.Id);
            if (a is null || b is null) return Finish(false, null, "LR002: cannot resolve the same native button by its stable source ID.");
            var originalValue = target.AllowsBackground ? a.Attribute("Background")?.Value : null;
            var candidateValue = target.AllowsBackground ? b.Attribute("Background")?.Value : null;
            var originalPadding = a.Attribute("Padding")?.Value;
            var requestedPadding = b.Attribute("Padding")?.Value;
            foreach (var property in target.Properties)
            {
                a.Attribute(property)?.Remove();
                b.Attribute(property)?.Remove();
            }
            if (!XNode.DeepEquals(original, candidate))
                return Finish(false, null, "LR003: this revision changes properties outside the reviewed property boundary; no changes applied.");
            if (candidateValue != originalValue && (candidateValue is null || candidateValue.Length != 7
                || candidateValue[0] != '#' || !candidateValue.Skip(1).All(Uri.IsHexDigit)))
                return Finish(false, null, "LR004: Background must be an opaque #RRGGBB literal.");
            Thickness? padding = null;
            if (requestedPadding != originalPadding)
            {
                if (requestedPadding is null || !DeveloperCuiPropertyEditor.TryParsePadding(requestedPadding, out var literal))
                    return Finish(false, null, "LR010: Padding must be a finite non-negative thickness of at most 256 on each side.")
                        with { DiagnosticId = "LR010" };
                padding = literal;
            }

            var options = new CuiCompilerOptions(new(CuiRuntimeCompatibility.LanguageVersion,
                CuiRuntimeCompatibility.RuntimeAbiVersion, CuiControlRegistry.ComponentRegistryVersion));
            var compilation = new CuiCompiler().Compile(source, Source, options);
            if (!compilation.Succeeded || compilation.Output is null)
            {
                var error = compilation.Diagnostics.FirstOrDefault(item => item.Severity == CuiDiagnosticSeverity.Error);
                return Finish(false, null, error is null ? "LR005: compiler did not produce an applicable revision." : $"{error.Code}: compiler rejected this property group.");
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
        return XDocument.Load(reader, LoadOptions.SetLineInfo);
    }

    private static XElement? Button(XDocument source, string targetId) =>
        source.Descendants().SingleOrDefault(item => (string?)item.Attribute("id") == targetId && item.Name == "Button");
}
#endif
