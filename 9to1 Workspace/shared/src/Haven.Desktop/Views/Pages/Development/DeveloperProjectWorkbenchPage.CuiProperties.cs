using System.Globalization;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record CuiPropertyItem(string SelectionKey, string Label, string Details, bool CanSelect);
    private DeveloperCuiPropertyInspection? _cuiPropertyInspection;
    private Guid _cuiPropertyTabId, _cuiPropertyAnalysisId;
    private string? _cuiPropertyName;
    private (Guid InspectionId, string Property, string Value)? _cuiRefusedProperty;
    private string _canvasSizeWidth = "", _canvasSizeHeight = "", _canvasSizeStatus = "";

    private bool CanEditSelectedCanvasSize() => ShowsCuiVisualEditor && !_pending &&
        CurrentCuiPropertyInspection()?.CanvasResizeSize is not null;

    private Avalonia.Size? ProposedCanvasSize()
    {
        if (CurrentCuiPropertyInspection()?.CanvasResizeSize is not { } before ||
            !DeveloperCuiPropertyEditor.IsValidCanvasDimension(_canvasSizeWidth) ||
            !DeveloperCuiPropertyEditor.IsValidCanvasDimension(_canvasSizeHeight))
            return null;
        var size = new Avalonia.Size(double.Parse(_canvasSizeWidth, CultureInfo.InvariantCulture),
            double.Parse(_canvasSizeHeight, CultureInfo.InvariantCulture));
        return size == before ? null : size;
    }

    private string _cuiPropertyDraftValue = "", _cuiPropertyStatus = "Select a named component in the CUI outline to inspect its existing properties.";

    private DeveloperCuiPropertyInspection? CurrentCuiPropertyInspection() => CurrentSourceTab()?.Id == _cuiPropertyTabId &&
        CurrentCuiAnalysis() is { } analysis && analysis.Id == _cuiPropertyAnalysisId &&
        _cuiPropertyInspection is { } inspection && inspection.ContentSha256 == analysis.ContentSha256 ? inspection : null;
    private DeveloperCuiInspectableProperty? SelectedCuiProperty() => CurrentCuiPropertyInspection()?.Properties.SingleOrDefault(property => property.Name == _cuiPropertyName);
    private void SetCuiPropertyInspection(Guid tabId, Guid analysisId, DeveloperCuiPropertyInspection? inspection)
    {
        // Keep all Add forms tied to the exact component and source that opened them.
        if (_draftPreviewShowTextTools && (tabId != _cuiPropertyTabId ||
            !StringComparer.Ordinal.Equals(inspection?.AuthoredId, _cuiPropertyInspection?.AuthoredId) ||
            !StringComparer.Ordinal.Equals(inspection?.ContentSha256, _cuiPropertyInspection?.ContentSha256)))
        {
            _draftPreviewShowTextTools = false;
            _draftPreviewChildKind = CuiChildFormKind.Text;
        }
        _layoutRemoval = null;
        _canvasPositionForm = null;
        // Preserve the edited property across a same-element re-inspection (the
        // post-edit visual refresh re-selects the element); on a fresh selection
        // pre-select the first editable literal so its editor and Update button
        // are visible immediately instead of requiring a second, undiscoverable
        // click (P0: "properties are missing").
        var previousName = _cuiPropertyInspection?.AuthoredId == inspection?.AuthoredId ? _cuiPropertyName : null;
        _cuiPropertyTabId = tabId; _cuiPropertyAnalysisId = analysisId; _cuiPropertyInspection = inspection;
        _cuiPropertyName = null; _cuiPropertyDraftValue = ""; _cuiRefusedProperty = null;
        var preselected = inspection?.Properties.FirstOrDefault(property => property.CanEdit && property.Name == previousName)
            ?? inspection?.Properties.FirstOrDefault(property => property.CanEdit);
        if (preselected is not null) { _cuiPropertyName = preselected.Name; _cuiPropertyDraftValue = preselected.Value; }
        _canvasSizeStatus = "";
        _canvasSizeWidth = inspection?.CanvasResizeSize?.Width.ToString("R", CultureInfo.InvariantCulture) ?? "";
        _canvasSizeHeight = inspection?.CanvasResizeSize?.Height.ToString("R", CultureInfo.InvariantCulture) ?? "";
        OnCuiTextChildTargetChanged(inspection);
        OnCuiTextEditingTargetChanged(inspection);
        _cuiPropertyStatus = inspection?.UnavailableReason ?? (inspection is null
            ? "This component has no authored id. Add a unique id in source before property editing."
            : preselected is not null
                ? $"{inspection.ComponentType} #{inspection.AuthoredId}: {preselected.Name} ({preselected.LanguageType}) is selected below — change its value, then choose Update property in draft. Choose another editable property above to edit that one instead. Bindings and structured values remain code-defined; review is required before saving." +
                    (inspection.Properties.Count > 100 ? " Showing the first 100 attributes." : "")
                : $"{inspection.ComponentType} #{inspection.AuthoredId}: no editable literal attributes. Bindings and structured values remain code-defined and are listed with their reason below." +
                    (inspection.Properties.Count > 100 ? " Showing the first 100 attributes." : ""));
    }
    private bool TryGetCuiPropertyValue(string path, out object? value)
    {
        var inspection = CurrentCuiPropertyInspection(); var property = SelectedCuiProperty();
        var propertyRefused = _cuiRefusedProperty is { } refused && inspection?.Id == refused.InspectionId &&
            property is { CanEdit: true } && property.Name == refused.Property && _cuiPropertyDraftValue == refused.Value;
        var canReorder = inspection is { CanRemoveText: true } or { CanMoveTextUp: true } or { CanMoveTextDown: true };
        var canAdd = inspection is { CanAddTextChild: true, UnavailableReason: null };
        var note = inspection?.UnavailableReason ?? (inspection is not null && !inspection.Properties.Take(100).Any(item => item.CanEdit)
            ? "No editable literal properties. Bindings and resources remain in source." : "");
        value = path switch
        {
            "CuiInspectorHasCanvasSize" => inspection?.CanvasResizeSize is not null,
            "CuiCanvasSizeWidth" => inspection?.CanvasResizeSize is not null ? _canvasSizeWidth : "",
            "CuiCanvasSizeHeight" => inspection?.CanvasResizeSize is not null ? _canvasSizeHeight : "",
            "CanEditCuiCanvasSize" => CanEditSelectedCanvasSize(),
            "CanApplyCuiCanvasSize" => IsActionAvailable("dev.resize-cui-canvas-child"),
            "HasCuiCanvasSizeStatus" => inspection?.CanvasResizeSize is not null && _canvasSizeStatus.Length != 0,
            "CuiCanvasSizeStatus" => inspection?.CanvasResizeSize is not null ? _canvasSizeStatus : "",
            "CuiInspectorHasSelection" => inspection is not null,
            "CuiInspectorHeading" => inspection is null ? "" : $"{inspection.ComponentType} #{inspection.AuthoredId}",
            "CuiInspectorNote" => note,
            "CuiInspectorHasNote" => note.Length != 0,
            "CuiInspectorHasProperty" => property is { CanEdit: true },
            "CuiInspectorHasPropertyRefusal" => propertyRefused,
            "CuiInspectorPropertyRefusal" => propertyRefused ? _cuiPropertyStatus : "",
            "CuiInspectorCanReorderText" => canReorder,
            "CuiInspectorCanAddText" => canAdd,
            "CuiInspectorHasTextTools" => canReorder || canAdd,
            "CuiEditableProperties" => inspection is null ? Array.Empty<CuiPropertyItem>() : inspection.Properties.Take(100)
                .Select((item, index) => (item, index)).Where(pair => pair.item.CanEdit).Select(pair => new CuiPropertyItem(
                    PropertyKey(inspection, pair.index), char.ToUpperInvariant(pair.item.Name[0]) + pair.item.Name[1..], "Editable literal attribute", !_pending)).ToArray(),
            "CuiPropertyStatus" => CurrentSourceTab()?.Id == _cuiPropertyTabId && CurrentCuiAnalysis() is { } analysis && analysis.Id == _cuiPropertyAnalysisId
                ? _cuiPropertyStatus : "Check the current CUI draft and select a uniquely named component in its outline. Existing literal attributes in XML-shaped CUI are editable; shorthand and bindings stay code-defined.",
            "CuiInspectableProperties" => inspection is null ? Array.Empty<CuiPropertyItem>() : inspection.Properties.Take(100).Select((item, index) => new CuiPropertyItem(
                PropertyKey(inspection, index), item.Name + " — " + item.LanguageType, item.UnavailableReason ?? "Editable literal attribute", !_pending && item.CanEdit)).ToArray(),
            "CuiSelectedProperty" => property is null ? "Choose an editable property." : $"{inspection!.AuthoredId} / {property.Name} ({property.LanguageType})",
            "CuiPropertyDraftValue" => property is null ? "" : _cuiPropertyDraftValue,
            "CanEditCuiProperty" => !_pending && property is { CanEdit: true },
            "CanChangeCuiProperty" => IsActionAvailable("dev.change-cui-property"),
            _ => null
        };
        return value is not null;
    }
    private static string PropertyKey(DeveloperCuiPropertyInspection inspection, int index) =>
        inspection.Id.ToString("D") + ":" + index.ToString(CultureInfo.InvariantCulture);

    private ValueTask SelectCuiProperty(object? parameter)
    {
        long generation; DeveloperCuiPropertyInspection inspection; DeveloperCuiInspectableProperty property;
        lock (_gate)
        {
            if (IsActionAvailable("dev.select-cui-property") != true || CurrentCuiPropertyInspection() is not { } current || parameter is not string key)
                throw new InvalidOperationException("Select a current component and one of its editable literal properties.");
            var index = Enumerable.Range(0, Math.Min(100, current.Properties.Count)).SingleOrDefault(candidate => PropertyKey(current, candidate) == key, -1);
            if (index < 0 || !current.Properties[index].CanEdit) throw new InvalidOperationException("This property is stale, unsupported or code-defined.");
            generation = _generation; inspection = current; property = current.Properties[index];
        }
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation)); original.DemandPublication();
            lock (_gate)
            {
                if (IsActionAvailable("dev.select-cui-property") != true || !ReferenceEquals(CurrentCuiPropertyInspection(), inspection))
                    throw new InvalidOperationException("This property inspection is no longer current.");
                _cuiPropertyName = property.Name; _cuiPropertyDraftValue = property.Value; _cuiRefusedProperty = null;
                _cuiPropertyStatus = "Edit this literal, then update the draft. Source saving still requires review and Home permission.";
            }
            NotifyOriginal(original);
        });
        return ValueTask.CompletedTask;
    }

    private ValueTask DispatchCuiPropertyChangeAsync(CancellationToken token, Avalonia.Point? canvasDelta = null, bool resizeCanvas = false,
        Avalonia.Size? canvasGestureSize = null, bool setCanvasPosition = false)
    {
        CanvasPositionForm? positionForm;
        Avalonia.Point? canvasPosition;
        long generation, revision; Guid tabId; DeveloperCuiPropertyInspection inspection; string? property; string value, text, width, height;
        Avalonia.Size? canvasSize;
        lock (_gate)
        {
            if (!_active || _work.IsRetiring || _pending || CurrentCuiPropertyInspection() is not { } current || CurrentSourceTab() is not { } tab ||
                (resizeCanvas ? canvasGestureSize is not null
                    ? !CanEditSelectedCanvasSize() || !IsCurrentCuiPreviewMounted()
                    : IsActionAvailable("dev.resize-cui-canvas-child") != true
                    : setCanvasPosition ? IsActionAvailable("dev.set-cui-canvas-position") != true
                    : canvasDelta is not null ? !current.CanDragCanvasChild || !IsCurrentCuiPreviewMounted()
                    : IsActionAvailable("dev.change-cui-property") != true || _cuiPropertyName is null))
                throw new InvalidOperationException("Select an editable current literal before updating the draft.");
            generation = _generation; revision = CurrentDraftRevision(); tabId = tab.Id; inspection = current;
            property = _cuiPropertyName; value = _cuiPropertyDraftValue; text = CurrentEditorText();
            width = _canvasSizeWidth; height = _canvasSizeHeight;
            canvasSize = resizeCanvas ? canvasGestureSize ?? ProposedCanvasSize() : null;
            _cuiRefusedProperty = null;
            positionForm = setCanvasPosition ? CurrentCanvasPositionForm() : null;
            canvasPosition = positionForm is null ? null : ProposedCanvasPosition(positionForm);
            if (setCanvasPosition && canvasPosition is null)
                throw new InvalidOperationException("Select a current Canvas item and enter valid percentages.");
            _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation)); var changed = false;
                try
                {
                    var (result, updatedAnalysis, updatedInspection) = await original.AwaitAsync(Task.Run(() =>
                    {
                        var change = canvasSize is { } size
                            ? DeveloperCuiPropertyEditor.ResizeCanvasChild(inspection, text, size, token)
                            : canvasPosition is { } position ? DeveloperCuiPropertyEditor.SetCanvasChildPosition(inspection, text, position, token)
                            : canvasDelta is { } delta ? DeveloperCuiPropertyEditor.MoveCanvasChild(inspection, text, delta, token)
                            : DeveloperCuiPropertyEditor.Change(inspection, text, property!, value, token);
                        if (change.Error is not null || change.Text == text) return (change, null, null);
                        var outline = DeveloperCuiSourceAnalysis.Analyze(inspection.RelativePath, change.Text, token);
                        var selected = DeveloperCuiPropertyEditor.Inspect(inspection.RelativePath, change.Text, inspection.AuthoredId, token);
                        return (change, (DeveloperCuiSourceObservation?)outline, (DeveloperCuiPropertyInspection?)selected);
                    }, token)).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        if (CurrentSourceTab() is not { } current || current.Id != tabId || CurrentDraftRevision() != revision ||
                            !ReferenceEquals(CurrentCuiPropertyInspection(), inspection) || _cuiPropertyName != property || _cuiPropertyDraftValue != value || CurrentEditorText() != text ||
                            (resizeCanvas && (!ShowsCuiVisualEditor || _canvasSizeWidth != width || _canvasSizeHeight != height)) ||
                            (setCanvasPosition && !ReferenceEquals(CurrentCanvasPositionForm(), positionForm)))
                        { _cuiPropertyStatus = "Source or inspector input changed. Inspect the current component again before updating its draft."; return; }
                        if (result.Error is { } error)
                        {
                            _cuiPropertyStatus = error;
                            if (resizeCanvas) _canvasSizeStatus = error;
                            else if (positionForm is not null) _canvasPositionForm = positionForm with { Error = error };
                            else if (canvasDelta is null && property is not null)
                                _cuiRefusedProperty = (inspection.Id, property, value);
                            return;
                        }
                        if (result.Text == text) { _cuiPropertyStatus = "This literal leaves the source unchanged."; return; }
                        InvokeOriginalSource(() => { UpdateCurrentDraftText(result.Text); return true; }); changed = true;
                        if (updatedAnalysis is not null)
                        {
                            current.CuiAnalysis = updatedAnalysis;
                            current.CuiAnalysisText = result.Text;
                            current.CuiAnalysisRevision = CurrentDraftRevision();
                            current.CuiProblemOffset = 0;
                            SetCuiPropertyInspection(tabId, updatedAnalysis.Id, updatedInspection);
                            if (updatedInspection?.Properties.FirstOrDefault(item => item.CanEdit && item.Name.Equals(canvasDelta is not null || setCanvasPosition ? "Position" : property, StringComparison.OrdinalIgnoreCase)) is { } attribute)
                            {
                                _cuiPropertyName = attribute.Name;
                                _cuiPropertyDraftValue = attribute.Value;
                            }
                        }
                        _cuiPropertyStatus = resizeCanvas ? "Updated both dimensions in the draft. Undo restores both."
                            : "Updated the draft. Undo is available; review before saving.";
                        _status = _cuiPropertyStatus;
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
