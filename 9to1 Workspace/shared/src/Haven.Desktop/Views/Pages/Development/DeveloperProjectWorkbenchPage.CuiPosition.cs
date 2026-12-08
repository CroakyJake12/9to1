using System.Globalization;
using Avalonia;
using CakeOS.Cui.Runtime;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record CanvasPositionForm(DeveloperCuiPropertyInspection Inspection, Point Before, string X, string Y,
        string Error = "");
    private CanvasPositionForm? _canvasPositionForm;

    private bool CanOfferCanvasPosition() => ShowsCuiVisualEditor && ShowsCuiComponentsRail &&
        !ShowsSavedLandingInVisual() && !ShowsCuiChildForm && CurrentLayoutRemoval() is null &&
        IsCurrentCuiPreviewMounted() && CurrentCuiPropertyInspection() is { } inspection &&
        DeveloperCuiPropertyEditor.TryGetCanvasChildPosition(inspection, out _);

    private CanvasPositionForm? CurrentCanvasPositionForm() => _canvasPositionForm is { } form &&
        ReferenceEquals(form.Inspection, CurrentCuiPropertyInspection()) && CanOfferCanvasPosition() ? form : null;

    private static Point? ProposedCanvasPosition(CanvasPositionForm form)
    {
        if (form.X.Length > 24 || form.Y.Length > 24 || form.X.Contains(',') || form.Y.Contains(',') ||
            !CuiCanvasCoordinates.TryParse(form.X + "," + form.Y, out var point))
            return null;
        return point;
    }

    private void ChangeCanvasPosition(string path, string text)
    {
        if (!_pending && CurrentCanvasPositionForm() is { } form)
            _canvasPositionForm = path == "CuiCanvasPositionX" ? form with { X = text, Error = "" } : form with { Y = text, Error = "" };
    }

    private void SetCanvasPositionForm(bool open, CancellationToken token)
    {
        long generation; lock (_gate) generation = _generation;
        _work.RunSynchronous(original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            original.DemandPublication();
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (IsActionAvailable(open ? "dev.begin-cui-canvas-position" : "dev.cancel-cui-canvas-position") != true)
                    return;
                CancelPendingCuiCanvasGesture();
                _canvasPositionForm = open && CurrentCuiPropertyInspection() is { } inspection &&
                    DeveloperCuiPropertyEditor.TryGetCanvasChildPosition(inspection, out var anchor)
                    ? new(inspection, anchor, anchor.X.ToString("R", CultureInfo.InvariantCulture),
                        anchor.Y.ToString("R", CultureInfo.InvariantCulture))
                    : null;
            }
            NotifyOriginal(original);
        });
    }

    private bool TryGetCuiPositionValue(string path, out object? value)
    {
        if (path is not ("CuiShowCanvasMove" or "CuiShowCanvasPosition" or "CuiCanvasPositionTitle" or
            "CuiCanvasPositionX" or "CuiCanvasPositionY" or "CanStartCuiCanvasPosition" or "CanEditCuiCanvasPosition" or "CanApplyCuiCanvasPosition" or
            "CuiHasCanvasPositionError" or "CuiCanvasPositionError"))
        { value = null; return false; }
        var form = CurrentCanvasPositionForm();
        value = path switch
        {
            "CuiShowCanvasMove" => form is null && CanOfferCanvasPosition(),
            "CuiShowCanvasPosition" => form is not null,
            "CuiCanvasPositionTitle" => form is null ? "Position" : "Position of " + form.Inspection.AuthoredId,
            "CuiCanvasPositionX" => form?.X ?? "",
            "CuiCanvasPositionY" => form?.Y ?? "",
            "CanStartCuiCanvasPosition" => IsActionAvailable("dev.begin-cui-canvas-position"),
            "CanEditCuiCanvasPosition" => form is not null && !_pending,
            "CanApplyCuiCanvasPosition" => IsActionAvailable("dev.set-cui-canvas-position"),
            "CuiHasCanvasPositionError" => form?.Error.Length > 0,
            "CuiCanvasPositionError" => form?.Error ?? "",
            _ => null
        };
        return value is not null;
    }
}
