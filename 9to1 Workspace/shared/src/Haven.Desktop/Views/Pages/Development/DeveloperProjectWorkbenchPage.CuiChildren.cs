using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private enum CuiChildFormKind { Text, Stack, Canvas }
    private string _cuiNewTextId = "new-text", _cuiNewTextValue = "New text";
    private string _cuiNewStackId = "new-stack", _cuiNewStackText = "Stack item";
    private string _cuiNewCanvasId = "new-canvas", _cuiNewCanvasWidth = "320", _cuiNewCanvasHeight = "200";
    private CuiChildFormKind _draftPreviewChildKind;
    private bool AddingStack => _draftPreviewChildKind == CuiChildFormKind.Stack;
    private bool AddingCanvas => _draftPreviewChildKind == CuiChildFormKind.Canvas;
    private bool AddingText => _draftPreviewChildKind == CuiChildFormKind.Text;
    private string _cuiTextChildStatus = "Select a Page or layout Container in the CUI outline.";
    private bool CanConfigureCuiTextChild() => CurrentCuiPropertyInspection() is { UnavailableReason: null, CanAddTextChild: true };
    // No mounted-preview gate: DeveloperCuiPropertyEditor re-inspects the exact
    // source and compiles the static preview subset before publishing any
    // Stack/Canvas splice, so requiring a mounted preview here only hid the
    // "+ Add Stack/Canvas" controls until a successful Refresh (P0 visibility).
    private bool CanConfigureCuiLayoutChild() =>
        CurrentCuiPropertyInspection() is { UnavailableReason: null, CanAddStaticLayoutChild: true };
    private bool ShowsCuiChildForm => _draftPreviewShowTextTools &&
        (AddingText ? CanConfigureCuiTextChild() : CanConfigureCuiLayoutChild());

    private void ToggleCuiChildForm(CuiChildFormKind kind)
    {
        if (_pending || !(kind == CuiChildFormKind.Text ? CanConfigureCuiTextChild() : CanConfigureCuiLayoutChild())) return;
        _draftPreviewShowTextTools = !_draftPreviewShowTextTools || _draftPreviewChildKind != kind;
        _draftPreviewChildKind = _draftPreviewShowTextTools ? kind : CuiChildFormKind.Text;
        OnCuiTextChildTargetChanged(CurrentCuiPropertyInspection());
    }

    private void OnCuiTextChildTargetChanged(DeveloperCuiPropertyInspection? inspection) =>
        _cuiTextChildStatus = inspection is not null && CanConfigureCuiTextChild()
            ? AddingCanvas ? "The Canvas starts empty, with an editable outline. Width and height are in CUI units."
                : (AddingStack ? "Add a Vertical Stack with an editable Text child inside " : "Add Text inside ") + inspection.AuthoredId + "."
            : "Select a Page, basic layout Container or literal Canvas. Other component types stay in source.";

    private static string ChildCommand(CuiChildFormKind kind) => kind switch
    {
        CuiChildFormKind.Stack => "dev.add-cui-stack-child",
        CuiChildFormKind.Canvas => "dev.add-cui-canvas-child",
        _ => "dev.add-cui-text-child"
    };

    private bool ShowsLauncher(CuiChildFormKind kind) =>
        !GivesSplitPropertiesMoreRoom &&
        (kind == CuiChildFormKind.Text ? CanConfigureCuiTextChild() : CanConfigureCuiLayoutChild()) &&
        (!_draftPreviewShowTextTools || _draftPreviewChildKind == kind);

    private bool TryGetCuiChildrenValue(string path, out object? value)
    {
        value = path switch
        {
            "CuiNewTextId" => AddingCanvas ? _cuiNewCanvasId : AddingStack ? _cuiNewStackId : _cuiNewTextId,
            "CuiNewTextValue" => AddingStack ? _cuiNewStackText : _cuiNewTextValue,
            "CuiNewCanvasWidth" => _cuiNewCanvasWidth,
            "CuiNewCanvasHeight" => _cuiNewCanvasHeight,
            "CuiChildFormLabel" => ShowsCuiChildForm && CurrentCuiPropertyInspection() is { } parent
                ? (AddingCanvas ? "Add Canvas to " : AddingStack ? "Add Stack to " : "Add Text to ") + parent.AuthoredId
                : "Add a component",
            "CuiChildIdPlaceholder" => AddingCanvas ? "new-canvas" : AddingStack ? "new-stack" : "new-text",
            "CuiChildIdAccessibleName" => AddingCanvas ? "Unique ID for the new Canvas" : AddingStack ? "Unique ID for the new Vertical Stack" : "Unique ID for the new Text component",
            "CuiChildTextAccessibleName" => AddingStack ? "Visible starter text for the new Vertical Stack" : "Fixed text for the new component",
            "CuiTextChildStatus" => _cuiTextChildStatus,
            "CanConfigureCuiTextChild" => !_pending && CanConfigureCuiTextChild(),
            "CanEditCuiChildForm" => !_pending && ShowsCuiChildForm,
            "CanAddCuiTextChild" => IsActionAvailable(ChildCommand(CuiChildFormKind.Text)),
            "CanAddCuiStackChild" => IsActionAvailable(ChildCommand(CuiChildFormKind.Stack)),
            "CanAddCuiCanvasChild" => IsActionAvailable(ChildCommand(CuiChildFormKind.Canvas)),
            "CuiChildFormUsesText" => ShowsCuiChildForm && !AddingCanvas,
            "CuiChildFormIsCanvas" => ShowsCuiChildForm && AddingCanvas,
            "CuiChildFormIsStack" => ShowsCuiChildForm && AddingStack,
            "CuiChildFormIsText" => ShowsCuiChildForm && AddingText,
            "CuiChildShowTextLauncher" => ShowsLauncher(CuiChildFormKind.Text),
            "CuiChildShowStackLauncher" => ShowsLauncher(CuiChildFormKind.Stack),
            "CuiChildShowCanvasLauncher" => ShowsLauncher(CuiChildFormKind.Canvas),
            "CuiChildStackLauncherLabel" => ShowsCuiChildForm && AddingStack ? "Cancel" : "+ Add Stack",
            "CuiChildCanvasLauncherLabel" => ShowsCuiChildForm && AddingCanvas ? "Cancel" : "+ Add Canvas",
            _ => null
        };
        return value is not null;
    }

    private ValueTask DispatchCuiChildAsync(CuiChildFormKind kind, CancellationToken token)
    {
        long generation, revision; Guid tabId; DeveloperCuiPropertyInspection inspection; string text, childId, value, height;
        var stack = kind == CuiChildFormKind.Stack;
        var canvas = kind == CuiChildFormKind.Canvas;
        lock (_gate)
        {
            if (IsActionAvailable(ChildCommand(kind)) != true ||
                CurrentCuiPropertyInspection() is not { } current || CurrentSourceTab() is not { } tab)
                throw new InvalidOperationException("Select a current Page or layout Container before adding a component.");
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; inspection = current;
            text = CurrentEditorText(); childId = ReadId();
            value = ReadValue(); height = _cuiNewCanvasHeight; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); var changed = false;
                try
                {
                    var result = await original.AwaitAsync(Task.Run(() => kind switch
                    {
                        CuiChildFormKind.Canvas => DeveloperCuiPropertyEditor.AddCanvasChild(inspection, text, childId, value, height, token),
                        CuiChildFormKind.Stack => DeveloperCuiPropertyEditor.AddVerticalStackChild(inspection, text, childId, value, token),
                        _ => DeveloperCuiPropertyEditor.AddTextChild(inspection, text, childId, value, token)
                    }, token)).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (CurrentSourceTab()?.Id != tabId || CurrentDraftRevision() != revision ||
                            !ReferenceEquals(CurrentCuiPropertyInspection(), inspection) || CurrentEditorText() != text ||
                            ReadId() != childId || ReadValue() != value || canvas && _cuiNewCanvasHeight != height)
                        { _cuiTextChildStatus = "The draft or new text changed. Check CUI and try again."; return; }
                        if (result.Error is { } error) { _cuiTextChildStatus = error; return; }
                        if (result.Text == text) { _cuiTextChildStatus = "The draft is unchanged."; return; }
                        InvokeOriginalSource(() => { UpdateCurrentDraftText(result.Text); return true; }); changed = true;
                        _draftPreviewShowTextTools = false;
                        _draftPreviewChildKind = CuiChildFormKind.Text;
                        _cuiTextChildStatus = (canvas ? "Canvas" : stack ? "Vertical Stack" : "Text") + " added to the draft. You can undo it or review before saving.";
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

        string ReadId() => canvas ? _cuiNewCanvasId : stack ? _cuiNewStackId : _cuiNewTextId;
        string ReadValue() => canvas ? _cuiNewCanvasWidth : stack ? _cuiNewStackText : _cuiNewTextValue;
    }
}
