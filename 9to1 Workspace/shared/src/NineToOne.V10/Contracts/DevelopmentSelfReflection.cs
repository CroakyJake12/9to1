namespace NineToOne.V10.Contracts;

/// <summary>Canonical Self-Reflection for ordinary owner-authorised task
/// lifecycle. Records mistake, correction and reusable lesson with time, agent
/// identity and originating task. Agent memory is permitted persistent memory
/// for later applicable work; task-only records never claim future retention
/// and are not retroactively presented as agent memory. Temporary
/// conversations, unavailable or read-only memory cannot produce a persistent
/// save; the draft remains and a task-only record is labelled accordingly.
/// Lessons are retrieved only through authorised GMP/Guardian admission and
/// remain separate from Dreaming and model-parameter training.</summary>
public sealed record SelfReflectionOpenRequest(
    string TaskId,
    string AgentIdentity,
    string SaveDestination = "Agent memory",
    bool TemporaryConversation = false,
    bool AgentMemoryAvailable = true,
    bool MemoryReadOnly = false);

public sealed record SelfReflectionSaveRequest(
    string TaskId,
    string AgentIdentity,
    string SaveDestination,
    string Mistake,
    string Correction,
    string Lesson);

public sealed record SelfReflectionCardView(
    string RecordId,
    string Mistake,
    string Correction,
    string Lesson,
    bool MistakeAsHeading,
    bool CorrectionBeneathMistake,
    bool LessonInHeavierText,
    string Scope,
    bool AgentMemoryRetained,
    DateTimeOffset Time,
    string OriginatingTask,
    string SourceTaskProvenance,
    bool ScopeTimeOriginatingTaskBelow,
    string AgentIdentity,
    bool ExistingTaskOnlyRecordNotAgentMemory);

public sealed record SelfReflectionDetailView(
    string TaskId,
    string PrincipalId,
    string AgentIdentity,
    IReadOnlyList<string> AgentIdentityOptions,
    string SaveDestination,
    IReadOnlyList<string> SaveDestinationOptions,
    string StatusRow,
    bool StatusRowNamesSelectedDestination,
    bool PersistentMemoryAvailable,
    bool TemporaryConversation,
    bool AgentMemoryAvailable,
    bool MemoryReadOnly,
    string SubmitButtonLabel,
    bool SubmitRequiresMistakeAndLesson,
    string MistakeLabel,
    string CorrectionLabel,
    string LessonForFutureWorkLabel,
    bool FieldsStackedVertically,
    bool FieldsLabelledMultiline,
    bool SubmitBelowFields,
    string Icon,
    string IconLayout,
    bool NotebookBindingMarksLeftEdge,
    bool NotebookTabsRightEdge,
    string AgentMemorySectionLabel,
    string TaskRecordsSectionLabel,
    bool SeparateSectionsBelowForm,
    IReadOnlyList<SelfReflectionCardView> AgentMemoryRecords,
    IReadOnlyList<SelfReflectionCardView> TaskRecords,
    bool ExistingTaskOnlyRecordsNotRetroactivelyAgentMemory,
    bool MemorySeparateFromDreamingAndModelTraining,
    bool RetrievalViaAuthorisedGmpAndGuardianAdmission,
    bool SameIdentityAloneDoesNotWidenAccess,
    bool LastSaveSucceeded,
    bool LastPersistentSaveSucceeded,
    string LastSavedScope,
    string LastSavedCardId,
    bool DraftAvailable,
    string DraftMistake,
    string DraftCorrection,
    string DraftLesson,
    bool TaskOnlyFallbackSaved,
    string TaskOnlyFallbackLabel,
    string Message,
    DateTimeOffset At);

public sealed record SelfReflectionLessonsView(
    string AgentIdentity,
    IReadOnlyList<SelfReflectionCardView> Lessons,
    bool UsesAuthorisedGmpAndGuardianAdmission,
    bool SameIdentityAloneDoesNotWidenAccess,
    bool MemorySeparateFromDreamingAndModelTraining,
    bool IncludesSourceTaskProvenance,
    string Message,
    DateTimeOffset At);

public interface IDevelopmentSelfReflectionService
{
    Task<SelfReflectionDetailView> OpenAsync(SelfReflectionOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SelfReflectionDetailView> SaveAsync(SelfReflectionSaveRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<SelfReflectionLessonsView> RetainedLessonsAsync(string agentIdentity, RequestContext ctx,
        CancellationToken ct = default);
}
