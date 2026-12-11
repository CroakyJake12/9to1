using System.Security.Cryptography;
using System.Text.Json;
using Haven.Application;
using Haven.Infrastructure;
using HavenOS.Apps.Dev.Autonomous;

namespace HavenOS.Apps.Dev.Host;

/// <summary>Headless entry point for the same production mission engine used by native Build.</summary>
internal static class HostApplication
{
    internal const string Help = """
        9to1 native agent
          configure --options FILE --config FILE [--socket ABSOLUTE_SOCKET] [--provider dulche-socket|opencode-go] [--resume-mission ID] [--max-turns COUNT|none]
          status --config FILE [--config-sha256 SHA256]
          run --config FILE --max-seconds SECONDS [--config-sha256 SHA256]
          step --config FILE --max-seconds SECONDS [--config-sha256 SHA256]
          stop --config FILE [--config-sha256 SHA256]
          resume --config FILE [--config-sha256 SHA256]
          prepare-rework --from-config OLD --from-config-sha256 SHA256 --config NEW --max-turns COUNT|none
          prepare-continuation --from-config OLD --from-config-sha256 SHA256 --config NEW --max-turns none
          rework --config FILE --request FILE --request-sha256 SHA256 [--config-sha256 SHA256]
          recover-delegation --config FILE --request FILE --request-sha256 SHA256 --failed-receipt-sha256 SHA256 [--config-sha256 SHA256]

        Configure binds one production Build mission to explicit repository, programme,
        model, integration and resource settings. It starts no inference. Run and step
        execute that same durable mission through the configured provider gateway, real
        worktree tools, guarded builds/tests, review and local commits. There is no
        fixture gateway or automatic Git push. The default provider is the real local
        Dulche socket; --provider opencode-go explicitly admits the managed OpenCode Go
        route (https://opencode.ai/zen/go/v1/) with its key read only from the canonical
        protected credential store. No environment or OpenCode client secret is read and
        no paid fallback is ever used; without a stored key the run stops with the exact
        OpenCode Go setup blocker and makes no network call.

        Omitted or null maxTurnsPerTask means no cumulative task turn limit. An explicit
        positive limit remains available for bounded qualification. Idle-progress,
        resource and per-invocation time safeguards remain independent.
        Stop latches future continuation off; resume explicitly clears the latch.
        Prepare-rework preserves a settled blocked mission and stages a new disabled
        configuration with only a higher cumulative task turn limit or no turn limit.
        Prepare-continuation stages the same finite-to-unlimited policy change for an
        exact settled paused mission. It preserves the mission, counters and receipts;
        neither preparation enables continuation or admits an action.
        Rework explicitly reopens one pinned blocked task while continuation is disabled.
        It retains cumulative turns, worktree and history, preserves the original blocked
        receipt, and starts no inference. Resume remains a separate operator action.
        Recover-delegation explicitly restores a verified candidate only after its
        unfinished read-only delegation was exactly stopped. It preserves the failed
        receipt and leaves the same task paused with continuation disabled.
        A time budget preserves resumable state. Interrupted inference needs the exact
        saved Dulche run's stop acknowledgement before more work can be admitted.

        Run exit codes: 0 completed; 10 settled budget/task/step/resource pause; 11 stopped;
        12 blocked/review; 13 failed or unconfirmed effects; 2 invalid configuration;
        75 another process owns the mission. JSON receipts are written beside config.
        """;

    internal static async Task<int> ExecuteAsync(string[] arguments, TextWriter output, TextWriter error, CancellationToken shutdown)
    {
        try
        {
            if (arguments.Length == 0 || arguments is ["--help"] or ["help"])
            {
                await output.WriteLineAsync(Help).ConfigureAwait(false);
                return 0;
            }
            var command = arguments[0];
            var values = ParseArguments(arguments[1..]);
            var allowed = command switch
            {
                "configure" => new[] { "config", "options", "socket", "provider", "resume-mission", "max-turns" },
                "run" or "step" => new[] { "config", "max-seconds", "config-sha256" },
                "status" or "stop" or "resume" => ["config", "config-sha256"],
                "prepare-rework" or "prepare-continuation" => ["from-config", "from-config-sha256", "config", "max-turns"],
                "rework" => ["config", "request", "request-sha256", "config-sha256"],
                "recover-delegation" => ["config", "request", "request-sha256", "failed-receipt-sha256", "config-sha256"],
                _ => throw new ArgumentException("Unknown native agent command: " + command)
            };
            if (values.Keys.Except(allowed, StringComparer.Ordinal).Any())
                throw new ArgumentException("Unsupported option for " + command + ".");
            var configurationPath = Require(values, "config");
            HostFiles.DemandAbsolute(configurationPath, "config");
            configurationPath = Path.GetFullPath(configurationPath);
            if (command == "configure")
                return await ConfigureAsync(configurationPath, values, output, shutdown).ConfigureAwait(false);
            if (command == "prepare-rework")
                return PrepareRework(configurationPath, values, output, shutdown);
            if (command == "prepare-continuation")
                return PrepareContinuation(configurationPath, values, output, shutdown);

            values.TryGetValue("config-sha256", out var expectedSha256);
            var configuration = HostFiles.ReadConfiguration(configurationPath, expectedSha256, out var configurationSha256);
            // Stop must remain available when execution resources or the retained
            // transcript are damaged. It needs the pinned identity, not a recovered
            // mission or a working model/SDK/repository.
            if (command == "stop")
            {
                var control = HostFiles.SetEnabled(configurationPath, false);
                Write(output, new { outcome = "stop_requested", missionId = configuration.MissionId, control,
                    message = "Continuation is disabled. An active host will settle its exact run; inspect status for acknowledgement." });
                return 0;
            }
            if (command == "status")
            {
                var mission = HostFiles.LoadBoundMission(configuration);
                Write(output, new { schema = "9to1.native-agent-host-status/v1", missionId = configuration.MissionId,
                    provider = configuration.Provider,
                    maxTurnsPerTask = configuration.Options.MaxTurnsPerTask,
                    control = HostFiles.ReadControl(configurationPath), mission = Summarize(mission),
                    lastRun = HostFiles.ReadLastRun(configurationPath),
                    stoppedDelegationRecoveryCandidate = HostFiles.StoppedDelegationRecoveryCandidate(configurationPath, configuration, mission) });
                return 0;
            }
            if (command == "resume")
            {
                using var lease = HostLease.Acquire(configurationPath + ".run.lock");
                HostFiles.ValidateOptions(configuration.Options);
                var mission = HostFiles.LoadBoundMission(configuration);
                var control = HostFiles.SetEnabled(configurationPath, true, mission.UpdatedAt);
                Write(output, new { outcome = "continuation_enabled", missionId = mission.MissionId, control });
                return 0;
            }
            if (command == "rework")
                return await ReworkAsync(configurationPath, configuration, configurationSha256,
                    values, output, shutdown).ConfigureAwait(false);
            if (command == "recover-delegation")
                return await RecoverDelegationAsync(configurationPath, configuration, configurationSha256,
                    values, output, shutdown).ConfigureAwait(false);
            if (!int.TryParse(Require(values, "max-seconds"), out var seconds) || seconds is < 1 or > 86400)
                throw new ArgumentException("max-seconds must be between 1 and 86400.");
            return await RunAsync(configurationPath, configuration, seconds, command == "step", output, error, shutdown).ConfigureAwait(false);
        }
        catch (HostBusyException exception)
        {
            Write(output, new { outcome = "busy", exitCode = 75, error = exception.Message });
            return 75;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            Write(output, new { outcome = "stopped", exitCode = 11 });
            return 11;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or InvalidDataException
            or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Write(output, new { outcome = "configuration_error", exitCode = 2, error = exception.Message });
            return 2;
        }
    }

    private static int PrepareRework(string path, Dictionary<string, string> values,
        TextWriter output, CancellationToken token)
    {
        var sourcePath = Require(values, "from-config");
        HostFiles.DemandAbsolute(sourcePath, "from-config");
        sourcePath = Path.GetFullPath(sourcePath);
        if (sourcePath == path)
            throw new InvalidDataException("Select a new configuration path; the original blocked invocation is immutable.");
        var maxTurns = ParseMaxTurns(Require(values, "max-turns"));
        token.ThrowIfCancellationRequested();
        using var oldRunLease = HostLease.Acquire(sourcePath + ".run.lock");
        using var oldControlLease = HostLease.Acquire(sourcePath + ".control.lock");
        var originalConfiguration = HostFiles.ReadConfiguration(sourcePath,
            Require(values, "from-config-sha256"), out var originalConfigurationSha256);
        var originalControl = HostFiles.ReadControl(sourcePath);
        if (originalControl.Enabled)
            throw new InvalidDataException("Disable the original continuation before preparing a new rework configuration.");
        HostFiles.ValidateOptions(originalConfiguration.Options);
        _ = HostFiles.LoadBoundMission(originalConfiguration);
        using var missionLease = HostFiles.AcquireRetainedMissionLease(originalConfiguration);
        var mission = HostFiles.LoadBoundMission(originalConfiguration);
        var originalReceipt = HostFiles.ReadBlockedRunReceipt(sourcePath, mission);
        var highestBlockedTurnCount = mission.BlockedTasks.Select(task => task.TurnCount).DefaultIfEmpty(-1).Max();
        if (mission.UnresolvedBlockedTaskCount == 0 || highestBlockedTurnCount < 0 ||
            originalConfiguration.Options.MaxTurnsPerTask is not int oldLimit ||
            maxTurns is int newLimit && (newLimit <= oldLimit || newLimit <= highestBlockedTurnCount))
            throw new InvalidDataException("Select no turn limit or a limit above both the original finite limit and the preserved cumulative blocked-task count.");

        var configuration = originalConfiguration with
        {
            Options = originalConfiguration.Options with { MaxTurnsPerTask = maxTurns },
            CreatedAt = DateTimeOffset.UtcNow
        };
        HostFiles.ValidateOptions(configuration.Options);
        HostFiles.DemandBinding(configuration, mission);
        HostFiles.DemandUnusedConfigurationPath(path);
        token.ThrowIfCancellationRequested();
        // These newly created leases are also evidence of an interrupted staging
        // attempt. A later attempt must select another path rather than overwrite it.
        using var newRunLease = HostLease.Acquire(path + ".run.lock");
        using var newControlLease = HostLease.Acquire(path + ".control.lock");
        var configurationBytes = JsonSerializer.SerializeToUtf8Bytes(configuration, HostFiles.Json);
        var configurationSha256 = Convert.ToHexStringLower(SHA256.HashData(configurationBytes));
        var receiptPath = path + ".prepare-rework.json";
        var receipt = new
        {
            schema = "9to1.native-agent-host-rework-configuration/v1", outcome = "rework_configuration_prepared",
            missionId = mission.MissionId, sourceConfigurationPath = sourcePath, originalConfigurationSha256,
            configurationPath = path, configurationSha256, originalHostReceiptSha256 = originalReceipt.Sha256,
            originalMaxTurnsPerTask = originalConfiguration.Options.MaxTurnsPerTask, maxTurnsPerTask = maxTurns,
            highestBlockedCumulativeTurnCount = highestBlockedTurnCount,
            missionUpdatedAt = mission.UpdatedAt, continuationEnabled = false, preparedAt = configuration.CreatedAt
        };
        token.ThrowIfCancellationRequested();
        HostFiles.PreserveBytes(path + ".last-run.json", originalReceipt.Bytes, allowExisting: false);
        HostFiles.Write(path + ".control.json", new HostControl(false, 0, configuration.CreatedAt), replace: false);
        HostFiles.Write(receiptPath, receipt, replace: false);
        token.ThrowIfCancellationRequested();
        // Config is the publication point. Partial sidecars never admit a run and
        // are retained on failure for inspection; no rollback can erase evidence.
        HostFiles.PreserveBytes(path, configurationBytes, allowExisting: false);
        Write(output, new { outcome = "rework_configuration_prepared", missionId = mission.MissionId,
            configurationPath = path, configurationSha256, originalHostReceiptSha256 = originalReceipt.Sha256,
            originalMaxTurnsPerTask = originalConfiguration.Options.MaxTurnsPerTask, maxTurnsPerTask = maxTurns,
            continuationEnabled = false, receiptPath });
        return 0;
    }

    private static int PrepareContinuation(string path, Dictionary<string, string> values,
        TextWriter output, CancellationToken token)
    {
        var sourcePath = Require(values, "from-config");
        HostFiles.DemandAbsolute(sourcePath, "from-config");
        sourcePath = Path.GetFullPath(sourcePath);
        if (sourcePath == path)
            throw new InvalidDataException("Select a new configuration path; the original invocation is immutable.");
        if (ParseMaxTurns(Require(values, "max-turns")) is not null)
            throw new ArgumentException("prepare-continuation supports only --max-turns none; it cannot silently change a finite qualification budget.");
        token.ThrowIfCancellationRequested();
        using var oldRunLease = HostLease.Acquire(sourcePath + ".run.lock");
        using var oldControlLease = HostLease.Acquire(sourcePath + ".control.lock");
        var originalConfiguration = HostFiles.ReadConfiguration(sourcePath,
            Require(values, "from-config-sha256"), out var originalConfigurationSha256);
        var originalControl = HostFiles.ReadControl(sourcePath);
        if (originalControl.Enabled)
            throw new InvalidDataException("Disable the original continuation and let its exact run settle before preparing an unlimited configuration.");
        HostFiles.ValidateOptions(originalConfiguration.Options);
        if (originalConfiguration.Options.MaxTurnsPerTask is null)
            throw new InvalidDataException("The original invocation already has no cumulative turn limit; preserve and reuse its configuration.");
        _ = HostFiles.LoadBoundMission(originalConfiguration);
        using var missionLease = HostFiles.AcquireRetainedMissionLease(originalConfiguration);
        var mission = HostFiles.LoadBoundMission(originalConfiguration);
        var originalReceipt = HostFiles.ReadPausedContinuationReceipt(sourcePath, originalConfiguration, mission);
        var missionSnapshotSha256 = Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(mission, DeveloperAutonomousMissionStore.JsonOptions)));
        var configuration = originalConfiguration with
        {
            Options = originalConfiguration.Options with { MaxTurnsPerTask = null },
            CreatedAt = DateTimeOffset.UtcNow
        };
        HostFiles.ValidateOptions(configuration.Options);
        HostFiles.DemandBinding(configuration, mission);
        HostFiles.DemandUnusedConfigurationPath(path);
        token.ThrowIfCancellationRequested();
        using var newRunLease = HostLease.Acquire(path + ".run.lock");
        using var newControlLease = HostLease.Acquire(path + ".control.lock");
        var configurationBytes = JsonSerializer.SerializeToUtf8Bytes(configuration, HostFiles.Json);
        var configurationSha256 = Convert.ToHexStringLower(SHA256.HashData(configurationBytes));
        var receiptPath = path + ".prepare-continuation.json";
        var receipt = new
        {
            schema = "9to1.native-agent-host-continuation-configuration/v1", outcome = "continuation_configuration_prepared",
            missionId = mission.MissionId, sourceConfigurationPath = sourcePath, originalConfigurationSha256,
            configurationPath = path, configurationSha256, originalHostReceiptSha256 = originalReceipt.Sha256,
            originalControlGeneration = originalControl.Generation, originalHostOutcome = originalReceipt.Value.Outcome,
            originalMaxTurnsPerTask = originalConfiguration.Options.MaxTurnsPerTask,
            maxTurnsPerTask = configuration.Options.MaxTurnsPerTask, missionSnapshotSha256,
            missionUpdatedAt = mission.UpdatedAt, currentRevision = mission.CurrentRevision,
            transcriptCount = mission.TranscriptCount, historyChainHead = mission.TranscriptChainHead,
            invocationPolicySha256 = DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(
                mission.RepositoryRoot, mission.InvocationPolicy),
            activeTaskId = mission.ActiveTask?.TaskId, cumulativeTurnCount = mission.ActiveTask?.TurnCount,
            idleTurns = mission.ActiveTask?.IdleTurns, worktreePath = mission.ActiveTask?.WorktreePath,
            taskSnapshotSha256 = mission.ActiveTask is { } task
                ? DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task) : null,
            continuationEnabled = false, preparedAt = configuration.CreatedAt
        };
        var preparationReceiptBytes = JsonSerializer.SerializeToUtf8Bytes(receipt, HostFiles.Json);
        var preparationReceiptSha256 = Convert.ToHexStringLower(SHA256.HashData(preparationReceiptBytes));
        token.ThrowIfCancellationRequested();
        // Retain the exact settled receipt, including owner stop/Auto-Advance
        // decisions. Preparation grants no new resume authority and writes no
        // mission, task, transcript, checkpoint or candidate bytes.
        HostFiles.PreserveBytes(path + ".last-run.json", originalReceipt.Bytes, allowExisting: false);
        HostFiles.Write(path + ".control.json", new HostControl(false, 0, configuration.CreatedAt), replace: false);
        HostFiles.PreserveBytes(receiptPath, preparationReceiptBytes, allowExisting: false);
        token.ThrowIfCancellationRequested();
        // Publish last. An interrupted staging attempt is retained and cannot be
        // replayed into the same path or mistaken for a configured invocation.
        HostFiles.PreserveBytes(path, configurationBytes, allowExisting: false);
        Write(output, new { outcome = "continuation_configuration_prepared", missionId = mission.MissionId,
            configurationPath = path, configurationSha256, originalHostReceiptSha256 = originalReceipt.Sha256,
            originalMaxTurnsPerTask = originalConfiguration.Options.MaxTurnsPerTask,
            maxTurnsPerTask = configuration.Options.MaxTurnsPerTask, missionSnapshotSha256,
            continuationEnabled = false, receiptPath, preparationReceiptSha256 });
        return 0;
    }

    private static async Task<int> ReworkAsync(string path, HostConfiguration configuration,
        string configurationSha256, Dictionary<string, string> values, TextWriter output, CancellationToken token)
    {
        var requestPath = Require(values, "request");
        HostFiles.DemandAbsolute(requestPath, "request");
        var request = HostFiles.ReadPinned<DeveloperBlockedTaskReworkRequest>(
            Path.GetFullPath(requestPath), Require(values, "request-sha256"));
        token.ThrowIfCancellationRequested();
        using var runLease = HostLease.Acquire(path + ".run.lock");
        using var controlLease = HostLease.Acquire(path + ".control.lock");
        var control = HostFiles.ReadControl(path);
        if (control.Enabled)
            throw new InvalidDataException("Disable continuation before explicitly reopening a blocked task.");
        HostFiles.ValidateOptions(configuration.Options);
        var mission = HostFiles.LoadBoundMission(configuration);
        var original = HostFiles.ReadBlockedRunReceipt(path, mission);
        token.ThrowIfCancellationRequested();

        var evidencePrefix = path + ".rework-" + request.Sha256;
        var originalReceiptPath = evidencePrefix + ".blocked-run.json";
        var retainedRequestPath = evidencePrefix + ".request.json";
        var reworkReceiptPath = evidencePrefix + ".receipt.json";
        if (File.Exists(reworkReceiptPath) || Directory.Exists(reworkReceiptPath) || new FileInfo(reworkReceiptPath).LinkTarget is not null)
            throw new InvalidDataException("This rework request already has a receipt; inspect the retained outcome instead of replaying it.");
        HostFiles.PreserveBytes(originalReceiptPath, original.Bytes);
        HostFiles.PreserveBytes(retainedRequestPath, request.Bytes);
        token.ThrowIfCancellationRequested();

        // Rework loads the exact blocked mission under its own writer lease. Normal
        // initialization would normalize state and must not run before these checks.
        var gateway = CreateGateway(configuration);
        using var gatewayDisposal = gateway as IDisposable;
        await using var engine = new DeveloperAutonomousMissionEngine(configuration.Options, gateway);
        DeveloperBlockedTaskReworkReceipt reopened;
        try
        {
            reopened = await engine.ReopenBlockedTaskForReworkAsync(configuration.MissionId,
                request.Value, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("already owned by a live engine", StringComparison.Ordinal))
        {
            throw new HostBusyException(exception.Message);
        }
        var receipt = new
        {
            schema = "9to1.native-agent-host-rework/v1", outcome = "rework_prepared", missionId = configuration.MissionId,
            configurationSha256, requestSha256 = request.Sha256, originalHostReceiptSha256 = original.Sha256,
            originalHostReceiptPath = originalReceiptPath, retainedRequestPath, controlGeneration = control.Generation,
            continuationEnabled = false, recordedAt = DateTimeOffset.UtcNow, rework = reopened
        };
        // Keep last-run exactly as observed. Its nonresumable outcome remains visible;
        // a later explicit resume/run is separate from preparing this rework.
        HostFiles.Write(reworkReceiptPath, receipt, replace: false);
        Write(output, new { outcome = "rework_prepared", missionId = configuration.MissionId,
            continuationEnabled = false, receiptPath = reworkReceiptPath, receipt });
        return 0;
    }

    private static async Task<int> RecoverDelegationAsync(string path, HostConfiguration configuration,
        string configurationSha256, Dictionary<string, string> values, TextWriter output, CancellationToken token)
    {
        var requestPath = Require(values, "request");
        HostFiles.DemandAbsolute(requestPath, "request");
        var request = HostFiles.ReadPinned<DeveloperStoppedDelegationRecoveryRequest>(
            Path.GetFullPath(requestPath), Require(values, "request-sha256"));
        token.ThrowIfCancellationRequested();
        using var runLease = HostLease.Acquire(path + ".run.lock");
        using var controlLease = HostLease.Acquire(path + ".control.lock");
        var control = HostFiles.ReadControl(path);
        if (control.Enabled)
            throw new InvalidDataException("Disable continuation before explicitly recovering a stopped advisory delegation.");
        HostFiles.ValidateOptions(configuration.Options);
        var mission = HostFiles.LoadBoundMission(configuration);
        var original = HostFiles.ReadFailedDelegationRunReceipt(path, mission, Require(values, "failed-receipt-sha256"));
        token.ThrowIfCancellationRequested();
        var prefix = path + ".delegation-recovery-" + request.Sha256;
        var originalReceiptPath = prefix + ".failed-run.json";
        var retainedRequestPath = prefix + ".request.json";
        var recoveryReceiptPath = prefix + ".receipt.json";
        if (File.Exists(recoveryReceiptPath) || Directory.Exists(recoveryReceiptPath) || new FileInfo(recoveryReceiptPath).LinkTarget is not null)
            throw new InvalidDataException("This recovery request already has a receipt; inspect it instead of replaying the operation.");
        HostFiles.PreserveBytes(originalReceiptPath, original.Bytes);
        HostFiles.PreserveBytes(retainedRequestPath, request.Bytes);
        token.ThrowIfCancellationRequested();

        // The fresh core API validates the original failed state under its mission
        // lease. Never normalize or resume that state before validating its pins.
        var gateway = CreateGateway(configuration);
        using var gatewayDisposal = gateway as IDisposable;
        await using var engine = new DeveloperAutonomousMissionEngine(configuration.Options, gateway);
        DeveloperStoppedDelegationRecoveryReceipt recovery;
        try
        {
            recovery = await engine.RecoverStoppedDelegationAsync(configuration.MissionId,
                request.Value, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("already owned by a live engine", StringComparison.Ordinal))
        {
            throw new HostBusyException(exception.Message);
        }
        var paused = engine.CurrentMission
            ?? throw new InvalidDataException("The recovered mission was not retained by its owner.");
        HostFiles.DemandBinding(configuration, paused);
        if (paused.State != DeveloperAutonomousMissionState.Paused || paused.CompletionStopUnconfirmed || paused.ActiveDulcheRunId is not null)
            throw new InvalidDataException("Delegation recovery did not establish a settled paused boundary.");
        var stopped = HostFiles.Receipt(paused, "stopped", 11, resumable: false);
        var stoppedSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(stopped, HostFiles.Json)));
        var receipt = new
        {
            schema = "9to1.native-agent-host-stopped-delegation-recovery/v1", outcome = "delegation_recovery_prepared",
            missionId = configuration.MissionId, configurationSha256, requestSha256 = request.Sha256,
            originalHostReceiptSha256 = original.Sha256, originalHostReceiptPath = originalReceiptPath,
            retainedRequestPath, controlGeneration = control.Generation, continuationEnabled = false,
            settledHostReceiptSha256 = stoppedSha256, settledHostReceipt = stopped, recovery,
            recordedAt = DateTimeOffset.UtcNow
        };
        // Publish evidence first, then replace last-run with a stopped receipt for
        // this exact new pause. The original failure remains immutable in its
        // archive. A partial publication grants no automatic resume or replay.
        HostFiles.Write(recoveryReceiptPath, receipt, replace: false);
        HostFiles.Write(path + ".last-run.json", stopped);
        Write(output, new { outcome = "delegation_recovery_prepared", missionId = configuration.MissionId,
            recovery.RecoveryId, continuationEnabled = false, receiptPath = recoveryReceiptPath,
            originalHostReceiptSha256 = original.Sha256, settledHostReceiptSha256 = stoppedSha256 });
        return 0;
    }

    /// <summary>
    /// Single admission point for mission gateways. The socket provider keeps every
    /// existing configuration compatible; the managed Go provider is admitted only
    /// when a configuration explicitly selects it. No route silently substitutes
    /// for the other.
    /// </summary>
    internal static IDeveloperModelGateway CreateGateway(HostConfiguration configuration) =>
        CreateGateway(configuration.Provider, configuration.SocketPath);

    internal static IDeveloperModelGateway CreateGateway(string provider, string socketPath) =>
        provider switch
        {
            HostConfiguration.OpenCodeGoProvider =>
                new OpenCodeGoDeveloperGateway(CanonicalOpenCodeGoKeyResolver()),
            HostConfiguration.DulcheSocketProvider => new DulcheUnixSocketGateway(socketPath),
            _ => throw new ArgumentException("Unknown native agent provider '" + provider + "'; select dulche-socket or opencode-go explicitly.")
        };

    /// <summary>
    /// Resolves the OpenCode Go key solely from the canonical protected credential
    /// store (Linux custody owner gated exactly like the desktop composition, or
    /// the Windows credential store). Environment variables and OpenCode client
    /// configuration are never consulted.
    /// </summary>
    private static Func<CancellationToken, Task<string?>> CanonicalOpenCodeGoKeyResolver()
    {
        IProviderSecretStore? store = null;
        string? unavailableReason = null;
        if (OperatingSystem.IsLinux())
        {
            store = ProviderSecretStoreGate.AcquireOrUnavailable(
                () => new LinuxProviderSecretStore(new AppPaths()),
                "the private application root is not owned by this user with owner-only permissions. " +
                "Existing insecure state is not adopted or rewritten; correct that folder's permissions, then restart.");
            if (store is UnavailableProviderSecretStore unavailable) unavailableReason = unavailable.Reason;
        }
        else if (OperatingSystem.IsWindows())
        {
            store = new WindowsProviderSecretStore();
        }
        return async cancellationToken =>
        {
            if (unavailableReason is not null)
                throw new InvalidOperationException("Local provider credentials are unavailable: " + unavailableReason);
            if (store is null) return null;
            return await store.GetAsync(OpenCodeGoDeveloperGateway.ProviderId,
                OpenCodeGoDeveloperGateway.SecretName, cancellationToken).ConfigureAwait(false);
        };
    }

    private static async Task<int> ConfigureAsync(string path, Dictionary<string, string> values, TextWriter output, CancellationToken token)
    {
        var optionsPath = Require(values, "options");
        HostFiles.DemandAbsolute(optionsPath, "options");
        var options = HostFiles.Read<DeveloperAutonomousMissionOptions>(optionsPath);
        if (values.TryGetValue("max-turns", out var selectedTurns))
            options = options with { MaxTurnsPerTask = ParseMaxTurns(selectedTurns) };
        HostFiles.ValidateOptions(options);
        var provider = values.TryGetValue("provider", out var selectedProvider)
            ? selectedProvider : HostConfiguration.DulcheSocketProvider;
        if (provider is not (HostConfiguration.DulcheSocketProvider or HostConfiguration.OpenCodeGoProvider))
            throw new ArgumentException("--provider must be dulche-socket or opencode-go.");
        var socket = provider == HostConfiguration.OpenCodeGoProvider
            ? values.GetValueOrDefault("socket") ?? ""
            : Require(values, "socket");
        if (!string.IsNullOrEmpty(socket)) HostFiles.DemandAbsolute(socket, "socket");
        values.TryGetValue("resume-mission", out var requestedMission);
        using var lease = HostLease.Acquire(path + ".run.lock");
        if (File.Exists(path))
        {
            var existing = HostFiles.ReadConfiguration(path);
            if (existing.Provider != provider || existing.SocketPath != socket || JsonSerializer.Serialize(existing.Options, HostFiles.Json) != JsonSerializer.Serialize(options, HostFiles.Json)
                || requestedMission is not null && existing.MissionId != requestedMission)
                throw new InvalidDataException("The configuration already binds a different mission or options. Preserve it and select a new config path.");
            var existingMission = HostFiles.LoadBoundMission(existing);
            _ = HostFiles.ReadControl(path);
            Write(output, new { outcome = "configured", reused = true, configuration = existing, mission = Summarize(existingMission) });
            return 0;
        }
        var catalog = DeveloperProgrammeCatalog.Load(options.ProgrammeDirectory!);
        if (catalog.TotalApprovedRecords == 0)
            throw new InvalidDataException("The selected programme contains no approved requirements.");
        if (Path.GetFullPath(options.ProgrammeDirectory!) != catalog.RootDirectory)
            throw new InvalidDataException("Select the programme's exact root directory: " + catalog.RootDirectory);
        if (requestedMission is not null)
        {
            var binding = new HostConfiguration(HostConfiguration.CurrentSchema, requestedMission, socket, options, DateTimeOffset.UtcNow, provider);
            _ = HostFiles.LoadBoundMission(binding);
        }
        var gateway = CreateGateway(provider, socket);
        using var gatewayDisposal = gateway as IDisposable;
        await using var engine = new DeveloperAutonomousMissionEngine(options, gateway);
        var mission = await engine.InitializeOrResumeAsync(requestedMission, token, resumeExistingForRepository: false).ConfigureAwait(false);
        var configuration = new HostConfiguration(HostConfiguration.CurrentSchema, mission.MissionId, socket, options, DateTimeOffset.UtcNow, provider);
        HostFiles.DemandBinding(configuration, mission);
        // Publish the immutable invocation identity last. Scheduled runs require all
        // these files and never create a replacement mission on failed recovery.
        HostFiles.Write(path + ".control.json", new HostControl(true, 0, DateTimeOffset.UtcNow, mission.UpdatedAt));
        HostFiles.Write(path + ".last-run.json", HostFiles.Receipt(mission, "configured", 0, resumable: true));
        HostFiles.Write(path, configuration, replace: false);
        Write(output, new { outcome = "configured", reused = false, configuration, mission = Summarize(mission) });
        return 0;
    }

    private static async Task<int> RunAsync(string path, HostConfiguration configuration, int seconds, bool singleStep,
        TextWriter output, TextWriter error, CancellationToken shutdown)
    {
        using var lease = HostLease.Acquire(path + ".run.lock");
        // A signal is a durable owner stop even when the loop has already completed
        // or this invocation returns before admitting it. Never let a callback throw
        // through the process signal handler; the synchronous check below retries
        // any transient control-lock contention before a resumable receipt is saved.
        using var signalLatch = shutdown.Register(() =>
        {
            try { HostFiles.SetEnabled(path, false); }
            catch (Exception) { }
        });
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown, budget.Token);
        bool StopRequested()
        {
            var currentControl = HostFiles.ReadControl(path);
            if (shutdown.IsCancellationRequested && currentControl.Enabled)
                currentControl = HostFiles.SetEnabled(path, false);
            return shutdown.IsCancellationRequested || !currentControl.Enabled;
        }
        HostFiles.ValidateOptions(configuration.Options);
        var mission = HostFiles.LoadBoundMission(configuration);
        var control = HostFiles.ReadControl(path);
        var last = HostFiles.ReadLastRun(path);
        int Save(string outcome, int exitCode, bool resumable, string? reason = null)
        {
            if (exitCode != 13 && StopRequested())
                (outcome, exitCode, resumable) = ("stopped", 11, false);
            var receipt = HostFiles.Receipt(mission, outcome, exitCode, resumable, reason);
            HostFiles.Write(path + ".last-run.json", receipt);
            Write(output, receipt);
            return exitCode;
        }

        if (StopRequested()) return Save("stopped", 11, false);
        // A receipt for this exact resource boundary must still describe the
        // persisted pause. Check before terminal-state shortcuts or Initialize,
        // which could otherwise normalize a contradictory mission and lose the
        // evidence. Only a fresh explicit owner acceptance overrides recovery.
        var unconfirmedResourceBoundary = last is { Resumable: true, Outcome: DeveloperResourceAdmissionDeferral.HostOutcome } &&
            last.MissionUpdatedAt == mission.UpdatedAt && mission.ResourceAdmissionDeferral?.MatchesPause(mission) != true;
        if (unconfirmedResourceBoundary && control.AcceptedMissionUpdatedAt != mission.UpdatedAt)
            return Save("recovery_unconfirmed", 13, false,
                "The saved resource-wait receipt does not match the persisted admission boundary. Inspect the exact mission before explicitly recovering it.");
        if (mission.ActiveTask?.NoProgressReview is { CompletedAt: null } &&
            ClassifySettledMission(mission, false, false, false) is { } pendingReview)
            return Save(pendingReview.Outcome, pendingReview.ExitCode, pendingReview.Resumable,
                "The retained non-progress review has not settled; inspect its exact evidence before recovery. Automatic replay is refused.");
        if (mission.State == DeveloperAutonomousMissionState.Completed) return Save("completed", 0, false);
        if (mission.State == DeveloperAutonomousMissionState.Blocked ||
            mission.ActiveTask is { State: DeveloperMissionTaskState.ReviewPending } && !mission.GuardedIntegration)
            return Save("blocked", 12, false);
        if (mission.State == DeveloperAutonomousMissionState.Integrating)
            return Save("recovery_unconfirmed", 13, false, "The previous process stopped during integration. Inspect the recorded branch and receipts before explicitly recovering it.");
        if (mission.State is DeveloperAutonomousMissionState.Paused or DeveloperAutonomousMissionState.Failed &&
            !HostFiles.CanResumePause(mission, control, last))
            return Save(mission.State == DeveloperAutonomousMissionState.Failed ? "failed" : "stopped",
                mission.State == DeveloperAutonomousMissionState.Failed ? 13 : 11, false,
                "This pause or failure was not an acknowledged resumable host boundary. Use resume after reviewing the exact saved mission.");

        var gateway = CreateGateway(configuration);
        using var gatewayDisposal = gateway as IDisposable;
        var engine = new DeveloperAutonomousMissionEngine(configuration.Options, gateway);
        Task? loop = null;
        var settlementAttempted = false;
        var autoAdvancePaused = false;
        var ownerPaused = false;
        var resourceDeferred = false;
        var taskCapReached = false;
        try
        {
            try
            {
                mission = await engine.InitializeOrResumeAsync(configuration.MissionId, lifetime.Token).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("already owned by a live engine", StringComparison.Ordinal))
            {
                throw new HostBusyException(exception.Message);
            }
            HostFiles.DemandBinding(configuration, mission);
            if (mission.CompletionStopUnconfirmed)
            {
                if (mission.ActiveDulcheRunId is null)
                    return Save("recovery_unconfirmed", 13, false, "Prior inference has no saved exact Dulche run identity; automatic replay is refused.");
                using var recovery = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                recovery.CancelAfter(TimeSpan.FromSeconds(20));
                await engine.StopActiveRunAsync(recovery.Token).WaitAsync(recovery.Token).ConfigureAwait(false);
                mission = engine.CurrentMission!;
            }
            // Initialization and exact-run recovery can take time. Recheck owner
            // control immediately before the first new action/model admission.
            if (StopRequested()) return Save("stopped", 11, false);
            if (budget.IsCancellationRequested) return Save("deadline", 10, true);
            HostFiles.Write(path + ".last-run.json", HostFiles.Receipt(mission, "running", 10, resumable: false));
            engine.EventRecorded += item =>
            {
                if (item.Kind == "auto_advance_disabled") autoAdvancePaused = true;
                if (item.Kind is "pause_requested" or DeveloperResourceAdmissionDeferral.CancelledEventKind) ownerPaused = true;
                if (item.Kind == DeveloperResourceAdmissionDeferral.EventKind) resourceDeferred = true;
                if (item.Kind == "run_cap_reached") taskCapReached = true;
                lock (error) error.WriteLine(JsonSerializer.Serialize(new { kind = "mission_event", item }, HostFiles.Json));
            };
            engine.TerminalOutputAppended += line => { lock (error) error.WriteLine(line); };
            loop = singleStep ? engine.RunSingleStepAsync(lifetime.Token) : engine.StartAsync(lifetime.Token);
            var stopRequested = false;
            var deadlineReached = false;
            while (!loop.IsCompleted)
            {
                // Signals are explicit stops. Budget expiry alone remains eligible
                // for another scheduled run after confirmed exact-run settlement.
                stopRequested = StopRequested();
                deadlineReached = budget.IsCancellationRequested;
                if (stopRequested || deadlineReached)
                {
                    settlementAttempted = true;
                    using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    await engine.StopActiveRunAsync(stopRequested ? DeveloperMissionStopIntent.Owner : DeveloperMissionStopIntent.Budget,
                        settlement.Token).WaitAsync(settlement.Token).ConfigureAwait(false);
                    await loop.WaitAsync(settlement.Token).ConfigureAwait(false);
                    break;
                }
                await Task.WhenAny(loop, Task.Delay(250)).ConfigureAwait(false);
            }
            await loop.ConfigureAwait(false);
            mission = engine.CurrentMission!;
            if (mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null) return Save("recovery_unconfirmed", 13, false);
            if (stopRequested || StopRequested()) return Save("stopped", 11, false);
            var settledBoundary = ClassifySettledMission(mission, ownerPaused, autoAdvancePaused, resourceDeferred);
            if (settledBoundary is { } boundary)
                return Save(boundary.Outcome, boundary.ExitCode, boundary.Resumable, mission.LastError);
            var pause = ClassifySettledPause(deadlineReached || budget.IsCancellationRequested, singleStep, autoAdvancePaused, taskCapReached);
            return Save(pause.Outcome, pause.ExitCode, pause.Resumable);
        }
        catch (HostBusyException) { throw; }
        catch (Exception exception)
        {
            var failure = exception.Message;
            // Losing control state or another host error must still stop an owned
            // completion. Never abandon a running engine merely to emit an error.
            if (!settlementAttempted && (loop is { IsCompleted: false } ||
                engine.CurrentMission is { CompletionStopUnconfirmed: true }))
            {
                try
                {
                    settlementAttempted = true;
                    using var settlement = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                    await engine.StopActiveRunAsync(settlement.Token).WaitAsync(settlement.Token).ConfigureAwait(false);
                    if (loop is not null) await loop.WaitAsync(settlement.Token).ConfigureAwait(false);
                }
                catch (Exception stopError) { failure += "; exact-run settlement: " + stopError.Message; }
            }
            mission = engine.CurrentMission ?? mission;
            // The loop can finish after settlement WaitAsync cancels and before
            // this catch observes it. Preserve the same terminal/owner/resource
            // boundary as normal completion; a coincident budget is not authority
            // to advance a stopped, reviewed or uncertain mission.
            var loopSettled = loop is null || loop.IsCompleted;
            if (loopSettled)
            {
                // Observe the final mission after confirming loop completion;
                // its state may have changed since the first catch snapshot.
                mission = engine.CurrentMission ?? mission;
                var settledBoundary = ClassifySettledMission(mission, ownerPaused, autoAdvancePaused, resourceDeferred);
                if (settledBoundary is { } boundary &&
                    (!boundary.Resumable || exception is OperationCanceledException && budget.IsCancellationRequested))
                    return Save(boundary.Outcome, boundary.ExitCode, boundary.Resumable, failure);
            }
            if (shutdown.IsCancellationRequested)
            {
                _ = StopRequested();
                if (!mission.CompletionStopUnconfirmed && mission.ActiveDulcheRunId is null && (loop is null ||
                    exception is OperationCanceledException && loop.IsCompleted))
                    return Save("stopped", 11, false);
            }
            if (exception is OperationCanceledException && budget.IsCancellationRequested &&
                !mission.CompletionStopUnconfirmed && mission.ActiveDulcheRunId is null && loopSettled)
                return Save("deadline", 10, true);
            return Save(mission.CompletionStopUnconfirmed || loop is { IsCompleted: false } ? "recovery_unconfirmed" : "failed", 13, false, failure);
        }
        finally
        {
            // A timed-out owner must not clear custody or hang indefinitely during
            // Dispose. Its unconfirmed receipt prevents automatic restart; the OS
            // releases the lease when this process exits.
            if (loop is null || loop.IsCompleted) await engine.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static (string Outcome, int ExitCode, bool Resumable) ClassifySettledPause(
        bool deadlineReached, bool singleStep, bool autoAdvancePaused, bool taskCapReached = false) =>
        // The engine's explicit owner pause takes precedence even if the budget
        // expires as the loop returns. A supervisor must not silently re-enable
        // Auto-Advance by restarting an otherwise successful task boundary.
        autoAdvancePaused ? ("auto_advance_disabled", 11, false)
            : deadlineReached ? ("deadline", 10, true)
            : singleStep ? ("step", 10, true)
            : taskCapReached ? ("task_cap", 10, true)
            : ("paused", 11, false);

    internal static (string Outcome, int ExitCode, bool Resumable) ClassifyResourcePause(DeveloperAutonomousMission mission) =>
        mission.ResourceAdmissionDeferral?.MatchesPause(mission) != true ? ("recovery_unconfirmed", 13, false)
            : mission.AutoAdvance ? (DeveloperResourceAdmissionDeferral.HostOutcome, 10, true) : ("paused", 11, false);

    internal static (string Outcome, int ExitCode, bool Resumable)? ClassifySettledMission(
        DeveloperAutonomousMission mission, bool ownerPaused, bool autoAdvancePaused, bool resourceDeferred)
    {
        if (mission.CompletionStopUnconfirmed || mission.ActiveDulcheRunId is not null ||
            mission.State == DeveloperAutonomousMissionState.Integrating)
            return ("recovery_unconfirmed", 13, false);
        if (mission.ActiveTask?.NoProgressReview is { CompletedAt: null }) return ("review_required", 12, false);
        if (mission.State == DeveloperAutonomousMissionState.Completed) return ("completed", 0, false);
        if (mission.State == DeveloperAutonomousMissionState.Blocked ||
            mission.ActiveTask is { State: DeveloperMissionTaskState.ReviewPending } && !mission.GuardedIntegration)
            return ("blocked", 12, false);
        if (mission.State == DeveloperAutonomousMissionState.Failed) return ("failed", 13, false);
        if (ownerPaused) return ("paused", 11, false);
        if (autoAdvancePaused) return ("auto_advance_disabled", 11, false);
        return resourceDeferred ? ClassifyResourcePause(mission) : null;
    }

    internal static Dictionary<string, string> ParseArguments(string[] arguments)
    {
        if (arguments.Length % 2 != 0) throw new ArgumentException("Every option requires an explicit value.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < arguments.Length; index += 2)
        {
            var name = arguments[index];
            if (!name.StartsWith("--", StringComparison.Ordinal) || name.Length == 2 || string.IsNullOrWhiteSpace(arguments[index + 1])
                || !result.TryAdd(name[2..], arguments[index + 1]))
                throw new ArgumentException("Invalid or duplicate native agent option: " + name);
        }
        return result;
    }

    private static string Require(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : throw new ArgumentException("Missing --" + key + ".");

    internal static int? ParseMaxTurns(string value) =>
        value == "none" ? null :
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var limit) && limit > 0 ? limit :
        throw new ArgumentException("max-turns must be 'none' or an explicitly selected positive cumulative limit.");

    private static object Summarize(DeveloperAutonomousMission mission) => new
    {
        mission.MissionId, mission.Name, mission.Objective, mission.State, mission.RepositoryRoot,
        mission.IntegrationBranch, mission.CurrentRevision, mission.WorkerModelId, mission.SupervisorModelId,
        activeTask = mission.ActiveTask?.TaskId, activeTaskTurnCount = mission.ActiveTask?.TurnCount,
        activeTaskIdleTurns = mission.ActiveTask?.IdleTurns, activeTaskNoProgressReview = mission.ActiveTask?.NoProgressReview,
        completedTasks = mission.CompletedTasks.Count,
        blockedTasks = mission.BlockedTasks.Count, mission.UnresolvedBlockedTaskCount,
        mission.ArchivedBlockedAttemptCount, mission.CompletionStopUnconfirmed,
        mission.ActiveDulcheRunId, mission.ResourceAdmissionDeferral, mission.LastError, mission.UpdatedAt,
        blockedTaskReworkCandidates = mission.BlockedTasks
            .Where(task => task.State == DeveloperMissionTaskState.Blocked && mission.ActiveTask?.TaskId != task.TaskId
                && !mission.CompletedTasks.Any(completed => completed.TaskId == task.TaskId))
            .GroupBy(task => task.TaskId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(task => task.TurnCount).ThenByDescending(task => task.CompletedAt).First())
            .Select(task => new
            {
                task.TaskId, task.WorktreePath, task.IdleTurns,
                expectedBaseRevision = task.BaseRevision, expectedCurrentRevision = mission.CurrentRevision,
                expectedDiffSha256 = task.DiffSha256, expectedHistoryChainHead = mission.TranscriptChainHead,
                expectedInvocationPolicySha256 = DeveloperBlockedTaskReworkRequest.ComputeInvocationPolicySha256(
                    mission.RepositoryRoot, mission.InvocationPolicy), expectedTurnCount = task.TurnCount,
                expectedTaskSnapshotSha256 = DeveloperBlockedTaskReworkRequest.ComputeTaskSnapshotSha256(task)
            }).ToArray()
    };

    private static void Write(TextWriter writer, object value)
    {
        lock (writer) writer.WriteLine(JsonSerializer.Serialize(value, HostFiles.Json));
    }
}
