using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;

namespace Haven.Desktop.Services;

/// <summary>A saved Train setup is an immutable revision, independent of the observed run.</summary>
internal sealed record TrainSetup
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.UtcNow;
    public string Objective { get; init; } = "";
    public string Instructions { get; init; } = "";
    public string MentorModel { get; init; } = "";
    public string TargetModel { get; init; } = "";
    public string ReviewerModel { get; init; } = "";
    public string BackendId { get; init; } = "";
    public string PromotionPolicy { get; init; } = "manual";
    public string WorkflowId { get; init; } = "";
    public string WorkflowSha256 { get; init; } = "";
    public string[] DeviceIds { get; init; } = [];
    public string Constraints { get; init; } = "";
    public TrainFileReference? SeedDataset { get; init; }
    public string StartingKind { get; init; } = "base";
    public string? StartingSha256 { get; init; }
    public int RamMib { get; init; } = 16384;
    public int VramMib { get; init; } = 12288;
    public double MaxGpuTemperatureC { get; init; } = 68;
    public int MaxWallSeconds { get; init; } = 3600;
    public int? PowerWatts { get; init; }
    public int? InactivitySeconds { get; init; }
    public int GeneratedRows { get; init; } = 24;
    public int MaxOutputTokens { get; init; } = 8192;

    public JsonObject ObjectiveRequest()
    {
        if (!TrainPendingCommand.ValidId(Id))
            throw new InvalidDataException("Use a valid setup revision.");
        if (WorkflowId != "" || WorkflowSha256 != "")
        {
            if (!TrainPendingCommand.ValidId(WorkflowId) || !IsDigest(WorkflowSha256))
                throw new InvalidDataException("Choose the exact registered workflow and its revision, or clear both.");
        }
        Need(Objective, "Describe the training objective.", 8192);
        Need(MentorModel, "Select a mentor model.", 256);
        Need(TargetModel, "Select a training target.", 256);
        Need(ReviewerModel, "Select an independent review model.", 256);
        Need(BackendId, "Select a training backend.", 256);
        if (PromotionPolicy is not ("manual" or "after_gates"))
            throw new InvalidDataException("Choose a declared candidate promotion policy.");
        Need(Constraints, "Describe the training constraints.", 4096);
        if (string.IsNullOrWhiteSpace(Instructions) || Encoding.UTF8.GetByteCount(Instructions) > 8192)
            throw new InvalidDataException("Provide training instructions of at most 8,192 UTF-8 bytes.");
        if (string.Equals(MentorModel, ReviewerModel, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an independent review model distinct from the mentor.");
        if (DeviceIds is not { Length: 1 or 2 } || DeviceIds.Any(id => string.IsNullOrWhiteSpace(id) ||
            id.Length > 256 || id.Any(char.IsControl) || id != id.Trim()) ||
            DeviceIds.Distinct(StringComparer.Ordinal).Count() != DeviceIds.Length)
            throw new InvalidDataException("Select one or two distinct, discovered devices.");
        if (RamMib is < 256 or > 1048576 || VramMib is < 0 or > 1048576 ||
            !double.IsFinite(MaxGpuTemperatureC) || MaxGpuTemperatureC is <= 0 or > 68 ||
            MaxWallSeconds is < 60 or > 86400 || PowerWatts is <= 0 or > 2000 ||
            InactivitySeconds is <= 0 or > 86400)
            throw new InvalidDataException("Check the memory, temperature, power, inactivity and time limits.");
        if (GeneratedRows is < 12 or > 64 || MaxOutputTokens is < 1024 or > 32768)
            throw new InvalidDataException("Choose 12–64 candidate rows and 1,024–32,768 mentor output tokens.");
        if (StartingKind is not ("base" or "adapter" or "checkpoint") ||
            (StartingKind != "base" && !IsDigest(StartingSha256)) ||
            (StartingKind == "base" && StartingSha256 is not null))
            throw new InvalidDataException("A continuation must name the exact adapter or checkpoint SHA-256.");
        if (SavedAt.DateTime > DateTime.MaxValue.AddSeconds(-MaxWallSeconds) ||
            SavedAt.UtcDateTime > DateTime.MaxValue.AddSeconds(-MaxWallSeconds))
            throw new InvalidDataException("The training deadline is outside the supported range.");
        var deadline = SavedAt.AddSeconds(MaxWallSeconds);
        if (deadline <= DateTimeOffset.UtcNow)
            throw new InvalidDataException("This saved configuration has expired. Save a new revision to extend its deadline.");
        var result = new JsonObject
        {
            ["id"] = Id, ["objective"] = Objective, ["mentor_model"] = MentorModel,
            ["target_model"] = TargetModel, ["device_ids"] = new JsonArray(DeviceIds.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
            ["constraints"] = Constraints, ["deadline"] = deadline.ToString("O", CultureInfo.InvariantCulture),
            ["generated_rows"] = GeneratedRows, ["max_output_tokens"] = MaxOutputTokens,
            ["training_setup"] = new JsonObject
            {
                ["schema"] = "train-setup-v1", ["instructions"] = Instructions,
                ["backend_id"] = BackendId, ["reviewer_model"] = ReviewerModel, ["promotion_policy"] = PromotionPolicy,
                ["starting_artifact"] = new JsonObject { ["kind"] = StartingKind, ["sha256"] = StartingSha256 },
                ["resources"] = new JsonObject
                {
                    ["ram_mib"] = RamMib, ["vram_mib"] = VramMib,
                    ["max_gpu_temperature_c"] = MaxGpuTemperatureC, ["max_wall_seconds"] = MaxWallSeconds,
                    ["power_watts"] = PowerWatts, ["inactivity_seconds"] = InactivitySeconds
                }
            }
        };
        if (SeedDataset is { } seed)
        {
            if (string.IsNullOrWhiteSpace(seed.Path) || !Path.IsPathFullyQualified(seed.Path) || !IsDigest(seed.Sha256))
                throw new InvalidDataException("Choose an existing dataset and verify its exact bytes.");
            result["seed_dataset"] = seed.ToJson();
        }
        return result;
    }

    private static void Need(string value, string message, int max)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max) throw new InvalidDataException(message);
    }

    internal static bool IsDigest(string? value) => value?.Length == 64 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

internal sealed record TrainFileReference(string Path, string Sha256)
{
    internal JsonObject ToJson() => new() { ["path"] = Path, ["sha256"] = Sha256 };

    internal static async Task<(TrainFileReference File, JsonObject Document)> ReadJsonAsync(string path, CancellationToken token)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) || path.Contains('\n') || path.Contains('\r'))
            throw new InvalidDataException("Choose a local JSON file by its full path.");
        // Reading and hashing happen off the UI thread. The service independently pins
        // the same digest; replacing the source after this read cannot change admission.
        return await Task.Run(async () =>
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                info.Length is <= 0 or > 1048576)
                throw new InvalidDataException("Choose a regular JSON file of at most 1 MiB.");
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length is <= 0 or > 1048576) throw new InvalidDataException("The JSON file size changed.");
            using var buffer = new MemoryStream();
            var chunk = new byte[65536];
            int count;
            while ((count = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > 1048576) throw new InvalidDataException("The JSON file exceeds 1 MiB.");
                buffer.Write(chunk, 0, count);
            }
            var bytes = buffer.ToArray();
            var root = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException("Choose a JSON object.");
            var file = new TrainFileReference(System.IO.Path.GetFullPath(path), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            return (file, root);
        }, token).ConfigureAwait(false);
    }

    internal static async Task<TrainFileReference> InspectSeedAsync(string path, CancellationToken token)
    {
        var (file, root) = await ReadJsonAsync(path, token).ConfigureAwait(false);
        if (root.Count != 1 || root["rows"] is not JsonArray rows ||
            rows.Count is < 1 or > 64 || rows.Any(row => row is not JsonObject item || item.Count != 2 ||
                item["prompt"] is not JsonValue p || !p.TryGetValue<string>(out var prompt) || string.IsNullOrWhiteSpace(prompt) ||
                item["response"] is not JsonValue r || !r.TryGetValue<string>(out var response) || string.IsNullOrWhiteSpace(response)))
            throw new InvalidDataException("The dataset must contain 1–64 prompt/response rows in a JSON rows array.");
        return file;
    }
}

internal sealed record TrainPendingCommand(string Route, string Body, string Key)
{
    // A missing receipt can cause this command to be retried after a restart.
    // Only rehydrate the operations for which this client has a review flow.
    internal static bool ValidId(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static bool ValidKey(string? value) => value is { Length: > 0 and <= 128 } &&
        char.IsAsciiLetterOrDigit(value[0]) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':');

    internal void Validate()
    {
        if (!ValidKey(Key) || string.IsNullOrWhiteSpace(Route) || string.IsNullOrWhiteSpace(Body))
            throw new InvalidDataException("Train cannot recover this request identity. Its journal was preserved.");
        using var document = JsonDocument.Parse(Body, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var body = document.RootElement;
        if (body.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The saved Train request has no valid body.");
        string? Text(string key) => body.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        var fields = body.GetPropertyCount();
        // Standalone jobs may also carry the wall-clock deadline reviewed by
        // Home. Legacy requests have no deadline. Never drop or replay extra fields.
        bool WithDeadline(int required) => body.TryGetProperty("deadline", out var deadline)
            ? fields == required + 1 && deadline.ValueKind == JsonValueKind.String && deadline.TryGetDateTimeOffset(out _)
            : fields == required;
        var supported = Route.Split('/') switch
        {
            ["objectives"] => ValidId(Text("id")) && body.TryGetProperty("training_setup", out var setup) &&
                setup.ValueKind == JsonValueKind.Object,
            ["workflows", "register"] => fields == 1 && body.TryGetProperty("manifest", out var manifest) &&
                manifest.ValueKind == JsonValueKind.Object,
            ["jobs"] => WithDeadline(2) && ValidId(Text("workflow_id")) && TrainSetup.IsDigest(Text("workflow_sha256")),
            ["objectives", var id, "start"] => ValidId(id) && fields == 2 &&
                ValidId(Text("workflow_id")) && TrainSetup.IsDigest(Text("workflow_sha256")),
            ["objectives", var id, "admit"] => ValidId(id) && fields == 2 &&
                ValidId(Text("ticket_id")) && TrainSetup.IsDigest(Text("ticket_sha256")),
            ["jobs", var id, "resume"] => WithDeadline(1) && ValidId(id) && TrainSetup.IsDigest(Text("checkpoint_sha256")),
            ["cycles", var id, "start" or "pause" or "resume" or "retry-gate" or "cancel"] => ValidId(id) && fields == 0,
            ["jobs", var id, "pause" or "cancel"] => ValidId(id) && fields == 0,
            ["objectives", var id, "cancel"] => ValidId(id) && fields == 0,
            _ => false
        };
        if (!supported)
            throw new InvalidDataException("The saved Train command is unsupported or incomplete. Its journal was preserved.");
    }

    internal bool IsWorkflowAction => Route is "workflows/register" or "jobs" ||
        Route.StartsWith("jobs/", StringComparison.Ordinal) && Route.EndsWith("/resume", StringComparison.Ordinal);
}

internal sealed class TrainReviewRequired(TrainPendingCommand pending) : Exception
{
    internal TrainPendingCommand Pending => pending;
}
internal sealed record TrainPendingCancellation(TrainPendingCommand Command,
    string SelectedKind, string SelectedId, string OwnerKind, string OwnerId)
{
    internal void Validate()
    {
        Command?.Validate();
        if (SelectedKind is not ("objectives" or "jobs" or "cycles") ||
            OwnerKind is not ("objectives" or "jobs" or "cycles") ||
            !TrainPendingCommand.ValidId(SelectedId) || !TrainPendingCommand.ValidId(OwnerId) || Command is null ||
            Command.Route != OwnerKind + "/" + OwnerId + "/cancel" || Command.Body != "{}" ||
            string.IsNullOrWhiteSpace(Command.Key) || Command.Key.Length > 128 ||
            (SelectedKind != "jobs" && (SelectedKind != OwnerKind || SelectedId != OwnerId)) ||
            (SelectedKind == "jobs" && OwnerKind is not ("jobs" or "cycles")) ||
            (OwnerKind == "jobs" && OwnerId != SelectedId))
            throw new InvalidDataException("Saved cancellation does not bind an exact supported owner. Its journal was preserved.");
    }

}

internal sealed record TrainStopFence(string PendingKey, string CancellationKey);
internal sealed record TrainWorkspaceState
{
    public int Schema { get; init; } = 2;
    public long Revision { get; init; }
    public TrainSetup? Setup { get; init; }
    // Keep rejected/uncertain inputs for repair. Only a completed owner receipt
    // can promote that local draft to an acknowledged setup, even after restart.
    public string? ConfirmedSetupId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public TrainSetup? ConfirmedSetup => ConfirmedSetupId is not null && Setup?.Id == ConfirmedSetupId ? Setup : null;
    public string SelectedKind { get; init; } = "objectives";
    public string SelectedId { get; init; } = "";
    public TrainPendingCommand? Pending { get; init; }
    public string? LastReceipt { get; init; }
    public TrainPendingCancellation? PendingCancellation { get; init; }
    public string? LastCancellationReceipt { get; init; }
    public TrainStopFence? StopFence { get; init; }
}

/// <summary>Only app-owned setup/command metadata is written here; datasets and checkpoints stay with their owners.</summary>
internal sealed class TrainWorkspaceStore(IAppPaths paths)
{
    // Retain the established filename, but publish schema 2: older readers that
    // know only schema 1 must refuse instead of dropping the cancellation fence.
    private readonly string _path = Path.Combine(paths.DataDirectory, "Train", "workspace-v1.json");

    private const int MaximumJournalBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions JournalOptions = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    private static void Validate(TrainWorkspaceState state)
    {
        if (state.Schema is not (1 or 2) || state.Revision < 0 ||
            state.SelectedKind is not ("objectives" or "jobs" or "cycles") ||
            state.SelectedId != "" && !TrainPendingCommand.ValidId(state.SelectedId))
            throw new InvalidDataException("Saved Train state uses an unsupported schema or selection. Its original file was preserved.");
        if (state.Schema == 1 && (state.PendingCancellation is not null ||
            state.LastCancellationReceipt is not null || state.StopFence is not null))
            throw new InvalidDataException("Schema 1 cannot carry cancellation intervention metadata. Its original file was preserved.");
        if (state.ConfirmedSetupId is { } confirmed &&
            (!TrainPendingCommand.ValidId(confirmed) || state.Setup?.Id != confirmed || state.Pending?.Route == "objectives"))
            throw new InvalidDataException("Saved Train confirmation does not match the setup. Its original file was preserved.");
        state.Pending?.Validate();
        state.PendingCancellation?.Validate();
        if (state.PendingCancellation is not null && state.Pending is not null && state.StopFence is null)
            throw new InvalidDataException("The uncertain command is missing its cancellation fence. Its journal was preserved.");
        if (state.StopFence is { } fence &&
            (state.Pending is null || state.Pending.Key != fence.PendingKey ||
             !TrainPendingCommand.ValidKey(fence.CancellationKey) || fence.CancellationKey == fence.PendingKey ||
             state.PendingCancellation is { } cancellation && cancellation.Command.Key != fence.CancellationKey))
            throw new InvalidDataException("The retained cancellation fence does not match its commands. The original file was preserved.");
    }

    internal async Task<TrainWorkspaceState> ReadAsync(CancellationToken token)
    {
        return await Task.Run(async () =>
        {
            RejectLinks();
            if (!File.Exists(_path)) return new TrainWorkspaceState();
            await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumJournalBytes)
                throw new InvalidDataException("Saved Train state exceeds its supported size. The original file was preserved.");
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (stream.ReadByte() >= 0) throw new IOException("The Train journal changed during reading.");
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("Schema", out _) || !document.RootElement.TryGetProperty("Revision", out _))
                throw new InvalidDataException("The Train journal has no saved schema or revision. Its original file was preserved.");
            var state = document.Deserialize<TrainWorkspaceState>(JournalOptions)
                ?? throw new InvalidDataException("Saved Train state is empty. The original file was preserved.");
            Validate(state);
            return state;
        }, token).ConfigureAwait(false);
    }

    internal async Task<TrainWorkspaceState> WriteAsync(TrainWorkspaceState state, CancellationToken token)
    {
        return await Task.Run(async () =>
        {
            RejectLinks();
            Validate(state);
            var directory = Path.GetDirectoryName(_path)!;
            var existed = Directory.Exists(directory);
            Directory.CreateDirectory(directory);
            if (!existed && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            RejectLinks();
            var lockPath = Path.Combine(directory, ".workspace.lock");
            if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Train state cannot use a linked lock file.");
            // A shared data directory can be opened in another window/process. The
            // exclusive lease and revision comparison prevent one journal from
            // replacing another window's unacknowledged command.
            await using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (File.Exists(_path))
            {
                var prior = await ReadAsync(token).ConfigureAwait(false);
                if (prior.Revision != state.Revision)
                    throw new IOException("Saved Train state changed in another window. Its command was preserved; refresh before continuing.");
            }
            else if (state.Revision != 0)
                throw new IOException("Saved Train state disappeared. No command was issued.");
            // Legacy schema-1 state is upgraded in the same atomic publication;
            // its original pending body/key, selection and revision are retained.
            var next = state with { Schema = 2, Revision = checked(state.Revision + 1) };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, JournalOptions);
            if (bytes.Length > MaximumJournalBytes)
                throw new InvalidDataException("This change would exceed the Train journal limit. The saved state is intact.");
            var temporary = Path.Combine(directory, ".workspace-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    16384, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }
                token.ThrowIfCancellationRequested();
                RejectLinks();
                File.Move(temporary, _path, overwrite: true);
                return next;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }, token).ConfigureAwait(false);
    }

    private void RejectLinks()
    {
        for (var current = new DirectoryInfo(Path.GetDirectoryName(_path)!); current is not null; current = current.Parent)
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Train state cannot be stored through a linked directory.");
        if (File.Exists(_path) && (File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Train state cannot replace a linked file.");
    }
}

/// <summary>
/// One ordinary durable command and one explicit cancel-only intervention. A lost
/// reply retains each independent key/body across page/process restarts. Cancellation
/// fences replay of the earlier uncertain action; it never erases that action.
/// </summary>
internal sealed class TrainServiceSession(DulcheLocalClient client, TrainWorkspaceStore store)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TrainWorkspaceState _state = new();
    private bool _loaded;
    internal TrainWorkspaceState State => _state;

    internal async Task LoadAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { if (!_loaded) { _state = await store.ReadAsync(token).ConfigureAwait(false); _loaded = true; } }
        finally { _gate.Release(); }
    }

    internal Task<JsonNode> GetAsync(string route, CancellationToken token) =>
        Task.Run(() => client.GetAsync("training/" + route, token), token);

    internal async Task SelectAsync(string kind, string id, CancellationToken token)
    {
        if (kind is not ("objectives" or "jobs" or "cycles")) throw new ArgumentOutOfRangeException(nameof(kind));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DemandLoaded();
            await PublishAsync(_state with { SelectedKind = kind, SelectedId = id }, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    internal async Task<JsonNode> SaveAsync(TrainSetup setup, CancellationToken token)
    {
        var body = setup.ObjectiveRequest().ToJsonString();
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DemandLoaded();
            if (_state.Pending is not null || _state.PendingCancellation is not null)
                throw new InvalidOperationException("Reconcile the pending Train command or cancellation before saving another revision.");
            var command = new TrainPendingCommand("objectives", body, "train-" + Guid.NewGuid().ToString("N"));
            await PublishAsync(_state with
            {
                Setup = setup, ConfirmedSetupId = null, SelectedKind = "objectives", SelectedId = setup.Id, Pending = command
            }, token).ConfigureAwait(false);
            return await DispatchAsync(command, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    internal async Task<JsonNode> CommandAsync(string route, JsonObject body, CancellationToken token,
        TrainPendingCommand? reviewedRetry = null)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DemandLoaded();
            if (_state.PendingCancellation is not null)
                throw new InvalidOperationException("Reconcile the retained cancellation before submitting another action.");
            if (_state.StopFence is not null)
                throw new InvalidOperationException("Cancellation fenced the earlier uncertain action. Reconcile its receipt; that action will not be replayed.");
            var text = body.ToJsonString();
            var command = _state.Pending;
            if (reviewedRetry != command && (reviewedRetry is not null || command?.IsWorkflowAction == true))
                throw new InvalidOperationException("The pending request changed. Review the current receipt before retrying.");
            if (command is not null && (command.Route != route || command.Body != text))
                throw new InvalidOperationException("A previous Train command has an unconfirmed outcome. Reconcile it before submitting another action.");
            command ??= new TrainPendingCommand(route, text, "train-" + Guid.NewGuid().ToString("N"));
            if (_state.Pending is null) await PublishAsync(_state with { Pending = command }, token).ConfigureAwait(false);
            return await DispatchAsync(command, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    internal async Task<JsonNode> CancelObservedAsync(string selectedKind, string selectedId,
        string ownerKind, string ownerId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DemandLoaded();
            if (_state.PendingCancellation is not null)
                throw new InvalidOperationException("A cancellation is already retained. Reconcile its exact request before cancelling another owner.");
            var command = new TrainPendingCommand(ownerKind + "/" + ownerId + "/cancel", "{}",
                "train-cancel-" + Guid.NewGuid().ToString("N"));
            var cancellation = new TrainPendingCancellation(command, selectedKind, selectedId, ownerKind, ownerId);
            cancellation.Validate();
            await VerifyCancellationOwnerAsync(cancellation, initial: true, token).ConfigureAwait(false);
            // Persist the independent cancellation AND the no-replay fence together
            // before dispatch. An absent original receipt must never reissue Start or
            // Resume after the user has asked this observed owner to stop.
            await PublishAsync(_state with
            {
                PendingCancellation = cancellation,
                StopFence = _state.Pending is { } pending
                    ? new TrainStopFence(pending.Key, command.Key) : _state.StopFence
            }, token).ConfigureAwait(false);
            return await DispatchAsync(command, token, cancellation: true).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task VerifyCancellationOwnerAsync(TrainPendingCancellation cancellation,
        bool initial, CancellationToken token)
    {
        cancellation.Validate();
        var selected = await GetAsync(cancellation.SelectedKind + "/" + cancellation.SelectedId, token).ConfigureAwait(false);
        if (TrainJson.Text(selected, "id") != cancellation.SelectedId)
            throw new IOException("Fresh cancellation observation returned a different selected identity. No stop request was issued.");
        var kind = cancellation.SelectedKind;
        var id = cancellation.SelectedId;
        if (kind == "jobs" && TrainJson.Text(selected, "cycle") is { Length: > 0 } cycle)
        {
            kind = "cycles"; id = cycle;
        }
        if (kind != cancellation.OwnerKind || id != cancellation.OwnerId)
            throw new IOException("The observed training owner changed. Refresh its exact identity before requesting cancellation.");
        var owner = kind == cancellation.SelectedKind ? selected :
            await GetAsync(kind + "/" + id, token).ConfigureAwait(false);
        if (TrainJson.Text(owner, "id") != id)
            throw new IOException("Fresh cancellation observation returned a different owner identity. No stop request was issued.");
        var phase = TrainJson.Text(owner, "state", TrainJson.Text(owner, "phase"));
        if (string.IsNullOrWhiteSpace(phase))
            throw new IOException("Fresh cancellation observation has no owner state. No stop request was issued.");
        if (initial && ((phase is "completed" or "cancelled") ||
            kind == "cycles" && (phase is "failed" or "final_failed" or "no_training")))
            throw new InvalidOperationException("This owner is terminal. Its retained artifacts do not need a new stop request.");
        // Reconciliation may observe 'cancelling' or a terminal owner after the first
        // dispatch. It can replay only the exact cancel key, never infer a clean exit.
    }

    internal async Task<JsonNode?> ReconcileAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DemandLoaded();
            // An explicit stop has priority. Finishing its receipt never clears or
            // dispatches the original uncertain command in this same operation.
            var cancellation = _state.PendingCancellation;
            var command = cancellation?.Command ?? _state.Pending;
            if (command is null) return null;
            JsonNode receipt;
            try { receipt = await ReadReceiptAsync(command, token).ConfigureAwait(false); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                if (cancellation is not null)
                    await VerifyCancellationOwnerAsync(cancellation, initial: false, token).ConfigureAwait(false);
                else if (_state.StopFence is not null)
                    throw new IOException("The earlier command has no receipt and cancellation fenced its replay. Its uncertain request remains retained for owner intervention.");
                else if (command.IsWorkflowAction)
                    throw new TrainReviewRequired(command);
                // Only the SAME immutable request/key may be retried. A cancelled
                // original action is never resurrected by a missing receipt.
                return await DispatchAsync(command, token, cancellation is not null).ConfigureAwait(false);
            }
            return await AcceptAsync(receipt, token, cancellation is not null).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<JsonNode> DispatchAsync(TrainPendingCommand command, CancellationToken token, bool cancellation = false)
    {
        JsonNode response;
        try
        {
            response = await client.PostAsync("training/" + command.Route,
                JsonNode.Parse(command.Body)!, token, command.Key).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException)
        {
            // A transport error, including a non-2xx dispatch response, is not proof
            // that the independent owner did nothing. Its durable receipt decides.
            if (token.IsCancellationRequested) throw;
            try { response = await ReadReceiptAsync(command, token).ConfigureAwait(false); }
            catch (Exception receiptError) when (receiptError is IOException or HttpRequestException or OperationCanceledException)
            {
                throw new IOException("Train could not confirm this command. Its exact request is saved; use Reconcile command when Dulche is available.", error);
            }
        }
        return await AcceptAsync(response, token, cancellation).ConfigureAwait(false);
    }

    private Task<JsonNode> ReadReceiptAsync(TrainPendingCommand command, CancellationToken token)
    {
        var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(command.Key)));
        return GetAsync("requests/" + id, token);
    }

    private async Task<JsonNode> AcceptAsync(JsonNode response, CancellationToken token, bool cancellation = false)
    {
        if (response is not JsonObject envelope || (envelope["request"] ?? response) is not JsonObject receipt)
            throw new IOException("The training receipt is incomplete. The request remains pending.");
        var pending = (cancellation ? _state.PendingCancellation?.Command : _state.Pending)
            ?? throw new IOException("No matching pending Train command is retained.");
        var expectedId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pending.Key)));
        if (receipt["id"] is not JsonValue id || !id.TryGetValue<string>(out var receiptId) || receiptId != expectedId ||
            receipt["route"] is not JsonArray route ||
            !route.Select(x => x is JsonValue item && item.TryGetValue<string>(out var name) ? name : null)
                .SequenceEqual(pending.Route.Split('/')))
            throw new IOException("The training receipt does not match the saved command identity and route. Its pending request was preserved.");
        var phase = TrainJson.Text(receipt, "state");
        if (phase is not ("completed" or "failed") ||
            receipt["outcome_unknown"] is not JsonValue outcome || !outcome.TryGetValue<bool>(out var unknown) ||
            unknown || phase == "completed" && receipt["result"] is not JsonObject)
            throw new IOException("The training owner has not confirmed the command outcome. The saved command remains pending.");
        var result = receipt["result"];
        // The owner retains full events/artifacts. Keep only the command receipt's
        // bounded identity/control projection locally, not a growing training history.
        var retained = new JsonObject();
        foreach (var key in new[] { "id", "state", "http_status", "outcome_unknown", "error", "route", "fingerprint" })
            if (receipt[key] is { } value) retained[key] = value.DeepClone();
        var summary = new JsonObject();
        if (result is JsonObject resultObject)
            foreach (var key in new[] { "id", "registered", "cycle", "cycle_id", "phase", "requested_action", "stop_confirmed" })
                if (resultObject[key] is { } value) summary[key] = value.DeepClone();
        retained["result"] = summary;
        var next = cancellation
            ? _state with { PendingCancellation = null, LastCancellationReceipt = retained.ToJsonString() }
            : _state with { Pending = null, LastReceipt = retained.ToJsonString(), StopFence = null };
        if (!cancellation && phase == "completed" && pending.Route == "objectives")
        {
            var objective = _state.Setup?.Id;
            if (!TrainPendingCommand.ValidId(objective) || TrainJson.Text(JsonNode.Parse(pending.Body), "id") != objective ||
                result?["id"] is not JsonValue owner || !owner.TryGetValue<string>(out var savedId) || savedId != objective ||
                result["state"] is not JsonValue status || !status.TryGetValue<string>(out var savedState) ||
                string.IsNullOrWhiteSpace(savedState))
                throw new IOException("The training owner did not confirm this setup revision. Its command remains pending.");
            next = next with { ConfirmedSetupId = savedId };
        }
        if (!cancellation && phase == "completed" && pending.IsWorkflowAction && pending.Route != "workflows/register")
        {
            if (result?["id"] is not JsonValue child || !child.TryGetValue<string>(out var issued) ||
                issued.Length != 32 || !issued.All(char.IsAsciiHexDigitLower))
                throw new IOException("The training attempt has no valid identity. Its command remains pending.");
            // Clear the acknowledgement and adopt the issued child in ONE durable
            // publication, including when reconciliation follows a page/process crash.
            next = next with { SelectedKind = "jobs", SelectedId = issued };
        }
        await PublishAsync(next, token).ConfigureAwait(false);
        if (phase == "failed")
            throw new InvalidOperationException(TrainJson.Text(receipt, "error", "The training owner refused this action."));
        return receipt["result"]?.DeepClone() ?? new JsonObject();
    }

    private async Task PublishAsync(TrainWorkspaceState next, CancellationToken token)
    {
        try { _state = await store.WriteAsync(next, token).ConfigureAwait(false); }
        catch (IOException)
        {
            // Recover another window's retained command instead of overwriting it.
            var recovered = await store.ReadAsync(token).ConfigureAwait(false);
            if (recovered.Revision >= _state.Revision) _state = recovered;
            throw;
        }
    }

    private void DemandLoaded()
    {
        if (!_loaded) throw new InvalidOperationException("Load saved Train state before issuing commands.");
    }
}

internal static class TrainJson
{
    internal static string Text(JsonNode? node, string key, string fallback = "") =>
        node is JsonObject obj && obj[key] is { } value ? value.ToString() : fallback;
    internal static bool True(JsonNode? node, string key) => node is JsonObject obj &&
        obj[key] is JsonValue value && value.TryGetValue<bool>(out var result) && result;
    internal static IEnumerable<JsonNode> Rows(JsonNode? value) => value is JsonArray rows ? rows.OfType<JsonNode>() : [];
    internal static string Pretty(string value) => value.Replace('_', ' ').Replace('-', ' ');
}
