using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Development;

/// <summary>
/// Repeat item resolution for the workbench's plain-record row types. Without this
/// bridge the CUI Repeat cannot resolve item keys/properties for records that do
/// not themselves implement <see cref="CakeOS.Cui.ICuiBindingContext"/>: key
/// resolution fails on refresh, the failure is retained as a runtime diagnostic,
/// and the explorer/file-navigation rows silently never materialize (live
/// candidate journey, 2026-12-10). Items that carry their own binding context
/// keep that exact projection. Mirrors the canonical per-type switch pattern of
/// <see cref="DeveloperSavedProjectsPage"/>.
/// </summary>
public sealed partial class DeveloperProjectWorkbenchPage
{
    bool ICuiRepeatItemBindingContext.TryGetItemValue(object item, string path, out object? value)
    {
        if (item is CakeOS.Cui.ICuiBindingContext bindings && bindings.TryGetValue(path, out value))
            return true;
        if (TryGetDevContextItemValue(item, path, out value)) return true;
        if (TryGetDevReviewItemValue(item, path, out value)) return true;
        if (TryGetDevDesignItemValue(item, path, out value)) return true;
        value = null;
        var matched = false;
        if (item is ProjectEntryItem entry)
        {
            (matched, value) = path switch
            {
                nameof(ProjectEntryItem.SelectionKey) => (true, (object?)entry.SelectionKey),
                nameof(ProjectEntryItem.Name) => (true, entry.Name),
                nameof(ProjectEntryItem.AccessibleName) => (true, entry.AccessibleName),
                nameof(ProjectEntryItem.CanOpen) => (true, entry.CanOpen),
                _ => (false, (object?)null)
            };
        }
        else if (item is FileNavigationItem file)
        {
            (matched, value) = path switch
            {
                nameof(FileNavigationItem.SelectionKey) => (true, (object?)file.SelectionKey),
                nameof(FileNavigationItem.RelativePath) => (true, file.RelativePath),
                nameof(FileNavigationItem.AccessibleName) => (true, file.AccessibleName),
                nameof(FileNavigationItem.CanOpen) => (true, file.CanOpen),
                _ => (false, (object?)null)
            };
        }
        else if (item is SearchResultItem search)
        {
            (matched, value) = path switch
            {
                nameof(SearchResultItem.SelectionKey) => (true, (object?)search.SelectionKey),
                nameof(SearchResultItem.Label) => (true, search.Label),
                nameof(SearchResultItem.AccessibleName) => (true, search.AccessibleName),
                nameof(SearchResultItem.CanOpen) => (true, search.CanOpen),
                _ => (false, (object?)null)
            };
        }
        else if (item is BuildProblemItem problem)
        {
            (matched, value) = path switch
            {
                nameof(BuildProblemItem.SelectionKey) => (true, (object?)problem.SelectionKey),
                nameof(BuildProblemItem.Label) => (true, problem.Label),
                nameof(BuildProblemItem.AccessibleName) => (true, problem.AccessibleName),
                nameof(BuildProblemItem.CanOpen) => (true, problem.CanOpen),
                _ => (false, (object?)null)
            };
        }
        else if (item is CuiSourceItem source)
        {
            (matched, value) = path switch
            {
                nameof(CuiSourceItem.SelectionKey) => (true, (object?)source.SelectionKey),
                nameof(CuiSourceItem.Label) => (true, source.Label),
                nameof(CuiSourceItem.AccessibleName) => (true, source.AccessibleName),
                nameof(CuiSourceItem.CanNavigate) => (true, source.CanNavigate),
                _ => (false, (object?)null)
            };
        }
        else if (item is CuiPropertyItem property)
        {
            (matched, value) = path switch
            {
                nameof(CuiPropertyItem.SelectionKey) => (true, (object?)property.SelectionKey),
                nameof(CuiPropertyItem.Label) => (true, property.Label),
                nameof(CuiPropertyItem.Details) => (true, property.Details),
                nameof(CuiPropertyItem.CanSelect) => (true, property.CanSelect),
                _ => (false, (object?)null)
            };
        }
        else if (item is RunTargetItem target)
        {
            (matched, value) = path switch
            {
                nameof(RunTargetItem.SelectionKey) => (true, (object?)target.SelectionKey),
                nameof(RunTargetItem.Label) => (true, target.Label),
                nameof(RunTargetItem.Details) => (true, target.Details),
                "Selected" => (true, _selectedRunTarget?.SelectionKey == target.SelectionKey),
                nameof(RunTargetItem.CanSelect) => (true, target.CanSelect),
                _ => (false, (object?)null)
            };
        }
        else if (item is SavedStageItem stage)
        {
            (matched, value) = path switch
            {
                nameof(SavedStageItem.SelectionKey) => (true, (object?)stage.SelectionKey),
                nameof(SavedStageItem.Label) => (true, stage.Label),
                nameof(SavedStageItem.Details) => (true, stage.Details),
                nameof(SavedStageItem.AccessibleName) => (true, stage.AccessibleName),
                "Selected" => (true, _selectedSavedStage?.SelectionKey == stage.SelectionKey),
                nameof(SavedStageItem.CanSelect) => (true, stage.CanSelect),
                _ => (false, (object?)null)
            };
        }
        else if (item is ManualRecoveryCandidateItem candidate)
        {
            (matched, value) = path switch
            {
                nameof(ManualRecoveryCandidateItem.SelectionKey) => (true, (object?)candidate.SelectionKey),
                nameof(ManualRecoveryCandidateItem.Label) => (true, candidate.Label),
                nameof(ManualRecoveryCandidateItem.AccessibleName) => (true, candidate.AccessibleName),
                nameof(ManualRecoveryCandidateItem.CanInspect) => (true, candidate.CanInspect),
                _ => (false, (object?)null)
            };
        }
        return matched;
    }

    bool ICuiRepeatItemBindingContext.TrySetItemValue(object item, string path, object? value) => false;
}
