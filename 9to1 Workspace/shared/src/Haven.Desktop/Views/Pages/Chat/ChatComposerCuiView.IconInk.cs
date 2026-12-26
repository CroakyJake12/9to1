using Avalonia.Controls;
using Avalonia.Media;
using Haven.Desktop.HavenUI.Backend;

namespace Haven.Desktop.Views.Pages.Chat;

public sealed partial class ChatComposerCuiView
{
    // The shared decoder tracks currentColor for every composer action,
    // including commands supplied by the carousel.
    private static IImage? ResolveComposerImage(string source, Control target) =>
        HavenPackagedSvgResolver.Resolve(source, target);
}
