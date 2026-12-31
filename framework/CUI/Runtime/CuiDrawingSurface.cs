using Avalonia.Controls;
using Avalonia.Media;

namespace CakeOS.Cui.Runtime;

/// <summary>A 9UI container for specialised rendered content. Placement, input,
/// decoration and accessibility stay on the authored control. The private
/// drawing layer has no interactive elements and never receives focus.</summary>
public abstract class CuiDrawingSurface : CuiContainerControl
{
    private sealed class Frame(CuiDrawingSurface owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (!owner._disposed) owner.DrawFrame(context);
        }
    }

    private readonly Frame _frame;
    private bool _disposed;

    protected CuiDrawingSurface() : base("Overlay")
    {
        _frame = new Frame(this) { ClipToBounds = true, IsHitTestVisible = false };
        Layout.Children.Add(_frame);
        ResourcesChanged += PaletteChanged;
    }

    private void PaletteChanged(object? sender, ResourcesChangedEventArgs args) => InvalidateFrame();

    public void InvalidateFrame()
    {
        if (!_disposed) _frame.InvalidateVisual();
    }

    protected abstract void DrawFrame(DrawingContext context);

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResourcesChanged -= PaletteChanged;
        base.Dispose();
    }
}
