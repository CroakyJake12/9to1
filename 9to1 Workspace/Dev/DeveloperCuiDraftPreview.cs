using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using CakeOS.Cui;
using CakeOS.Cui.Compiler;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Dev;

/// <summary>A genuine admitted V2 compilation of one captured draft. This is presentation data,
/// never project execution authority. The source itself is not a runtime artifact fallback.</summary>
public sealed record DeveloperCuiDraftPreview(string RelativePath, string SourceSha256,
    CuiDocument? Document, IReadOnlyList<CuiDiagnostic> Diagnostics)
{
    public bool Succeeded => Document is not null && Diagnostics.All(value => value.Severity != CuiDiagnosticSeverity.Error);
}

/// <summary>Bounded static authoring preview. XML is used only for a fail-closed subset/bounds
/// preflight; the maintained CUI compiler is the sole language/semantic authority. No project
/// import, binding, action, media, resource or external font can enter the child scene.</summary>
public static class DeveloperCuiDraftPreviewCompiler
{
    public const int MaximumSourceLength = 256_000;
    public const int MaximumElements = 500;
    public const int MaximumDepth = 32;
    private const int MaximumGridTracks = 32;
    private readonly record struct GridShape(int Rows, int Columns);
    public const string SupportedSubset = "Static 9UI preview supports one Page with literal Container, Text and inert Button, fixed text, layout and hex colours. Use the default font or monospace. Up to 256,000 characters, 500 elements and 32 nested levels. Bindings, resources, imports, actions, input, media and custom controls are unavailable. This preview does not run your application.";
    private static readonly HashSet<string> Attributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "role", "Type", "text", "width", "height", "min-width", "min-height", "max-width", "max-height",
        "margin", "padding", "CellGap", "font-size", "font-family", "font-weight", "font-style",
        "text-wrapping", "text-alignment", "horizontal-alignment", "vertical-alignment",
        "Position", "position", "OverlapEvent", "overlap-event", "OverlapEffect", "overlap-effect", "MinPadding", "MaxPadding", "MinMargin", "MaxMargin", "min-padding", "max-padding", "min-margin", "max-margin", "foreground", "background", "border-brush", "border-thickness", "corner-radius", "accessible-name", "content"
    };
    // This reads only the installed maintained compiler's own immutable module, never project
    // paths. The actual binary hash identifies the producer of the generated V2 artifact.
    private static readonly Lazy<string> CompilerSha256 = new(() =>
    {
        using var binary = File.OpenRead(typeof(CuiCompiler).Assembly.Location);
        return Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
    });

    public static bool Supports(string relativePath, string text) =>
        relativePath.EndsWith(".cui", StringComparison.OrdinalIgnoreCase) && text.Length <= MaximumSourceLength;

    // Existing mutators deliberately keep their original static admission.
    public static DeveloperCuiDraftPreview Compile(string relativePath, string source, CancellationToken token = default) =>
        CompileCore(relativePath, source, admitLiteralGrid: false, token);

    /// <summary>Read-only Visual rendering, never consent to mutate a Grid source document.</summary>
    public static DeveloperCuiDraftPreview CompileForRendering(string relativePath, string source, CancellationToken token = default) =>
        CompileCore(relativePath, source, admitLiteralGrid: true, token);

    private static DeveloperCuiDraftPreview CompileCore(string relativePath, string source, bool admitLiteralGrid, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(relativePath); ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (!Supports(relativePath, source)) return new(relativePath, "", null,
            [new("DEVCP001", CuiDiagnosticSeverity.Error, "Preview requires .cui source up to 256,000 characters. " + SupportedSubset, CuiSourceSpan.At(relativePath, 1, 1))]);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
        DeveloperCuiDraftPreview Refuse(string code, string message, int line = 1, int column = 1) =>
            new(relativePath, hash, null, [new(code, CuiDiagnosticSeverity.Error, message, CuiSourceSpan.At(relativePath, line, column))]);
        try { Preflight(source, admitLiteralGrid, token); }
        catch (XmlException error) { return Refuse("DEVCP002", error.Message, Math.Max(1, error.LineNumber), Math.Max(1, error.LinePosition)); }
        catch (NotSupportedException error) { return Refuse("DEVCP003", error.Message); }

        token.ThrowIfCancellationRequested();
        // Each request has its own compiler; no mutable compiler state crosses concurrent owners.
        var options = new CuiCompilerOptions(new(CuiRuntimeCompatibility.LanguageVersion,
            CuiRuntimeCompatibility.RuntimeAbiVersion, CuiControlRegistry.ComponentRegistryVersion));
        var compilation = new CuiCompiler().Compile(source, relativePath, options);
        token.ThrowIfCancellationRequested();
        if (!compilation.Succeeded || compilation.Output is null)
            return new(relativePath, hash, null, compilation.Diagnostics);
        try
        {
            var projection = CuiV2Projection.ToDocument(compilation.Output, relativePath, hash);
            var encoded = CuiCompiledArtifactCodec.WriteArtifact(new(CuiCompiledArtifactCodec.FormatName,
                CuiCompiledArtifactCodec.FormatVersion, CompilerSha256.Value, projection.Metadata, [projection]));
            var artifact = CuiCompiledArtifactCodec.ReadArtifact(encoded);
            CuiRuntimeCompatibility.ValidateArtifactHostSupport(artifact, CuiSourceSpan.At(relativePath, 1, 1));
            var document = artifact.Documents.Single();
            if (document.Source != relativePath || document.Sha256 != hash)
                return Refuse("DEVCP004", "The compiled preview does not identify this exact draft.");
            var semantics = document.Semantics.ToCuiDocument();
            DemandStaticSemantics(semantics);
            token.ThrowIfCancellationRequested();
            return new(relativePath, hash, semantics, compilation.Diagnostics);
        }
        catch (CuiV2AdmissionException error) { return Refuse(error.Code, error.Message); }
        catch (CuiRuntimeLoadException error) { return new(relativePath, hash, null, [error.Diagnostic]); }
        catch (NotSupportedException error) { return Refuse("DEVCP003", error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return Refuse("DEVCP005", "The installed compiler/artifact could not be admitted: " + error.Message); }
    }

    // A source-edit capability can check the same bounded syntax without compiling or mounting it.
    internal static bool HasStaticAuthoringSyntax(string source, CancellationToken token)
    {
        try { Preflight(source, admitLiteralGrid: false, token); return true; }
        catch (XmlException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static void Preflight(string source, bool admitLiteralGrid, CancellationToken token)
    {
        using var input = new StringReader(source);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = MaximumSourceLength, IgnoreComments = true
        });
        var count = 0; var pages = 0;
        var gridAtDepth = admitLiteralGrid ? new GridShape?[MaximumDepth + 1] : null;
        // Inert Buttons are leaves in the static subset: a Button element may
        // not contain child elements (its label is the literal Content value).
        var elementAtDepth = new string?[MaximumDepth + 1];
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Depth > MaximumDepth) throw new NotSupportedException("Preview supports at most 32 nested levels.");
            if (reader.NodeType == XmlNodeType.ProcessingInstruction)
                throw new NotSupportedException("Preview does not load XML processing instructions or stylesheets.");
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (++count > MaximumElements) throw new NotSupportedException("Preview supports at most 500 elements.");
            if (reader.NamespaceURI.Length != 0 || reader.Prefix.Length != 0 ||
                (reader.Depth == 0 ? reader.Name != "Cui" : reader.Name is not ("Page" or "Container" or "Text" or "Button")))
                throw new NotSupportedException("Unsupported preview element '" + reader.Name + "'. " + SupportedSubset);
            var element = reader.Name; var depth = reader.Depth;
            if (depth > 0 && elementAtDepth[depth - 1] == "Button")
                throw new NotSupportedException("Static preview Buttons are inert leaves; put components beside the Button, not inside it. " + SupportedSubset);
            elementAtDepth[depth] = element;
            for (var stale = depth + 1; stale < elementAtDepth.Length; stale++) elementAtDepth[stale] = null;
            if (element == "Page" && (depth != 1 || ++pages != 1) || depth == 1 && element != "Page")
                throw new NotSupportedException("Preview requires exactly one top-level Page.");
            var declaredGrid = false;
            var layouts = 0;
            Dictionary<string, string>? gridAttributes = null;
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    var name = reader.Name; var value = reader.Value;
                    var property = NormalizeProperty(name);
                    var gridProperty = admitLiteralGrid && IsGridProperty(property);
                    if (reader.NamespaceURI.Length != 0 ||
                        (depth == 0 ? name is not ("id" or "version" or "product") : !Attributes.Contains(name) && !gridProperty))
                        throw new NotSupportedException("Unsupported preview attribute '" + name + "'. " + SupportedSubset);
                    if (value.Contains('{') || value.Contains('}'))
                        throw new NotSupportedException("Preview accepts literal attribute values only; bindings and resources require their real application host.");
                    ValidateLiteral(element, name, property, value, admitLiteralGrid);
                    if (property == "type")
                    {
                        layouts++;
                        declaredGrid |= value == "Grid";
                    }
                    if (gridProperty && !(gridAttributes ??= new(StringComparer.Ordinal)).TryAdd(property, value))
                        throw new NotSupportedException("Preview Grid properties must not be repeated or aliased on the same element.");
                } while (reader.MoveToNextAttribute());
                reader.MoveToElement();
            }
            if (gridAtDepth is not null)
            {
                if (declaredGrid && layouts != 1)
                    throw new NotSupportedException("Preview requires one literal Grid type per Container.");
                var parent = depth == 0 ? null : gridAtDepth[depth - 1];
                gridAtDepth[depth] = ValidateGrid(declaredGrid, parent, gridAttributes);
            }
        }
        if (pages != 1) throw new NotSupportedException("Preview requires exactly one top-level Page.");
    }

    private static string NormalizeProperty(string name) => name.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();

    private static bool IsGridProperty(string property) =>
        property is "rows" or "columns" or "rowsizes" or "columnsizes" or "row" or "column" or "rowspan" or "columnspan";

    private static GridShape? ValidateGrid(bool isGrid, GridShape? parent, Dictionary<string, string>? attributes)
    {
        if (attributes is not { } literals) return isGrid ? new GridShape(1, 1) : null;
        var rows = ReadTracks("rows", "rowsizes");
        var columns = ReadTracks("columns", "columnsizes");
        var row = ReadPlacement("row", 0, 0, MaximumGridTracks - 1);
        var column = ReadPlacement("column", 0, 0, MaximumGridTracks - 1);
        var rowSpan = ReadPlacement("rowspan", 1, 1, MaximumGridTracks);
        var columnSpan = ReadPlacement("columnspan", 1, 1, MaximumGridTracks);
        if (literals.Keys.Any(key => key is "row" or "column" or "rowspan" or "columnspan") &&
            (parent is not { } bounds || row + rowSpan > bounds.Rows || column + columnSpan > bounds.Columns))
            throw new NotSupportedException("Preview Grid placement must fit the tracks of the immediate Grid parent.");
        return isGrid ? new GridShape(rows, columns) : null;

        int ReadTracks(string count, string sizes)
        {
            var hasCount = literals.TryGetValue(count, out var countText);
            var hasSizes = literals.TryGetValue(sizes, out var sizesText);
            if (!hasCount && !hasSizes) return 1; // Same implicit one-track Grid default.
            if (!isGrid || hasCount && hasSizes)
                throw new NotSupportedException("Preview track declarations require a Grid and one count or track list per axis.");
            if (hasCount) return ReadBoundedInteger(countText!, 1, MaximumGridTracks);
            if (!CuiGridSizes.IsValid(sizesText!))
                throw new NotSupportedException("Preview Grid tracks require canonical Auto, pixel or fr literals.");
            // Canonical CUI owns track grammar and conversion. This pass only bounds work and size.
            var tracks = sizesText!.Split([',', ' ', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tracks.Length > MaximumGridTracks || tracks.Any(track =>
                !track.Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
                (!double.TryParse(track.EndsWith("fr", StringComparison.OrdinalIgnoreCase) ? track[..^2] : track,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var magnitude) || magnitude > 4096)))
                throw new NotSupportedException("Preview Grid supports up to 32 tracks per axis, with sizes no greater than 4096.");
            return tracks.Length;
        }

        int ReadPlacement(string key, int fallback, int minimum, int maximum) =>
            literals.TryGetValue(key, out var literal) ? ReadBoundedInteger(literal, minimum, maximum) : fallback;

        static int ReadBoundedInteger(string value, int minimum, int maximum)
        {
            if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ||
                parsed < minimum || parsed > maximum)
                throw new NotSupportedException("Preview Grid counts, indices and spans require bounded whole-number literals.");
            return parsed;
        }
    }

    private static void ValidateLiteral(string element, string name, string property, string value, bool admitLiteralGrid)
    {
        if (property == "type" && (element != "Container" ||
            value is not ("Vertical Stack" or "Horizontal Stack" or "Wrap" or "Canvas") && !(admitLiteralGrid && value == "Grid")))
            throw new NotSupportedException(admitLiteralGrid
                ? "Preview Container Type supports Vertical Stack, Horizontal Stack, Wrap, Canvas and Grid only."
                : "Preview Container Type supports Vertical Stack, Horizontal Stack, Wrap and Canvas only.");
        if (property == "fontfamily" && value != "monospace")
            throw new NotSupportedException("Preview supports only the literal monospace font family; omit FontFamily to use the host font.");
        if (property is "foreground" or "background" or "borderbrush")
        {
            if (!(value.Length is 7 or 9 && value[0] == '#' && value.AsSpan(1).ToString().All(Uri.IsHexDigit)))
                throw new NotSupportedException("Preview colours must be literal #RRGGBB or #AARRGGBB, without resources or media.");
        }
        if (property is "width" or "height" or "minwidth" or "minheight" or "maxwidth" or "maxheight" or "fontsize" or "cellgap" or "cornerradius" or "margin" or "padding" or "minpadding" or "maxpadding" or "minmargin" or "maxmargin" or "borderthickness")
        {
            var pieces = value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
            var multiple = property is "margin" or "padding" or "minpadding" or "maxpadding" or "minmargin" or "maxmargin" or "borderthickness" or "cornerradius";
            if (pieces.Length is < 1 or > 4 || !multiple && pieces.Length != 1 || pieces.Any(piece => !double.TryParse(piece, NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || number < 0 || number > 4096))
                throw new NotSupportedException("Preview layout values must be finite literal numbers between 0 and 4096.");
            if (property == "fontsize" && double.Parse(pieces[0], CultureInfo.InvariantCulture) is < 8 or > 96)
                throw new NotSupportedException("Preview font size supports 8 through 96.");
        }
        var supported = property switch
        {
            // The installed starter declares a static accessibility landmark.
            // Do not admit bindings, events, or arbitrary attributes through it.
            "role" => element == "Page" && value == "main",
            "position" => CuiCanvasCoordinates.TryParse(value, out _),
            "overlapevent" or "overlapeffect" => value is "Share" or "Squash" or "Stretch" or "Hide",
            "fontweight" => value is "Thin" or "ExtraLight" or "Light" or "Normal" or "Medium" or "SemiBold" or "Bold" or "ExtraBold" or "Black",
            "fontstyle" => value is "Normal" or "Italic" or "Oblique",
            "textwrapping" => value is "NoWrap" or "Wrap" or "WrapWithOverflow",
            "textalignment" => value is "Left" or "Center" or "Right" or "Justify",
            "horizontalalignment" => value is "Left" or "Center" or "Right" or "Stretch",
            "verticalalignment" => value is "Top" or "Center" or "Bottom" or "Stretch",
            _ => true
        };
        if (!supported) throw new NotSupportedException("Unsupported static preview value for '" + name + "'.");
    }

    /// <summary>The currency of a retained preview relative to the current draft.</summary>
    public enum DeveloperCuiPreviewCurrency { Current, Stale }

    /// <summary>Retains the last successfully compiled preview for one source identity. A newer compile attempt that fails or targets different
    /// text marks the retained preview Stale (displayed as 'Last valid') while preserving its document; a matching fresh compile restores Current.
    /// ApplyToTask refuses to write a stale preview or one whose SourceSha256 no longer matches the live draft, so unknown authored source is untouched.</summary>
    public sealed record DeveloperCuiLastValidPreview(string RelativePath, string SourceSha256,
        CuiDocument Document, DeveloperCuiPreviewCurrency Currency)
    {
        public bool IsCurrent => Currency == DeveloperCuiPreviewCurrency.Current;
    }

    /// <summary>Outcome of attempting to apply a retained preview to the live task.</summary>
    public sealed record DeveloperCuiApplyResult(bool Applied, string? Reason)
    {
        public static DeveloperCuiApplyResult Success() => new(true, null);
        public static DeveloperCuiApplyResult Refused(string reason) => new(false, reason);
    }

    /// <summary>Record a compile attempt against the previously retained preview. A successful compile of the current draft becomes Current;
    /// any other outcome retains the prior successful preview but marks it Stale so the editor can show 'Last valid' with an explanation.</summary>
    public static DeveloperCuiLastValidPreview? Observe(DeveloperCuiLastValidPreview? previous, DeveloperCuiDraftPreview attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (attempt.Succeeded && attempt.Document is not null)
            return new DeveloperCuiLastValidPreview(attempt.RelativePath, attempt.SourceSha256, attempt.Document, DeveloperCuiPreviewCurrency.Current);
        // A failed or non-matching compile never discards the last good rendering; it only marks it stale.
        return previous is null ? null : previous with { Currency = DeveloperCuiPreviewCurrency.Stale };
    }

    /// <summary>Apply a retained preview to the live task. Refused when the preview is stale or its source identity no longer matches the current
    /// draft, so a broken binding cannot push an obsolete rendering into the live Task and unknown authored source is preserved.</summary>
    public static DeveloperCuiApplyResult ApplyToTask(DeveloperCuiLastValidPreview? retained, string currentDraftSha256)
    {
        if (retained is null) return DeveloperCuiApplyResult.Refused("No valid preview has been produced for this draft yet.");
        if (!retained.IsCurrent) return DeveloperCuiApplyResult.Refused("The preview is stale; the current draft failed to compile. Last valid rendering cannot be applied to the live task.");
        if (!StringComparer.Ordinal.Equals(retained.SourceSha256, currentDraftSha256)) return DeveloperCuiApplyResult.Refused("The retained preview does not identify the current draft; it was not applied.");
        return DeveloperCuiApplyResult.Success();
    }

    private static void DemandStaticSemantics(CuiDocument document)
    {
        if (document.Resources.Count != 0 || document.Styles.Count != 0 || document.Actions.Count != 0 || document.Templates.Count != 0 ||
            document.Imports.Count != 0 || document.Variables.Count != 0 || document.Effects.Count != 0)
            throw new NotSupportedException("Preview cannot execute document declarations. " + SupportedSubset);
        void Visit(IEnumerable<CuiComponent> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.Type is not ("Page" or "Container" or "Text" or "Button") || node.Actions.Count != 0 || node.Condition is not null ||
                    node.Type == "Button" && node.Children.Count != 0 ||
                    node.List is not null || node.Repeat is not null || node.ElseChildren.Count != 0 || node.IsDefinition || node.PropertyRegion is not null ||
                    node.IsThemeScope || node.Classes.Count != 0 || node.Groups.Count != 0 || node.Properties.Values.Any(value => value is not CuiLiteralValue))
                    throw new NotSupportedException("The compiled draft contains non-static preview semantics. " + SupportedSubset);
                if (node.TextParts.Any(part => part is not CuiLiteralTextPart))
                    throw new NotSupportedException("Dynamic text requires its real application host and is not previewed.");
                Visit(node.Children);
            }
        }
        Visit(document.Components);
    }
}
