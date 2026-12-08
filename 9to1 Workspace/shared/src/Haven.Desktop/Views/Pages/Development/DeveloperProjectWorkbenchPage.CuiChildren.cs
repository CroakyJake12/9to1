using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private string _cuiNewTextId = "new-text", _cuiNewTextValue = "New text";
    private string _cuiNewStackId = "new-stack", _cuiNewStackText = "Stack item";
    private bool _draftPreviewAddingStack;
    private string _cuiTextChildStatus = "Select a Page or layout Container in the CUI outline.";
    private bool CanConfigureCuiTextChild() => CurrentCuiPropertyInspection() is { UnavailableReason: null, CanAddTextChild: true };
    private bool CanConfigureCuiStackChild() => IsCurrentCuiPreviewMounted() &&
        CurrentCuiPropertyInspection() is { UnavailableReason: null, CanAddVerticalStackChild: true };
    private bool ShowsCuiChildForm => _draftPreviewShowTextTools &&
        (_draftPreviewAddingStack ? CanConfigureCuiStackChild() : CanConfigureCuiTextChild());
    private void ToggleCuiChildForm(bool stack)
    {
        if (_pending || !(stack ? CanConfigureCuiStackChild() : CanConfigureCuiTextChild())) return;
        _draftPreviewShowTextTools = !_draftPreviewShowTextTools || _draftPreviewAddingStack != stack;
        _draftPreviewAddingStack = stack && _draftPreviewShowTextTools;
        OnCuiTextChildTargetChanged(CurrentCuiPropertyInspection());
    }
    private void OnCuiTextChildTargetChanged(DeveloperCuiPropertyInspection? inspection) =>
        _cuiTextChildStatus = inspection is not null && CanConfigureCuiTextChild()
            ? (_draftPreviewAddingStack ? "Add a Vertical Stack with an editable Text child inside " : "Add Text inside ") +
                inspection.AuthoredId + "."
            : "Select a Page, basic layout Container or literal Canvas. Other component types stay in source.";

    private bool TryGetCuiChildrenValue(string path, out object? value)
    {
        value = path switch
        {
            "CuiNewTextId" => _draftPreviewAddingStack ? _cuiNewStackId : _cuiNewTextId,
            "CuiNewTextValue" => _draftPreviewAddingStack ? _cuiNewStackText : _cuiNewTextValue,
            "CuiChildFormLabel" => _draftPreviewAddingStack ? "Add a Vertical Stack" : "Add a Text child",
            "CuiChildIdPlaceholder" => _draftPreviewAddingStack ? "new-stack" : "new-text",
            "CuiChildIdAccessibleName" => _draftPreviewAddingStack ? "Unique ID for the new Vertical Stack" : "Unique ID for the new Text component",
            "CuiChildTextAccessibleName" => _draftPreviewAddingStack ? "Visible starter text for the new Vertical Stack" : "Fixed text for the new component",
            "CuiTextChildStatus" => _cuiTextChildStatus,
            "CanConfigureCuiTextChild" => !_pending && CanConfigureCuiTextChild(),
            "CanEditCuiChildForm" => !_pending && ShowsCuiChildForm,
            "CanAddCuiTextChild" => IsActionAvailable("dev.add-cui-text-child"),
            "CanAddCuiStackChild" => IsActionAvailable("dev.add-cui-stack-child"),
            "CuiChildFormIsStack" => ShowsCuiChildForm && _draftPreviewAddingStack,
            "CuiChildFormIsText" => ShowsCuiChildForm && !_draftPreviewAddingStack,
            "CuiChildShowTextLauncher" => CanConfigureCuiTextChild() && (!_draftPreviewShowTextTools || !_draftPreviewAddingStack),
            "CuiChildShowStackLauncher" => CanConfigureCuiStackChild() && (!_draftPreviewShowTextTools || _draftPreviewAddingStack),
            "CuiChildStackLauncherLabel" => ShowsCuiChildForm && _draftPreviewAddingStack ? "Cancel" : "+ Add Stack",
            _ => null
        };
        return value is not null;
    }

    private ValueTask DispatchCuiChildAsync(bool stack, CancellationToken token)
    {
        long generation, revision; Guid tabId; DeveloperCuiPropertyInspection inspection; string text, childId, value;
        lock (_gate)
        {
            if (IsActionAvailable(stack ? "dev.add-cui-stack-child" : "dev.add-cui-text-child") != true ||
                CurrentCuiPropertyInspection() is not { } current || CurrentSourceTab() is not { } tab)
                throw new InvalidOperationException("Select a current Page or layout Container before adding a component.");
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; inspection = current;
            text = CurrentEditorText(); childId = stack ? _cuiNewStackId : _cuiNewTextId;
            value = stack ? _cuiNewStackText : _cuiNewTextValue; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); var changed = false;
                try
                {
                    var result = await original.AwaitAsync(Task.Run(() => stack
                        ? DeveloperCuiPropertyEditor.AddVerticalStackChild(inspection, text, childId, value, token)
                        : DeveloperCuiPropertyEditor.AddTextChild(inspection, text, childId, value, token), token)).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (CurrentSourceTab()?.Id != tabId || CurrentDraftRevision() != revision ||
                            !ReferenceEquals(CurrentCuiPropertyInspection(), inspection) || CurrentEditorText() != text ||
                            (stack ? _cuiNewStackId : _cuiNewTextId) != childId || (stack ? _cuiNewStackText : _cuiNewTextValue) != value)
                        { _cuiTextChildStatus = "The draft or new text changed. Check CUI and try again."; return; }
                        if (result.Error is { } error) { _cuiTextChildStatus = error; return; }
                        if (result.Text == text) { _cuiTextChildStatus = "The draft is unchanged."; return; }
                        InvokeOriginalSource(() => { UpdateCurrentDraftText(result.Text); return true; }); changed = true;
                        _draftPreviewShowTextTools = false;
                        _draftPreviewAddingStack = false;
                        _cuiTextChildStatus = (stack ? "Vertical Stack" : "Text") + " added to the draft. You can undo it or review before saving.";
                        _status = _cuiTextChildStatus;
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
