using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record LayoutRemovalConfirmation(string Key, DeveloperCuiPropertyInspection Inspection)
    {
        public string Label => "Remove " + Inspection.AuthoredId;
        public string Detail => Inspection.RemovableLayoutDescendantCount is int count && count > 0
            ? $"Remove {Inspection.AuthoredId} and its {count} {(count == 1 ? "child component" : "child components")} from this draft?"
            : $"Remove {Inspection.AuthoredId} from this draft?";
    }
    private LayoutRemovalConfirmation? _layoutRemoval;
    private LayoutRemovalConfirmation? CurrentLayoutRemoval() => _layoutRemoval is { } confirmation &&
        ReferenceEquals(CurrentCuiPropertyInspection(), confirmation.Inspection) ? confirmation : null;
    // No mounted-preview gate: RemoveStaticLayoutChild revalidates the exact
    // static subtree and recompiles before publishing; the inspection's
    // RemovableLayoutDescendantCount already carries the static-subset proof.
    private bool CanOfferLayoutRemoval() => ShowsCuiVisualEditor &&
        CurrentCuiPropertyInspection()?.RemovableLayoutDescendantCount is not null;

    private void SetLayoutRemovalConfirmation(bool open, CancellationToken token)
    {
        long generation;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _pending || open && !CanOfferLayoutRemoval()) return;
            generation = _generation;
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication(); token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (open) _canvasPositionForm = null;
                _layoutRemoval = open && CanOfferLayoutRemoval() && CurrentCuiPropertyInspection() is { } target
                    ? new(Guid.NewGuid().ToString("N"), target) : null;
            }
            NotifyOriginal(original);
        });
    }

    private string _cuiTextEditingStatus = "Select a uniquely named self-closing literal Text in a named Page or basic layout Container.";
    private Guid _cuiTextEditingStatusTab;
    private long _cuiTextEditingStatusRevision = -1;
    private void SetCuiTextEditingStatus(string value)
    { _cuiTextEditingStatus = value; _cuiTextEditingStatusTab = CurrentSourceTab()?.Id ?? Guid.Empty; _cuiTextEditingStatusRevision = CurrentDraftRevision(); }
    private void OnCuiTextEditingTargetChanged(DeveloperCuiPropertyInspection? inspection) => SetCuiTextEditingStatus(
        inspection is { CanRemoveText: true } ? "Move or remove Text #" + inspection.AuthoredId + " in this draft. Surrounding comments stay in place."
            : "Select a uniquely named self-closing literal Text in a named Page or basic layout Container. Bindings, actions, shorthand and managed scopes stay in source.");

    private bool TryGetCuiTextEditingValue(string path, out object? value)
    {
        value = path switch
        {
            "CuiTextEditingStatus" => CurrentSourceTab()?.Id == _cuiTextEditingStatusTab && CurrentDraftRevision() == _cuiTextEditingStatusRevision
                ? _cuiTextEditingStatus : "Check the current CUI draft and select a uniquely named self-closing literal Text to move or remove it.",
            "CanMoveCuiTextUp" => IsActionAvailable("dev.move-cui-text-up"),
            "CanMoveCuiTextDown" => IsActionAvailable("dev.move-cui-text-down"),
            "ShowCuiLayoutRemove" => CanOfferLayoutRemoval() && CurrentLayoutRemoval() is null,
            "CanStartCuiLayoutRemove" => CanOfferLayoutRemoval() && !_pending,
            "CanConfirmCuiLayoutRemove" => CurrentLayoutRemoval() is not null && !_pending,
            "CuiLayoutRemoveConfirmation" => CurrentLayoutRemoval() is { } confirmation ? new[] { confirmation } : Array.Empty<LayoutRemovalConfirmation>(),
            "CanRemoveCuiText" => IsActionAvailable("dev.remove-cui-text"),
            _ => null
        };
        return path is "CuiTextEditingStatus" or "CanMoveCuiTextUp" or "CanMoveCuiTextDown" or "CanRemoveCuiText" or "ShowCuiLayoutRemove" or "CanStartCuiLayoutRemove" or "CanConfirmCuiLayoutRemove" or "CuiLayoutRemoveConfirmation";
    }
    private ValueTask DispatchCuiTextEditingAsync(string command, CancellationToken token, object? parameter = null)
    {
        long generation, revision; Guid tabId; DeveloperCuiPropertyInspection inspection; string text;
        var removingLayout = command == "dev.remove-cui-layout-child";
        LayoutRemovalConfirmation? removal;
        lock (_gate)
        {
            removal = removingLayout ? CurrentLayoutRemoval() : null;
            if (removingLayout && (!_active || _work.IsRetiring || _pending || !CanOfferLayoutRemoval() ||
                removal is null || parameter is not string key || !StringComparer.Ordinal.Equals(key, removal.Key)))
                return ValueTask.CompletedTask;
            if (IsActionAvailable(command) != true || CurrentCuiPropertyInspection() is not { } current || CurrentSourceTab() is not { } tab)
                throw new InvalidOperationException("Select a supported current Text component before moving or removing it.");
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; inspection = current;
            text = CurrentEditorText(); _pending = true;
        }
        var edit = removingLayout ? DeveloperCuiTextChildEdit.Remove : command switch { "dev.move-cui-text-up" => DeveloperCuiTextChildEdit.MoveUp,
            "dev.move-cui-text-down" => DeveloperCuiTextChildEdit.MoveDown, "dev.remove-cui-text" => DeveloperCuiTextChildEdit.Remove,
            _ => throw new ArgumentOutOfRangeException(nameof(command)) };
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); var changed = false;
                try
                {
                    var result = await original.AwaitAsync(Task.Run(() => removal is null ? DeveloperCuiPropertyEditor.EditTextChild(inspection, text, edit, token)
                        : DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(inspection, text, inspection.RemovableLayoutDescendantCount!.Value, token), token)).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (CurrentSourceTab()?.Id != tabId || CurrentDraftRevision() != revision ||
                            !ReferenceEquals(CurrentCuiPropertyInspection(), inspection) || CurrentEditorText() != text ||
                            removingLayout && !ReferenceEquals(CurrentLayoutRemoval(), removal))
                        { SetCuiTextEditingStatus(removingLayout ? "The draft changed. Select the current container again."
                            : "The draft changed. Check CUI and select the current Text again."); return; }
                        if (removingLayout) _layoutRemoval = null;
                        if (result.Error is { } error) { SetCuiTextEditingStatus(error); return; }
                        if (result.Text == text) { SetCuiTextEditingStatus("The draft is unchanged."); return; }
                        InvokeOriginalSource(() => { UpdateCurrentDraftText(result.Text); return true; }); changed = true;
                        SetCuiTextEditingStatus((removingLayout ? "Container removed from this draft. Undo restores it and its children."
                            : edit == DeveloperCuiTextChildEdit.Remove ? "Text removed from the draft. Undo is available."
                            : "Text moved in the draft. Surrounding comments stayed in place. Undo is available.") +
                            " Check CUI to refresh the outline, and review before saving.");
                        _status = _cuiTextEditingStatus;
                    }).ConfigureAwait(false);
                    if (changed) { ScheduleManualRecoverySave(); ScheduleTaskRecoverySave(); }
                }
                catch (Exception error) { original.Retain(error); }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
}
