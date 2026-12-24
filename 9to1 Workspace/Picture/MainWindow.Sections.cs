using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace HavenOS.Images;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, Control> _mountedControls = new(StringComparer.Ordinal);
    private bool _blurSectionOpen;
    private bool _imageSizeSectionOpen;
    private bool _canvasSizeSectionOpen;
    private bool _colorSectionOpen;
    private bool _exportSectionOpen;
    private bool _layersSectionOpen;
    private bool _historySectionOpen;

    private void PrepareInspectorSectionsForMount()
    {
        // Keep section bodies mounted during initial ShowAsync so eager Find<T>
        // lookups and event wiring succeed before CuiContainerControl removes
        // hidden cells from Layout.Children.
        _blurSectionOpen = true;
        _imageSizeSectionOpen = true;
        _canvasSizeSectionOpen = true;
        _colorSectionOpen = true;
        _exportSectionOpen = true;
        _layersSectionOpen = true;
        _historySectionOpen = true;
        _layout.Set("SelectedIsRotation", true);
        PublishInspectorSectionBindings();
    }

    private void CollapseInspectorSectionsAfterMount()
    {
        _mountedControls.Clear();
        foreach (var control in this.GetLogicalDescendants().OfType<Control>())
        {
            if (!string.IsNullOrEmpty(control.Name))
                _mountedControls.TryAdd(control.Name, control);
        }

        _blurSectionOpen = false;
        _imageSizeSectionOpen = false;
        _canvasSizeSectionOpen = false;
        _colorSectionOpen = false;
        _exportSectionOpen = false;
        _layersSectionOpen = false;
        _historySectionOpen = false;
        _layout.Set("SelectedIsRotation", false);
        PublishInspectorSectionBindings();
    }

    private bool TryToggleInspectorSection(string command)
    {
        switch (command)
        {
            case "9to1.Picture.ToggleBlurSection": _blurSectionOpen = !_blurSectionOpen; break;
            case "9to1.Picture.ToggleImageSizeSection": _imageSizeSectionOpen = !_imageSizeSectionOpen; break;
            case "9to1.Picture.ToggleCanvasSizeSection": _canvasSizeSectionOpen = !_canvasSizeSectionOpen; break;
            case "9to1.Picture.ToggleColorSection": _colorSectionOpen = !_colorSectionOpen; break;
            case "9to1.Picture.ToggleExportSection": _exportSectionOpen = !_exportSectionOpen; break;
            case "9to1.Picture.ToggleLayersSection": _layersSectionOpen = !_layersSectionOpen; break;
            case "9to1.Picture.ToggleHistorySection": _historySectionOpen = !_historySectionOpen; break;
            default: return false;
        }

        PublishInspectorSectionBindings();
        return true;
    }

    private void PublishInspectorSectionBindings()
    {
        _layout.Set("BlurSectionOpen", _blurSectionOpen);
        _layout.Set("BlurSectionLabel", (_blurSectionOpen ? "▾ " : "› ") + "Blur rectangle");
        _layout.Set("ImageSizeSectionOpen", _imageSizeSectionOpen);
        _layout.Set("ImageSizeSectionLabel", (_imageSizeSectionOpen ? "▾ " : "› ") + "Image size");
        _layout.Set("CanvasSizeSectionOpen", _canvasSizeSectionOpen);
        _layout.Set("CanvasSizeSectionLabel", (_canvasSizeSectionOpen ? "▾ " : "› ") + "Canvas size");
        _layout.Set("ColorSectionOpen", _colorSectionOpen);
        _layout.Set("ColorSectionLabel", (_colorSectionOpen ? "▾ " : "› ") + "Light and colour");
        _layout.Set("ExportSectionOpen", _exportSectionOpen);
        _layout.Set("ExportSectionLabel", (_exportSectionOpen ? "▾ " : "› ") + "Export");
        _layout.Set("LayersSectionOpen", _layersSectionOpen);
        _layout.Set("LayersSectionLabel", (_layersSectionOpen ? "▾ " : "› ") + "Layers and shapes");
        _layout.Set("HistorySectionOpen", _historySectionOpen);
        _layout.Set("HistorySectionLabel", (_historySectionOpen ? "▾ " : "› ") + "History & adjustments");
    }
}
