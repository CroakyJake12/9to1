using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage : ICuiRepeatItemBindingContext
{
    // CUI deliberately does not reflect over arbitrary CLR objects. Expose only the authored
    // row fields used by the outline, Problems and inspector, never the row object itself.
    bool ICuiRepeatItemBindingContext.TryGetItemValue(object item, string path, out object? value)
    {
        value = (item, path) switch
        {
            (CuiSourceItem row, nameof(CuiSourceItem.SelectionKey)) => row.SelectionKey,
            (CuiSourceItem row, nameof(CuiSourceItem.Label)) => row.Label,
            (CuiSourceItem row, nameof(CuiSourceItem.AccessibleName)) => row.AccessibleName,
            (CuiSourceItem row, nameof(CuiSourceItem.CanNavigate)) => row.CanNavigate,
            (CuiPropertyItem row, nameof(CuiPropertyItem.SelectionKey)) => row.SelectionKey,
            (CuiPropertyItem row, nameof(CuiPropertyItem.Label)) => row.Label,
            (CuiPropertyItem row, nameof(CuiPropertyItem.Details)) => row.Details,
            (CuiPropertyItem row, nameof(CuiPropertyItem.CanSelect)) => row.CanSelect,
            _ => null
        };
        return value is not null;
    }

    bool ICuiRepeatItemBindingContext.TrySetItemValue(object item, string path, object? value) => false;
}
