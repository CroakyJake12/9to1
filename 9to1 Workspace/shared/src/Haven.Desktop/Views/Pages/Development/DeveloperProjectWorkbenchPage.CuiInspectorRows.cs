using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage : ICuiRepeatItemBindingContext
{
    // CUI deliberately does not reflect over arbitrary CLR objects. Expose only the authored
    // row fields used by Explorer, search, the outline, Problems and inspector, never the row object itself.
    bool ICuiRepeatItemBindingContext.TryGetItemValue(object item, string path, out object? value)
    {
        value = (item, path) switch
        {
            (ProjectEntryItem row, nameof(ProjectEntryItem.SelectionKey)) => row.SelectionKey,
            (ProjectEntryItem row, nameof(ProjectEntryItem.Name)) => row.Name,
            (ProjectEntryItem row, nameof(ProjectEntryItem.Indent)) => row.Indent,
            (ProjectEntryItem row, nameof(ProjectEntryItem.AccessibleName)) => row.AccessibleName,
            (ProjectEntryItem row, nameof(ProjectEntryItem.CanOpen)) => row.CanOpen,
            (FileNavigationItem row, nameof(FileNavigationItem.SelectionKey)) => row.SelectionKey,
            (FileNavigationItem row, nameof(FileNavigationItem.RelativePath)) => row.RelativePath,
            (FileNavigationItem row, nameof(FileNavigationItem.AccessibleName)) => row.AccessibleName,
            (FileNavigationItem row, nameof(FileNavigationItem.CanOpen)) => row.CanOpen,
            (SearchResultItem row, nameof(SearchResultItem.SelectionKey)) => row.SelectionKey,
            (SearchResultItem row, nameof(SearchResultItem.Label)) => row.Label,
            (SearchResultItem row, nameof(SearchResultItem.AccessibleName)) => row.AccessibleName,
            (SearchResultItem row, nameof(SearchResultItem.CanOpen)) => row.CanOpen,
            (CuiSourceItem row, nameof(CuiSourceItem.SelectionKey)) => row.SelectionKey,
            (CuiSourceItem row, nameof(CuiSourceItem.Label)) => row.Label,
            (CuiSourceItem row, nameof(CuiSourceItem.AccessibleName)) => row.AccessibleName,
            (CuiSourceItem row, nameof(CuiSourceItem.CanNavigate)) => row.CanNavigate,
            (CuiPropertyItem row, nameof(CuiPropertyItem.SelectionKey)) => row.SelectionKey,
            (CuiPropertyItem row, nameof(CuiPropertyItem.Label)) => row.Label,
            (CuiPropertyItem row, nameof(CuiPropertyItem.Details)) => row.Details,
            (CuiPropertyItem row, nameof(CuiPropertyItem.CanSelect)) => row.CanSelect,
            (LayoutRemovalConfirmation row, nameof(LayoutRemovalConfirmation.Key)) => row.Key,
            (LayoutRemovalConfirmation row, nameof(LayoutRemovalConfirmation.Label)) => row.Label,
            (LayoutRemovalConfirmation row, nameof(LayoutRemovalConfirmation.Detail)) => row.Detail,
            _ => null
        };
        return value is not null;
    }

    bool ICuiRepeatItemBindingContext.TrySetItemValue(object item, string path, object? value) => false;
}
