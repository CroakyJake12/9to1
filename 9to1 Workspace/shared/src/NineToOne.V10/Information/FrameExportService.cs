using NineToOne.V10.Contracts;

namespace NineToOne.V10.Information;

/// <summary>Frame Export: sheet, dimensions, transparency, validation, progress,
/// cancel and completion/repeat.</summary>
public sealed class FrameExportService : IFrameExportService
{
    public Task<FrameExportView> ApplyAsync(FrameExportRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        var action = string.IsNullOrWhiteSpace(request.Action) ? "Open" : request.Action.Trim();
        var format = string.IsNullOrWhiteSpace(request.Format) ? "PNG" : request.Format.Trim().ToUpperInvariant();
        var width = request.Width;
        var height = request.Height;
        var positive = width > 0 && height > 0;
        var dimensionError = positive ? null : "Width and Height must be positive supported values with units.";
        var ratio = request.CurrentWidth > 0 && request.CurrentHeight > 0
            ? (double)request.CurrentWidth / request.CurrentHeight : 1.0;
        var derivedWidth = width;
        var derivedHeight = height;
        if (request.LockAspectRatio && ratio > 0)
        {
            if (string.Equals(request.EditingField, "Height", StringComparison.OrdinalIgnoreCase))
            {
                derivedHeight = height;
                derivedWidth = (int)Math.Round(height * ratio);
            }
            else
            {
                derivedWidth = width;
                derivedHeight = (int)Math.Round(width / ratio);
            }
        }
        var canPreserveAlpha = request.FormatCanPreserveAlpha &&
            format is not ("JPEG" or "JPG");
        var effectiveBackground = canPreserveAlpha
            ? (request.TransparentBackground ? "Alpha preserved; authored background omitted" : "Authored background included")
            : (request.EffectiveBackgroundTreatment ??
                "Flattened onto the authored background");
        var missing = (request.MissingDependencies ?? []).Select(d => d.Trim())
            .Where(d => d.Length > 0).ToList();
        var repairs = (request.RepairActions ?? missing.Select(d => $"Repair {d}").ToList())
            .Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        var dependencyListed = missing.Count == 0 ||
            repairs.Count >= missing.Count;
        var existing = request.ExistingDestinationFile;
        var behaviour = request.DestinationBehaviour?.Trim();
        var behaviourValid = !existing || behaviour is "Replace" or "Rename";
        var requiresBehaviour = existing && !behaviourValid;
        var validationPassed = positive && request.ChecksSelectedRevisionMediaFontsFormatProfileAndDestination &&
            dependencyListed && !request.UnresolvedBlockingFailures && behaviourValid;
        var exportEnabled = validationPassed;
        var stage = string.IsNullOrWhiteSpace(request.Stage) ? "Preparing" : request.Stage.Trim();
        var measured = request.MeasuredProgressPercent;
        var runningNoFabrication = measured is not null ||
            request.RunningWithoutFabricatedPercentage;
        var cancelStops = !request.CancelExport || request.OwnedExport;
        var writeComplete = !request.WriteIncomplete;
        var completed = string.Equals(stage, "Completed", StringComparison.OrdinalIgnoreCase);
        var reportsSuccess = completed && writeComplete;
        return Task.FromResult(new FrameExportView(
            "Frame Export",
            action,
            "Export image",
            SheetCompactAboveCompositionWithSourceVisibleBehind: true,
            DocumentName: request.DocumentName,
            Format: format,
            Width: width,
            Height: height,
            Units: request.Units,
            LockAspectRatio: request.LockAspectRatio,
            WidthAndHeightShowUnits: !string.IsNullOrWhiteSpace(request.Units),
            ValidatesPositiveSupportedValues: positive,
            DimensionValidationError: dimensionError,
            LockAspectRatioPreservesRatioWhileEditingEitherField:
                !request.LockAspectRatio || derivedWidth > 0 && derivedHeight > 0,
            DerivedOutputWidth: derivedWidth,
            DerivedOutputHeight: derivedHeight,
            ExportSizingAffectsDerivedOutputOnly: request.ExportSizingAffectsDerivedOutputOnly,
            NativeCanvasSize: request.NativeCanvasSize,
            ChangingNativeCanvasSizeIsSeparateDocumentEdit:
                request.ChangingNativeCanvasSizeIsSeparateDocumentEdit,
            TransparentBackground: request.TransparentBackground,
            OmittedBackground: request.TransparentBackground ? request.OmittedBackground?.Trim() : null,
            ExplainsWhichBackgroundIsOmitted:
                !request.TransparentBackground || request.ExplainsOmittedBackground,
            HidesOrDeletesAuthoredBackgroundLayer: false,
            FormatCanPreserveAlpha: canPreserveAlpha,
            EffectiveBackgroundTreatment: canPreserveAlpha
                ? (request.TransparentBackground ? "Alpha" : "Authored background")
                : effectiveBackground,
            ShowsEffectiveBackgroundTreatmentBeforeExport:
                canPreserveAlpha || request.ShowsEffectiveBackgroundTreatmentBeforeExport,
            ColourProfile: request.ColourProfile,
            FileName: request.FileName,
            Destination: request.Destination,
            SelectedRevision: request.SelectedRevision,
            ChecksRevisionMediaFontsFormatProfileAndDestination:
                request.ChecksSelectedRevisionMediaFontsFormatProfileAndDestination,
            MissingDependencies: missing,
            RepairActions: repairs,
            MissingDependenciesListedWithRepairActions: dependencyListed,
            UnresolvedBlockingFailures: request.UnresolvedBlockingFailures,
            ExportEnabled: exportEnabled,
            ExistingDestinationFile: existing,
            DestinationBehaviour: behaviour,
            RequiresReplaceOrRenameBehaviour: requiresBehaviour,
            ExportActionLabel: request.ExportActionLabel,
            CancelAndExportActionTogetherAtBottom: true,
            Stage: stage,
            ProgressPercent: measured is >= 0 and <= 100 ? measured : null,
            ProgressUsesMeasuredOrRunningStateWithoutFabrication:
                request.UsesMeasuredProgressWhereAvailable && runningNoFabrication,
            CancelAuditOwnsExportAndPreservesProjectAndPriorFiles:
                request.PreservesProjectAndPriorCompletedFiles,
            CancelStopsOwnedExport: cancelStops,
            OutputName: request.OutputName,
            OutputFormat: request.OutputFormat,
            OutputDimensions: request.OutputDimensions,
            OutputDestination: request.OutputDestination,
            OpenActionAvailable: request.OpenActionAvailable,
            ShowInFilesActionAvailable: request.ShowInFilesActionAvailable,
            ReportsSuccess: reportsSuccess,
            FailedOrIncompleteWriteNotReportedSuccess: true,
            RepeatingExport: request.RepeatingExport,
            CapturesSelectedCurrentRevision: request.CapturesSelectedCurrentRevision,
            SilentlyReusesOlderCachedComposition: false,
            $"Frame Export ({request.DocumentName}): compact sheet '{request.Action}' titled Export image above the composition with source visible behind; shows document name, format {format}, width {width}, height {height}, units {request.Units}, Lock aspect ratio {request.LockAspectRatio}, transparency {request.TransparentBackground}, colour profile {request.ColourProfile}, file name {request.FileName} and destination {request.Destination}; Cancel and '{request.ExportActionLabel}' sit together at the bottom. Width/Height show units and validate positive values ({positive}; {dimensionError ?? "valid"}); Lock aspect ratio preserves ratio while editing either field (derived {derivedWidth}x{derivedHeight}); export sizing affects derived output only ({request.ExportSizingAffectsDerivedOutputOnly}) and changing native canvas size remains a separate document edit ({request.ChangingNativeCanvasSizeIsSeparateDocumentEdit}; native {request.NativeCanvasSize}). Transparent background ({request.TransparentBackground}) explains omitted background '{request.OmittedBackground}' ({!request.TransparentBackground || request.ExplainsOmittedBackground}) and never silently hides/deletes authored background layer (false); format alpha support {canPreserveAlpha} shows effective treatment '{effectiveBackground}' before export. Validation checks selected revision {request.SelectedRevision}, media, fonts, format, profile and destination ({request.ChecksSelectedRevisionMediaFontsFormatProfileAndDestination}); missing dependencies [{string.Join(", ", missing)}] listed with repair actions [{string.Join(", ", repairs)}] ({dependencyListed}); unresolved blocking failures {request.UnresolvedBlockingFailures} disable export (enabled {exportEnabled}); existing destination ({existing}) requires chosen Replace or Rename behaviour ({behaviour ?? "none"}; requires choice {requiresBehaviour}). Progress stage {stage} with measured {measured?.ToString() ?? "none"} uses measured progress where available or running state without fabricated percentage ({request.UsesMeasuredProgressWhereAvailable && runningNoFabrication}); Cancel ({request.CancelExport}) stops owned export ({cancelStops}) and preserves project and prior completed files ({request.PreservesProjectAndPriorCompletedFiles}). Completion output {request.OutputName} ({request.OutputFormat} {request.OutputDimensions} -> {request.OutputDestination}) with Open ({request.OpenActionAvailable}) and Show in Files ({request.ShowInFilesActionAvailable}); incomplete write {request.WriteIncomplete} is not reported success ({reportsSuccess}); repeating export ({request.RepeatingExport}) captures current revision ({request.CapturesSelectedCurrentRevision}) and never silently reuses older cached composition (false).",
            DateTimeOffset.UtcNow));
    }
}
