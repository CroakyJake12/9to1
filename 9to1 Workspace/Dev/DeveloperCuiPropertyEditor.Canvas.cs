using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.Apps.Dev;

public static partial class DeveloperCuiPropertyEditor
{
    private static bool IsCanvasPosition(string name) =>
        CuiControlRegistry.Default.TryGetProperty(name, out var descriptor) && descriptor.Name == "Position";

    private static bool CanDragCanvasChild(CuiDocument document, CuiComponent component, XElement target,
        IReadOnlyList<DeveloperCuiInspectableProperty> properties)
    {
        // Author only within the ordinary static scene, never a class, template, conditional
        // instance, computed position or property region. Verify both XML and semantic parent.
        if (target.Parent is not { } xmlParent || xmlParent.Name != "Container" ||
            document.Imports.Count != 0 || document.Styles.Count != 0 || document.Templates.Count != 0)
            return false;
        var parent = Descendants(document.Components).SingleOrDefault(parent => parent.Children.Contains(component));
        if (parent is null || !IsLiteralCanvas(parent)) return false;
        if (target.AncestorsAndSelf().Any(element => element.Name.Namespace != XNamespace.None ||
            element.Name.LocalName is not ("Cui" or "Page" or "Container" or "Text")) ||
            component.Condition is not null || component.IsDefinition || component.Repeat is not null ||
            component.PropertyRegion is not null || component.Classes.Count != 0) return false;

        var count = target.Attributes().Count(attribute => IsCanvasPosition(attribute.Name.LocalName));
        var semanticCount = component.Properties.Keys.Count(IsCanvasPosition);
        return count == 0 && semanticCount == 0 ||
            count == 1 && semanticCount == 1 && properties.Count(property => IsCanvasPosition(property.Name) && property.CanEdit) == 1;
    }

    private static bool IsRuntimeProperty(string name, string property) =>
        CuiControlRegistry.Default.TryGetProperty(name, out var descriptor) && descriptor.Name == property;

    private static DeveloperCuiInspectableProperty? CanvasDimension(
        IReadOnlyList<DeveloperCuiInspectableProperty> properties, string name) =>
        properties.SingleOrDefault(property => property.CanEdit && IsRuntimeProperty(property.Name, name));

    private static Avalonia.Size? ResolveCanvasResizeSize(CuiComponent component, XElement target,
        IReadOnlyList<DeveloperCuiInspectableProperty> properties)
    {
        if (target.Name != "Container" || !string.Equals(component.Type, "Container", StringComparison.OrdinalIgnoreCase) ||
            component.Properties.Keys.Any(name => IsRuntimeProperty(name, "MinWidth") || IsRuntimeProperty(name, "MaxWidth") ||
                IsRuntimeProperty(name, "MinHeight") || IsRuntimeProperty(name, "MaxHeight")))
            return null;
        var width = CanvasDimension(properties, "Width");
        var height = CanvasDimension(properties, "Height");
        if (width is null || height is null || !IsValidCanvasDimension(width.Value) || !IsValidCanvasDimension(height.Value))
            return null;
        return new(double.Parse(width.Value, CultureInfo.InvariantCulture), double.Parse(height.Value, CultureInfo.InvariantCulture));
    }

    /// <summary>Produce one draft containing both verified literal dimensions or return the
    /// original unchanged. Intermediate drafts have no publication, recovery or undo lifetime.</summary>
    public static DeveloperCuiPropertyChange ResizeCanvasChild(DeveloperCuiPropertyInspection inspection,
        string currentText, Avalonia.Size size, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Hash(currentText) != inspection.ContentSha256)
            return new(currentText, "The source changed. Select the current Canvas item before resizing it.");
        var width = FormattableString.Invariant($"{size.Width:0.###}");
        var height = FormattableString.Invariant($"{size.Height:0.###}");
        if (size.Width is < MinimumCanvasDimension or > MaximumCanvasDimension ||
            size.Height is < MinimumCanvasDimension or > MaximumCanvasDimension ||
            !IsValidCanvasDimension(width) || !IsValidCanvasDimension(height))
            return new(currentText, "Width and height must be finite and within the supported Canvas size range.");
        var fresh = Capture(inspection.RelativePath, currentText, inspection.AuthoredId, token);
        if (fresh.Inspection.CanvasResizeSize is not { } previousSize ||
            CanvasDimension(fresh.Inspection.Properties, "Width") is not { } widthProperty ||
            CanvasDimension(fresh.Inspection.Properties, "Height") is not { } heightProperty)
            return new(currentText, "Resize requires a uniquely named, explicitly sized Container inside a literal Canvas.");
        // Keep untouched axes byte-exact even if their authored number has more precision.
        if (size.Width == previousSize.Width) width = widthProperty.Value;
        if (size.Height == previousSize.Height) height = heightProperty.Value;
        var resized = Change(fresh.Inspection, currentText, widthProperty.Name, width, token);
        if (resized.Error is not null) return new(currentText, resized.Error);
        var intermediate = resized.Text == currentText
            ? fresh.Inspection : Inspect(inspection.RelativePath, resized.Text, inspection.AuthoredId, token);
        var completed = Change(intermediate, resized.Text, heightProperty.Name, height, token);
        if (completed.Error is not null) return new(currentText, completed.Error);
        if (completed.Text == currentText) return new(currentText);

        var preview = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, completed.Text, token);
        var selected = preview.Document is { } document ? Descendants(document.Components)
            .SingleOrDefault(node => node.AuthoredId == inspection.AuthoredId) : null;
        if (!preview.Succeeded || selected is null || !selected.TryGetLiteralAttribute(widthProperty.Name, out var compiledWidth) ||
            compiledWidth != width || !selected.TryGetLiteralAttribute(heightProperty.Name, out var compiledHeight) || compiledHeight != height)
            return new(currentText, "The static preview could not verify both exact sizes. The draft is unchanged.");
        return completed;
    }

    public static bool TryGetCanvasChildPosition(DeveloperCuiPropertyInspection inspection, out Avalonia.Point position)
    {
        position = CuiCanvasCoordinates.DefaultAnchor;
        if (!inspection.CanDragCanvasChild) return false;
        var property = inspection.Properties.SingleOrDefault(item => IsCanvasPosition(item.Name));
        return property is null || CuiCanvasCoordinates.TryParse(property.Value, out position);
    }

    public static DeveloperCuiPropertyChange MoveCanvasChild(DeveloperCuiPropertyInspection inspection,
        string currentText, Avalonia.Point delta, CancellationToken token = default) =>
        ChangeCanvasChildPosition(inspection, currentText, delta, relative: true, token);

    public static DeveloperCuiPropertyChange SetCanvasChildPosition(DeveloperCuiPropertyInspection inspection,
        string currentText, Avalonia.Point position, CancellationToken token = default) =>
        ChangeCanvasChildPosition(inspection, currentText, position, relative: false, token);

    private static DeveloperCuiPropertyChange ChangeCanvasChildPosition(DeveloperCuiPropertyInspection inspection,
        string currentText, Avalonia.Point point, bool relative, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Hash(currentText) != inspection.ContentSha256)
            return new(currentText, "The source changed. Select the current Canvas item before moving it.");
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            !relative && (point.X is < 0 or > 100 || point.Y is < 0 or > 100))
            return new(currentText, relative ? "The Canvas move is not a finite offset." : "Enter percentages from 0 to 100.");
        var fresh = Capture(inspection.RelativePath, currentText, inspection.AuthoredId, token);
        if (fresh.Element is not { } element || !TryGetCanvasChildPosition(fresh.Inspection, out var anchor))
            return new(currentText, "Only a uniquely named, literal direct Canvas item can be moved. Code-defined positions stay in source.");
        var property = fresh.Inspection.Properties.SingleOrDefault(item => IsCanvasPosition(item.Name));
        var x = relative ? Math.Clamp(anchor.X + point.X, 0, 100) : point.X;
        var y = relative ? Math.Clamp(anchor.Y + point.Y, 0, 100) : point.Y;
        if (x == anchor.X && y == anchor.Y) return new(currentText);
        var value = relative ? FormattableString.Invariant($"{x:0.###}, {y:0.###}")
            : FormattableString.Invariant($"{x:R}, {y:R}");
        string revised;
        if (property is not null)
        {
            var changed = Change(fresh.Inspection, currentText, property.Name, value, token);
            if (changed.Error is not null) return changed;
            revised = changed.Text;
        }
        else
        {
            var info = (IXmlLineInfo)element;
            int start;
            try { start = VerifyTagAnchor(currentText, info.LineNumber, info.LinePosition, "<" + element.Name.LocalName, token); }
            catch (NotSupportedException error) { return new(currentText, error.Message); }
            // Insert after the verified element name, leaving all attribute order, whitespace,
            // comments and quote spelling untouched. The generated coordinate contains no XML syntax.
            var insertion = " Position=\"" + value + "\"";
            if ((long)currentText.Length + insertion.Length > DeveloperCuiSourceAnalysis.MaximumAnalysisCharacters)
                return new(currentText, "The changed source would exceed the bounded designer limit.");
            revised = currentText.Insert(start + 1 + element.Name.LocalName.Length, insertion);
        }
        if (revised == currentText) return new(currentText);
        // This gesture belongs to the bounded static preview. Its normal admission rejects
        // scene-controlled syntax throughout the document, including styles, bindings and regions.
        var preview = DeveloperCuiDraftPreviewCompiler.Compile(inspection.RelativePath, revised, token);
        var selected = preview.Document is { } document ? Descendants(document.Components)
            .SingleOrDefault(node => node.AuthoredId == inspection.AuthoredId) : null;
        if (!preview.Succeeded || selected is null ||
            !selected.TryGetLiteralAttribute(property?.Name ?? "Position", out var compiled) || compiled != value)
            return new(currentText, "The static preview could not verify an exact Canvas position. The draft is unchanged.");
        return new(revised);
    }
}
