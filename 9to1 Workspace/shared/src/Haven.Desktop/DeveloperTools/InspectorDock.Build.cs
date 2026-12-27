#if !ANDROID
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Development;
using NineToOne.Cui.AI;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
    internal sealed record SourceLink(string Id, string Hash, long Revision);

    private SourceLink? BuildLink(Control control)
    {
        if (_target is not { } target || BuildPage is not { } page ||
            !page.TryMapPreview(target.Profile, [control], out var snapshot, out var elements) ||
            snapshot == null || elements[0].AuthoredId is not { } id) return null;
        return new(id, snapshot.SourceTextSha256, snapshot.DraftRevision);
    }

    private bool CanStageInBuild => BuildPage != null && _changes.Count > 0 &&
        _changes.All(c => c.Source is not null && c.Native is not null);

    private async Task StageInBuildAsync(CancellationToken token)
    {
        const string stale = "The source or preview changed. Undo these styles and inspect the current preview.";
        var generation = _generation;
        if (!CanStageInBuild || BuildPage is not { } page ||
            !page.TryGetAnnotationTarget(out var snapshot) || snapshot == null)
        { Message(stale); return; }
        var changes = _changes.ToArray();
        if (changes.Any(c => c.Source!.Hash != snapshot.SourceTextSha256 ||
            c.Source.Revision != snapshot.DraftRevision || !PaintValues.Valid(c.Rule, false)))
        { Message(stale); return; }
        var edits = changes.GroupBy(c => (c.Source!.Id, c.Rule.Property)).Select(g => g.Last())
            .Select(c => new DeveloperProjectWorkbenchPage.VisualEdit(c.Native!, c.Source!.Id,
                c.Rule.Property, c.Rule.Value)).ToArray();
        bool CurrentEdit() => Visible && Current(generation) && ReferenceEquals(BuildPage, page) &&
            _changes.SequenceEqual(changes);
        var result = await page.ApplyInspectorEditsAsync(snapshot, edits, CurrentEdit, token);
        if (!CurrentEdit()) return;
        if (result.Changed)
        {
            ReleaseNativePaint(changes);
            _changes.Clear();
            await CaptureAsync(token);
        }
        if (Current(generation)) Message(result.Message);
    }

    private sealed record BuildSelection(DeveloperProjectWorkbenchPage Page, BuildAnnotationTargetSnapshot Snapshot,
        Control[] Controls, BuildAnnotationElement[] Elements, AppAiModelOption? Route);

    private BuildSelection? _buildSelection;

    private DeveloperProjectWorkbenchPage? BuildPage =>
        _target is { IsWeb: false, Privacy: BrowserTabPrivacy.Standard, Address.Authority: "dev",
            Root: Border { Child: DeveloperProjectWorkbenchPage page } } ? page : null;

    private BuildSelection? MapBuildSelection()
    {
        if (!Annotating || _picking || _selected.Count == 0 || _target is not { } target ||
            BuildPage is not { HasSharedAiBar: true } page) return null;
        var controls = new List<Control>(_selected.Count);
        foreach (var key in _selected)
        {
            if (!_nativeById.TryGetValue(key, out var node) || !Attached(target, node.Element)) return null;
            controls.Add(node.Element);
        }
        return page.TryMapPreview(target.Profile, controls, out var live, out var elements) && live != null
            ? new(page, live, controls.ToArray(), elements, page.AnnotationRoute) : null;
    }

    private async Task SubmitBuildNoteAsync(CancellationToken token)
    {
        var generation = _generation;
        if (!Current(generation) || _buildSelection is not { } captured ||
            MapBuildSelection() is not { } current || !ReferenceEquals(current.Page, captured.Page) ||
            !current.Controls.SequenceEqual(captured.Controls) ||
            !current.Elements.Select(e => e.ElementIdentity).SequenceEqual(captured.Elements.Select(e => e.ElementIdentity)))
        {
            Message("The preview changed. Select the elements again.");
            return;
        }
        var note = _note.Text ?? "";
        var request = new BuildAnnotationNoteRequest(note, captured.Snapshot,
            captured.Elements.Select(e => e.ElementIdentity).ToArray());
        _guide.Clear();
        var result = await captured.Page.RequestFromInspectorAsync(request, captured.Route, token);
        if (!Current(generation) || !Visible) return;
        if (result.Status == BuildAnnotationAcceptanceStatus.Accepted && _note.Text == note)
        {
            _note.Text = "";
            CancelPicking();
        }
        Message(result.Message);
    }
}
#endif
