using Avalonia.Media;
using Haven.Core;
using Haven.UI;
using HavenOS.Home.NativeUI;

namespace Haven.Desktop.Views.Pages.Work;

/// <summary>Write and Present pass their document geometry to the same
/// painter used by Canvas and Boards. This command owns no editing state.</summary>
internal sealed record WorkVectorCommand(HavenRect Rect, DocumentVectorShape Shape, double Alpha)
    : HavenDrawCommand(Rect, Alpha)
{
    internal void Draw(DrawingContext context) =>
        WorkBlockView.DrawShape(context, Shape, new Avalonia.Rect(Rect.X, Rect.Y, Rect.Width, Rect.Height));
}
