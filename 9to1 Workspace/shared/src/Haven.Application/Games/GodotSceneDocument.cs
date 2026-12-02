using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Haven.Application.Games;

public sealed record GodotSceneNodeIdentity(string ProjectRoot, string SceneRelativePath, string NodePath);
public readonly record struct GodotSceneTextSpan(int Start, int Length)
{
    public int End => checked(Start + Length);
}
public enum GodotSceneValueKind { Unsupported, Number, Boolean, String, Vector2, Vector3, Transform2D, Transform3D, Color }
public enum GodotSceneTransformKind { None, Spatial3D, Canvas2D, Control, Unsupported }
public enum GodotPrimitiveMeshKind { Box, Sphere, Capsule, Cylinder, Plane, Quad }

public sealed record GodotSceneDocumentProperty(string Name, string RawValue, GodotSceneTextSpan ValueSpan,
    int SourceLine, GodotSceneValueKind Kind, bool IsEditable, string? ReadOnlyReason,
    double? Number, bool? Boolean, string? Text, IReadOnlyList<double> Components);

public sealed record GodotPrimitiveMesh(GodotPrimitiveMeshKind Kind, string ResourceId, Vector3 Size,
    Vector3 CenterOffset, double Radius, double TopRadius, double BottomRadius, double Height, int PlaneOrientation);
public readonly record struct GodotControlRect(double X, double Y, double Width, double Height);
public sealed record GodotControlLayout(string? Text, double AnchorLeft, double AnchorTop,
    double AnchorRight, double AnchorBottom, double OffsetLeft, double OffsetTop,
    double OffsetRight, double OffsetBottom, Vector2 MinimumSize, bool IsSupported, string? Notice,
    int GrowHorizontal = 1, int GrowVertical = 1)
{
    public double? Width => AnchorLeft == AnchorRight ? OffsetRight - OffsetLeft : null;
    public GodotControlRect ResolveRect(Vector2 parentSize)
    {
        if (!IsSupported || !float.IsFinite(parentSize.X) || !float.IsFinite(parentSize.Y)
            || parentSize.X < 0 || parentSize.Y < 0)
            throw new InvalidOperationException(Notice ?? "A finite parent size is required for this Control layout.");
        var left = AnchorLeft * parentSize.X + OffsetLeft;
        var top = AnchorTop * parentSize.Y + OffsetTop;
        var width = AnchorRight * parentSize.X + OffsetRight - left;
        var height = AnchorBottom * parentSize.Y + OffsetBottom - top;
        var extraX = Math.Max(0, MinimumSize.X - width); var extraY = Math.Max(0, MinimumSize.Y - height);
        left -= GrowHorizontal == 0 ? extraX : GrowHorizontal == 2 ? extraX / 2 : 0;
        top -= GrowVertical == 0 ? extraY : GrowVertical == 2 ? extraY / 2 : 0;
        return new(left, top, width + extraX, height + extraY);
    }
}

public sealed record GodotSceneDocumentNode
{
    public required GodotSceneNodeIdentity Identity { get; init; }
    public required GodotSceneNode Declaration { get; init; }
    public required IReadOnlyList<GodotSceneDocumentProperty> Properties { get; init; }
    public required GodotSceneTransformKind TransformKind { get; init; }
    /// <summary>Row-vector matrix: rows 1–3 are Godot's basis X/Y/Z axes and row 4 is its origin.
    /// For an applicable spatial parent, world = local * parentWorld. TopLevel skips that parent.
    /// 3D is +X right, +Y up, -Z forward; native 2D uses +Y down.</summary>
    public required Matrix4x4 LocalTransform { get; init; }
    public required Vector3 Position { get; init; }
    public Vector3? RotationDegrees { get; init; }
    public Vector3? Scale { get; init; }
    public required bool HasSupportedTransform { get; init; }
    public required bool TopLevel { get; init; }
    public string? TransformNotice { get; init; }
    public GodotControlLayout? Control { get; init; }
    public GodotPrimitiveMesh? Mesh { get; init; }
    public required bool IsEditable { get; init; }
    public string? ReadOnlyReason { get; init; }
    public string NodePath => Identity.NodePath;
    public string Name => Declaration.Name;
    public string? Type => Declaration.Type;
    public string? Parent => Declaration.Parent;
    public string? ScriptPath => Declaration.ScriptPath;
    public GodotSceneDocumentProperty? Property(string name) => Properties.FirstOrDefault(p => p.Name == name);
}

/// <summary>A bounded, non-executing view of the original TSCN text. Edits replace selected
/// value spans or insert explicitly requested built-in properties; no scene conversion occurs.
/// Unknown values and every untouched byte-equivalent UTF-16 span remain verbatim.
/// Disk publication belongs to IGodotProjectWorkspace.SaveAsync and its baseline SHA-256 check.</summary>
public sealed partial class GodotSceneDocument
{
    public const int MaximumSourceBytes = 2 * 1024 * 1024;
    public const int MaximumProperties = 32768;
    public const double MaximumAbsoluteValue = 1_000_000_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Line(int Start, int ContentEnd, int End, int Number);
    private sealed class Section(string kind, Dictionary<string, string> attributes, Line header)
    {
        internal string Kind { get; } = kind;
        internal Dictionary<string, string> Attributes { get; } = attributes;
        internal Line Header { get; } = header;
        internal List<GodotSceneDocumentProperty> Properties { get; } = [];
    }
    private readonly Dictionary<string, Section> _nodeSections;
    private readonly IReadOnlyList<Section> _sections;
    public string ProjectRoot { get; }
    public string SceneRelativePath { get; }
    public string SourceText { get; }
    /// <summary>Hash of this exact editor text encoded as UTF-8; the workspace separately owns the disk/BOM hash.</summary>
    public string SourceSha256 { get; }
    public IReadOnlyList<GodotSceneDocumentNode> Nodes { get; }
    public IReadOnlyList<string> Warnings { get; }
    public bool IsEditable { get; }

    private GodotSceneDocument(string root, string relative, string text, List<Section> sections,
        GodotSceneOutlineResult outline, List<string> warnings, bool editable)
    {
        ProjectRoot = root; SceneRelativePath = relative; SourceText = text;
        _sections = sections.AsReadOnly();
        SourceSha256 = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text))).ToLowerInvariant();
        _nodeSections = new(StringComparer.Ordinal);
        var subresources = sections.Where(s => s.Kind == "sub_resource" && s.Attributes.ContainsKey("id"))
            .Select(s => (Id: ScalarId(s.Attributes["id"]), Section: s)).Where(x => x.Id is not null)
            .GroupBy(x => x.Id!, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Section, StringComparer.Ordinal);
        var byLine = sections.Where(s => s.Kind == "node").ToDictionary(s => s.Header.Number);
        var nodes = new List<GodotSceneDocumentNode>();
        foreach (var declaration in outline.Nodes)
        {
            if (!byLine.TryGetValue(declaration.SourceLine, out var section)) { editable = false; continue; }
            if (!_nodeSections.TryAdd(declaration.NodePath, section)) { editable = false; continue; }
            nodes.Add(BuildNode(declaration, section, subresources, editable));
        }
        if (nodes.Count == 0 || nodes[0].Parent is not null || nodes.Count(n => n.Parent is null) != 1)
        { warnings.Add("A scene must have exactly one declared root node; edits are disabled."); editable = false; }
        var paths = nodes.Select(n => n.NodePath).ToHashSet(StringComparer.Ordinal);
        if (nodes.Any(n => n.Parent is { } parent && !paths.Contains(parent)))
            warnings.Add("Some parents belong to unexpanded inherited/instanced scenes; those transforms need engine resolution.");
        IsEditable = editable;
        Nodes = nodes.Select(n => n with
        {
            IsEditable = editable && n.IsEditable,
            ReadOnlyReason = !editable ? "The scene structure is malformed, ambiguous or beyond the supported limits." : n.ReadOnlyReason
        }).ToArray();
        Warnings = warnings.Distinct(StringComparer.Ordinal).Take(64).ToArray();
    }

    public static GodotSceneDocument Parse(string projectRoot, string sceneRelativePath, string sourceText)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        if (string.IsNullOrWhiteSpace(projectRoot) || !Path.IsPathFullyQualified(projectRoot) || projectRoot.Contains('\0'))
            throw new InvalidDataException("A fully qualified project identity is required.");
        if (string.IsNullOrWhiteSpace(sceneRelativePath) || GodotDiagnostics.SafeProjectRelativePath(sceneRelativePath) != sceneRelativePath
            || !sceneRelativePath.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a project-relative .tscn scene.");
        if (sourceText.Length > MaximumSourceBytes || sourceText.Contains('\0') || Utf8.GetByteCount(sourceText) > MaximumSourceBytes)
            throw new InvalidDataException("The scene exceeds the bounded UTF-8 source limit or is not text.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        if (OperatingSystem.IsWindows()) root = root.ToUpperInvariant();
        var outline = GodotSceneOutline.Parse(sourceText, sceneRelativePath);
        var warnings = outline.Warnings.ToList();
        var editable = !outline.Truncated;
        var lines = Lines(sourceText);
        var sections = new List<Section>();
        Section? current = null;
        var properties = 0;
        var initialized = false;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var raw = sourceText[line.Start..line.ContentEnd];
            var trimmed = raw.Trim().TrimStart('\ufeff');
            if (trimmed.Length == 0 || trimmed.StartsWith(';')) continue;
            if (trimmed.StartsWith('['))
            {
                current = null;
                if (!TryHeader(trimmed, out var kind, out var attributes))
                { warnings.Add($"Line {line.Number}: malformed section header; edits are disabled."); editable = false; continue; }
                if (!initialized)
                {
                    initialized = true;
                    if (kind != "gd_scene" || !attributes.TryGetValue("format", out var format) || format is not ("2" or "3")) editable = false;
                }
                else if (kind == "gd_scene") editable = false;
                if (kind is not ("gd_scene" or "node" or "ext_resource" or "sub_resource" or "connection" or "editable"))
                { editable = false; warnings.Add($"Line {line.Number}: unsupported section {kind}; edits are disabled."); }
                current = new(kind, attributes, line); sections.Add(current);
                continue;
            }
            if (!initialized || current is null)
            { editable = false; warnings.Add($"Line {line.Number}: entry outside a valid section."); continue; }
            var equals = raw.IndexOf('=');
            if (equals <= 0 || !ValidPropertyName(raw[..equals].Trim()))
            { editable = false; warnings.Add($"Line {line.Number}: unsupported property declaration; edits are disabled."); continue; }
            if (++properties > MaximumProperties)
            { editable = false; warnings.Add("The property limit was exceeded; edits are disabled."); break; }
            var name = raw[..equals].Trim();
            var start = line.Start + equals + 1;
            while (start < line.ContentEnd && char.IsWhiteSpace(sourceText[start])) start++;
            var state = new ValueScan();
            var lastEnd = start;
            var firstIndex = index;
            do
            {
                var part = lines[index];
                var from = index == firstIndex ? start : part.Start;
                state.Scan(sourceText, from, part.ContentEnd, ref lastEnd);
                if (state.Complete || state.Invalid) break;
                if (++index >= lines.Count) break;
            } while (true);
            if (!state.Complete || state.Invalid || lastEnd == start)
            { editable = false; warnings.Add($"Line {line.Number}: unfinished or mismatched property value; edits are disabled."); }
            var span = new GodotSceneTextSpan(start, Math.Max(0, lastEnd - start));
            var value = sourceText.Substring(span.Start, span.Length);
            current.Properties.Add(ParseProperty(name, value, span, line.Number, index != firstIndex));
        }
        if (!initialized || sections.Count(s => s.Kind == "node") != outline.Nodes.Count
            || outline.Nodes.Select(n => n.NodePath).Distinct(StringComparer.Ordinal).Count() != outline.Nodes.Count)
            editable = false;
        return new(root, sceneRelativePath, sourceText, sections, outline, warnings, editable);
    }

    public GodotSceneDocumentNode GetNode(string nodePath) => Nodes.FirstOrDefault(n => n.NodePath == nodePath)
        ?? throw new InvalidDataException("The selected node is not declared in this scene.");

    public string EditProperty(string currentSourceText, GodotSceneNodeIdentity identity, string propertyName, string newLiteral)
    {
        ArgumentNullException.ThrowIfNull(newLiteral);
        var node = DemandCurrent(currentSourceText, identity);
        var property = node.Property(propertyName) ?? throw new InvalidDataException("Only an existing exported/node property can be edited here.");
        if (!property.IsEditable) throw new InvalidDataException(property.ReadOnlyReason ?? "This property is read-only.");
        var replacement = ParseProperty(propertyName, newLiteral, default, 0, newLiteral.Contains('\n') || newLiteral.Contains('\r'));
        if (!replacement.IsEditable || replacement.Kind != property.Kind)
            throw new InvalidDataException("Use a finite literal of the existing property's type; expressions and multiline edits are unsupported.");
        return Replace(currentSourceText, [(property.ValueSpan, newLiteral)]);
    }

    private GodotSceneDocumentNode DemandCurrent(string currentSourceText, GodotSceneNodeIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (!string.Equals(currentSourceText, SourceText, StringComparison.Ordinal))
            throw new IOException("The scene source changed after inspection. Refresh the selected node before applying this edit.");
        if (identity.ProjectRoot != ProjectRoot || identity.SceneRelativePath != SceneRelativePath)
            throw new InvalidDataException("This selection belongs to another project or scene.");
        var node = GetNode(identity.NodePath);
        if (!IsEditable || !node.IsEditable) throw new InvalidDataException(node.ReadOnlyReason ?? "This scene cannot safely be edited.");
        return node;
    }

    private string SetKnownProperties(string current, GodotSceneNodeIdentity identity, IReadOnlyList<(string Name, string Literal)> values)
    {
        var node = DemandCurrent(current, identity);
        List<(GodotSceneTextSpan Span, string Text)> edits = [];
        var added = new List<string>();
        foreach (var (name, literal) in values)
        {
            var parsed = ParseProperty(name, literal, default, 0, false);
            if (!parsed.IsEditable) throw new InvalidDataException("A finite, supported property literal is required.");
            if (node.Property(name) is { } existing)
            {
                if (!existing.IsEditable || existing.Kind != parsed.Kind)
                    throw new InvalidDataException(existing.ReadOnlyReason ?? $"The existing {name} value has an unsupported type.");
                if (existing.RawValue != literal) edits.Add((existing.ValueSpan, literal));
            }
            else added.Add(name + " = " + literal);
        }
        if (added.Count > 0)
        {
            var header = _nodeSections[node.NodePath].Header;
            var ending = SourceText[header.ContentEnd..header.End];
            var newline = ending.Length > 0 ? ending : PreferredNewline();
            var text = ending.Length > 0 ? string.Join(newline, added) + newline : newline + string.Join(newline, added);
            edits.Add((new(header.End, 0), text));
        }
        return Replace(current, edits);
    }

    private static string Replace(string current, IReadOnlyList<(GodotSceneTextSpan Span, string Text)> edits)
    {
        var result = new StringBuilder(current);
        foreach (var edit in edits.OrderByDescending(e => e.Span.Start)) result.Remove(edit.Span.Start, edit.Span.Length).Insert(edit.Span.Start, edit.Text);
        var text = result.ToString();
        if (text.Length > MaximumSourceBytes || Utf8.GetByteCount(text) > MaximumSourceBytes)
            throw new InvalidDataException("The edited scene exceeds the source limit; no source was changed.");
        return text;
    }

    private static List<Line> Lines(string text)
    {
        List<Line> result = []; var start = 0; var number = 1;
        while (start < text.Length)
        {
            var end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
            var next = end;
            if (next < text.Length && text[next++] == '\r' && next < text.Length && text[next] == '\n') next++;
            result.Add(new(start, end, next, number++)); start = next;
        }
        return result;
    }

    private string PreferredNewline()
    {
        var line = Lines(SourceText).FirstOrDefault(l => l.End > l.ContentEnd);
        return line is null ? "\n" : SourceText[line.ContentEnd..line.End];
    }
}
