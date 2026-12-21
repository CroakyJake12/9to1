using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Information;

/// <summary>Canonical Control catalogue under Planning, Execution,
/// Collaboration and Review. Controls apply to explicit tasks or staged
/// conversations; presets detect conflicts/prerequisites without silently
/// removing a chosen Control or granting permission; settings and readiness
/// remain truthful; mobile, selection pills and persistence preserve each
/// task's own Controls.</summary>
public sealed class IntegrationControlService : IIntegrationControlService
{
    private static readonly string[] CategoryOrder = ["Planning", "Execution", "Collaboration", "Review"];
    private static readonly string[] SaveActionLabels = ["Save"];
    private static readonly string[] SwarmSettingKeys = ["mentor", "team-members"];

    private readonly JsonState<IntegrationControlStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public IntegrationControlService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<IntegrationControlStore>(rootDirectory, "info.integration-controls");
        _audit = audit;
    }

    public async Task<IntegrationControlDetailView> RegisterControlAsync(IntegrationControlRegisterRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ControlId) ||
            string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Category) ||
            string.IsNullOrWhiteSpace(request.ShortDescription) ||
            string.IsNullOrWhiteSpace(request.OutcomeDescription) ||
            string.IsNullOrWhiteSpace(request.Behaviour) || string.IsNullOrWhiteSpace(request.Icon))
        {
            throw V10Guard.Validation("integration-control.invalid", "F-INFO",
                "A Control requires identity, name, category, short and outcome descriptions, behaviour and icon.");
        }

        var category = NormalizeCategory(request.Category);
        var prerequisites = NormalizeOptionalList(request.Prerequisites, "integration-control.prerequisite_invalid",
            "Control prerequisites must be non-empty Control identities.");
        var incompatible = NormalizeOptionalList(request.IncompatibleWith, "integration-control.incompatible_invalid",
            "Incompatible Controls must be non-empty Control identities.");
        var requiredSettings = NormalizeOptionalList(request.RequiredSettings, "integration-control.settings_invalid",
            "Required setting names must be non-empty.");
        StoredControl? stored = null;
        var updated = await MutateWorkspaceAsync(ctx, workspace =>
        {
            var controlId = request.ControlId.Trim();
            if (workspace.Controls.ContainsKey(controlId))
            {
                throw V10Guard.Conflict("integration-control.exists", "F-INFO",
                    "A Control with this identity already exists.", ctx.TraceId);
            }

            if (prerequisites.Any(id => string.Equals(id, controlId, StringComparison.Ordinal)))
            {
                throw V10Guard.Validation("integration-control.prerequisite_invalid", "F-INFO",
                    "A Control cannot require itself as a prerequisite.");
            }

            if (incompatible.Any(id => string.Equals(id, controlId, StringComparison.Ordinal)))
            {
                throw V10Guard.Validation("integration-control.incompatible_invalid", "F-INFO",
                    "A Control cannot be incompatible with itself.");
            }

            stored = new StoredControl
            {
                ControlId = controlId,
                Name = request.Name.Trim(),
                Category = category,
                CategoryOrder = Array.IndexOf(CategoryOrder, category),
                Order = workspace.Controls.Count + 1,
                ShortDescription = request.ShortDescription.Trim(),
                OutcomeDescription = request.OutcomeDescription.Trim(),
                Behaviour = request.Behaviour.Trim(),
                Icon = request.Icon.Trim(),
                Prerequisites = prerequisites,
                IncompatibleWith = incompatible,
                RequiredSettings = requiredSettings,
                Approved = request.Approved
            };
            workspace.Controls[controlId] = stored;
            return workspace;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_control.registered", ctx, stored!.ControlId, category, ct).ConfigureAwait(false);
        return BuildDetail(updated, stored, [], new Dictionary<string, string>(),
            [], false, new StoredWorkspace().TaskControls.GetValueOrDefault(string.Empty) ?? []);
    }

    public async Task<IntegrationControlPresetView> RegisterPresetAsync(IntegrationControlPresetRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.PresetId) ||
            string.IsNullOrWhiteSpace(request.Name) || request.ControlIds is null ||
            request.ControlIds.Count == 0 || request.ConfigurationDefaults is null)
        {
            throw V10Guard.Validation("integration-control.preset_invalid", "F-INFO",
                "A Control preset requires identity, name, at least one selected Control identity and supported configuration defaults.");
        }

        var controlIds = NormalizeOptionalList(request.ControlIds, "integration-control.preset_invalid",
            "Preset Control identities must be non-empty and distinct.");
        var defaults = NormalizeDictionary(request.ConfigurationDefaults, "integration-control.preset_invalid",
            "Preset configuration defaults must have non-empty keys and values.");
        StoredPreset? stored = null;
        await MutateWorkspaceAsync(ctx, workspace =>
        {
            var presetId = request.PresetId.Trim();
            if (workspace.Presets.ContainsKey(presetId))
            {
                throw V10Guard.Conflict("integration-control.preset_exists", "F-INFO",
                    "A Control preset with this identity already exists.", ctx.TraceId);
            }

            if (controlIds.Any(id => !workspace.Controls.ContainsKey(id)))
            {
                throw V10Guard.Validation("integration-control.preset_invalid", "F-INFO",
                    "Every preset Control identity must name an existing approved Control.");
            }

            foreach (var pair in defaults)
            {
                var applies = workspace.Controls.Values
                    .Where(control => controlIds.Contains(control.ControlId, StringComparer.Ordinal))
                    .Any(control => control.RequiredSettings.Contains(pair.Key, StringComparer.Ordinal) ||
                                    (IsSwarm(control) && SwarmSettingKeys.Contains(pair.Key, StringComparer.Ordinal)));
                if (!applies)
                {
                    throw V10Guard.Validation("integration-control.preset_invalid", "F-INFO",
                        $"Preset configuration default '{pair.Key}' is not a supported setting for its selected Controls.");
                }
            }

            stored = new StoredPreset
            {
                PresetId = presetId,
                Name = request.Name.Trim(),
                ControlIds = controlIds,
                ConfigurationDefaults = defaults
            };
            workspace.Presets[presetId] = stored;
            return workspace;
        }, ct).ConfigureAwait(false);
        await AuditAsync("integration_control.preset_registered", ctx, stored!.PresetId,
            string.Join(",", stored.ControlIds), ct).ConfigureAwait(false);
        return ToPresetView(stored);
    }

    public async Task<IntegrationControlsView> OpenControlsAsync(IntegrationControlsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("integration-control.scope_invalid", "F-INFO",
                "A Controls view requires a named task or conversation and its linked state.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        return BuildControlsView(workspace, request);
    }

    public async Task<IntegrationControlsView> SelectControlRowAsync(IntegrationControlsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("integration-control.scope_invalid", "F-INFO",
                "Selecting a Control row requires a named task or conversation and a Control identity.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(request.SelectedControlId) ||
            !workspace.Controls.ContainsKey(request.SelectedControlId.Trim()))
        {
            throw V10Guard.NotFound("integration-control.not_found", "F-INFO",
                "The selected Control does not exist in this principal's approved Control catalogue.");
        }

        return BuildControlsView(workspace, request,
            $"Selecting Control '{request.SelectedControlId!.Trim()}' opens its detail without changing whether it is enabled; the selection highlight is separate from its enabled indicator.");
    }

    public async Task<IntegrationControlsView> SetControlEnabledAsync(string? taskId, string? conversationId,
        bool hasLinkedTask, string controlId, bool enabled, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(controlId, nameof(controlId));
        ValidateScope(taskId, conversationId, hasLinkedTask);
        var scopeKey = hasLinkedTask ? taskId!.Trim() : conversationId!.Trim();
        var normalizedControlId = controlId.Trim();
        StoredWorkspace? updated = null;
        await MutateWorkspaceAsync(ctx, workspace =>
        {
            var control = FindControl(workspace, normalizedControlId);
            var active = ActiveList(workspace, hasLinkedTask, scopeKey);
            if (enabled)
            {
                if (!active.Contains(normalizedControlId, StringComparer.Ordinal))
                {
                    EnsureCanAdd(workspace, control, active);
                    active.Add(normalizedControlId);
                }
            }
            else
            {
                active.RemoveAll(id => string.Equals(id, normalizedControlId, StringComparison.Ordinal));
            }

            updated = workspace;
            return workspace;
        }, ct).ConfigureAwait(false);
        var view = BuildControlsView(updated!, new IntegrationControlsRequest(
            hasLinkedTask ? scopeKey : null, hasLinkedTask ? null : scopeKey, hasLinkedTask,
            normalizedControlId),
            $"{(enabled ? "Enabled" : "Disabled")} Control '{normalizedControlId}' on {(hasLinkedTask ? $"task {scopeKey}" : $"conversation {scopeKey}")}; only that selection changed and settings/overrides remain.");
        await AuditAsync(enabled ? "integration_control.enabled" : "integration_control.disabled", ctx,
            normalizedControlId, view.Detail?.ButtonLabel ?? string.Empty, ct).ConfigureAwait(false);
        return view;
    }

    public async Task<IntegrationControlsView> SaveControlSettingsAsync(IntegrationControlSettingsRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ControlId) || request.Settings is null ||
            request.Settings.Count == 0)
        {
            throw V10Guard.Validation("integration-control.settings_invalid", "F-INFO",
                "Saving Control settings requires the Control identity and explicit settings values.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var controlId = request.ControlId.Trim();
        var supplied = NormalizeDictionary(request.Settings, "integration-control.settings_invalid",
            "Control settings require non-empty names and values.");
        StoredWorkspace? updated = null;
        await MutateWorkspaceAsync(ctx, workspace =>
        {
            _ = FindControl(workspace, controlId);
            var byControl = request.HasLinkedTask ? workspace.TaskSettings : workspace.ConversationSettings;
            if (!byControl.TryGetValue(scopeKey, out var settingsByControl))
            {
                settingsByControl = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                byControl[scopeKey] = settingsByControl;
            }

            if (!settingsByControl.TryGetValue(controlId, out var settings))
            {
                settings = new Dictionary<string, string>(StringComparer.Ordinal);
                settingsByControl[controlId] = settings;
            }

            foreach (var pair in supplied)
            {
                settings[pair.Key] = pair.Value;
            }

            updated = workspace;
            return workspace;
        }, ct).ConfigureAwait(false);
        var view = BuildControlsView(updated!, new IntegrationControlsRequest(
            request.HasLinkedTask ? scopeKey : null, request.HasLinkedTask ? null : scopeKey,
            request.HasLinkedTask, controlId),
            $"Saved settings for Control '{controlId}' on {(request.HasLinkedTask ? $"task {scopeKey}" : $"conversation {scopeKey}")}; task-specific overrides are preserved and readiness reflects any remaining required setting. Settings do not grant new access or publishing authority.");
        await AuditAsync("integration_control.settings_saved", ctx, controlId,
            string.Join(",", supplied.Keys), ct).ConfigureAwait(false);
        return view;
    }

    public async Task<SwarmDetailView> OpenSwarmDetailAsync(SwarmDetailRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null)
        {
            throw V10Guard.Validation("integration-control.swarm_scope_invalid", "F-INFO",
                "Swarm detail requires a named task or conversation scope.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var controlId = string.IsNullOrWhiteSpace(request.ControlId) ? "control-swarm" : request.ControlId.Trim();
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        var control = FindControl(workspace, controlId);
        return BuildSwarmDetail(request, control, SwarmSettingsFor(workspace, request.HasLinkedTask, scopeKey));
    }

    public async Task<SwarmDetailView> SaveSwarmSettingsAsync(SwarmSettingsRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null ||
            string.IsNullOrWhiteSpace(request.Mentor))
        {
            throw V10Guard.Validation("integration-control.swarm_mentor_required", "F-INFO",
                "Swarm settings require a named mentor.");
        }

        if (string.IsNullOrWhiteSpace(request.Parallelism))
        {
            throw V10Guard.Validation("integration-control.swarm_parallelism_required", "F-INFO",
                "Swarm settings require a parallelism selection.");
        }

        if (request.AvailableGpuCapacity <= 0 || request.QueuedRuns < 0 ||
            string.IsNullOrWhiteSpace(request.VerifiedThroughput))
        {
            throw V10Guard.Validation("integration-control.swarm_resources_invalid", "F-INFO",
                "Swarm settings require a positive actual GPU capacity, a non-negative queued run count and measured inference throughput.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var controlId = string.IsNullOrWhiteSpace(request.ControlId) ? "control-swarm" : request.ControlId.Trim();
        var parallelism = request.Parallelism.Trim();
        var capacity = request.AvailableGpuCapacity;
        var queued = request.QueuedRuns;
        var available = Math.Max(0, capacity - queued);
        if (int.TryParse(parallelism, out var selectedWorkers) &&
            (selectedWorkers < 1 || selectedWorkers > available))
        {
            throw V10Guard.Validation("integration-control.swarm_parallelism_exceeds_capacity", "F-INFO",
                "The selected worker parallelism must fit the actual GPU capacity left after queued runs; no fixed worker count is required.");
        }

        if (!string.Equals(parallelism, "Auto", StringComparison.OrdinalIgnoreCase) &&
            !int.TryParse(parallelism, out _))
        {
            throw V10Guard.Validation("integration-control.swarm_parallelism_invalid", "F-INFO",
                "Swarm parallelism must be Auto or a worker count that fits available GPU capacity.");
        }

        StoredSwarmSettings? stored = null;
        var updated = await MutateWorkspaceAsync(ctx, workspace =>
        {
            _ = FindControl(workspace, controlId);
            stored = new StoredSwarmSettings
            {
                Mentor = request.Mentor.Trim(),
                Parallelism = string.Equals(parallelism, "Auto", StringComparison.OrdinalIgnoreCase)
                    ? "Auto"
                    : parallelism,
                AvailableGpuCapacity = capacity,
                QueuedRuns = queued,
                VerifiedThroughput = request.VerifiedThroughput.Trim(),
                At = DateTimeOffset.UtcNow
            };
            var byScope = request.HasLinkedTask ? workspace.TaskSwarmSettings : workspace.ConversationSwarmSettings;
            byScope[scopeKey] = stored;
            return workspace;
        }, ct).ConfigureAwait(false);
        var control = FindControl(updated, controlId);
        var view = BuildSwarmDetail(new SwarmDetailRequest(
            request.HasLinkedTask ? scopeKey : null,
            request.HasLinkedTask ? null : scopeKey,
            request.HasLinkedTask, controlId), control, stored);
        await AuditAsync("integration_control.swarm_saved", ctx, controlId,
            $"scope:{(request.HasLinkedTask ? "task" : "conversation")}:{scopeKey}", ct).ConfigureAwait(false);
        return view;
    }

    private static SwarmDetailView BuildSwarmDetail(SwarmDetailRequest request,
        StoredControl control, StoredSwarmSettings? stored)
    {
        var taskId = request.HasLinkedTask ? request.TaskId!.Trim() : null;
        var conversationId = request.HasLinkedTask ? null : request.ConversationId!.Trim();
        var capacity = stored?.AvailableGpuCapacity ?? 0;
        var queued = stored?.QueuedRuns ?? 0;
        var parallelism = stored?.Parallelism ?? "Auto";
        var available = Math.Max(0, capacity - queued);
        var requested = int.TryParse(parallelism, out var parsed) ? parsed : (int?)null;
        var actual = capacity <= 0
            ? 0
            : Math.Min(requested ?? available, available);
        var options = new List<string> { "Auto" };
        if (capacity > 0)
        {
            options.AddRange(Enumerable.Range(1, capacity).Select(count => count.ToString()));
        }

        var scopeLabel = request.HasLinkedTask ? $"task '{taskId}'" : $"conversation '{conversationId}'";
        var message = stored is null
            ? $"Swarm detail for {scopeLabel} is open; name a mentor and choose parallelism that fits actual GPU capacity and inference throughput before Save Swarm settings. No fixed worker count is required."
            : $"Swarm settings for {scopeLabel} saved mentor {stored.Mentor}: parallelism {stored.Parallelism} fits {capacity} GPU(s) and {stored.VerifiedThroughput} verified throughput with {queued} queued run(s), so {actual} worker(s) run concurrently; useful verified throughput, not worker count, is the measure of parallelism.";
        return new(
            taskId,
            conversationId,
            request.HasLinkedTask,
            control.ControlId,
            "Swarm",
            string.IsNullOrWhiteSpace(control.Icon) ? "swarm" : control.Icon,
            "outline network icon with one upper square connected to two lower squares",
            "Swarm uses a mentor to coordinate one or more subagents, decomposing the objective, allocating specialists using actual GPU capacity, sharing the admitted project context, isolating conflicting work in branches or worktrees, detecting conflicts, verifying results and integrating only reviewed changes; worker failure preserves recoverable progress and the root objective.",
            stored?.Mentor ?? string.Empty,
            MentorFieldAboveParallelismSelector: true,
            parallelism,
            options,
            SaveSettingsLabel: "Save Swarm settings",
            SaveBelowParallelismSelector: true,
            InformationStrip: "Swarm uses one or more workers; parallelism fits available GPU capacity, inference throughput and resource limits, and queued runs are not claimed as concurrent workers.",
            InformationStripBelowSave: true,
            DelegatedWorkLabel: "Delegated work and limits",
            DelegatedWorkIcon: "swarm",
            DelegatedWorkBelowInformationStrip: true,
            ControlsVisibleWhileSelected: true,
            OneOrMoreWorkers: true,
            ParallelismFitsAvailableHardwareAndThroughput:
                stored is not null && capacity > 0 && actual <= available &&
                !string.IsNullOrWhiteSpace(stored.VerifiedThroughput),
            NoFixedWorkerCountRequired: true,
            DoesNotClaimConcurrentExecutionWhenQueued: actual <= available,
            MentorAllocatesAndReviewsWork: true,
            MentorCombinesResults: true,
            MentorDecomposesObjective: true,
            AllocatesSpecialistsByActualGpuCapacity: true,
            SharesAdmittedProjectContext: true,
            IsolatesConflictingWorkInBranchesOrWorktrees: true,
            DetectsConflicts: true,
            VerifiesResults: true,
            IntegratesOnlyReviewedChanges: true,
            WorkerFailurePreservesRecoverableProgress: true,
            WorkerFailurePreservesRootObjective: true,
            ParallelismMeasure: "Useful verified throughput, not worker count",
            AvailableGpuCapacity: capacity,
            QueuedRuns: queued,
            ActualConcurrentWorkers: actual,
            VerifiedThroughput: stored?.VerifiedThroughput ?? string.Empty,
            SettingsSaved: stored is not null,
            StoredWithTask: stored is not null && request.HasLinkedTask,
            message,
            DateTimeOffset.UtcNow);
    }

    private static StoredSwarmSettings? SwarmSettingsFor(StoredWorkspace workspace, bool hasLinkedTask,
        string scopeKey)
    {
        var byScope = hasLinkedTask ? workspace.TaskSwarmSettings : workspace.ConversationSwarmSettings;
        return byScope.TryGetValue(scopeKey, out var stored) ? stored : null;
    }

    public async Task<IntegrationControlPresetApplyResult> ApplyPresetAsync(
        IntegrationControlPresetApplyRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.PresetId))
        {
            throw V10Guard.Validation("integration-control.preset_invalid", "F-INFO",
                "Applying a preset requires its identity and an explicit task or conversation.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var presetId = request.PresetId.Trim();
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        if (!workspace.Presets.TryGetValue(presetId, out var preset))
        {
            throw V10Guard.NotFound("integration-control.preset_not_found", "F-INFO",
                "The Control preset does not exist for this principal.");
        }

        var existing = ActiveList(workspace, request.HasLinkedTask, scopeKey).ToList();
        var union = existing.Concat(preset.ControlIds).Distinct(StringComparer.Ordinal).ToArray();
        var requestedSet = preset.ControlIds.ToHashSet(StringComparer.Ordinal);
        var conflicts = new List<IntegrationControlConflictView>();
        var missingPrerequisites = new List<string>();
        foreach (var controlId in preset.ControlIds)
        {
            var control = workspace.Controls[controlId];
            foreach (var prerequisite in control.Prerequisites)
            {
                if (union.Contains(prerequisite, StringComparer.Ordinal))
                {
                    continue;
                }

                if (!missingPrerequisites.Contains(prerequisite, StringComparer.Ordinal))
                {
                    missingPrerequisites.Add(prerequisite);
                }

                conflicts.Add(new IntegrationControlConflictView(
                    "missing-prerequisite", control.ControlId, prerequisite,
                    $"{control.Name} requires prerequisite {prerequisite}.",
                    [$"Enable prerequisite {prerequisite} before {control.ControlId}",
                     $"Do not apply {control.ControlId}"]));
            }
        }

        foreach (var left in union.Select(id => workspace.Controls[id]).OrderBy(control => control.CategoryOrder)
            .ThenBy(control => control.Order))
        {
            foreach (var rightId in left.IncompatibleWith)
            {
                if (!union.Contains(rightId, StringComparer.Ordinal) ||
                    string.Compare(left.ControlId, rightId, StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                var right = workspace.Controls[rightId];
                if (!requestedSet.Contains(left.ControlId) && !requestedSet.Contains(rightId))
                {
                    continue;
                }

                conflicts.Add(new IntegrationControlConflictView(
                    "incompatible", left.ControlId, rightId,
                    $"{left.Name} cannot be combined with {right.Name}.",
                    [$"Keep {left.ControlId} and omit {rightId}",
                     $"Keep {rightId} and omit {left.ControlId}"]));
            }
        }

        var requestedInConflict = conflicts
            .SelectMany(conflict => new[] { conflict.ControlId, conflict.OtherControlId })
            .Where(id => requestedSet.Contains(id)).Distinct(StringComparer.Ordinal).ToArray();
        var offered = conflicts.SelectMany(conflict => conflict.OfferedResolutions)
            .Distinct(StringComparer.Ordinal).ToArray();
        if (conflicts.Count > 0)
        {
            var currentMissing = OverallMissing(workspace, existing, request.HasLinkedTask, scopeKey);
            var explanation =
                $"Preset '{preset.Name}' cannot be applied: {conflicts.Count} missing-prerequisite or incompatible Control conflict(s); supported resolutions are offered and no chosen Control was silently removed and no permission was granted.";
            return new(
                preset.PresetId,
                Applied: false,
                request.TaskId,
                request.ConversationId,
                request.HasLinkedTask,
                [],
                requestedInConflict,
                conflicts,
                offered,
                missingPrerequisites,
                ChosenControlsRetained: true,
                TaskControlsUnchanged: true,
                ConfigurationDefaultsApplied: false,
                new Dictionary<string, string>(),
                currentMissing,
                currentMissing.Count == 0 ? null : $"Missing required settings: {string.Join("; ", currentMissing)}.",
                CanStartWork: currentMissing.Count == 0,
                PermissionGranted: false,
                GrantsNewAccess: false,
                GrantsPublishingAuthority: false,
                explanation,
                $"Preset '{preset.Name}' requires resolution before it can be applied to {(request.HasLinkedTask ? $"task {scopeKey}" : $"conversation {scopeKey}")}; no selected Control was removed and no permission was granted.",
                DateTimeOffset.UtcNow);
        }

        StoredWorkspace? updated = null;
        var appliedDefaults = new Dictionary<string, string>(StringComparer.Ordinal);
        await MutateWorkspaceAsync(ctx, workspace2 =>
        {
            var active = ActiveList(workspace2, request.HasLinkedTask, scopeKey);
            foreach (var controlId in preset.ControlIds)
            {
                if (!active.Contains(controlId, StringComparer.Ordinal))
                {
                    active.Add(controlId);
                }
            }

            var byControl = request.HasLinkedTask ? workspace2.TaskSettings : workspace2.ConversationSettings;
            if (!byControl.TryGetValue(scopeKey, out var settingsByControl))
            {
                settingsByControl = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                byControl[scopeKey] = settingsByControl;
            }

            foreach (var pair in preset.ConfigurationDefaults)
            {
                foreach (var controlId in preset.ControlIds)
                {
                    var control = workspace2.Controls[controlId];
                    var supported = control.RequiredSettings.Contains(pair.Key, StringComparer.Ordinal) ||
                        (IsSwarm(control) && SwarmSettingKeys.Contains(pair.Key, StringComparer.Ordinal));
                    if (!supported)
                    {
                        continue;
                    }

                    if (!settingsByControl.TryGetValue(controlId, out var settings))
                    {
                        settings = new Dictionary<string, string>(StringComparer.Ordinal);
                        settingsByControl[controlId] = settings;
                    }

                    if (!settings.ContainsKey(pair.Key))
                    {
                        settings[pair.Key] = pair.Value;
                        appliedDefaults[pair.Key] = pair.Value;
                    }
                }
            }

            updated = workspace2;
            return workspace2;
        }, ct).ConfigureAwait(false);
        var activeAfter = ActiveList(updated!, request.HasLinkedTask, scopeKey);
        var missingAfter = OverallMissing(updated!, activeAfter, request.HasLinkedTask, scopeKey);
        var readiness = missingAfter.Count == 0 ? null : $"Missing required settings: {string.Join("; ", missingAfter)}.";
        await AuditAsync("integration_control.preset_applied", ctx, presetId,
            request.HasLinkedTask ? $"task:{scopeKey}" : $"conversation:{scopeKey}", ct).ConfigureAwait(false);
        return new(
            preset.PresetId,
            Applied: true,
            request.TaskId,
            request.ConversationId,
            request.HasLinkedTask,
            preset.ControlIds.ToArray(),
            [],
            [],
            [],
            [],
            ChosenControlsRetained: true,
            TaskControlsUnchanged: false,
            ConfigurationDefaultsApplied: appliedDefaults.Count > 0,
            appliedDefaults,
            missingAfter,
            readiness,
            CanStartWork: missingAfter.Count == 0,
            PermissionGranted: false,
            GrantsNewAccess: false,
            GrantsPublishingAuthority: false,
            ConflictExplanation: null,
            $"Applied preset '{preset.Name}' explicitly to {(request.HasLinkedTask ? $"task {scopeKey}" : $"conversation {scopeKey}")} with Controls {string.Join(", ", preset.ControlIds)}; supported configuration defaults were applied only where no task-specific override existed, and no new access or publishing authority was granted.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationControlSearchView> SearchControlsAsync(IntegrationControlSearchRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Query))
        {
            throw V10Guard.Validation("integration-control.query_invalid", "F-INFO",
                "Searching Controls requires the newly entered query.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var active = ActiveList(workspace, request.HasLinkedTask, scopeKey);
        var query = request.Query.Trim();
        var rows = workspace.Controls.Values
            .Where(control => Matches(control, query))
            .OrderBy(control => control.CategoryOrder).ThenBy(control => control.Order)
            .Select(control => ToRow(control, active.Contains(control.ControlId, StringComparer.Ordinal),
                selected: false, request.HasLinkedTask, request.HasLinkedTask ? scopeKey : null,
                request.HasLinkedTask ? null : scopeKey))
            .ToArray();
        return new(
            rows,
            query,
            OnlyNewQuerySearched: true,
            ExistingDraftAndReferencesIntact: true,
            ExpandedList: true,
            SliderTracksLeft: 3,
            DisclosureChevron: "chevron-right",
            AttachPosition: "below Skills and above Actions",
            AddPlusOnRight: true,
            CheckmarkEnabledOrStaged: rows.Any(row => row.CheckmarkWhenSelected),
            PermissionGranted: false,
            $"Typing in the composer searches Controls using only the newly entered query '{query}'; existing draft text and references remain intact. Each expanded row shows an icon, name, short description and add-plus; a checkmark identifies an enabled Control on the linked task or a Control already staged for this conversation.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationControlSelectView> SelectControlAsync(IntegrationControlSelectRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ControlId) ||
            request.ExistingDraft is null || string.IsNullOrWhiteSpace(request.Query) ||
            request.ExistingReferences is null || request.QueryStart < 0 ||
            request.QueryStart > request.ExistingDraft.Length ||
            request.QueryStart + request.Query.Length > request.ExistingDraft.Length ||
            !string.Equals(request.ExistingDraft.Substring(request.QueryStart, request.Query.Length),
                request.Query, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("integration-control.selection_invalid", "F-INFO",
                "Selecting a Control requires the existing draft, the newly typed query at its exact position and the retained rest of the draft.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var existingRefs = NormalizeOptionalList(request.ExistingReferences, "integration-control.references_invalid",
            "Existing references must be non-empty.");
        var existingControls = request.ExistingControlReferences is null
            ? []
            : NormalizeOptionalList(request.ExistingControlReferences, "integration-control.references_invalid",
                "Existing Control references must be non-empty.");
        var scopeKey = request.HasLinkedTask ? request.TaskId!.Trim() : request.ConversationId!.Trim();
        var controlId = request.ControlId.Trim();
        var control = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        _ = FindControl(control, controlId);
        var alreadySelected = false;
        var selectionChanged = false;
        var updated = await MutateWorkspaceAsync(ctx, workspace =>
        {
            var stored = FindControl(workspace, controlId);
            var active = ActiveList(workspace, request.HasLinkedTask, scopeKey);
            alreadySelected = active.Contains(controlId, StringComparer.Ordinal);
            if (!alreadySelected)
            {
                EnsureCanAdd(workspace, stored, active);
                active.Add(controlId);
                selectionChanged = true;
            }
            else
            {
                selectionChanged = false;
            }

            return workspace;
        }, ct).ConfigureAwait(false);
        var finalActive = ActiveList(updated, request.HasLinkedTask, scopeKey);
        var inlineReference = $"@control:{controlId}";
        var prefix = request.ExistingDraft[..request.QueryStart];
        var suffix = request.ExistingDraft[(request.QueryStart + request.Query.Length)..];
        var draft = prefix + inlineReference + suffix;
        var retainedControls = existingControls.Concat([inlineReference]).Distinct(StringComparer.Ordinal).ToArray();
        var scopePrefix = request.HasLinkedTask ? "task" : "conversation";
        var scopeState = request.HasLinkedTask
            ? finalActive.Contains(controlId, StringComparer.Ordinal) ? "Enabled" : "Disabled"
            : finalActive.Contains(controlId, StringComparer.Ordinal) ? "Staged" : "Not staged";
        await AuditAsync("integration_control.selection_applied", ctx, controlId,
            request.HasLinkedTask ? $"task:{scopeKey}" : $"conversation:{scopeKey}", ct).ConfigureAwait(false);
        return new(
            request.TaskId,
            request.ConversationId,
            request.HasLinkedTask,
            controlId,
            inlineReference,
            draft,
            OnlyQueryReplaced: true,
            RetainedTextAndReferences: true,
            retainedControls,
            EnabledOnTask: request.HasLinkedTask && finalActive.Contains(controlId, StringComparer.Ordinal),
            StagedForConversation: !request.HasLinkedTask && finalActive.Contains(controlId, StringComparer.Ordinal),
            Scope: $"{scopePrefix}:{scopeKey}",
            ScopeState: scopeState,
            SelectionChanged: selectionChanged,
            AlreadySelected: alreadySelected,
            DoesNotSwitchOff: true,
            OtherTasksUnchanged: true,
            PermissionGranted: false,
            alreadySelected
                ? $"Repeating the selection of Control '{controlId}' did not switch it off or duplicate its reference; {inlineReference} appears once, existing text/references and other Controls remain retained."
                : $"Selected Control '{controlId}' with named inline pill {inlineReference}; only the query was replaced, existing text/references and other Controls remain, and it is now {scopeState.ToLowerInvariant()} for {scopePrefix}:{scopeKey} while other tasks remain unchanged. No permission was granted.",
            DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationControlPillView> OpenControlPillAsync(IntegrationControlPillRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ControlId))
        {
            throw V10Guard.Validation("integration-control.pill_invalid", "F-INFO",
                "Opening a Control pill requires its Control identity and named task or conversation.");
        }

        ValidateScope(request.TaskId, request.ConversationId, request.HasLinkedTask);
        var workspace = await ReadWorkspaceAsync(ctx, ct).ConfigureAwait(false);
        return ToPill(workspace, request.ControlId.Trim(), request.HasLinkedTask, request.TaskId, request.ConversationId);
    }

    public async Task<IntegrationControlPillView> ChangeConversationStagedControlAsync(string conversationId,
        string controlId, bool staged, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(conversationId, nameof(conversationId));
        V10Guard.Required(controlId, nameof(controlId));
        var conversationKey = conversationId.Trim();
        var controlKey = controlId.Trim();
        StoredWorkspace? updated = null;
        await MutateWorkspaceAsync(ctx, workspace =>
        {
            var control = FindControl(workspace, controlKey);
            var active = ActiveList(workspace, false, conversationKey);
            if (staged)
            {
                if (!active.Contains(controlKey, StringComparer.Ordinal))
                {
                    EnsureCanAdd(workspace, control, active);
                    active.Add(controlKey);
                }
            }
            else
            {
                active.RemoveAll(id => string.Equals(id, controlKey, StringComparison.Ordinal));
            }

            updated = workspace;
            return workspace;
        }, ct).ConfigureAwait(false);
        var pill = ToPill(updated!, controlKey, false, null, conversationKey);
        await AuditAsync(staged ? "integration_control.staged" : "integration_control.stage_removed", ctx,
            controlKey, $"conversation:{conversationKey}", ct).ConfigureAwait(false);
        return pill;
    }

    public async Task<IntegrationControlDraftRemovalView> RemoveDraftControlReferenceAsync(
        IntegrationControlDraftReferenceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || request.ExistingDraft is null ||
            string.IsNullOrWhiteSpace(request.InlineReference))
        {
            throw V10Guard.Validation("integration-control.draft_reference_invalid", "F-INFO",
                "Removing a draft Control reference requires the existing draft and inline reference.");
        }

        var reference = request.InlineReference.Trim();
        if (!request.ExistingDraft.Contains(reference, StringComparison.Ordinal))
        {
            throw V10Guard.Validation("integration-control.draft_reference_invalid", "F-INFO",
                "The draft does not contain the Control reference to remove.");
        }

        var draft = request.ExistingDraft.Replace(reference, string.Empty, StringComparison.Ordinal);
        while (draft.Contains("  ", StringComparison.Ordinal))
        {
            draft = draft.Replace("  ", " ", StringComparison.Ordinal);
        }

        return new(
            draft,
            reference,
            SavedTaskSelectionUnchanged: true,
            SavedConversationSelectionUnchanged: true,
            $"Removed draft Control reference {reference} from the draft text; the saved task or conversation selection remains unchanged.",
            DateTimeOffset.UtcNow);
    }

    private static IntegrationControlsView BuildControlsView(StoredWorkspace workspace,
        IntegrationControlsRequest request, string? messageOverride = null)
    {
        var taskId = request.HasLinkedTask ? request.TaskId!.Trim() : null;
        var conversationId = request.HasLinkedTask ? null : request.ConversationId!.Trim();
        var scopeKey = taskId ?? conversationId!;
        var categoryFilter = string.IsNullOrWhiteSpace(request.CategoryFilter)
            ? null
            : NormalizeCategory(request.CategoryFilter);
        var active = ActiveList(workspace, request.HasLinkedTask, scopeKey);
        var activeSet = active.ToHashSet(StringComparer.Ordinal);
        var selectedId = string.IsNullOrWhiteSpace(request.SelectedControlId)
            ? null
            : request.SelectedControlId.Trim();
        if (selectedId is not null && !workspace.Controls.ContainsKey(selectedId))
        {
            throw V10Guard.NotFound("integration-control.not_found", "F-INFO",
                "The selected Control does not exist in this principal's approved Control catalogue.");
        }

        var visibleControls = workspace.Controls.Values
            .Where(control => categoryFilter is null || control.Category == categoryFilter)
            .OrderBy(control => control.CategoryOrder).ThenBy(control => control.Order).ToArray();
        if (selectedId is null)
        {
            selectedId = visibleControls.FirstOrDefault()?.ControlId;
        }

        var categories = new List<IntegrationControlCategoryView>();
        foreach (var category in CategoryOrder)
        {
            if (categoryFilter is not null && category != categoryFilter)
            {
                continue;
            }

            var controls = visibleControls.Where(control => control.Category == category)
                .Select(control => ToRow(control, activeSet.Contains(control.ControlId), selectedId == control.ControlId,
                    request.HasLinkedTask, taskId, conversationId)).ToArray();
            categories.Add(new IntegrationControlCategoryView(category, Array.IndexOf(CategoryOrder, category) + 1, controls));
        }

        var activeControls = workspace.Controls.Values.Where(control => activeSet.Contains(control.ControlId))
            .OrderBy(control => control.CategoryOrder).ThenBy(control => control.Order).ToArray();
        var overallMissing = OverallMissing(workspace, active, request.HasLinkedTask, scopeKey);
        var readiness = overallMissing.Count == 0 ? null : $"Missing required settings: {string.Join("; ", overallMissing)}.";
        StoredControl? selected = selectedId is null ? null : workspace.Controls[selectedId];
        var detail = selected is null
            ? null
            : BuildDetail(workspace, selected, active, SettingsFor(workspace, request.HasLinkedTask, scopeKey,
                selected.ControlId), activeControls, request.HasLinkedTask, overallMissing);
        var presets = workspace.Presets.Values.OrderBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToPresetView).ToArray();
        var scopeLabel = request.HasLinkedTask ? $"task '{taskId}'" : $"conversation '{conversationId}'";
        var message = messageOverride
            ?? (workspace.Controls.Count == 0
                ? "No approved Controls have been recorded for this principal's Control catalogue."
                : $"Controls view for {scopeLabel} shows {visibleControls.Length} applicable Control(s) across {categories.Count} categor{(categories.Count == 1 ? "y" : "ies")}; selecting a row opens its detail without changing its enabled state.");
        return new(
            workspace.PrincipalId,
            taskId,
            conversationId,
            request.HasLinkedTask,
            request.HasLinkedTask ? $"Task {taskId}" : $"Conversation {conversationId}",
            CurrentTaskVisible: true,
            BackToTaskLabel: "Back to task",
            BackToTaskIcon: "arrow-left",
            BackToTaskPosition: "upper-right-of-heading",
            EntryPoints: ["Attach", "Advanced -> Controls"],
            AdvancedOpensDedicatedView: true,
            CategoryOrder,
            categories,
            presets,
            selectedId,
            detail,
            activeControls.Select(control => control.ControlId).ToArray(),
            overallMissing,
            readiness,
            CanStartWork: overallMissing.Count == 0,
            GrantsNewAccess: false,
            GrantsPublishingAuthority: false,
            SelectionsAndConfigurationPersistWithTask: true,
            SwitchingTasksLoadsOwnControls: true,
            PresetSilentlyAppliedToNewTask: false,
            Layout,
            message,
            DateTimeOffset.UtcNow);
    }

    private static IntegrationControlDetailView BuildDetail(StoredWorkspace workspace, StoredControl control,
        IReadOnlyList<string> active, IReadOnlyDictionary<string, string> settings,
        IReadOnlyList<StoredControl> activeControls, bool hasLinkedTask,
        IReadOnlyList<string>? overallMissing = null)
    {
        var missing = MissingFor(control, settings);
        var readiness = missing.Count == 0
            ? null
            : $"Missing required settings for {control.Name}: {string.Join(", ", missing)}.";
        var enabled = active.Contains(control.ControlId, StringComparer.Ordinal);
        var combined = activeControls.Count == 0
            ? string.Empty
            : string.Join(" | ", activeControls.Select(item => $"{item.Name}: {item.Behaviour}"));
        var settingsSaved = settings.Count > 0;
        var allMissing = overallMissing ?? OverallMissing(workspace, active, hasLinkedTask,
            hasLinkedTask ? workspace.TaskControls.FirstOrDefault(pair => pair.Value.Contains(control.ControlId, StringComparer.Ordinal)).Key
                          : workspace.ConversationStagedControls.FirstOrDefault(pair => pair.Value.Contains(control.ControlId, StringComparer.Ordinal)).Key);
        var buttonLabel = enabled ? "Disable Control" : "Enable Control";
        var emphasis = enabled ? "secondary" : "emphasised";
        return new(
            control.ControlId,
            control.Name,
            control.Category,
            control.Icon,
            LargerOutlineIconLeftOfName: true,
            control.ShortDescription,
            control.Behaviour,
            buttonLabel,
            emphasis,
            control.RequiredSettings.ToArray(),
            new Dictionary<string, string>(settings, StringComparer.Ordinal),
            missing,
            readiness,
            settingsSaved,
            CanStartWork: allMissing.Count == 0,
            CombinedBehaviourVisible: combined.Length > 0,
            combined,
            CombinedBehaviourInSeparateCardBelow: true,
            MissingConfigurationStripVisible: missing.Count > 0 || allMissing.Count > 0,
            MissingConfigurationStripTinted: true,
            MissingConfigurationInfoIcon: "info",
            VisibleWithoutHover: true,
            EnableControlEmphasised: true,
            DisableControlSecondary: true,
            FieldLabelsAboveInputs: true,
            FullWidthRoundedInputs: true,
            HelperTextBelow: true,
            new AssumptionActionView("save-settings", "Save", "save", true, false),
            [new AssumptionActionView("save-settings", "Save", "save", true, false)],
            GrantsNewAccess: false,
            GrantsPublishingAuthority: false,
            readiness ?? $"{control.Name} is ready; fields or links are shown for this Control and {buttonLabel} applies only to this selection.",
            DateTimeOffset.UtcNow);
    }

    private static IntegrationControlRowView ToRow(StoredControl control, bool active, bool selected,
        bool hasLinkedTask, string? taskId, string? conversationId)
    {
        var inline = $"@control:{control.ControlId}";
        return new(
            control.ControlId,
            control.Name,
            control.Icon,
            control.ShortDescription,
            control.OutcomeDescription,
            control.Behaviour,
            control.Category,
            control.CategoryOrder + 1,
            EnabledOnTask: hasLinkedTask && active,
            StagedForConversation: !hasLinkedTask && active,
            Selected: selected,
            AccentBorder: selected,
            TintedBackground: selected,
            IndicatorThumbRight: active,
            IndicatorTrackFilled: active,
            PillIndicatorOnRight: true,
            UnfilledOutlineIcon: true,
            RoundedBorderedCard: true,
            inline,
            CheckmarkWhenSelected: active,
            AddPlusOnRight: true,
            PermissionGranted: false);
    }

    private static IntegrationControlPresetView ToPresetView(StoredPreset preset) =>
        new(preset.PresetId, preset.Name, preset.ControlIds.ToArray(),
            new Dictionary<string, string>(preset.ConfigurationDefaults, StringComparer.Ordinal), "Apply preset");

    private static IntegrationControlPillView ToPill(StoredWorkspace workspace, string controlId,
        bool hasLinkedTask, string? taskId, string? conversationId)
    {
        _ = FindControl(workspace, controlId);
        var scopeKey = hasLinkedTask ? taskId!.Trim() : conversationId!.Trim();
        var active = ActiveList(workspace, hasLinkedTask, scopeKey);
        var present = active.Contains(controlId, StringComparer.Ordinal);
        var scope = (hasLinkedTask ? "task" : "conversation") + ":" + scopeKey;
        var scopeState = hasLinkedTask
            ? present ? "Enabled" : "Disabled"
            : present ? "Staged" : "Not staged";
        var actions = hasLinkedTask
            ? new[] { new AssumptionActionView("open-control-settings", "Open Control settings", "settings", true, false) }
            : present
                ? new[] { new AssumptionActionView("remove-staged-control", "Remove staged Control", "x", true, false) }
                : new[] { new AssumptionActionView("stage-for-conversation", "Stage for this conversation", "plus", true, false) };
        return new(
            controlId,
            hasLinkedTask,
            taskId,
            conversationId,
            $"{scope}",
            scope,
            scopeState,
            actions,
            AffectsOnlyThatControl: true,
            PermissionGranted: false,
            $"Opening the inline pill for Control '{controlId}' shows named {(hasLinkedTask ? $"task {scopeKey}" : $"conversation {scopeKey}")}, its scope {scope} and state {scopeState}; offered actions affect that Control alone and grant no permission.",
            DateTimeOffset.UtcNow);
    }

    private static StoredControl FindControl(StoredWorkspace workspace, string controlId) =>
        workspace.Controls.TryGetValue(controlId, out var control)
            ? control
            : throw V10Guard.NotFound("integration-control.not_found", "F-INFO",
                "The Control does not exist in this principal's approved Control catalogue.");

    private static List<string> ActiveList(StoredWorkspace workspace, bool hasLinkedTask, string scopeKey)
    {
        var dictionary = hasLinkedTask ? workspace.TaskControls : workspace.ConversationStagedControls;
        if (!dictionary.TryGetValue(scopeKey, out var active))
        {
            active = [];
            dictionary[scopeKey] = active;
        }

        return active;
    }

    private static Dictionary<string, string> SettingsFor(StoredWorkspace workspace, bool hasLinkedTask,
        string scopeKey, string controlId)
    {
        var outer = hasLinkedTask ? workspace.TaskSettings : workspace.ConversationSettings;
        return outer.TryGetValue(scopeKey, out var byControl) &&
               byControl.TryGetValue(controlId, out var settings)
            ? settings
            : new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static void EnsureCanAdd(StoredWorkspace workspace, StoredControl control, List<string> active)
    {
        var missing = control.Prerequisites
            .Where(prerequisite => !active.Contains(prerequisite, StringComparer.Ordinal)).ToArray();
        if (missing.Length > 0)
        {
            throw V10Guard.Conflict("integration-control.missing_prerequisite", "F-INFO",
                $"Control '{control.ControlId}' requires prerequisite(s) {string.Join(", ", missing)}; keep existing choices and enable the prerequisite before selecting it.");
        }

        foreach (var currentId in active)
        {
            var current = workspace.Controls[currentId];
            if (control.IncompatibleWith.Contains(currentId, StringComparer.Ordinal) ||
                current.IncompatibleWith.Contains(control.ControlId, StringComparer.Ordinal))
            {
                throw V10Guard.Conflict("integration-control.incompatible", "F-INFO",
                    $"Control '{control.ControlId}' cannot be combined with '{currentId}'; keep {control.ControlId} and disable {currentId}, or keep {currentId} and omit {control.ControlId}. No chosen Control was removed.");
            }
        }
    }

    private static IReadOnlyList<string> MissingFor(StoredControl control, IReadOnlyDictionary<string, string> settings)
    {
        var missing = control.RequiredSettings
            .Where(key => !settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value)).ToList();
        if (IsSwarm(control))
        {
            var hasMentor = settings.TryGetValue("mentor", out var mentor) && !string.IsNullOrWhiteSpace(mentor);
            var members = settings.TryGetValue("team-members", out var team)
                ? team.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Count(member => member.Length > 0)
                : 0;
            if (!hasMentor && members < 2)
            {
                missing.Add("mentor or at least two Team members");
            }
        }

        return missing;
    }

    private static List<string> OverallMissing(StoredWorkspace workspace, IReadOnlyList<string> active,
        bool hasLinkedTask, string? scopeKey)
    {
        if (string.IsNullOrWhiteSpace(scopeKey))
        {
            return [];
        }

        var missing = new List<string>();
        foreach (var controlId in active)
        {
            var control = workspace.Controls[controlId];
            var controlMissing = MissingFor(control, SettingsFor(workspace, hasLinkedTask, scopeKey, controlId));
            if (controlMissing.Count > 0)
            {
                missing.Add($"{control.Name}: {string.Join(", ", controlMissing)}");
            }
        }

        return missing;
    }

    private static bool IsSwarm(StoredControl control) =>
        control.ControlId.Contains("swarm", StringComparison.OrdinalIgnoreCase) ||
        control.Name.Contains("Swarm", StringComparison.OrdinalIgnoreCase) ||
        control.Behaviour.Contains("Swarm", StringComparison.OrdinalIgnoreCase);

    private static bool Matches(StoredControl control, string query) =>
        Matches(control.Name, query) || Matches(control.ControlId, query) ||
        Matches(control.ShortDescription, query) || Matches(control.OutcomeDescription, query) ||
        Matches(control.Behaviour, query) || Matches(control.Category, query) ||
        Matches(control.Icon, query);

    private static bool Matches(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static void ValidateScope(string? taskId, string? conversationId, bool hasLinkedTask)
    {
        if (hasLinkedTask && string.IsNullOrWhiteSpace(taskId))
        {
            throw V10Guard.Validation("integration-control.scope_invalid", "F-INFO",
                "A linked task Control operation requires the named task identity.");
        }

        if (!hasLinkedTask && string.IsNullOrWhiteSpace(conversationId))
        {
            throw V10Guard.Validation("integration-control.scope_invalid", "F-INFO",
                "A conversation Control operation requires the named conversation identity.");
        }
    }

    private static string NormalizeCategory(string? category)
    {
        var match = CategoryOrder.FirstOrDefault(value =>
            string.Equals(value, category?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("integration-control.category_invalid", "F-INFO",
            "Control category must be Planning, Execution, Collaboration or Review; category membership uses relevant metadata rather than a fixed count.");
    }

    private static List<string> NormalizeOptionalList(IReadOnlyList<string>? values, string code, string message)
    {
        if (values is null)
        {
            return [];
        }

        if (values.Any(string.IsNullOrWhiteSpace))
        {
            throw V10Guard.Validation(code, "F-INFO", message);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Select(value => value.Trim()).Where(seen.Add).ToList();
    }

    private static Dictionary<string, string> NormalizeDictionary(IReadOnlyDictionary<string, string> values,
        string code, string message)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in values)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
            {
                throw V10Guard.Validation(code, "F-INFO", message);
            }

            if (!result.TryAdd(pair.Key.Trim(), pair.Value.Trim()))
            {
                throw V10Guard.Validation(code, "F-INFO", message);
            }
        }

        return result;
    }

    private async Task<StoredWorkspace> ReadWorkspaceAsync(RequestContext ctx, CancellationToken ct)
    {
        var workspace = await _state.ReadAsync(persisted =>
            persisted.Workspaces.TryGetValue(ctx.Principal.PrincipalId, out var found) ? found : null,
            ct).ConfigureAwait(false);
        if (workspace is null)
        {
            workspace = new StoredWorkspace { PrincipalId = ctx.Principal.PrincipalId };
        }
        else if (string.IsNullOrWhiteSpace(workspace.PrincipalId))
        {
            workspace.PrincipalId = ctx.Principal.PrincipalId;
        }

        return workspace;
    }

    private async Task<StoredWorkspace> MutateWorkspaceAsync(RequestContext ctx,
        Func<StoredWorkspace, StoredWorkspace> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Workspaces.TryGetValue(ctx.Principal.PrincipalId, out var workspace))
                {
                    workspace = new StoredWorkspace { PrincipalId = ctx.Principal.PrincipalId };
                }

                workspace = update(workspace);
                workspace.PrincipalId = ctx.Principal.PrincipalId;
                persisted.Workspaces[ctx.Principal.PrincipalId] = workspace;
                return workspace;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task AuditAsync(string action, RequestContext ctx, string controlId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(controlId, ctx.Principal.PrincipalId, "integration.control"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private static readonly IntegrationControlsLayoutView Layout = new(
        DesktopLayout: "categorised-list-left, detail-panel-right",
        DesktopListCategorised: true,
        DesktopDetailPanelRight: true,
        DesktopRowRoundedBorderedCard: true,
        DesktopRowUnfilledOutlineIconLeft: true,
        DesktopRowBoldNameSmallerDescriptionMiddle: true,
        DesktopRowPillIndicatorRight: true,
        IndicatorThumbLeftWhenDisabled: true,
        IndicatorThumbRightWhenEnabled: true,
        IndicatorTrackAccentFilledWhenEnabled: true,
        SelectedRowAccentBorderAndTintedBackground: true,
        SelectionHighlightSeparateFromEnabledState: true,
        CategoryBelowControls: "Actions",
        CategoryLabelChangeDoesNotAlterControlWorkflow: true,
        BackToTaskPosition: "upper-right-of-heading",
        BackToTaskIcon: "arrow-left",
        AttachPosition: "Controls sits below Skills and above Actions",
        AttachSliderTracksLeft: 3,
        AttachDisclosureChevron: "chevron-right",
        MobileNavigation: "Navigation drawer from floating bottom App bar",
        MobileNavigationDrawerTitlePosition: "upper-left",
        MobileNavigationDrawerCloseIcon: "x",
        MobileNavigationDrawerClosePosition: "upper-right",
        MobileNavigationDrawerOverDimmedWorkspace: true,
        MobileNavigationOpensFromFloatingBottomAppBar: true,
        MobileListLayout: "two-column grid above the detail panel",
        MobileTwoColumnGridAboveDetailPanel: true,
        MobileEqualWidthCardsFitScreen: true,
        MobileGridRetainsIconNameAndEnabledIndicator: true,
        MobileGridHidesSmallerDescriptions: true,
        MobileSelectedFullDescriptionRemainsInPanelBelow: true,
        MobilePageHeadingAndActionsStackVertically: true,
        MobileBottomNavigationRetainsAppAndHavenLayerSelectors: true,
        MobileAppLayerControls: ["Spaces", "Navigation", "More"],
        ButtonsVisibleKeyboardFocusOutline: true,
        MobileMinimumTouchHeightPx: 40,
        ControlsVisibleWithoutHover: true);

    private sealed class IntegrationControlStore
    {
        public Dictionary<string, StoredWorkspace> Workspaces { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredWorkspace
    {
        public string PrincipalId { get; set; } = string.Empty;
        public Dictionary<string, StoredControl> Controls { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredPreset> Presets { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> TaskControls { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> ConversationStagedControls { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, Dictionary<string, string>>> TaskSettings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, Dictionary<string, string>>> ConversationSettings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredSwarmSettings> TaskSwarmSettings { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredSwarmSettings> ConversationSwarmSettings { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredControl
    {
        public string ControlId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public int CategoryOrder { get; set; }
        public int Order { get; set; }
        public string ShortDescription { get; set; } = string.Empty;
        public string OutcomeDescription { get; set; } = string.Empty;
        public string Behaviour { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        public List<string> Prerequisites { get; set; } = [];
        public List<string> IncompatibleWith { get; set; } = [];
        public List<string> RequiredSettings { get; set; } = [];
        public bool Approved { get; set; } = true;
    }

    private sealed class StoredSwarmSettings
    {
        public string Mentor { get; set; } = string.Empty;
        public string Parallelism { get; set; } = "Auto";
        public int AvailableGpuCapacity { get; set; }
        public int QueuedRuns { get; set; }
        public string VerifiedThroughput { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredPreset
    {
        public string PresetId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<string> ControlIds { get; set; } = [];
        public Dictionary<string, string> ConfigurationDefaults { get; set; } = new(StringComparer.Ordinal);
    }
}
