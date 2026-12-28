using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    internal sealed record VisualEdit(Control Target, string Id, string Property, string Value);

    internal async Task<(bool Changed, string Message)> ApplyInspectorEditsAsync(
        BuildAnnotationTargetSnapshot expected, IReadOnlyList<VisualEdit> edits, Func<bool> current, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        const string stale = "The preview changed. Your source was kept. Inspect the current preview again.";
        if (edits.Count is 0 or > 32) return (false, "Choose up to 32 styles to apply together.");
        var targets = edits.Select(e => e.Target).ToArray();
        bool Ready() => current() && TryMapPreview(expected.ProfileId, targets, out var live, out var nodes) &&
            live != null && SameAnnotationTarget(expected, live) && _sourcePath == live.RelativePath &&
            nodes.Select(n => n.AuthoredId).SequenceEqual(edits.Select(e => e.Id));
        if (!Ready() || CurrentSourceTab() is not { } tab) return (false, stale);
        var text = CurrentEditorText();
        var path = expected.RelativePath;
        var literals = edits.Select(e => (e.Id, e.Property, e.Value)).ToArray();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _businessToken);
        var ct = lifetime.Token;

        // Work on a string only. The compiler used by the other visual editing commands
        // decides if this document can be edited. A rendering-only preview is insufficient.
        var result = await Task.Run(() =>
        {
            if (!DeveloperCuiDraftPreviewCompiler.Compile(path, text, ct).Succeeded)
                return new DeveloperCuiPropertyChange(text, "This preview is read-only. Open Code to edit its source.");
            var draft = text;
            var registry = CuiControlRegistry.Default;
            foreach (var (id, property, value) in literals)
            {
                ct.ThrowIfCancellationRequested();
                if (!registry.TryGetProperty(property, out var requested))
                    return new DeveloperCuiPropertyChange(text, "Unknown 9UI property. The draft is unchanged.");
                var inspection = DeveloperCuiPropertyEditor.Inspect(path, draft, id, ct);
                var candidates = inspection.Properties.Where(p => p.CanEdit &&
                    registry.TryGetProperty(p.Name, out var mapped) && mapped.Name == requested.Name).ToArray();
                if (candidates.Length != 1)
                    return new DeveloperCuiPropertyChange(text, $"#{id} needs an editable {property} literal in Code. No changes applied.");
                var change = DeveloperCuiPropertyEditor.Change(inspection, draft, candidates[0].Name, value, ct);
                if (change.Error != null) return new DeveloperCuiPropertyChange(text, change.Error);
                draft = change.Text;
            }
            if (!DeveloperCuiDraftPreviewCompiler.Compile(path, draft, ct).Succeeded)
                return new DeveloperCuiPropertyChange(text, "These styles cannot be previewed. The draft is unchanged.");
            return new DeveloperCuiPropertyChange(draft);
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (result.Error != null) return (false, result.Error);
        if (text == result.Text) return (false, "The source already has these values.");
        if (!Ready() || CurrentSourceTab()?.Id != tab.Id || text != CurrentEditorText()) return (false, stale);

        return await CommitVerifiedDraftAsync(tab.Id, result.Text, current, ct);
    }

    private async Task<(bool Changed, string Message)> CommitVerifiedDraftAsync(
        Guid tabId, string draft, Func<bool> current, CancellationToken ct)
    {
        // One normal editor change, hence one Undo and the existing recovery + review flow.
        const string stale = "The draft changed. Review the current source before applying.";
        if (!TrySetValue("DraftText", draft)) return (false, stale);
        const string updated = "Updated the Build draft. Undo in Build or review before saving.";
        if (!HasCuiDesignerSource()) return (true, updated);
        try
        {
            bool SameDraft() => current() && CurrentSourceTab()?.Id == tabId && CurrentEditorText() == draft;
            if (SameDraft() && IsActionAvailable("dev.analyze-cui-draft") == true)
                await DispatchAsync("dev.analyze-cui-draft", null, ct);
            if (SameDraft() && IsActionAvailable("dev.preview-cui-draft") == true)
                await DispatchAsync("dev.preview-cui-draft", null, ct);
            return (true, SameDraft() && IsCurrentCuiPreviewMounted()
                ? updated : "Build draft updated. Refresh the preview to see the changes.");
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException)
        {
            return (true, "Draft updated. The preview could not refresh. Review the draft in Build.");
        }
    }
}
