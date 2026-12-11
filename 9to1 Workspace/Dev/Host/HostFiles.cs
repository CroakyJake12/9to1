using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using HavenOS.Apps.Dev.Autonomous;

namespace HavenOS.Apps.Dev.Host;

internal sealed record HostConfiguration(
    string Schema,
    string MissionId,
    string SocketPath,
    DeveloperAutonomousMissionOptions Options,
    DateTimeOffset CreatedAt,
    string Provider = HostConfiguration.DulcheSocketProvider)
{
    public const string CurrentSchema = "9to1.native-agent-host/v1";
    /// <summary>Resident local Dulche daemon over its Unix socket (existing default).</summary>
    public const string DulcheSocketProvider = "dulche-socket";
    /// <summary>Managed OpenCode Go admission through the canonical credential store.</summary>
    public const string OpenCodeGoProvider = "opencode-go";

    /// <summary>True only for the explicitly configured managed cloud provider.</summary>
    internal bool UsesOpenCodeGo => string.Equals(Provider, OpenCodeGoProvider, StringComparison.Ordinal);
}

internal sealed record HostControl(bool Enabled, long Generation, DateTimeOffset UpdatedAt,
    DateTimeOffset? AcceptedMissionUpdatedAt = null);

internal sealed record HostRunReceipt(
    string Schema,
    string MissionId,
    string Outcome,
    bool Resumable,
    int ExitCode,
    string State,
    string CurrentRevision,
    string? CheckpointId,
    int CompletedTasks,
    int BlockedTasks,
    bool CompletionStopUnconfirmed,
    string? ActiveDulcheRunId,
    DateTimeOffset MissionUpdatedAt,
    DateTimeOffset RecordedAt,
    string? Error = null);

internal sealed class HostBusyException(string message) : IOException(message);

internal sealed record HostFileSnapshot<T>(T Value, byte[] Bytes, string Sha256);

internal static class HostFiles
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static T Read<T>(string path)
    {
        return JsonSerializer.Deserialize<T>(ReadBytes(path), Json)
            ?? throw new InvalidDataException("The host file is empty or invalid: " + path);
    }

    private static byte[] ReadBytes(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget is not null || file.Length > 1024 * 1024)
            throw new InvalidDataException("The host file must be a regular local file no larger than 1 MiB: " + path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[Math.Min(stream.Length, 1024 * 1024 + 1)];
        stream.ReadExactly(bytes);
        if (bytes.Length > 1024 * 1024 || stream.ReadByte() != -1)
            throw new InvalidDataException("The host file exceeded its bounded read: " + path);
        return bytes;
    }

    internal static HostConfiguration ReadConfiguration(string path, string? expectedSha256 = null)
        => ReadConfiguration(path, expectedSha256, out _);

    internal static HostConfiguration ReadConfiguration(string path, string? expectedSha256, out string sha256)
    {
        var bytes = ReadBytes(path);
        sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expectedSha256 is not null && (expectedSha256.Length != 64 ||
            !string.Equals(sha256, expectedSha256, StringComparison.Ordinal)))
            throw new InvalidDataException("The exact configured invocation bytes changed; no mission was admitted.");
        var configuration = JsonSerializer.Deserialize<HostConfiguration>(bytes, Json)
            ?? throw new InvalidDataException("The native agent configuration is empty.");
        if (configuration.Schema != HostConfiguration.CurrentSchema ||
            string.IsNullOrWhiteSpace(configuration.MissionId))
            throw new InvalidDataException("Unknown native agent configuration or missing mission identity.");
        ArgumentNullException.ThrowIfNull(configuration.Options);
        if (configuration.Provider is not (HostConfiguration.DulcheSocketProvider or HostConfiguration.OpenCodeGoProvider))
            throw new InvalidDataException("Unknown native agent provider '" + configuration.Provider + "'; select dulche-socket or opencode-go explicitly.");
        if (!configuration.UsesOpenCodeGo)
            DemandAbsolute(configuration.SocketPath, "socketPath");
        else if (!string.IsNullOrEmpty(configuration.SocketPath))
            DemandAbsolute(configuration.SocketPath, "socketPath");
        return configuration;
    }

    internal static HostFileSnapshot<T> ReadPinned<T>(string path, string expectedSha256)
    {
        if (expectedSha256.Length != 64 || expectedSha256.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new InvalidDataException("Select the exact lowercase SHA-256 of the rework request.");
        var bytes = ReadBytes(path);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(sha256, expectedSha256, StringComparison.Ordinal))
            throw new InvalidDataException("The rework request bytes changed; no task was reopened.");
        var value = JsonSerializer.Deserialize<T>(bytes, Json)
            ?? throw new InvalidDataException("The rework request is empty or invalid.");
        return new(value, bytes, sha256);
    }

    internal static HostFileSnapshot<HostRunReceipt> ReadBlockedRunReceipt(
        string configurationPath, DeveloperAutonomousMission mission)
    {
        var bytes = ReadBytes(configurationPath + ".last-run.json");
        var receipt = JsonSerializer.Deserialize<HostRunReceipt>(bytes, Json)
            ?? throw new InvalidDataException("The original blocked host receipt is absent or invalid.");
        if (mission.State != DeveloperAutonomousMissionState.Blocked || mission.ActiveTask is not null ||
            mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null ||
            receipt.Schema != "9to1.native-agent-host-run/v1" || receipt.MissionId != mission.MissionId ||
            receipt.Outcome != "blocked" || receipt.State != "blocked" || receipt.ExitCode != 12 || receipt.Resumable ||
            receipt.CompletionStopUnconfirmed || receipt.ActiveDulcheRunId is not null ||
            receipt.MissionUpdatedAt != mission.UpdatedAt || receipt.CurrentRevision != mission.CurrentRevision ||
            receipt.BlockedTasks != mission.BlockedTasks.Count || receipt.CompletedTasks != mission.CompletedTasks.Count ||
            receipt.CheckpointId != mission.Checkpoints.LastOrDefault()?.CheckpointId)
            throw new InvalidDataException("Rework requires the exact settled blocked mission and its original nonresumable host receipt.");
        return new(receipt, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    internal static HostFileSnapshot<HostRunReceipt> ReadPausedContinuationReceipt(
        string configurationPath, HostConfiguration configuration, DeveloperAutonomousMission mission)
    {
        var bytes = ReadBytes(configurationPath + ".last-run.json");
        var receipt = JsonSerializer.Deserialize<HostRunReceipt>(bytes, Json)
            ?? throw new InvalidDataException("The original settled host receipt is absent or invalid.");
        var knownBoundary = receipt.Outcome switch
        {
            "deadline" or "step" or "task_cap" => receipt.ExitCode == 10 && receipt.Resumable,
            DeveloperResourceAdmissionDeferral.HostOutcome => receipt.ExitCode == 10 && receipt.Resumable &&
                mission.AutoAdvance && mission.ResourceAdmissionDeferral?.MatchesPause(mission) == true,
            "stopped" or "paused" => receipt.ExitCode == 11 && !receipt.Resumable,
            "auto_advance_disabled" => receipt.ExitCode == 11 && !receipt.Resumable && !mission.AutoAdvance,
            _ => false
        };
        if (mission.State != DeveloperAutonomousMissionState.Paused ||
            mission.ActiveTask is { State: not (DeveloperMissionTaskState.Queued or DeveloperMissionTaskState.Active
                or DeveloperMissionTaskState.Implementing or DeveloperMissionTaskState.Verifying or DeveloperMissionTaskState.ReworkRequired) } ||
            mission.ActiveTask is { TurnCount: < 0 } or { IdleTurns: < 0 } ||
            mission.ActiveTask?.NoProgressReview is { CompletedAt: null } ||
            mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null ||
            mission.ResourceAdmissionDeferral is { } marker && !marker.MatchesPause(mission) ||
            !knownBoundary || receipt.Schema != "9to1.native-agent-host-run/v1" || receipt.MissionId != mission.MissionId ||
            receipt.State != "paused" || receipt.CompletionStopUnconfirmed || receipt.ActiveDulcheRunId is not null ||
            receipt.MissionUpdatedAt != mission.UpdatedAt || receipt.CurrentRevision != mission.CurrentRevision ||
            receipt.BlockedTasks != mission.BlockedTasks.Count || receipt.CompletedTasks != mission.CompletedTasks.Count ||
            receipt.CheckpointId != mission.Checkpoints.LastOrDefault()?.CheckpointId)
            throw new InvalidDataException("Continuation preparation requires the exact settled paused mission and host receipt, with no review or uncertain effects.");
        var history = new DeveloperAutonomousMissionStore(configuration.Options.StoreDirectory!)
            .ReadTranscript(mission.MissionId);
        if (history.Count != mission.TranscriptCount || (history.LastOrDefault()?.ChainSha256 ?? "") != mission.TranscriptChainHead)
            throw new InvalidDataException("The saved mission does not bind the complete retained transcript; no configuration was prepared.");
        return new(receipt, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    internal static HostFileSnapshot<HostRunReceipt> ReadFailedDelegationRunReceipt(
        string configurationPath, DeveloperAutonomousMission mission, string? expectedSha256 = null)
    {
        var bytes = ReadBytes(configurationPath + ".last-run.json");
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expectedSha256 is not null && !string.Equals(sha256, expectedSha256, StringComparison.Ordinal))
            throw new InvalidDataException("The reviewed failed host receipt changed; no recovery was admitted.");
        var receipt = JsonSerializer.Deserialize<HostRunReceipt>(bytes, Json)
            ?? throw new InvalidDataException("The original failed host receipt is absent or invalid.");
        if (mission.State != DeveloperAutonomousMissionState.Failed ||
            mission.ActiveTask is not { State: DeveloperMissionTaskState.Verifying, Review: null, Integration: null, NoProgressReview: null } ||
            mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null ||
            receipt.Schema != "9to1.native-agent-host-run/v1" || receipt.MissionId != mission.MissionId ||
            receipt.Outcome != "failed" || receipt.State != "failed" || receipt.ExitCode != 13 || receipt.Resumable ||
            receipt.CompletionStopUnconfirmed || receipt.ActiveDulcheRunId is not null ||
            receipt.MissionUpdatedAt != mission.UpdatedAt || receipt.CurrentRevision != mission.CurrentRevision ||
            receipt.BlockedTasks != mission.BlockedTasks.Count || receipt.CompletedTasks != mission.CompletedTasks.Count ||
            receipt.CheckpointId != mission.Checkpoints.LastOrDefault()?.CheckpointId)
            throw new InvalidDataException("Recovery requires the exact failed host receipt and settled verified task; uncertain effects or review cannot be reopened here.");
        return new(receipt, bytes, sha256);
    }

    internal static object? StoppedDelegationRecoveryCandidate(
        string path, HostConfiguration configuration, DeveloperAutonomousMission mission)
    {
        if (mission.State != DeveloperAutonomousMissionState.Failed || mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null ||
            mission.ActiveTask is not { State: DeveloperMissionTaskState.Verifying, Review: null, Integration: null, NoProgressReview: null } task)
            return null;
        var store = new DeveloperAutonomousMissionStore(configuration.Options.StoreDirectory!);
        var history = store.ReadTranscript(mission.MissionId);
        var last = history.LastOrDefault();
        if (last is null || last.Role != "assistant" || history.Count != mission.TranscriptCount || last.ChainSha256 != mission.TranscriptChainHead)
            return null;
        var (action, parseError) = DeveloperAutonomousMissionEngine.ParseJsonAction(last.Content);
        if (parseError is not null || action?["op"]?.ToString() != "delegate") return null;
        var events = DeveloperStoppedDelegationRecoveryRequest.ReadEventTail(store.GetMissionDirectory(mission.MissionId));
        if (events.Tail.Count != 4 || events.Tail[0].Kind != DeveloperWorkerCompletionBinding.EventKind ||
            events.Tail[1].Kind != "delegation_started" || events.Tail[2].Kind != "model_run_stop_confirmed" ||
            events.Tail[3].Kind != "mission_error") return null;
        var stop = events.Tail[2];
        var failure = events.Tail[3];
        const string prefix = "Dulche confirmed stopping owned run '";
        const string suffix = "'.";
        if (!stop.Message.StartsWith(prefix, StringComparison.Ordinal) || !stop.Message.EndsWith(suffix, StringComparison.Ordinal) ||
            stop.Message.Length <= prefix.Length + suffix.Length) return null;
        var runId = stop.Message[prefix.Length..^suffix.Length];
        if (runId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '.' and not ':')) return null;
        var original = ReadFailedDelegationRunReceipt(path, mission);
        var taskPins = new DeveloperBlockedTaskReworkRequest(task.TaskId, task.BaseRevision!, mission.CurrentRevision,
            task.DiffSha256, mission.TranscriptChainHead,
            DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(mission.RepositoryRoot, mission.InvocationPolicy),
            task.TurnCount, "", DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task));
        var request = new DeveloperStoppedDelegationRecoveryRequest(taskPins,
            DeveloperStoppedDelegationRecoveryRequest.ComputeMissionSnapshotSha256(mission), events.Sha256, runId,
            stop.Sequence, DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(stop),
            failure.Sequence, DeveloperStoppedDelegationRecoveryRequest.ComputeEventSha256(failure), last.Index, last.Sha256);
        // Candidate pins aid explicit inspection only. The fresh core API still
        // verifies the complete history, successful verification and actual diff;
        // the required operator reason is intentionally empty here.
        return new { candidateOnly = true, expectedFailedHostReceiptSha256 = original.Sha256, request };
    }

    internal static void PreserveBytes(string path, byte[] bytes, bool allowExisting = true)
    {
        // Existing matching evidence is reusable after a pre-mutation interruption.
        // Conflicting, linked or non-file evidence is never overwritten.
        if (File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null)
        {
            if (!allowExisting || !ReadBytes(path).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Existing retained rework evidence differs: " + path);
            return;
        }
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void DemandUnusedConfigurationPath(string path)
    {
        if (File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null)
            throw new InvalidDataException("The rework configuration destination already exists; preserve it and select a new path.");
        var directory = Path.GetDirectoryName(path)!;
        var prefix = Path.GetFileName(path) + ".";
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory)
            .Any(entry => Path.GetFileName(entry).StartsWith(prefix, comparison)))
            throw new InvalidDataException("The new configuration has existing sidecars or a partial publication; inspect them and select a new path.");
    }

    internal static IDisposable AcquireRetainedMissionLease(HostConfiguration configuration)
    {
        if (!Directory.Exists(configuration.Options.StoreDirectory))
            throw new DirectoryNotFoundException("The configured mission store is unavailable.");
        try
        {
            return new DeveloperAutonomousMissionStore(configuration.Options.StoreDirectory!)
                .AcquireMissionLease(configuration.MissionId);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("already owned by a live engine", StringComparison.Ordinal))
        {
            throw new HostBusyException(exception.Message);
        }
    }

    internal static void ValidateOptions(DeveloperAutonomousMissionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        DemandDirectory(options.RepositoryRoot, "repositoryRoot");
        DemandDirectory(options.ProgrammeDirectory, "programmeDirectory");
        DemandAbsolute(options.StoreDirectory, "storeDirectory");
        DemandAbsolute(options.SdkLockPath, "sdkLockPath");
        DemandAbsolute(options.DotNetExecutable, "dotNetExecutable");
        if (!File.Exists(options.DotNetExecutable))
            throw new InvalidDataException("The configured .NET executable does not exist.");
        if (options.WorktreesRoot is not null) DemandAbsolute(options.WorktreesRoot, "worktreesRoot");
        if (options.GuardedBuildScriptPath is not null) DemandAbsolute(options.GuardedBuildScriptPath, "guardedBuildScriptPath");
        if (string.IsNullOrWhiteSpace(options.WorkerModelId) || string.IsNullOrWhiteSpace(options.SupervisorModelId)
            || string.IsNullOrWhiteSpace(options.Objective) || string.IsNullOrWhiteSpace(options.IntegrationBranch))
            throw new InvalidDataException("Choose the exact worker, supervisor, objective and integration branch before configuring continuation.");
        _ = options.InvocationPolicy?.Normalize(options.RepositoryRoot);
        if (options.MemoryFloorMiB <= 0 || options.DiskFloorGiB <= 0
            || options.DiskFloorGiB > long.MaxValue / (1024L * 1024 * 1024)
            || options.ContextBudgetTokens < 512 || options.CompactThresholdTokens < 1
            || options.MaxCompletionTokens is < 64 or > 32768
            || options.StreamIdleTimeout <= TimeSpan.Zero || options.StreamIdleTimeout > TimeSpan.FromHours(1)
            || options.MaxTurnsPerTask is <= 0 || options.MaxIdleTurns < 1
            || options.MaxTasksPerRun is <= 0 || options.CommandTimeoutSeconds is < 15 or > 2400)
            throw new InvalidDataException("Native agent limits must be positive and within the production runner's supported bounds.");
    }

    internal static void DemandAbsolute(string? path, string name)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException(name + " must be an explicitly selected absolute path.");
    }

    private static void DemandDirectory(string? path, string name)
    {
        DemandAbsolute(path, name);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException(name + " does not exist: " + path);
    }

    internal static DeveloperAutonomousMission LoadBoundMission(HostConfiguration configuration)
    {
        if (!Directory.Exists(configuration.Options.StoreDirectory))
            throw new DirectoryNotFoundException("The configured mission store is unavailable.");
        var store = new DeveloperAutonomousMissionStore(configuration.Options.StoreDirectory!);
        var mission = store.LoadMission(configuration.MissionId)
            ?? throw new InvalidDataException("The configured mission is absent; no replacement mission will be created.");
        DemandBinding(configuration, mission);
        if (!store.VerifyTranscriptIntegrity(mission.MissionId, out var error))
            throw new InvalidDataException("The retained mission transcript failed verification: " + error);
        return mission;
    }

    internal static void DemandBinding(HostConfiguration configuration, DeveloperAutonomousMission mission)
    {
        var options = configuration.Options;
        if (mission.MissionId != configuration.MissionId ||
            Path.GetFullPath(mission.RepositoryRoot) != Path.GetFullPath(options.RepositoryRoot) ||
            string.IsNullOrWhiteSpace(mission.ProgrammeDirectory) ||
            Path.GetFullPath(mission.ProgrammeDirectory) != Path.GetFullPath(options.ProgrammeDirectory!) ||
            mission.IntegrationBranch != options.IntegrationBranch || mission.Objective != options.Objective ||
            mission.WorkerModelId != options.WorkerModelId || mission.SupervisorModelId != options.SupervisorModelId ||
            mission.GuardedIntegration != options.GuardedIntegration ||
            mission.RequireSupervisorReview != options.RequireSupervisorReview ||
            mission.RequireTestFileChange != options.RequireTestFileChange ||
            mission.AutoAdvance != options.AutoAdvance || mission.EnableReasoning != options.EnableReasoning ||
            !DeveloperAutonomousInvocationPolicy.Equivalent(options.RepositoryRoot, options.InvocationPolicy, mission.InvocationPolicy))
            throw new InvalidDataException("The persisted mission differs from this host's exact configured objective, repository, models, scope or verification authority.");
    }

    internal static void Write(string path, object value, bool replace = true)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else Directory.CreateDirectory(directory);
        }
        var temporary = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, fileOptions))
            {
                JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: replace);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static HostControl ReadControl(string configurationPath)
    {
        var control = Read<HostControl>(configurationPath + ".control.json");
        if (control.Generation < 0) throw new InvalidDataException("Invalid host control generation.");
        return control;
    }

    internal static HostControl SetEnabled(string configurationPath, bool enabled, DateTimeOffset? acceptedMissionUpdatedAt = null)
    {
        using var lease = HostLease.Acquire(configurationPath + ".control.lock");
        var previous = ReadControl(configurationPath);
        var updated = new HostControl(enabled, checked(previous.Generation + 1), DateTimeOffset.UtcNow, acceptedMissionUpdatedAt);
        Write(configurationPath + ".control.json", updated);
        return updated;
    }

    internal static HostRunReceipt? ReadLastRun(string configurationPath) =>
        File.Exists(configurationPath + ".last-run.json") ? Read<HostRunReceipt>(configurationPath + ".last-run.json") : null;

    internal static HostRunReceipt Receipt(DeveloperAutonomousMission mission, string outcome, int exitCode, bool resumable, string? error = null) =>
        new("9to1.native-agent-host-run/v1", mission.MissionId, outcome, resumable, exitCode,
            mission.State.ToString().ToLowerInvariant(), mission.CurrentRevision,
            mission.Checkpoints.LastOrDefault()?.CheckpointId, mission.CompletedTasks.Count, mission.BlockedTasks.Count,
            mission.CompletionStopUnconfirmed, mission.ActiveDulcheRunId, mission.UpdatedAt, DateTimeOffset.UtcNow, error);

    internal static bool CanResumePause(DeveloperAutonomousMission mission, HostControl control, HostRunReceipt? last) =>
        control.AcceptedMissionUpdatedAt == mission.UpdatedAt ||
        (last is { Resumable: true } && last.MissionId == mission.MissionId && last.MissionUpdatedAt == mission.UpdatedAt &&
            (last.Outcome != DeveloperResourceAdmissionDeferral.HostOutcome ||
                mission.AutoAdvance && mission.ResourceAdmissionDeferral?.MatchesPause(mission) == true));
}

internal sealed class HostLease : IDisposable
{
    private readonly FileStream _stream;
    private readonly bool _unix;
    private bool _disposed;

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int descriptor, int operation);

    private HostLease(FileStream stream, bool unix) { _stream = stream; _unix = unix; }

    internal static HostLease Acquire(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!Directory.Exists(directory))
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else Directory.CreateDirectory(directory);
        }
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            var unix = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
            if (unix)
            {
                if (Flock(stream.SafeFileHandle.DangerousGetHandle().ToInt32(), 2 | 4) != 0)
                {
                    var nativeError = Marshal.GetLastPInvokeError();
                    throw new IOException("The native host lock could not be acquired (flock errno " + nativeError + ").", nativeError);
                }
            }
            else if (OperatingSystem.IsWindows()) stream.Lock(0, 1);
            else throw new PlatformNotSupportedException("Native agent ownership requires operating-system file locks.");
            return new HostLease(stream, unix);
        }
        catch (IOException exception) when (IsContention(exception))
        {
            stream?.Dispose();
            throw new HostBusyException("Another process owns the native agent host lock.");
        }
        catch { stream?.Dispose(); throw; }
    }

    // FileStream itself obtains a shared flock on Unix before our exclusive one.
    // Its EWOULDBLOCK is the raw errno, whereas Windows uses sharing/lock HRESULTs.
    // Do not turn permission, storage or unsupported-lock errors into busy retries.
    private static bool IsContention(IOException exception) =>
        OperatingSystem.IsWindows()
            ? exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
            : OperatingSystem.IsLinux() ? exception.HResult == 11
            : OperatingSystem.IsMacOS() && exception.HResult == 35;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_unix) Flock(_stream.SafeFileHandle.DangerousGetHandle().ToInt32(), 8);
            else if (OperatingSystem.IsWindows()) _stream.Unlock(0, 1);
        }
        finally { _stream.Dispose(); }
    }
}
