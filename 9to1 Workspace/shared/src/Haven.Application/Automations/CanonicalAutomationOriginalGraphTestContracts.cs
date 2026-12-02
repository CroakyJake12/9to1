using Haven.Core;

namespace Haven.Application.Automations;

/// <summary>One privately issued simulation of the exact local draft. This is
/// neither an AutomationRun nor permission to save, activate or dispatch effects.</summary>
public interface ICanonicalAutomationOriginalGraphTestObservation
{
    ICanonicalAutomationOriginalGraphEditSession OriginalSession { get; }
    AuthenticatedResourceActor Actor { get; }
    Guid AutomationId { get; }
    Guid GraphId { get; }
    long SavedDraftRevision { get; }
    long LocalRevision { get; }
    string SourceDigest { get; }
    AutomationGraphRunResult Result { get; }
}

/// <summary>Read-only simulation through the original saved-graph owner. The
/// owner supplies its compiled schema/bindings and revalidates the same Home
/// and SQL observations; caller JSON and copied sessions supply no authority.</summary>
public interface ICanonicalAutomationOriginalGraphTestSource : ICanonicalAutomationOriginalGraphEditSource
{
    Task<ICanonicalAutomationOriginalGraphTestObservation> TestOriginalGraphDraftWithinSourceAsync(
        ICanonicalAutomationOriginalGraphEditSession sameSession, long expectedLocalRevision,
        Action<Action> scope, Action<Task> retain, CancellationToken token);
    bool IsIssuedOriginalGraphTestObservation(ICanonicalAutomationOriginalGraphTestObservation sameObservation);
    Task RevalidateOriginalGraphTestWithinSourceAsync(ICanonicalAutomationOriginalGraphTestObservation sameObservation,
        Action<Action> scope, Action<Task> retain, CancellationToken token);
}
