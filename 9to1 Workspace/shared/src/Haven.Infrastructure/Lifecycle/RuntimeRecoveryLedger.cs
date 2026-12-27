using System.Text.Json;
using Haven.Application;

namespace Haven.Infrastructure;

/// <summary>
/// Persists transient active-operation breadcrumbs and quarantined targets in
/// <c>runtime-recovery.json</c>, strictly isolated from user documents, conversations,
/// settings, and ownership stores. If a run terminates abnormally while an operation is
/// active, subsequent launches attribute that crash and quarantine the target after
/// bounded failures instead of retrying indefinitely into a crash loop.
/// </summary>
public sealed class RuntimeRecoveryLedger : IRuntimeRecoveryLedger
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);
    private const int QuarantineThreshold = 2;

    private readonly string _path;
    private readonly IProductionDiagnostics _diagnostics;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _snapshotGate = new();
    private Dictionary<string, QuarantinedOperationRecord> _quarantined = new(StringComparer.Ordinal);
    private LedgerState _state = new(1, [], []);
    private bool _loaded;

    public RuntimeRecoveryLedger(IAppPaths paths, IProductionDiagnostics diagnostics)
    {
        _path = Path.Combine(paths.DataDirectory, "runtime-recovery.json");
        _diagnostics = diagnostics;
    }

    public async Task<IReadOnlyList<QuarantinedOperationRecord>> BeginRunAsync(
        bool previousRunUnclean,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var state = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var health = state.Targets.ToDictionary(item => item.Key, StringComparer.Ordinal);
            var newlyQuarantined = new List<QuarantinedOperationRecord>();

            if (previousRunUnclean && state.ActiveOperations.Count > 0)
            {
                foreach (var implicated in state.ActiveOperations)
                {
                    if (string.IsNullOrWhiteSpace(implicated.TargetKey)) continue;
                    var updated = RecordFailureCore(health, implicated.Component, implicated.TargetKey,
                        implicated.Label, "Implicated in an abnormal shutdown before completing.", now);
                    if (updated is not null) newlyQuarantined.Add(updated);
                }
            }

            // Active operations from any prior run are cleared now so we never re-attribute the same crash.
            PruneExpiredFailures(health, now);
            _state = new LedgerState(1, [], health.Values.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray());
            await SaveLockedAsync(_state, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();

            if (newlyQuarantined.Count > 0)
            {
                await SafeAuditAsync(ReliabilitySeverity.Warning, "quarantined",
                    $"Quarantined {newlyQuarantined.Count} target(s) after abnormal shutdown.",
                    new Dictionary<string, string>
                    {
                        ["targets"] = string.Join(",", newlyQuarantined.Select(item => item.Key))
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            return GetQuarantined();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<RuntimeOperationToken> BeginOperationAsync(
        string component,
        string targetKey,
        string label,
        CancellationToken cancellationToken = default)
    {
        var token = new RuntimeOperationToken(
            Guid.NewGuid().ToString("N"),
            string.IsNullOrWhiteSpace(component) ? "app" : component.Trim(),
            string.IsNullOrWhiteSpace(targetKey) ? "unknown" : targetKey.Trim(),
            string.IsNullOrWhiteSpace(label) ? targetKey : label.Trim());

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var active = state.ActiveOperations.Append(new ActiveOperationEntry(
                token.OperationId, token.Component, token.TargetKey, token.Label, DateTimeOffset.UtcNow)).ToArray();
            _state = state with { ActiveOperations = active };
            await SaveLockedAsync(_state, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CompleteOperationAsync(RuntimeOperationToken token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(token);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var remaining = state.ActiveOperations
                .Where(item => !string.Equals(item.OperationId, token.OperationId, StringComparison.Ordinal))
                .ToArray();
            if (remaining.Length == state.ActiveOperations.Count) return;
            _state = state with { ActiveOperations = remaining };
            await SaveLockedAsync(_state, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<QuarantinedOperationRecord?> RecordFailureAsync(
        string component,
        string targetKey,
        string label,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var state = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var health = state.Targets.ToDictionary(item => item.Key, StringComparer.Ordinal);
            var quarantined = RecordFailureCore(health, component, targetKey.Trim(), label, reason, now);
            PruneExpiredFailures(health, now);
            _state = state with { Targets = health.Values.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray() };
            await SaveLockedAsync(_state, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
            if (quarantined is not null)
            {
                await SafeAuditAsync(ReliabilitySeverity.Warning, "target-quarantined",
                    $"Quarantined '{quarantined.Label}' after {quarantined.FailureCount} failures.",
                    new Dictionary<string, string> { ["targetKey"] = quarantined.Key, ["component"] = quarantined.Component },
                    cancellationToken).ConfigureAwait(false);
            }
            return quarantined;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool IsQuarantined(string targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return false;
        lock (_snapshotGate) return _quarantined.ContainsKey(targetKey);
    }

    public bool ShouldAllowAutoResume(string targetKey) => !IsQuarantined(targetKey);

    public IReadOnlyList<QuarantinedOperationRecord> GetQuarantined()
    {
        lock (_snapshotGate) return _quarantined.Values.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
    }

    public async Task ResetQuarantineAsync(string targetKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await LoadLockedAsync(cancellationToken).ConfigureAwait(false);
            var remaining = state.Targets
                .Where(item => !string.Equals(item.Key, targetKey, StringComparison.Ordinal))
                .ToArray();
            if (remaining.Length == state.Targets.Count) return;
            _state = state with { Targets = remaining };
            await SaveLockedAsync(_state, cancellationToken).ConfigureAwait(false);
            PublishSnapshotLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static QuarantinedOperationRecord? RecordFailureCore(
        Dictionary<string, TargetHealthEntry> health,
        string component,
        string key,
        string label,
        string reason,
        DateTimeOffset now)
    {
        health.TryGetValue(key, out var existing);
        var recent = (existing?.RecentFailures ?? [])
            .Where(at => now - at <= FailureWindow && at <= now)
            .Append(now)
            .OrderBy(at => at)
            .ToList();
        var alreadyQuarantined = existing?.Quarantined == true;
        var shouldQuarantine = alreadyQuarantined || recent.Count >= QuarantineThreshold;
        var quarantinedAt = existing?.QuarantinedAtUtc ?? (shouldQuarantine ? now : null);
        var entry = new TargetHealthEntry(
            key,
            string.IsNullOrWhiteSpace(component) ? existing?.Component ?? "app" : component.Trim(),
            string.IsNullOrWhiteSpace(label) ? existing?.Label ?? key : label.Trim(),
            recent,
            shouldQuarantine,
            quarantinedAt,
            string.IsNullOrWhiteSpace(reason) ? existing?.Reason ?? "Repeated failures." : reason.Trim());
        health[key] = entry;
        if (!shouldQuarantine || alreadyQuarantined) return null;
        return new QuarantinedOperationRecord(entry.Key, entry.Component, entry.Label, entry.RecentFailures.Count, entry.QuarantinedAtUtc ?? now, entry.Reason);
    }

    private static void PruneExpiredFailures(Dictionary<string, TargetHealthEntry> health, DateTimeOffset now)
    {
        foreach (var key in health.Keys.ToArray())
        {
            var entry = health[key];
            if (entry.Quarantined) continue;
            var kept = entry.RecentFailures.Where(at => now - at <= FailureWindow && at <= now).ToArray();
            if (kept.Length == 0) health.Remove(key);
            else if (kept.Length != entry.RecentFailures.Count) health[key] = entry with { RecentFailures = kept };
        }
    }

    private void PublishSnapshotLocked()
    {
        var map = _state.Targets
            .Where(item => item.Quarantined)
            .ToDictionary(
                item => item.Key,
                item => new QuarantinedOperationRecord(
                    item.Key, item.Component, item.Label, item.RecentFailures.Count,
                    item.QuarantinedAtUtc ?? DateTimeOffset.UtcNow, item.Reason),
                StringComparer.Ordinal);
        lock (_snapshotGate) _quarantined = map;
    }

    private async Task<LedgerState> LoadLockedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return _state;
        _loaded = true;
        if (!File.Exists(_path))
        {
            _state = new LedgerState(1, [], []);
            PublishSnapshotLocked();
            return _state;
        }
        try
        {
            await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var parsed = await JsonSerializer.DeserializeAsync<LedgerState>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            _state = parsed is { ActiveOperations: not null, Targets: not null } ? parsed : new LedgerState(1, [], []);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var quarantine = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
            try { File.Move(_path, quarantine, overwrite: false); } catch { }
            await SafeAuditAsync(ReliabilitySeverity.Warning, "ledger-quarantined",
                "The runtime recovery ledger was unreadable and has been quarantined.", null, cancellationToken).ConfigureAwait(false);
            _state = new LedgerState(1, [], []);
        }
        PublishSnapshotLocked();
        return _state;
    }

    private async Task SaveLockedAsync(LedgerState state, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonOptions);
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    private async Task SafeAuditAsync(
        ReliabilitySeverity severity,
        string eventName,
        string message,
        IReadOnlyDictionary<string, string>? metadata,
        CancellationToken cancellationToken)
    {
        try
        {
            await _diagnostics.WriteAsync(severity, "runtime-recovery", eventName, message, metadata, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Diagnostics must never block crash recovery.
        }
    }

    private sealed record LedgerState(int Version, IReadOnlyList<ActiveOperationEntry> ActiveOperations, IReadOnlyList<TargetHealthEntry> Targets);
    private sealed record ActiveOperationEntry(string OperationId, string Component, string TargetKey, string Label, DateTimeOffset StartedAtUtc);
    private sealed record TargetHealthEntry(string Key, string Component, string Label, IReadOnlyList<DateTimeOffset> RecentFailures, bool Quarantined, DateTimeOffset? QuarantinedAtUtc, string Reason);
}
