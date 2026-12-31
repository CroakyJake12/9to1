using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    private readonly CuiDisclosureMotion _directoryMotion;
    private bool _directoryCollapsed, _peekDirectory;
    private double _directoryDefaultWidth = 278, _directoryWidthLimit = 460;
    private double? _directoryWidth;
    private IPointer? _directoryPointer;
    private double _directoryOffset;

    private void BindDirectory(Control root)
    {
        var directory = root.GetVisualDescendants().OfType<CuiContainerControl>()
            .FirstOrDefault(control => control.Name == "home-settings-nav");
        if (directory == null) return;
        directory.PointerEntered += (_, _) =>
        {
            if (!_directoryCollapsed || _narrowLayout != false) return;
            _peekDirectory = true;
            AnimateDirectory();
        };
        directory.PointerExited += (_, _) =>
        {
            if (!_peekDirectory || _directoryPointer != null || directory.IsKeyboardFocusWithin) return;
            _peekDirectory = false;
            AnimateDirectory();
        };
        directory.LostFocus += (_, _) =>
        {
            if (!_peekDirectory || directory.IsPointerOver || directory.IsKeyboardFocusWithin) return;
            _peekDirectory = false;
            AnimateDirectory();
        };
        var edge = root.GetVisualDescendants().OfType<CuiContainerControl>()
            .FirstOrDefault(control => control.Name == "settings-resize-edge");
        if (edge == null) return;
        edge.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        edge.PointerPressed += (_, args) =>
        {
            if (_narrowLayout != false || !args.GetCurrentPoint(edge).Properties.IsLeftButtonPressed) return;
            args.Handled = true;
            if (args.ClickCount == 2) { _directoryWidth = null; PaintDirectory(); return; }
            _directoryOffset = args.GetPosition(this).X - directory.Bounds.Width;
            _directoryPointer = args.Pointer;
            args.Pointer.Capture(edge);
        };
        edge.PointerMoved += (_, args) =>
        {
            if (args.Pointer != _directoryPointer || _narrowLayout != false) return;
            _directoryWidth = Math.Clamp(args.GetPosition(this).X - _directoryOffset, 220, _directoryWidthLimit);
            PaintDirectory();
            args.Handled = true;
        };
        edge.PointerReleased += (_, args) =>
        {
            if (args.Pointer != _directoryPointer) return;
            args.Pointer.Capture(null);
            args.Handled = true;
        };
        edge.PointerCaptureLost += (_, _) => _directoryPointer = null;
    }

    private void AnimateDirectory()
    {
        _directoryMotion.Set(!_directoryCollapsed || _peekDirectory);
        PaintDirectory();
    }

    private void PaintDirectory()
    {
        var narrow = _narrowLayout == true;
        var expanded = narrow || _directoryMotion.Fraction >= .98;
        var width = Math.Min(_directoryWidth ?? _directoryDefaultWidth, _directoryWidthLimit);
        var current = Math.Round(76 + (width - 76) * _directoryMotion.Fraction);
        _bindings.Set("SettingsColumns", narrow ? "1fr" : $"{current:0} 1fr");
        _bindings.Set("SettingsCategoriesVisible", !narrow && expanded);
        _bindings.Set("SettingsDirectoryExpanded", expanded);
        _bindings.Set("SettingsDirectoryDesktop", !narrow);
        _bindings.Set("SettingsResizeVisible", !narrow && expanded && !_directoryCollapsed);
        _bindings.Set("SettingsDirectoryIcon", _directoryCollapsed ? "icon:chevron-right" : "icon:chevron-left");
        _bindings.Set("SettingsDirectoryHint", _directoryCollapsed ? "Expand sidebar" : "Collapse sidebar");
    }
}
