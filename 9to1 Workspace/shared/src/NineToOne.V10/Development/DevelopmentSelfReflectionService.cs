using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Development;

/// <summary>Canonical Self-Reflection for ordinary owner-authorised tasks:
/// mistake/correction/lesson records, permitted Agent memory versus
/// task-only retention, draft preservation when persistent memory cannot be
/// written, and later-work lesson retrieval with source task provenance.
/// Memory remains separate from Dreaming and model-parameter training.</summary>
public sealed class DevelopmentSelfReflectionService : IDevelopmentSelfReflectionService
{
    private static readonly string[] SaveDestinations = ["Agent memory", "This task only"];

    private readonly JsonState<SelfReflectionStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public DevelopmentSelfReflectionService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<SelfReflectionStore>(rootDirectory, "development.self-reflection");
        _audit = audit;
    }

    public async Task<SelfReflectionDetailView> OpenAsync(SelfReflectionOpenRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.AgentIdentity))
        {
            throw V10Guard.Validation("development-self-reflection.open_invalid", "F-PLAT",
                "Self-Reflection requires task identity and agent identity.");
        }

        var destination = NormalizeDestination(request.SaveDestination);
        var key = ContextKey(ctx, request.TaskId.Trim());
        var context = await MutateStoreAsync(store =>
        {
            if (store.Contexts.TryGetValue(key, out var existing))
            {
                existing.AgentIdentity = request.AgentIdentity.Trim();
                existing.SaveDestination = destination;
                existing.TemporaryConversation = request.TemporaryConversation;
                existing.AgentMemoryAvailable = request.AgentMemoryAvailable;
                existing.MemoryReadOnly = request.MemoryReadOnly;
                existing.Message = "Self-Reflection form is open; choose Agent memory or This task only, enter Mistake, Correction and Lesson for future work, then save.";
                existing.At = DateTimeOffset.UtcNow;
                return existing;
            }

            var created = new StoredReflectionContext
            {
                TaskId = request.TaskId.Trim(),
                PrincipalId = ctx.Principal.PrincipalId,
                AgentIdentity = request.AgentIdentity.Trim(),
                SaveDestination = destination,
                TemporaryConversation = request.TemporaryConversation,
                AgentMemoryAvailable = request.AgentMemoryAvailable,
                MemoryReadOnly = request.MemoryReadOnly,
                Message = "Self-Reflection form is open; choose Agent memory or This task only, enter Mistake, Correction and Lesson for future work, then save.",
                At = DateTimeOffset.UtcNow
            };
            store.Contexts[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        return BuildDetail(context, await ReadMemoryAsync(ctx, context.AgentIdentity, ct).ConfigureAwait(false));
    }

    public async Task<SelfReflectionDetailView> SaveAsync(SelfReflectionSaveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.TaskId) ||
            string.IsNullOrWhiteSpace(request.AgentIdentity))
        {
            throw V10Guard.Validation("development-self-reflection.agent_identity_required", "F-PLAT",
                "Saving a lesson requires task identity and agent identity.");
        }

        if (string.IsNullOrWhiteSpace(request.Mistake))
        {
            throw V10Guard.Validation("development-self-reflection.mistake_required", "F-PLAT",
                "Saving a lesson requires a mistake.");
        }

        if (string.IsNullOrWhiteSpace(request.Lesson))
        {
            throw V10Guard.Validation("development-self-reflection.lesson_required", "F-PLAT",
                "Saving a lesson requires a reusable lesson for future work.");
        }

        var destination = NormalizeDestination(request.SaveDestination);
        var key = ContextKey(ctx, request.TaskId.Trim());
        var memoryKey = MemoryKey(ctx, request.AgentIdentity.Trim());
        StoredReflectionContext? context = null;
        List<StoredReflectionCard>? memory = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _state.MutateAsync(store =>
            {
                if (!store.Contexts.TryGetValue(key, out context) ||
                    !string.Equals(context.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("development-self-reflection.task_not_found", "F-PLAT",
                        "The Self-Reflection task does not exist for this principal.");
                }

                var now = DateTimeOffset.UtcNow;
                var mistake = request.Mistake.Trim();
                var correction = string.IsNullOrWhiteSpace(request.Correction)
                    ? "Correction not recorded"
                    : request.Correction.Trim();
                var lesson = request.Lesson.Trim();
                if (destination == "This task only")
                {
                    var taskCard = NewCard(mistake, correction, lesson, "This task only", request.AgentIdentity.Trim(),
                        context.TaskId, now);
                    context.TaskRecords.Add(taskCard);
                    context.DraftMistake = string.Empty;
                    context.DraftCorrection = string.Empty;
                    context.DraftLesson = string.Empty;
                    context.LastSaveSucceeded = true;
                    context.LastPersistentSaveSucceeded = false;
                    context.LastSavedScope = "This task only";
                    context.LastSavedCardId = taskCard.RecordId;
                    context.LastTaskOnlyFallbackSaved = false;
                    context.LastTaskOnlyFallbackLabel = string.Empty;
                    context.Message = $"Saved task-only lesson to This task's records for task {context.TaskId}; it does not claim future retention and is not presented as Agent memory.";
                }
                else if (context.TemporaryConversation || !context.AgentMemoryAvailable || context.MemoryReadOnly)
                {
                    var reason = context.TemporaryConversation
                        ? "Temporary conversations cannot write persistent Agent memory."
                        : !context.AgentMemoryAvailable
                            ? "Agent memory is unavailable."
                            : "Agent memory is read-only.";
                    var fallback = NewCard(mistake, correction, lesson, "This task only", request.AgentIdentity.Trim(),
                        context.TaskId, now);
                    context.TaskRecords.Add(fallback);
                    context.DraftMistake = mistake;
                    context.DraftCorrection = correction;
                    context.DraftLesson = lesson;
                    context.LastSaveSucceeded = false;
                    context.LastPersistentSaveSucceeded = false;
                    context.LastSavedScope = "This task only";
                    context.LastSavedCardId = fallback.RecordId;
                    context.LastTaskOnlyFallbackSaved = true;
                    context.LastTaskOnlyFallbackLabel = "Saved as task-only record because Agent memory could not be written; draft remains available.";
                    context.Message = $"Persistent save to Agent memory did not succeed: {reason} Draft remains available and the task-only record is labelled accordingly; the record does not claim future retention.";
                }
                else
                {
                    var card = NewCard(mistake, correction, lesson, "Agent memory", request.AgentIdentity.Trim(),
                        context.TaskId, now);
                    if (!store.AgentMemory.TryGetValue(memoryKey, out memory))
                    {
                        memory = new List<StoredReflectionCard>();
                        store.AgentMemory[memoryKey] = memory;
                    }

                    memory.Add(card);
                    context.DraftMistake = string.Empty;
                    context.DraftCorrection = string.Empty;
                    context.DraftLesson = string.Empty;
                    context.LastSaveSucceeded = true;
                    context.LastPersistentSaveSucceeded = true;
                    context.LastSavedScope = "Agent memory";
                    context.LastSavedCardId = card.RecordId;
                    context.LastTaskOnlyFallbackSaved = false;
                    context.LastTaskOnlyFallbackLabel = string.Empty;
                    context.Message = $"Saved lesson to Agent memory for agent identity {request.AgentIdentity.Trim()}; it is retained in that agent's permitted persistent memory for later applicable work with source task provenance {context.TaskId}.";
                }

                context.AgentIdentity = request.AgentIdentity.Trim();
                context.SaveDestination = destination;
                context.At = now;
                return context;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync(context!.LastSaveSucceeded ? "development_self_reflection.saved" :
            "development_self_reflection.persistent_save_blocked", ctx, context.TaskId, context.LastSavedScope, ct)
            .ConfigureAwait(false);
        var agentMemory = await ReadMemoryAsync(ctx, context.AgentIdentity, ct).ConfigureAwait(false);
        return BuildDetail(context, agentMemory);
    }

    public async Task<SelfReflectionLessonsView> RetainedLessonsAsync(string agentIdentity, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(agentIdentity, nameof(agentIdentity));
        var memory = await ReadMemoryAsync(ctx, agentIdentity.Trim(), ct).ConfigureAwait(false);
        var cards = memory.Select(ToCardView).ToArray();
        return new(
            agentIdentity.Trim(),
            cards,
            UsesAuthorisedGmpAndGuardianAdmission: true,
            SameIdentityAloneDoesNotWidenAccess: true,
            MemorySeparateFromDreamingAndModelTraining: true,
            IncludesSourceTaskProvenance: true,
            $"Retained lessons for agent identity {agentIdentity.Trim()} come only from that identity's permitted Agent memory through authorised GMP and Guardian admission; {cards.Length} lesson(s) include source task provenance. The same identity alone does not widen access, and Self-Reflection memory remains separate from Dreaming and model-parameter training.",
            DateTimeOffset.UtcNow);
    }

    private static string NormalizeDestination(string? value)
    {
        var match = SaveDestinations.FirstOrDefault(option =>
            string.Equals(option, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw V10Guard.Validation("development-self-reflection.save_destination_invalid", "F-PLAT",
            "Save destination must be Agent memory or This task only.");
    }

    private static StoredReflectionCard NewCard(string mistake, string correction, string lesson, string scope,
        string agentIdentity, string taskId, DateTimeOffset now) => new()
    {
        RecordId = $"self-reflection-{Guid.NewGuid():N}",
        Mistake = mistake,
        Correction = correction,
        Lesson = lesson,
        Scope = scope,
        AgentIdentity = agentIdentity,
        OriginatingTask = taskId,
        At = now
    };

    private static string ContextKey(RequestContext ctx, string taskId) => $"{ctx.Principal.PrincipalId}:{taskId}";

    private static string MemoryKey(RequestContext ctx, string agentIdentity) =>
        $"{ctx.Principal.PrincipalId}:{agentIdentity}";

    private async Task<List<StoredReflectionCard>> ReadMemoryAsync(RequestContext ctx, string agentIdentity,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
                store.AgentMemory.TryGetValue(MemoryKey(ctx, agentIdentity), out var memory)
                    ? memory.Select(CloneCard).ToList()
                    : new List<StoredReflectionCard>(), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredReflectionContext> MutateStoreAsync(
        Func<SelfReflectionStore, StoredReflectionContext> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store => mutation(store), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static StoredReflectionCard CloneCard(StoredReflectionCard source) => new()
    {
        RecordId = source.RecordId,
        Mistake = source.Mistake,
        Correction = source.Correction,
        Lesson = source.Lesson,
        Scope = source.Scope,
        AgentIdentity = source.AgentIdentity,
        OriginatingTask = source.OriginatingTask,
        At = source.At
    };

    private static SelfReflectionCardView ToCardView(StoredReflectionCard card) => new(
        card.RecordId,
        card.Mistake,
        card.Correction,
        card.Lesson,
        MistakeAsHeading: true,
        CorrectionBeneathMistake: true,
        LessonInHeavierText: true,
        card.Scope,
        AgentMemoryRetained: card.Scope == "Agent memory",
        card.At,
        card.OriginatingTask,
        SourceTaskProvenance: $"source task {card.OriginatingTask}",
        ScopeTimeOriginatingTaskBelow: true,
        card.AgentIdentity,
        ExistingTaskOnlyRecordNotAgentMemory: card.Scope == "This task only");

    private static SelfReflectionDetailView BuildDetail(StoredReflectionContext context,
        IReadOnlyList<StoredReflectionCard> agentMemory)
    {
        var persistentAvailable = context.AgentMemoryAvailable && !context.MemoryReadOnly &&
                                  !context.TemporaryConversation;
        var status = context.SaveDestination == "This task only"
            ? "Selected memory destination: This task only; this record does not claim future retention and is not presented as Agent memory."
            : !persistentAvailable
                ? context.TemporaryConversation
                    ? "Selected memory destination: Agent memory is unavailable in a temporary conversation; the draft remains available and a task-only record is labelled accordingly."
                    : !context.AgentMemoryAvailable
                        ? "Selected memory destination: Agent memory is unavailable; the draft remains available and a task-only record is labelled accordingly."
                        : "Selected memory destination: Agent memory is read-only; persistent save is unavailable; the draft remains available and a task-only record is labelled accordingly."
                : $"Selected memory destination: Agent memory, permitted persistent memory for agent identity {context.AgentIdentity}.";
        var memoryCards = agentMemory.Select(ToCardView).ToArray();
        var taskCards = context.TaskRecords.Select(ToCardView).ToArray();
        return new(
            context.TaskId,
            context.PrincipalId,
            context.AgentIdentity,
            [context.AgentIdentity],
            context.SaveDestination,
            SaveDestinations,
            status,
            StatusRowNamesSelectedDestination: true,
            persistentAvailable,
            context.TemporaryConversation,
            context.AgentMemoryAvailable,
            context.MemoryReadOnly,
            SubmitButtonLabel: context.SaveDestination == "This task only"
                ? "Save task-only lesson"
                : "Save lesson to agent memory",
            SubmitRequiresMistakeAndLesson: true,
            MistakeLabel: "Mistake",
            CorrectionLabel: "Correction",
            LessonForFutureWorkLabel: "Lesson for future work",
            FieldsStackedVertically: true,
            FieldsLabelledMultiline: true,
            SubmitBelowFields: true,
            Icon: "notebook",
            IconLayout: "notebook icon with binding marks along its left edge and tabs on its right",
            NotebookBindingMarksLeftEdge: true,
            NotebookTabsRightEdge: true,
            AgentMemorySectionLabel: "Available agent memory",
            TaskRecordsSectionLabel: "This task's records",
            SeparateSectionsBelowForm: true,
            memoryCards,
            taskCards,
            ExistingTaskOnlyRecordsNotRetroactivelyAgentMemory: true,
            MemorySeparateFromDreamingAndModelTraining: true,
            RetrievalViaAuthorisedGmpAndGuardianAdmission: true,
            SameIdentityAloneDoesNotWidenAccess: true,
            context.LastSaveSucceeded,
            context.LastPersistentSaveSucceeded,
            context.LastSavedScope,
            context.LastSavedCardId,
            DraftAvailable: !string.IsNullOrWhiteSpace(context.DraftMistake) ||
                            !string.IsNullOrWhiteSpace(context.DraftLesson),
            context.DraftMistake,
            context.DraftCorrection,
            context.DraftLesson,
            context.LastTaskOnlyFallbackSaved,
            context.LastTaskOnlyFallbackLabel,
            context.Message,
            DateTimeOffset.UtcNow);
    }

    private async Task AuditAsync(string action, RequestContext ctx, string taskId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(taskId, ctx.Principal.PrincipalId, "development.self-reflection"),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class SelfReflectionStore
    {
        public Dictionary<string, StoredReflectionContext> Contexts { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<StoredReflectionCard>> AgentMemory { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredReflectionContext
    {
        public string TaskId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string AgentIdentity { get; set; } = string.Empty;
        public string SaveDestination { get; set; } = "Agent memory";
        public bool TemporaryConversation { get; set; }
        public bool AgentMemoryAvailable { get; set; } = true;
        public bool MemoryReadOnly { get; set; }
        public string DraftMistake { get; set; } = string.Empty;
        public string DraftCorrection { get; set; } = string.Empty;
        public string DraftLesson { get; set; } = string.Empty;
        public bool LastSaveSucceeded { get; set; }
        public bool LastPersistentSaveSucceeded { get; set; }
        public string LastSavedScope { get; set; } = string.Empty;
        public string LastSavedCardId { get; set; } = string.Empty;
        public bool LastTaskOnlyFallbackSaved { get; set; }
        public string LastTaskOnlyFallbackLabel { get; set; } = string.Empty;
        public List<StoredReflectionCard> TaskRecords { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredReflectionCard
    {
        public string RecordId { get; set; } = string.Empty;
        public string Mistake { get; set; } = string.Empty;
        public string Correction { get; set; } = string.Empty;
        public string Lesson { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string AgentIdentity { get; set; } = string.Empty;
        public string OriginatingTask { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
