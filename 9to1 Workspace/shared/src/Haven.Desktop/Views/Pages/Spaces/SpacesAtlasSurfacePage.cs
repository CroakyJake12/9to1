using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Views.Pages.Home;
using HavenOS.Apps.Spaces.Atlas;
using HavenOS.Apps.Spaces.UI.Atlas;

namespace Haven.Desktop.Views.Pages.Spaces;

/// <summary>Canonical Atlas V8 secondary surfaces for Spaces (subagents, subagent detail,
/// work log, generated files, export recovery, presentation working state, and
/// canvas working state). Each surface loads its authored CUI document from HavenOS.Spaces and
/// binds strictly to observed state; unbound actions fail closed. The Assumptions Bank
/// (spaces-assumptions) is deliberately not duplicated here: its canonical home is the
/// per-task tab in SpaceTaskWidget (SpaceTaskWidgetPage.Assumptions.cs).</summary>
public enum SpacesAtlasSurfaceKind
{
    Subagents = 0,
    SubagentDetail = 1,
    WorkLog = 2,
    GeneratedFiles = 3,
    ExportRecovery = 4,
    PresentWorking = 5,
    CanvasWorking = 6
}

/// <summary>Observed state bundle projected into a hosted <see cref="SpacesAtlasSurfacePage"/>.
/// Callers populate only the observed slice for the active surface; absent slices render honest
/// empty/unavailable states rather than synthetic rows.</summary>
public sealed record SpacesAtlasSurfaceSnapshot(
    SpacesSubagentsState? Subagents = null,
    SpacesSubagentDetailState? SubagentDetail = null,
    string? WorkLogSummary = null,
    IReadOnlyList<SpacesWorkLogEntry>? WorkLogEntries = null,
    IReadOnlyList<SpacesGeneratedFileReceipt>? GeneratedFiles = null,
    SpacesExportFailureRecord? ExportRecovery = null,
    SpacesLiveArtifactWorkingState? PresentWorking = null,
    SpacesLiveArtifactWorkingState? CanvasWorking = null)
{
    public static SpacesAtlasSurfaceSnapshot Empty { get; } = new();
}

/// <summary>Hosts one of the seven authored Spaces Atlas V8 CUI surfaces inside the Haven.Desktop
/// Spaces workspace mount region. Never fabricates rows or actions when unbound.</summary>
public sealed class SpacesAtlasSurfacePage : UserControl
{
    private readonly SpacesAtlasCuiBindingsBase _bindings;
    private readonly CuiControlLoader _loader = new(HomeAppsCuiDocument.CreateControlRegistry());
    private SpacesAtlasSurfaceSnapshot _snapshot;

    public SpacesAtlasSurfaceKind SurfaceKind { get; }
    public string CanonicalSurfaceId { get; }

    public SpacesAtlasSurfacePage(
        SpacesAtlasSurfaceKind kind,
        SpacesAtlasSurfaceSnapshot? initialSnapshot = null,
        Func<string, object?, CancellationToken, ValueTask>? dispatch = null)
    {
        SurfaceKind = kind;
        CanonicalSurfaceId = GetCanonicalSurfaceId(kind);
        _snapshot = initialSnapshot ?? SpacesAtlasSurfaceSnapshot.Empty;
        _bindings = CreateBindings(kind, () => _snapshot, dispatch);
        _loader.SetBindingContext(_bindings);
        _loader.SetActionDispatcher(_bindings);
        var document = LoadDocument(kind);
        var (tree, diagnostics) = _loader.TryLoad(document);
        if (tree is not Control root || diagnostics.Count > 0)
            throw new InvalidOperationException($"Failed to load Spaces Atlas CUI surface '{CanonicalSurfaceId}' ({diagnostics.Count} diagnostic(s)).");
        _loader.WireBindings(root);
        Content = root;
    }

    public void UpdateSnapshot(SpacesAtlasSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        _bindings.Refresh();
    }

    internal SpacesAtlasCuiBindingsBase Bindings => _bindings;

    public static string GetCanonicalSurfaceId(SpacesAtlasSurfaceKind kind) => kind switch
    {
        SpacesAtlasSurfaceKind.Subagents => "spaces-subagents",
        SpacesAtlasSurfaceKind.SubagentDetail => "spaces-subagent-detail",
        SpacesAtlasSurfaceKind.WorkLog => "spaces-work-log",
        SpacesAtlasSurfaceKind.GeneratedFiles => "spaces-generated-files",
        SpacesAtlasSurfaceKind.ExportRecovery => "spaces-export-recovery",
        SpacesAtlasSurfaceKind.PresentWorking => "spaces-present-working",
        SpacesAtlasSurfaceKind.CanvasWorking => "spaces-canvas-working",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Spaces Atlas surface kind.")
    };

    public static bool TryParseCanonicalSurfaceId(string? value, out SpacesAtlasSurfaceKind kind)
    {
        switch (value)
        {
            case "spaces-subagents": kind = SpacesAtlasSurfaceKind.Subagents; return true;
            case "spaces-subagent-detail": kind = SpacesAtlasSurfaceKind.SubagentDetail; return true;
            // "spaces-assumptions" deliberately fails closed here: the canonical
            // Assumptions Bank is the per-task SpaceTaskWidget tab, not this host.
            case "spaces-work-log": kind = SpacesAtlasSurfaceKind.WorkLog; return true;
            case "spaces-generated-files": kind = SpacesAtlasSurfaceKind.GeneratedFiles; return true;
            case "spaces-export-recovery": kind = SpacesAtlasSurfaceKind.ExportRecovery; return true;
            case "spaces-present-working": kind = SpacesAtlasSurfaceKind.PresentWorking; return true;
            case "spaces-canvas-working": kind = SpacesAtlasSurfaceKind.CanvasWorking; return true;
            default: kind = default; return false;
        }
    }

    private static CuiDocument LoadDocument(SpacesAtlasSurfaceKind kind) => kind switch
    {
        SpacesAtlasSurfaceKind.Subagents => SpacesAtlasSurfaceCuiDocuments.LoadSubagents(),
        SpacesAtlasSurfaceKind.SubagentDetail => SpacesAtlasSurfaceCuiDocuments.LoadSubagentDetail(),
        SpacesAtlasSurfaceKind.WorkLog => SpacesAtlasSurfaceCuiDocuments.LoadWorkLog(),
        SpacesAtlasSurfaceKind.GeneratedFiles => SpacesAtlasSurfaceCuiDocuments.LoadGeneratedFiles(),
        SpacesAtlasSurfaceKind.ExportRecovery => SpacesAtlasSurfaceCuiDocuments.LoadExportRecovery(),
        SpacesAtlasSurfaceKind.PresentWorking => SpacesAtlasSurfaceCuiDocuments.LoadPresentWorking(),
        SpacesAtlasSurfaceKind.CanvasWorking => SpacesAtlasSurfaceCuiDocuments.LoadCanvasWorking(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Spaces Atlas surface kind.")
    };

    private static SpacesAtlasCuiBindingsBase CreateBindings(
        SpacesAtlasSurfaceKind kind,
        Func<SpacesAtlasSurfaceSnapshot> snapshot,
        Func<string, object?, CancellationToken, ValueTask>? dispatch) => kind switch
    {
        SpacesAtlasSurfaceKind.Subagents => new SpacesSubagentsCuiBindings(
            () => snapshot().Subagents ?? new SpacesSubagentsState("Subagents", "No observed subagent runs.", []),
            dispatch),
        SpacesAtlasSurfaceKind.SubagentDetail => new SpacesSubagentDetailCuiBindings(
            () => snapshot().SubagentDetail ?? new SpacesSubagentDetailState(
                string.Empty, "Subagent detail", "Unavailable", "No observed subagent is selected.",
                "None", "None", "Unavailable", false, false, []),
            dispatch),
        SpacesAtlasSurfaceKind.WorkLog => new SpacesWorkLogCuiBindings(
            () => snapshot().WorkLogSummary ?? "No observed work-log entries.",
            () => snapshot().WorkLogEntries ?? [],
            dispatch),
        SpacesAtlasSurfaceKind.GeneratedFiles => new SpacesGeneratedFilesCuiBindings(
            () => snapshot().GeneratedFiles ?? [],
            dispatch),
        SpacesAtlasSurfaceKind.ExportRecovery => new SpacesExportRecoveryCuiBindings(
            () => snapshot().ExportRecovery ?? new SpacesExportFailureRecord(
                string.Empty, "Export recovery", "Unknown", "Unavailable", 0,
                "No observed export failure is active.", false, false, false, false),
            dispatch),
        SpacesAtlasSurfaceKind.PresentWorking => new SpacesLiveArtifactWorkingCuiBindings(
            "present-working",
            () => snapshot().PresentWorking ?? new SpacesLiveArtifactWorkingState(
                string.Empty, "Presentation", "Idle", "No active slide edit.", false, false, []),
            dispatch),
        SpacesAtlasSurfaceKind.CanvasWorking => new SpacesLiveArtifactWorkingCuiBindings(
            "canvas-working",
            () => snapshot().CanvasWorking ?? new SpacesLiveArtifactWorkingState(
                string.Empty, "Canvas", "Idle", "No active canvas edit.", false, false, []),
            dispatch),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Spaces Atlas surface kind.")
    };
}
