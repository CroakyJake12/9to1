using System.Text.Json;
using HavenOS.Apps.Sites.Application;
using HavenOS.Apps.Sites.Domain;
using HavenOS.Apps.Sites.Runtime;

namespace HavenOS.Apps.Sites.NativeUI;

/// <summary>A display row retaining the actual observed source component. A diagnostic row issues no selection.</summary>
public sealed record SitesComponentOutlineRow(SiteComponent? Component, int Depth, string Path,
    string Breadcrumb, string Label, string? Issue = null);

public sealed partial class SitesNativeAuthoringSurface
{
    private const int MaximumOutlineRows = 2048;
    private const int MaximumOutlineDepth = 64;
    private IReadOnlyList<SitesComponentOutlineRow> _outline = [];
    private string _outlineStatus = "Select a page to inspect its source components.";
    private NativeSelection? _pendingTarget;
    private readonly Dictionary<TextDraftKey, ComponentTextDraft> _textDrafts = [];
    private (TextDraftKey Key, string Description)? _unavailableTextTarget;

    private sealed record NativeSelection(SiteNativeAuthoringPage? Observation, SiteProject? Project,
        SitePage? Page, SiteComponent? Component, string? OutlinePath, string Description);
    private readonly record struct TextDraftKey(Guid SiteId, Guid ProjectId, Guid PageId, Guid ComponentId);
    private sealed record ComponentTextDraft(string Text, string SavedBaseline, long BaselineRevision)
    {
        public string Key { get; } = Guid.NewGuid().ToString("N");
    }

    private bool _showDrafts;
    private ComponentTextDraft? _discardConfirmation;

    private void ManageDraft(string action, object? parameter)
    {
        var confirmation = _discardConfirmation;
        _discardConfirmation = null;
        if (action == "9to1.Sites.Drafts") _showDrafts = !_showDrafts;
        else if (_showDrafts && parameter is string id &&
            _textDrafts.FirstOrDefault(item => item.Value.Key == id) is { Value: { } draft, Key: var key })
        {
            if (action == "9to1.Sites.OpenDraft")
            {
                var project = _page?.Projects.SingleOrDefault(item => item.ProjectId == key.ProjectId && item.SiteId == key.SiteId);
                var page = project?.Pages.SingleOrDefault(item => item.PageId == key.PageId);
                if (project is null || page is null)
                {
                    _status = "The original page is unavailable. The draft is still in this tab.";
                }
                else
                {
                    Project = project;
                    SelectedPage = page;
                    RebuildOutline();
                    _selected = _outline.FirstOrDefault(item => item.Component?.ComponentId == key.ComponentId);
                    if (_selected is null) _unavailableTextTarget = (key, page.Name);
                    SyncComponentText();
                    ClearPreview();
                    _showDrafts = false;
                }
            }
            else if (ReferenceEquals(confirmation, draft))
            {
                _textDrafts.Remove(key);
                if (_unavailableTextTarget?.Key == key) _unavailableTextTarget = null;
                if (Component?.ComponentId == key.ComponentId || Component is null) SyncComponentText();
                if (_textDrafts.Count == 0) _showDrafts = false;
                _status = "Draft discarded. Saved content is unchanged.";
            }
            else _discardConfirmation = draft;
        }
        Changed();
    }

    private static bool SameSelection(NativeSelection left, NativeSelection right) =>
        ReferenceEquals(left.Observation, right.Observation) && ReferenceEquals(left.Project, right.Project) &&
        ReferenceEquals(left.Page, right.Page) && ReferenceEquals(left.Component, right.Component);

    private NativeSelection CaptureSelection() => new(_page, Project, SelectedPage, Component,
        _selected?.Path,
        Project is not { } project ? "New Sites project" :
            $"{project.Name} · {SelectedPage?.Name ?? "Project"} · {ComponentLabel(Component)} · saved revision {project.Revision}");

    private bool PendingSelectionIsCurrent => _pendingTarget is { } target &&
        ReferenceEquals(target.Observation, _page) && ReferenceEquals(target.Project, Project) &&
        ReferenceEquals(target.Page, SelectedPage) && ReferenceEquals(target.Component, Component);

    private void RebuildOutline()
    {
        _outline = Project is { } project && SelectedPage is { } page ? BuildOutline(project, page) : [];
        var issues = _outline.Where(row => row.Issue is not null).Select(row => row.Issue).Distinct().ToArray();
        var count = _outline.Count(row => row.Component is not null);
        _outlineStatus = SelectedPage is null ? "Select a page to inspect its source components." :
            (count == 1 ? "1 component" : $"{count} components") +
            (issues.Length == 0 ? "" : " " + string.Join(" ", issues));
        _selected = null;
        _view++;
        _route = DraftRoute?.Pattern ?? "";
        SyncComponentText();
    }

    private static IReadOnlyList<SitesComponentOutlineRow> BuildOutline(SiteProject project, SitePage page)
    {
        var sources = project.Components.ToLookup(component => component.ComponentId);
        var rows = new List<SitesComponentOutlineRow>();
        var ancestors = new HashSet<Guid>();
        var truncated = false;
        foreach (var root in page.RootComponentIds) Visit(root, 0, "root:" + root.ToString("N"), page.Name, null);
        return rows;

        void Visit(Guid id, int depth, string path, string parent, string? slot)
        {
            if (rows.Count >= MaximumOutlineRows)
            {
                if (!truncated)
                {
                    truncated = true;
                    Issue(depth, path, parent, "The outline exceeds 2,048 rows. Remaining source components are not displayed.");
                }
                return;
            }
            if (depth > MaximumOutlineDepth)
            { Issue(depth, path, parent, "The source hierarchy exceeds 64 levels. Deeper components are not displayed."); return; }
            if (ancestors.Contains(id))
            { Issue(depth, path, parent, $"Cyclic component reference {id:N}; this reference cannot be edited."); return; }
            var matches = sources[id].Take(2).ToArray();
            if (matches.Length != 1)
            {
                Issue(depth, path, parent, matches.Length == 0 ? $"Missing source component {id:N}." :
                    $"Multiple source components have identity {id:N}; the target is ambiguous.");
                return;
            }
            var component = matches[0];
            var label = (slot is null ? "" : "Slot " + slot + " · ") + ComponentLabel(component);
            var breadcrumb = parent + " / " + label;
            rows.Add(new(component, depth, path, breadcrumb, label));
            ancestors.Add(id);
            foreach (var child in component.ChildIds)
                Visit(child, depth + 1, path + "/child:" + child.ToString("N"), breadcrumb, null);
            foreach (var named in component.Slots)
                foreach (var child in named.Value)
                    Visit(child, depth + 1, path + "/slot:" + named.Key + "/" + child.ToString("N"), breadcrumb, named.Key);
            if (component.ReusableDefinitionId is { } definition)
                Issue(depth + 1, path + "/definition:" + definition, breadcrumb,
                    $"Linked reusable definition {definition} is not expanded by this outline. Its original source is retained.");
            ancestors.Remove(id);
        }
        void Issue(int depth, string path, string breadcrumb, string message) => rows.Add(new(null, depth, path, breadcrumb, message, message));
    }

    private static string ComponentLabel(SiteComponent? component)
    {
        if (component is null) return "No component selected";
        var name = PropertyText(component, "name");
        if (string.IsNullOrWhiteSpace(name)) name = Text(component);
        if (string.IsNullOrWhiteSpace(name)) name = PropertyText(component, "alt");
        name = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > 96) name = name[..96] + "…";
        return string.IsNullOrWhiteSpace(name) ? component.ComponentType : component.ComponentType + " · " + name;
    }

    private static string PropertyText(SiteComponent component, string property) =>
        component.Properties.TryGetValue(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private string DescribeSelectedComponent() => _selected is SitesComponentOutlineRow row
        ? row.Component is not null
            ? row.Breadcrumb
            : row.Issue ?? "Select a source component."
        : _unavailableTextTarget is { } unavailable ? unavailable.Description + " · source component unavailable" : "Enter a heading or paragraph, or select an existing block.";

    private string DescribeComponentSource() => Component?.SourceMapping is { } mapping
        ? mapping.RelativePath + (mapping.StartLine is { } line ? $" · line {line}" : "") : "";

    private void SyncComponentText()
    {
        if (_pending is not null) return;
        var value = "";
        if (Component is not null) _unavailableTextTarget = null;
        if (_unavailableTextTarget is { } unavailable)
        {
            if (Project is not { } current || current.SiteId != unavailable.Key.SiteId || current.ProjectId != unavailable.Key.ProjectId || SelectedPage?.PageId != unavailable.Key.PageId)
                _unavailableTextTarget = null;
            else if (_textDrafts.TryGetValue(unavailable.Key, out var retained)) value = retained.Text;
        }
        if (TryTextDraftKey(out var key) && Component is { } component)
        {
            _unavailableTextTarget = null;
            var saved = Text(component);
            value = saved;
            if (_textDrafts.TryGetValue(key, out var draft))
            {
                if (string.Equals(draft.Text, saved, StringComparison.Ordinal)) _textDrafts.Remove(key);
                else
                {
                    value = draft.Text;
                    // An unrelated layout save may advance the component revision without
                    // changing the saved text this draft was based on.
                    if (string.Equals(draft.SavedBaseline, saved, StringComparison.Ordinal))
                        _textDrafts[key] = draft with { BaselineRevision = component.Revision };
                }
            }
        }
        _text = value;
    }

    private bool TryTextDraftKey(out TextDraftKey key)
    {
        if (Project is { } project && SelectedPage is { } page && Component is { ComponentType: "heading" or "text" } component)
        { key = new(project.SiteId, project.ProjectId, page.PageId, component.ComponentId); return true; }
        key = default; return false;
    }

    private void CaptureTextDraft()
    {
        if (!TryTextDraftKey(out var key) || Component is not { } component)
        {
            if (_unavailableTextTarget is { } unavailable && _textDrafts.TryGetValue(unavailable.Key, out var retained))
                _textDrafts[unavailable.Key] = retained with { Text = _text };
            return;
        }
        var value = _text; var saved = Text(component);
        if (string.Equals(value, saved, StringComparison.Ordinal)) { _textDrafts.Remove(key); return; }
        _textDrafts[key] = _textDrafts.TryGetValue(key, out var existing)
            ? existing with { Text = value } : new(value, saved, component.Revision);
    }

    private string DescribeTextDraft()
    {
        if (_unavailableTextTarget is not null)
            return "The selected component is no longer on this page. Your unsaved text draft is retained. Copy it or restore the original component before saving it.";
        if (!TryTextDraftKey(out var key) || Component is not { } component || !_textDrafts.TryGetValue(key, out var draft)) return "";
        return string.Equals(draft.SavedBaseline, Text(component), StringComparison.Ordinal)
            ? "Unsaved text draft retained for this component. Save text starts its own review."
            : $"Saved text changed since this draft began at component revision {draft.BaselineRevision}. Your draft is retained. Review the current saved text before saving.";
    }

    private string SavedTextForReview() => TryTextDraftKey(out var key) && Component is { } component &&
        _textDrafts.TryGetValue(key, out var draft) && !string.Equals(draft.SavedBaseline, Text(component), StringComparison.Ordinal)
        ? "Current saved text: " + Text(component) : "";

    private void RestoreSelection(SiteNativeAuthoringPage fresh, NativeSelection previous, Guid? siteId)
    {
        _page = fresh;
        Project = fresh.Projects.SingleOrDefault(project => project.SiteId == siteId);
        SelectedPage = Project?.Pages.SingleOrDefault(page => page.PageId == previous.Page?.PageId);
        RebuildOutline();
        var sameComponent = _outline.Where(row => row.Component?.ComponentId == previous.Component?.ComponentId && row.Component is not null).ToArray();
        _selected = sameComponent.FirstOrDefault(row => row.Path == previous.OutlinePath) ?? sameComponent.FirstOrDefault();
        if (Component is null && previous.Project is { } oldProject && previous.Page is { } oldPage && previous.Component is { } oldComponent
            && Project?.SiteId == oldProject.SiteId && SelectedPage?.PageId == oldPage.PageId)
        {
            var draftKey = new TextDraftKey(oldProject.SiteId, oldProject.ProjectId, oldPage.PageId, oldComponent.ComponentId);
            if (_textDrafts.ContainsKey(draftKey)) _unavailableTextTarget = (draftKey, previous.Description);
        }
        SyncComponentText(); ClearPreview();
    }

    private void ShowResponsiveObservation(SiteResponsiveLayoutObservation observed)
    {
        var viewport = observed.Breakpoint is null ? "Desktop / base" : $"{observed.Breakpoint} · max {observed.MaximumWidth} px";
        var values = observed.Properties.Values.OrderBy(property => property.Name, StringComparer.Ordinal)
            .Select(property => property.Name + ": " + property.Value + (property.IsExplicitOverride ? " (override)" :
                property.InheritedFromBreakpoint is { } inherited ? " (inherited from " + inherited + ")" : " (base)"));
        _responsiveBreakpoint = observed.Breakpoint;
        _maximumWidth = observed.Properties.TryGetValue("max-width", out var width) && width.IsExplicitOverride ? width.Value.ToString() : "";
        _responsiveEvidence = $"{SelectedPage?.Name} / {ComponentLabel(Component)} · saved revision {observed.ProjectRevision} · {viewport} • " +
            (observed.Properties.Count == 0 ? "No authored layout properties." : string.Join(" • ", values));
    }
}
