#if !ANDROID
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Views.Pages.Development;
using NineToOne.Cui.AI;

namespace Haven.Desktop.DeveloperTools;

internal sealed partial class InspectorDock
{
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
