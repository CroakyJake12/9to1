using Avalonia.Controls;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages;

// Only static fields from the two Settings documents are indexed. Hidden 9UI cells
// are retained by their owner and are deliberately absent from the live visual tree.
internal sealed class SettingsControlIndex
{
    private readonly Dictionary<string, Control> _named = new(StringComparer.Ordinal);

    internal SettingsControlIndex(Control root)
    {
        Visit(root);

        void Visit(Control control)
        {
            if (control.Name is { Length: > 0 } name) _named.TryAdd(name, control);
            switch (control)
            {
                case CuiContainerControl container:
                    foreach (var child in container.AuthoredChildren) Visit(child);
                    break;
                case Panel panel:
                    foreach (var child in panel.Children) Visit(child);
                    break;
                case Decorator { Child: Control nested }: Visit(nested); break;
                case ContentControl { Content: Control content }: Visit(content); break;
            }
        }
    }

    internal T Get<T>(string name) where T : Control =>
        _named.GetValueOrDefault(name) as T ?? throw new InvalidDataException($"Missing Settings field {name}.");
}
