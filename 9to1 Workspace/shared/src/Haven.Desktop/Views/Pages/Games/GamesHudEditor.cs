using System.Globalization;
using System.Numerics;
using System.Text;
using Haven.Application.Games;

namespace Haven.Desktop.Views.Pages.Games;

internal sealed record GamesHudEditBaseline(
    GodotSceneNodeIdentity Identity, string SourceSha256, string Text, int AnchorIndex,
    double X, double Y, double Width, bool CanEditText, bool CanEditLayout,
    string? LayoutNotice, Vector2 ParentSize, bool AncestorLayoutSupported, Vector2? ResolvedSize = null,
    double Height = 0);

/// <summary>Pure HUD inspector editing against one exact scene snapshot. Text edits do
/// not rewrite layout. Coordinates are offsets from the selected corner; index 4 keeps
/// authored anchors and exposes the authored left/top offsets. Disk custody is external.</summary>
internal static class GamesHudEditor
{
    private static readonly HashSet<string> TextControlTypes = new(StringComparer.Ordinal)
    {
        "Label", "Button", "CheckBox", "CheckButton", "OptionButton", "MenuButton", "LinkButton",
        "LineEdit", "TextEdit", "CodeEdit", "RichTextLabel"
    };

    public static GamesHudEditBaseline Read(GodotSceneDocument doc, GodotSceneDocumentNode node,
        Vector2 parentSize, bool ancestorLayoutSupported, Vector2? resolvedSize = null)
    {
        var actual = CurrentNode(doc, node);
        var layout = actual.Control ?? throw new InvalidDataException("Select a Control node before editing HUD content.");
        if (!Finite(parentSize.X) || !Finite(parentSize.Y) || parentSize.X < 0 || parentSize.Y < 0)
            throw new InvalidDataException("The parent canvas must have finite non-negative dimensions.");
        if (resolvedSize is { } measured && (!Finite(measured.X) || !Finite(measured.Y) || measured.X < 0 || measured.Y < 0))
            throw new InvalidDataException("The engine-resolved Control size must have finite non-negative dimensions within the inspector bounds.");
        var editable = doc.IsEditable && actual.IsEditable;
        var textProperty = actual.Property("text");
        var textSupported = textProperty is null ? actual.Type is not null && TextControlTypes.Contains(actual.Type) :
            textProperty.IsEditable && textProperty.Kind == GodotSceneValueKind.String;
        var canLayout = editable && layout.IsSupported && ancestorLayoutSupported && parentSize.X > 0 && parentSize.Y > 0;
        var anchor = Corner(layout);
        var x = anchor is 1 or 3 ? -layout.OffsetRight : layout.OffsetLeft;
        var y = anchor is 2 or 3 ? -layout.OffsetBottom : layout.OffsetTop;
        var width = canLayout
            ? resolvedSize is { } resolved ? resolved.X : layout.ResolveRect(parentSize).Width
            : Math.Max(0, layout.Width ?? layout.OffsetRight - layout.OffsetLeft);
        var height = canLayout
            ? resolvedSize is { } resolvedHeight ? resolvedHeight.Y : layout.ResolveRect(parentSize).Height
            : Math.Max(0, layout.OffsetBottom - layout.OffsetTop);
        var notice = !editable ? actual.ReadOnlyReason ?? "This scene is read-only." :
            !ancestorLayoutSupported ? "An ancestor layout requires engine resolution. Text can still be edited." :
            !layout.IsSupported ? layout.Notice ?? "This Control's layout requires engine resolution. Text can still be edited." :
            parentSize.X <= 0 || parentSize.Y <= 0 ? "The parent canvas size is unknown. Text can still be edited." : null;
        return new(actual.Identity, doc.SourceSha256, layout.Text ?? "", anchor,
            DisplayNumber(x), DisplayNumber(y), DisplayNumber(width),
            editable && textSupported, canLayout, notice, parentSize, ancestorLayoutSupported, resolvedSize, DisplayNumber(height));
    }

    public static string Apply(GodotSceneDocument doc, GodotSceneDocumentNode node, GamesHudEditBaseline baseline,
        string currentText, int currentAnchorIndex, double currentX, double currentY, double currentWidth,
        double? currentHeight = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(currentText);
        var actual = CurrentNode(doc, node);
        if (baseline.Identity != actual.Identity || !string.Equals(baseline.SourceSha256, doc.SourceSha256, StringComparison.Ordinal))
            throw new InvalidDataException("The selected project, scene or source changed after HUD inspection. Refresh it before applying.");
        var canonical = Read(doc, actual, baseline.ParentSize, baseline.AncestorLayoutSupported, baseline.ResolvedSize);
        if (canonical != baseline)
            throw new InvalidDataException("The HUD inspector baseline no longer matches the authored node.");
        if (currentAnchorIndex is < 0 or > 4)
            throw new InvalidDataException("Choose a corner anchor or Keep authored anchors.");
        if (currentText.Length > GodotSceneDocument.MaximumSourceBytes)
            throw new InvalidDataException("The HUD text exceeds the supported scene size.");

        var textChanged = currentText != baseline.Text;
        var anchorsChanged = currentAnchorIndex != 4 && currentAnchorIndex != baseline.AnchorIndex;
        var xChanged = currentX != baseline.X;
        var yChanged = currentY != baseline.Y;
        var widthChanged = currentWidth != baseline.Width;
        var height = currentHeight ?? baseline.Height;
        var heightChanged = height != baseline.Height;
        var layoutChanged = anchorsChanged || xChanged || yChanged || widthChanged || heightChanged;
        if (!textChanged && !layoutChanged) return doc.SourceText;
        if (textChanged && !baseline.CanEditText)
            throw new InvalidDataException("This node's text property is read-only or unsupported.");
        if (layoutChanged && !baseline.CanEditLayout)
            throw new InvalidDataException(baseline.LayoutNotice ?? "This layout cannot safely be edited.");
        if (layoutChanged && (!Finite(currentX) || !Finite(currentY) || !double.IsFinite(currentWidth) || !double.IsFinite(height)))
            throw new InvalidDataException("HUD coordinates must be finite and within the inspector bounds.");
        // Large original resolved dimensions may be valid. Bound each axis only
        // when explicitly resized; text or position changes must not clamp it.
        if (widthChanged && (!Finite(currentWidth) || currentWidth < 0))
            throw new InvalidDataException("Use a finite non-negative width within the inspector bounds.");
        if (heightChanged && (!Finite(height) || height < 0))
            throw new InvalidDataException("Use a finite non-negative height within the inspector bounds.");

        var source = doc.SourceText;
        if (layoutChanged)
        {
            var layout = actual.Control!;
            var parent = baseline.ParentSize;
            var rect = layout.ResolveRect(parent);
            var effectiveAnchor = currentAnchorIndex == 4 ? baseline.AnchorIndex : currentAnchorIndex;
            var right = effectiveAnchor is 1 or 3;
            var bottom = effectiveAnchor is 2 or 3;
            var al = layout.AnchorLeft; var ar = layout.AnchorRight;
            var at = layout.AnchorTop; var ab = layout.AnchorBottom;
            var left = layout.OffsetLeft; var top = layout.OffsetTop;
            var rightOffset = layout.OffsetRight; var bottomOffset = layout.OffsetBottom;
            if (anchorsChanged)
            {
                al = ar = right ? 1 : 0; at = ab = bottom ? 1 : 0;
                // The engine includes intrinsic text/theme minimums that the source
                // rectangle alone cannot resolve. A reanchor keeps that actual size.
                var resolvedWidth = baseline.ResolvedSize is { } size ? size.X : rect.Width;
                var resolvedHeight = baseline.ResolvedSize is { } heightSize ? heightSize.Y : rect.Height;
                var width = widthChanged ? currentWidth : resolvedWidth;
                var targetHeight = heightChanged ? height : resolvedHeight;
                left = right ? -currentX - width : currentX;
                rightOffset = right ? -currentX : currentX + width;
                top = bottom ? -currentY - targetHeight : currentY;
                bottomOffset = bottom ? -currentY : currentY + targetHeight;
            }
            else
            {
                if (xChanged)
                {
                    var delta = (currentX - baseline.X) * (right ? -1 : 1);
                    left += delta; rightOffset += delta;
                }
                if (yChanged)
                {
                    var delta = (currentY - baseline.Y) * (bottom ? -1 : 1);
                    top += delta; bottomOffset += delta;
                }
                if (widthChanged)
                {
                    if (right) left = rightOffset + (ar - al) * parent.X - currentWidth;
                    else rightOffset = left + currentWidth - (ar - al) * parent.X;
                }
                if (heightChanged)
                {
                    if (bottom) top = bottomOffset + (ab - at) * parent.Y - height;
                    else bottomOffset = top + height - (ab - at) * parent.Y;
                }
            }
            if (widthChanged)
            {
                if (currentWidth < layout.MinimumSize.X)
                    throw new InvalidDataException("The requested width is below this Control's authored minimum size.");
                var available = right ? ar * parent.X + rightOffset : parent.X - (al * parent.X + left);
                available = Math.Clamp(available, 0, parent.X);
                if (currentWidth > available)
                    throw new InvalidDataException($"The requested width exceeds the available parent span ({available.ToString("0.###", CultureInfo.InvariantCulture)}).");
            }
            if (heightChanged)
            {
                if (height < layout.MinimumSize.Y)
                    throw new InvalidDataException("The requested height is below this Control's authored minimum size.");
                var available = bottom ? ab * parent.Y + bottomOffset : parent.Y - (at * parent.Y + top);
                available = Math.Clamp(available, 0, parent.Y);
                if (height > available)
                    throw new InvalidDataException($"The requested height exceeds the available parent span ({available.ToString("0.###", CultureInfo.InvariantCulture)}).");
            }
            if (new[] { al, ar, at, ab, left, rightOffset, top, bottomOffset }.Any(v => !Finite(v)))
                throw new InvalidDataException("The resulting HUD layout exceeds the finite inspector bounds.");
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            void Changed(string key, double before, double after) { if (before != after) values.Add(key, after); }
            Changed("anchor_left", layout.AnchorLeft, al); Changed("anchor_top", layout.AnchorTop, at);
            Changed("anchor_right", layout.AnchorRight, ar); Changed("anchor_bottom", layout.AnchorBottom, ab);
            Changed("offset_left", layout.OffsetLeft, left); Changed("offset_top", layout.OffsetTop, top);
            Changed("offset_right", layout.OffsetRight, rightOffset); Changed("offset_bottom", layout.OffsetBottom, bottomOffset);
            source = ReplaceNumericValues(doc, actual, values);
        }
        if (textChanged)
        {
            var updated = source == doc.SourceText ? doc : GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, source);
            source = updated.SetControlText(source, actual.Identity, currentText);
        }
        return source;
    }

    private static GodotSceneDocumentNode CurrentNode(GodotSceneDocument doc, GodotSceneDocumentNode node)
    {
        ArgumentNullException.ThrowIfNull(doc); ArgumentNullException.ThrowIfNull(node);
        if (node.Identity.ProjectRoot != doc.ProjectRoot || node.Identity.SceneRelativePath != doc.SceneRelativePath)
            throw new InvalidDataException("This HUD selection belongs to another project or scene.");
        return doc.GetNode(node.NodePath);
    }

    private static int Corner(GodotControlLayout layout)
    {
        if (layout.AnchorLeft != layout.AnchorRight || layout.AnchorTop != layout.AnchorBottom ||
            layout.AnchorLeft is not (0 or 1) || layout.AnchorTop is not (0 or 1)) return 4;
        return (layout.AnchorTop == 1 ? 2 : 0) + (layout.AnchorLeft == 1 ? 1 : 0);
    }
    private static bool Finite(double value) => double.IsFinite(value) && Math.Abs(value) <= GodotSceneDocument.MaximumAbsoluteValue;
    // NumericUpDown stores decimal. Compare against the exact values it can display,
    // so a binary rounding remainder is never mistaken for an explicit layout edit.
    // Source calculations continue to use the document's original doubles.
    private static double DisplayNumber(double value) => (double)(decimal)value;

    private static string ReplaceNumericValues(GodotSceneDocument doc, GodotSceneDocumentNode node,
        IReadOnlyDictionary<string, double> values)
    {
        if (values.Count == 0) return doc.SourceText;
        var replacements = new List<(int Start, int Length, string Text)>();
        var added = new List<string>();
        foreach (var (name, value) in values)
        {
            var literal = value == 0 ? "0" : value.ToString("R", CultureInfo.InvariantCulture);
            if (node.Property(name) is { } property)
            {
                // The application's typed writer is the authority for existing values;
                // retain its admission checks while editing only the selected numeric span.
                _ = doc.EditProperty(doc.SourceText, node.Identity, name, literal);
                replacements.Add((property.ValueSpan.Start, property.ValueSpan.Length, literal));
            }
            else added.Add(name + " = " + literal);
        }
        if (added.Count > 0)
        {
            var source = doc.SourceText; var line = 1; var start = 0;
            while (line < node.Declaration.SourceLine && start < source.Length)
            {
                while (start < source.Length && source[start] is not ('\r' or '\n')) start++;
                if (start < source.Length && source[start++] == '\r' && start < source.Length && source[start] == '\n') start++;
                line++;
            }
            if (line != node.Declaration.SourceLine || !source[start..].TrimStart().StartsWith("[node", StringComparison.Ordinal))
                throw new InvalidDataException("The inspected node header is no longer available for this edit.");
            var end = start;
            while (end < source.Length && source[end] is not ('\r' or '\n')) end++;
            var contentEnd = end;
            if (end < source.Length && source[end++] == '\r' && end < source.Length && source[end] == '\n') end++;
            var ending = source[contentEnd..end];
            var newline = ending.Length > 0 ? ending : source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            replacements.Add((end, 0, (ending.Length == 0 ? newline : "") + string.Join(newline, added) + newline));
        }
        var builder = new StringBuilder(doc.SourceText);
        foreach (var edit in replacements.OrderByDescending(e => e.Start)) builder.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);
        var result = builder.ToString();
        // Reparse before returning: source bounds, declaration identity and supported
        // layout remain authoritative even when a missing built-in value was inserted.
        var updated = GodotSceneDocument.Parse(doc.ProjectRoot, doc.SceneRelativePath, result);
        if (!updated.IsEditable || updated.GetNode(node.NodePath).Control?.IsSupported != true)
            throw new InvalidDataException("The proposed HUD layout could not be represented safely. The original source was preserved.");
        return result;
    }
}
