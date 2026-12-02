namespace HavenOS.Apps.Dev;

/// <summary>Live Reload operating mode. Automatic coalesces and builds on threshold/debounce; Manual only builds on explicit request; Paused queues without building.</summary>
public enum DeveloperLiveReloadMode { Automatic, Manual, Paused }

/// <summary>The live-status indicator state for a target (ED-BUILD-LIVE-004).</summary>
public enum DeveloperLiveReloadStatus { Watching, Queued, Compiling, Running, Failed, Paused, Unavailable }

/// <summary>A saved configuration identifying the exact target, environment, toolchain, build adapter and authorised project root. It carries no executable command; execution stays behind the existing trust/mutation/admission pipeline.</summary>
public sealed record DeveloperLiveReloadConfiguration(Guid ProjectId, string TargetId, string EnvironmentId, string ToolchainId, string BuildAdapterId, Guid AuthorizedRootId, int ChangeThreshold, TimeSpan Debounce, TimeSpan MaximumWait)
{
    public DeveloperLiveReloadConfiguration Capture()
    {
        if (ProjectId == Guid.Empty || AuthorizedRootId == Guid.Empty) throw new InvalidDataException("A live reload configuration requires a project and authorised root identity.");
        if (string.IsNullOrWhiteSpace(TargetId) || string.IsNullOrWhiteSpace(EnvironmentId) || string.IsNullOrWhiteSpace(ToolchainId) || string.IsNullOrWhiteSpace(BuildAdapterId)) throw new InvalidDataException("A live reload configuration must name its target, environment, toolchain and build adapter.");
        if (ChangeThreshold < 1) throw new InvalidDataException("The change threshold must be at least one edit unit.");
        if (Debounce < TimeSpan.Zero || MaximumWait < TimeSpan.Zero) throw new InvalidDataException("Debounce and maximum wait may not be negative.");
        if (MaximumWait > TimeSpan.Zero && MaximumWait < Debounce) throw new InvalidDataException("The maximum wait must not be shorter than the debounce quiet period.");
        return this;
    }
}

/// <summary>An incoming source change arriving through the canonical source owner, tagged with the exact working revision it produced and a coherent changed-line/edit-unit count.</summary>
public sealed record DeveloperLiveReloadChange(long SourceRevision, int ChangedUnits)
{
    public DeveloperLiveReloadChange Capture()
    {
        if (SourceRevision < 1) throw new InvalidDataException("A live reload change requires a positive source revision.");
        if (ChangedUnits < 0) throw new InvalidDataException("A live reload change unit count may not be negative.");
        return this;
    }
}

/// <summary>The outcome of evaluating whether/what to build. Superseded/Stale never overwrite newer state; Coalesced reports the merged revision.</summary>
public enum DeveloperLiveReloadDecision { Idle, Queued, BuildNow, Superseded, Paused }

public sealed record DeveloperLiveReloadIntent(DeveloperLiveReloadDecision Decision, long? BuildRevision, string? Reason)
{
    /// <summary>The exact admitted attempt. Capture this with BuildRevision and return it when completing or cancelling a build.</summary>
    public long? AttemptId { get; init; }
}

/// <summary>A build result tied to its exact source snapshot revision. A failure carries diagnostics and never clears the last valid preview.</summary>
public sealed record DeveloperBuildResult(long SourceRevision, bool Succeeded, IReadOnlyList<DeveloperDiagnostic> Diagnostics)
{
    public DeveloperBuildResult Capture()
    {
        if (SourceRevision < 1) throw new InvalidDataException("A build result requires a positive source revision.");
        return this with { Diagnostics = (Diagnostics ?? []).ToArray() };
    }
}

/// <summary>
/// Typed Live Reload coordinator (ED-BUILD-LIVE-001..003). Pure and deterministic: it aggregates coherent changed units,
/// applies threshold/debounce/maximum-wait, coalesces superseded queued changes, runs at most one build per target, keeps monotonic revision
/// ordering so stale results never overwrite newer state, and retains the last valid preview on failure/cancellation. It performs no process
/// execution — the caller's existing trust/mutation/admission pipeline is the only execution boundary; this type decides intent and folds results.
/// Its owner serializes access and supplies clock ages for the currently pending batch. A failed or cancelled revision waits for an explicit
/// retry or a fresh source change instead of repeatedly rebuilding itself from a timer.
/// </summary>
public sealed class DeveloperLiveReloadCoordinator(DeveloperLiveReloadConfiguration configuration)
{
    private readonly DeveloperLiveReloadConfiguration _configuration = configuration.Capture();

    public DeveloperLiveReloadMode Mode { get; private set; } = DeveloperLiveReloadMode.Automatic;
    public DeveloperLiveReloadStatus Status { get; private set; } = DeveloperLiveReloadStatus.Watching;

    /// <summary>The current authored source revision (highest change seen).</summary>
    public long AuthoredRevision { get; private set; }
    /// <summary>The revision currently being built, if any.</summary>
    public long? BuildingRevision { get; private set; }
    /// <summary>The current attempt identity. Retrying the same revision receives a new identity.</summary>
    public long? BuildingAttemptId { get; private set; }
    /// <summary>The last successfully built/running revision.</summary>
    public long? LastRunningRevision { get; private set; }
    /// <summary>The last valid preview (successful build) diagnostics snapshot; retained across failures.</summary>
    public DeveloperBuildResult? LastValidPreview { get; private set; }
    /// <summary>The last accepted result, including failure diagnostics, tied to its source revision.</summary>
    public DeveloperBuildResult? LastBuildResult { get; private set; }
    /// <summary>The latest source waiting for admission, including a failed/cancelled source retained for explicit retry.</summary>
    public long? PendingRevision => _queuedRevision == 0 ? null : _queuedRevision;
    /// <summary>A timer may not automatically retry failed/cancelled work until a fresh source change is observed.</summary>
    public bool AutomaticRetryBlocked { get; private set; }

    // Coalescing accumulator: changed units since the last build, and the newest queued revision.
    private int _pendingUnits;
    private long _queuedRevision;
    private int _buildingUnits;
    private long _attemptSequence;
    private DeveloperLiveReloadStatus _settledStatus = DeveloperLiveReloadStatus.Watching;

    public DeveloperLiveReloadConfiguration Configuration => _configuration;

    /// <summary>Record a source change arriving through the canonical owner. Monotonic: an older/equal revision is ignored (stale). Returns the resulting intent.</summary>
    public DeveloperLiveReloadIntent RecordChange(DeveloperLiveReloadChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var captured = change.Capture();
        if (captured.SourceRevision <= AuthoredRevision) return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Superseded, null, "An older or equal source revision was ignored.");
        AuthoredRevision = captured.SourceRevision;
        // Only reaching the threshold matters. Saturation prevents an unbounded edit stream overflowing the counter.
        _pendingUnits = (int)Math.Min(_configuration.ChangeThreshold, (long)_pendingUnits + captured.ChangedUnits);
        _queuedRevision = captured.SourceRevision;
        AutomaticRetryBlocked = false;
        RefreshStatus();

        if (Mode == DeveloperLiveReloadMode.Paused) return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Paused, null, "Live reload is paused.");
        if (Mode == DeveloperLiveReloadMode.Manual) return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Queued, null, "Manual mode waits for an explicit build.");
        if (BuildingRevision is not null) return InFlightIntent();

        // Automatic: build when the coherent change threshold is met. Debounce/maximum-wait timing is evaluated by the caller's clock adapter
        // via ShouldBuildNow; here we only decide whether the accumulated units already justify a build.
        if (_pendingUnits >= _configuration.ChangeThreshold) return BeginBuildIntent();
        return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Queued, null, "Below the change threshold; waiting for debounce or more changes.");
    }

    /// <summary>Explicit 'build now' or retry. Coalesces pending changes into one build. Paused mode must be resumed first.</summary>
    public DeveloperLiveReloadIntent BuildNow() => BeginBuildIntent();

    /// <summary>Compatibility overload for a quiet-period clock. Use the two-age overload to enforce maximum wait during continuous editing.</summary>
    public bool ShouldBuildNow(TimeSpan sinceLastChange) => ShouldBuildNow(sinceLastChange, sinceLastChange);

    /// <summary>Whether automatic admission is due. pendingAge is measured from the first still-pending change, not the most recent edit.</summary>
    public bool ShouldBuildNow(TimeSpan sinceLastChange, TimeSpan pendingAge)
    {
        if (sinceLastChange < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(sinceLastChange));
        if (pendingAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pendingAge));
        if (Mode != DeveloperLiveReloadMode.Automatic || BuildingRevision is not null || AutomaticRetryBlocked || _queuedRevision == 0) return false;
        if (_pendingUnits >= _configuration.ChangeThreshold) return true;
        if (sinceLastChange >= _configuration.Debounce) return true;
        return _configuration.MaximumWait > TimeSpan.Zero && pendingAge >= _configuration.MaximumWait;
    }

    private DeveloperLiveReloadIntent BeginBuildIntent()
    {
        if (Mode == DeveloperLiveReloadMode.Paused) return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Paused, null, "Resume live reload before building.");
        if (BuildingRevision is not null) return InFlightIntent();
        if (_queuedRevision == 0) return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.Idle, null, "No pending changes to build.");

        var attempt = checked(_attemptSequence + 1);
        _attemptSequence = attempt;
        BuildingAttemptId = attempt;
        BuildingRevision = _queuedRevision;
        Status = DeveloperLiveReloadStatus.Compiling;
        // Coalesce: the build covers everything up to the newest queued revision.
        var revision = _queuedRevision;
        _buildingUnits = _pendingUnits;
        _queuedRevision = 0;
        _pendingUnits = 0;
        AutomaticRetryBlocked = false;
        return new DeveloperLiveReloadIntent(DeveloperLiveReloadDecision.BuildNow, revision, null) { AttemptId = attempt };
    }

    private DeveloperLiveReloadIntent InFlightIntent() => new(DeveloperLiveReloadDecision.Queued, PendingRevision,
        "A build is already in flight; pending changes will coalesce into the next build.");

    /// <summary>Compatibility completion for callers that already fence attempt ownership. Accepts only the exact in-flight revision.
    /// New asynchronous callers should use the attempt overload so a late completion from a cancelled same-revision attempt is ignored.</summary>
    public void ApplyBuildResult(DeveloperBuildResult result) => CompleteBuild(result, null);

    /// <summary>Accept only the exact source revision and admitted attempt. A stale, future or cancelled attempt cannot settle another build.</summary>
    public void ApplyBuildResult(long attemptId, DeveloperBuildResult result) => CompleteBuild(result, attemptId);

    private void CompleteBuild(DeveloperBuildResult result, long? attemptId)
    {
        ArgumentNullException.ThrowIfNull(result);
        var captured = result.Capture();
        if (BuildingRevision != captured.SourceRevision || (attemptId is not null && BuildingAttemptId != attemptId)) return;

        LastBuildResult = captured;
        BuildingRevision = null;
        BuildingAttemptId = null;
        if (captured.Succeeded)
        {
            LastValidPreview = captured;
            LastRunningRevision = captured.SourceRevision;
            _settledStatus = DeveloperLiveReloadStatus.Running;
        }
        else
        {
            _settledStatus = DeveloperLiveReloadStatus.Failed;
            // Keep this source retryable without repeatedly submitting it from an automatic timer.
            // A distinct newer revision already queued may still proceed normally.
            if (_queuedRevision == 0)
            {
                _queuedRevision = captured.SourceRevision;
                _pendingUnits = _buildingUnits;
                AutomaticRetryBlocked = true;
            }
        }
        _buildingUnits = 0;
        RefreshStatus();
    }

    /// <summary>Cancel the currently owned attempt. Retain pending source for an explicit retry without automatically restarting stopped work.</summary>
    public void CancelBuild() => CancelCurrentBuild(null);

    /// <summary>Cancel only the identified attempt; a late cancellation cannot stop a replacement build.</summary>
    public void CancelBuild(long attemptId) => CancelCurrentBuild(attemptId);

    private void CancelCurrentBuild(long? attemptId)
    {
        if (BuildingRevision is not { } revision || (attemptId is not null && BuildingAttemptId != attemptId)) return;
        if (_queuedRevision == 0)
        {
            _queuedRevision = revision;
            _pendingUnits = _buildingUnits;
        }
        _buildingUnits = 0;
        BuildingRevision = null;
        BuildingAttemptId = null;
        AutomaticRetryBlocked = true;
        _settledStatus = LastValidPreview is null ? DeveloperLiveReloadStatus.Watching : DeveloperLiveReloadStatus.Running;
        RefreshStatus();
    }

    public void SetMode(DeveloperLiveReloadMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Mode = mode;
        RefreshStatus();
    }

    private void RefreshStatus() => Status = BuildingRevision is not null ? DeveloperLiveReloadStatus.Compiling
        : Mode == DeveloperLiveReloadMode.Paused ? DeveloperLiveReloadStatus.Paused
        : AutomaticRetryBlocked && _settledStatus == DeveloperLiveReloadStatus.Failed ? DeveloperLiveReloadStatus.Failed
        : _queuedRevision != 0 ? DeveloperLiveReloadStatus.Queued : _settledStatus;

    /// <summary>Whether the last valid preview is stale relative to the current authored source.</summary>
    public bool IsPreviewStale => LastValidPreview is not null && LastValidPreview.SourceRevision != AuthoredRevision;
}
