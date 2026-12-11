using Avalonia.Threading;
using Haven.UI.Components;
using Haven.UI;

namespace Haven.Desktop.Views.Pages.Write;

public sealed partial class WritePage
{
    private bool? _embeddedReadOnly;

    /// <summary>Applies the embedded view mode to the real Write scene. Document selection,
    /// scrolling and copy remain available; editing surfaces and authored controls are disabled.
    /// File-level actions (New/Open/Import/Export/Previous/Next) live in the document file
    /// menu, so embedded read-only disables every authored control in the scene.</summary>
    internal void SetEmbeddedReadOnly(bool readOnly)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_embeddedReadOnly == readOnly) return;
        _embeddedReadOnly = readOnly;
        _route.SetHostReadOnly(readOnly);
        foreach (var element in Descendants(_route.Root))
            if (element is Button or Input or Select or Toggle)
                element.SetValue(HavenProperties.Enabled, !readOnly);
    }

    private static IEnumerable<HavenElement> Descendants(HavenElement element) =>
        new[] { element }.Concat(element.Children.SelectMany(Descendants));
}
