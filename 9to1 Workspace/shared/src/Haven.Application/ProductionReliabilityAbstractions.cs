/*
 * FILE DOCUMENTATION
 * Where: src/Haven.Application/ProductionReliabilityAbstractions.cs, in the Application layer, which coordinates use cases through abstractions without owning platform details.
 * What: This file owns ReliabilitySeverity, ReliabilityEvent, DatabaseHealthReport, DatabaseBackupInfo, ManagedDatabaseBackup, PendingDatabaseRestore, DatabaseRestoreResult, StartupRecoveryState, RecoverySafetyAssessment, IProductionDiagnostics, IDatabaseMaintenance, IDatabaseRestoreService, IStartupRecoveryCoordinator, IRecoverySafetyProbe, IDiagnosticsBundleService, RuntimeSafetyState. Read the type and member comments below as a map of each responsibility.
 * How: Public members form the callable contract; private members hold implementation details; asynchronous members carry cancellation through I/O.
 * Why: The implementation depends on interfaces so policy remains testable and platform-specific details can be replaced.
 * Maintenance: Preserve the layer boundary, nullability annotations, cancellation flow, and existing public signatures when changing this file.
 */

namespace Haven.Application;

/// <summary>
/// Lists the supported reliability severity values used to make state explicit and type-safe.
/// </summary>
public enum ReliabilitySeverity
{
    Trace = 0,
    Information = 1,
    Warning = 2,
    Error = 3,
    Critical = 4
}

/// <summary>
/// Represents reliability event and keeps its related state and behavior together.
/// </summary>
public sealed record ReliabilityEvent(
    DateTimeOffset Timestamp,
    ReliabilitySeverity Severity,
    string Component,
    string EventName,
    string Message,
    string CorrelationId,
    IReadOnlyDictionary<string, string> Data);

/// <summary>
/// Represents database health report and keeps its related state and behavior together.
/// </summary>
public sealed record DatabaseHealthReport(
    bool IsHealthy,
    int SchemaVersion,
    IReadOnlyList<string> IntegrityMessages,
    IReadOnlyList<string> ForeignKeyViolations,
    DateTimeOffset CheckedAt);

/// <summary>
/// Represents database backup info and keeps its related state and behavior together.
/// </summary>
public sealed record DatabaseBackupInfo(
    string DatabasePath,
    string ManifestPath,
    int FromVersion,
    int ToVersion,
    long SizeBytes,
    string Sha256,
    DateTimeOffset CreatedAt);

/// <summary>
/// Represents managed database backup and keeps its related state and behavior together.
/// </summary>
public sealed record ManagedDatabaseBackup(
    string FileName,
    string DatabasePath,
    string ManifestPath,
    int FromVersion,
    int ToVersion,
    long SizeBytes,
    string Sha256,
    DateTimeOffset CreatedAt,
    bool IsVerified,
    string VerificationMessage);

/// <summary>
/// Represents pending database restore and keeps its related state and behavior together.
/// </summary>
public sealed record PendingDatabaseRestore(
    string BackupFileName,
    string Sha256,
    DateTimeOffset RequestedAt,
    bool IsPending,
    string Message);

/// <summary>
/// Represents database restore result and keeps its related state and behavior together.
/// </summary>
public sealed record DatabaseRestoreResult(
    string BackupFileName,
    string EmergencyBackupPath,
    int RestoredSchemaVersion,
    DateTimeOffset RestoredAt,
    string Message);

/// <summary>
/// Represents startup recovery state and keeps its related state and behavior together.
/// </summary>
public sealed record StartupRecoveryState(
    bool IsSafeMode,
    int RecentUncleanStarts,
    string RunId,
    string Reason,
    DateTimeOffset StartedAt);

/// <summary>
/// Represents recovery safety assessment and keeps its related state and behavior together.
/// </summary>
public sealed record RecoverySafetyAssessment(
    bool IsSafeMode,
    bool StateWasReadable,
    int RecentUncleanStarts,
    string Reason,
    DateTimeOffset AssessedAt);

/// <summary>
/// Defines the production diagnostics contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IProductionDiagnostics : IAsyncDisposable
{
    ValueTask WriteAsync(
        ReliabilitySeverity severity,
        string component,
        string eventName,
        string message,
        IReadOnlyDictionary<string, string>? data = null,
        string? correlationId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReliabilityEvent>> ReadRecentAsync(int limit, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the database maintenance contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IDatabaseMaintenance
{
    Task<DatabaseBackupInfo?> PrepareForMigrationAsync(int targetVersion, CancellationToken cancellationToken);
    Task<DatabaseHealthReport> VerifyIntegrityAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Defines the database restore service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IDatabaseRestoreService
{
    Task<IReadOnlyList<ManagedDatabaseBackup>> GetBackupsAsync(CancellationToken cancellationToken);
    Task<PendingDatabaseRestore?> GetPendingAsync(CancellationToken cancellationToken);
    Task<PendingDatabaseRestore> RequestRestoreAsync(string backupFileName, CancellationToken cancellationToken);
    Task CancelPendingAsync(CancellationToken cancellationToken);
    Task<DatabaseRestoreResult?> ApplyPendingRestoreAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Defines the startup recovery coordinator contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IStartupRecoveryCoordinator
{
    StartupRecoveryState Current { get; }
    Task<StartupRecoveryState> BeginStartupAsync(CancellationToken cancellationToken);
    Task MarkStartupCompletedAsync(CancellationToken cancellationToken);
    Task MarkCleanShutdownAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Prepares the original startup owner's final store writer while diagnostics are alive.
/// Hosts must retain this SAME issued writer through actual provider/original retirement.
/// </summary>
public interface IStartupRecoveryFinalCleanWriterSource
{
    Task<IStartupRecoveryFinalCleanWriter> PrepareFinalCleanWriterAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Optional native-host capability for a deliberate close before startup finishes.
/// The host supplies its SAME original successful startup retirement, not a readiness
/// surrogate. A clean interrupted run must retain StartupCompleted=false.
/// </summary>
public interface IStartupRecoveryRetiredStartupFinalCleanWriterSource
{
    Task<IStartupRecoveryFinalCleanWriter> PrepareFinalCleanWriterAfterStartupRetirementAsync(
        Task actualStartupRetirement, CancellationToken cancellationToken);
}

/// <summary>
/// Records clean only after the supplied genuine host-owned drain settles successfully.
/// This port is not an actor, permission, presentation or generic completed-task authority.
/// </summary>
public interface IStartupRecoveryFinalCleanWriter
{
    Task CompleteAfterOriginalDrainAsync(Task actualRequiredOriginalDrain, CancellationToken cancellationToken);
}

/// <summary>
/// Defines the recovery safety probe contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IRecoverySafetyProbe
{
    Task<RecoverySafetyAssessment> AssessAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Defines the diagnostics bundle service contract so callers depend on a capability rather than one implementation.
/// </summary>
public interface IDiagnosticsBundleService
{
    Task<string> CreateBundleAsync(string destinationDirectory, CancellationToken cancellationToken);
}

/// <summary>
/// Process-wide fail-closed state used by runtime policy gates. It is set only by
/// startup recovery before user/model work begins and reset after a clean restart.
/// </summary>
public static class RuntimeSafetyState
{
    /// <summary>
    /// Stores safe mode locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static int _safeMode;
    private static int _forcedSafeMode;
    /// <summary>
    /// Stores reason locally so this component can preserve the dependency, cache, or state between member calls.
    /// </summary>
    private static string _reason = string.Empty;

    /// <summary>
    /// Reports whether safe mode applies to the current state.
    /// </summary>
    public static bool IsSafeMode => Volatile.Read(ref _safeMode) == 1 || Volatile.Read(ref _forcedSafeMode) == 1;
    public static bool IsForcedSafeMode => Volatile.Read(ref _forcedSafeMode) == 1;
    /// <summary>
    /// Gets or updates reason, the bindable or domain state represented by this property.
    /// </summary>
    public static string Reason => Volatile.Read(ref _reason) ?? string.Empty;

    /// <summary>
    /// Performs the enable safe mode step owned by this component.
    /// </summary>
    public static void EnableSafeMode(string reason)
    {
        Volatile.Write(ref _reason, string.IsNullOrWhiteSpace(reason) ? "Crash-loop recovery safe mode is active." : reason.Trim());
        Volatile.Write(ref _safeMode, 1);
    }

    /// <summary>Enables safe mode explicitly for this process run (for example via --safe-mode);
    /// automatic startup recovery checks cannot clear it.</summary>
    public static void EnableForcedSafeMode(string reason)
    {
        Volatile.Write(ref _reason, string.IsNullOrWhiteSpace(reason) ? "Safe recovery mode requested for this launch." : reason.Trim());
        Volatile.Write(ref _forcedSafeMode, 1);
        Volatile.Write(ref _safeMode, 1);
    }

    /// <summary>
    /// Performs the disable safe mode step owned by this component.
    /// </summary>
    public static void DisableSafeMode()
    {
        if (Volatile.Read(ref _forcedSafeMode) == 1) return;
        Volatile.Write(ref _safeMode, 0);
        Volatile.Write(ref _reason, string.Empty);
    }

    internal static void ResetForcedSafeModeForTests()
    {
        Volatile.Write(ref _forcedSafeMode, 0);
        Volatile.Write(ref _safeMode, 0);
        Volatile.Write(ref _reason, string.Empty);
    }
}

/// <summary>Represents a component or tab target quarantined after repeated abnormal stops or failures.</summary>
public sealed record QuarantinedOperationRecord(
    string Key,
    string Component,
    string Label,
    int FailureCount,
    DateTimeOffset QuarantinedAtUtc,
    string Reason);

/// <summary>Represents a tracked in-flight runtime operation persisted independently of user data.</summary>
public sealed record RuntimeOperationToken(string OperationId, string Component, string TargetKey, string Label);

/// <summary>
/// Shared transient crash-recovery ledger across all 9to1 apps. Tracks active operations,
/// attributes abnormal shutdowns, quarantines implicated targets instead of crash-looping,
/// and enforces bounded retries without modifying documents, conversations, or settings.
/// </summary>
public interface IRuntimeRecoveryLedger
{
    Task<IReadOnlyList<QuarantinedOperationRecord>> BeginRunAsync(bool previousRunUnclean, CancellationToken cancellationToken = default);
    Task<RuntimeOperationToken> BeginOperationAsync(string component, string targetKey, string label, CancellationToken cancellationToken = default);
    Task CompleteOperationAsync(RuntimeOperationToken token, CancellationToken cancellationToken = default);
    Task<QuarantinedOperationRecord?> RecordFailureAsync(string component, string targetKey, string label, string reason, CancellationToken cancellationToken = default);
    bool IsQuarantined(string targetKey);
    bool ShouldAllowAutoResume(string targetKey);
    IReadOnlyList<QuarantinedOperationRecord> GetQuarantined();
    Task ResetQuarantineAsync(string targetKey, CancellationToken cancellationToken = default);
}

/// <summary>Thread-safe bounded-retry circuit breaker reusable across components and worker processes.</summary>
public sealed class BoundedOperationCircuitBreaker
{
    private readonly int _maxFailures;
    private readonly TimeSpan _window;
    private readonly TimeSpan _cooldown;
    private readonly Queue<DateTimeOffset> _failures = new();
    private DateTimeOffset? _openUntilUtc;
    private readonly object _gate = new();

    public BoundedOperationCircuitBreaker(int maxFailures = 3, TimeSpan? window = null, TimeSpan? cooldown = null)
    {
        if (maxFailures < 1) throw new ArgumentOutOfRangeException(nameof(maxFailures));
        _maxFailures = maxFailures;
        _window = window ?? TimeSpan.FromMinutes(15);
        _cooldown = cooldown ?? TimeSpan.FromMinutes(2);
    }

    public bool IsOpen(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_openUntilUtc is { } until && now < until) return true;
            if (_openUntilUtc is not null) _openUntilUtc = null;
            return false;
        }
    }

    public bool TryAllowAttempt(DateTimeOffset now) => !IsOpen(now);

    public bool RecordFailure(DateTimeOffset now)
    {
        lock (_gate)
        {
            while (_failures.Count > 0 && now - _failures.Peek() > _window) _failures.Dequeue();
            _failures.Enqueue(now);
            if (_failures.Count >= _maxFailures)
            {
                _openUntilUtc = now + _cooldown;
                return true;
            }
            return false;
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            _failures.Clear();
            _openUntilUtc = null;
        }
    }
}
