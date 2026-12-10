namespace Haven.Application;

/// <summary>One exported procedure node in the Dulche supervisor graph format
/// (eng/dulche/service/procedure.py): kind execute/review, a profile key
/// ("model:profile"), instruction + acceptance, typed dependencies and the
/// handoff inputs implied by those dependencies.</summary>
public sealed record ProcedureNodeExport(
    string Id,
    string Kind,
    string ProfileKey,
    string Instruction,
    string Acceptance,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> InputsFrom,
    string Role);

/// <summary>One exported model profile fact for the supervisor's admission registry.</summary>
public sealed record ProcedureProfileExport(string Model, string Profile);

/// <summary>Result of authoring conversion: exported nodes/profiles plus every
/// validation error found. When <see cref="Errors"/> is non-empty the export is
/// not admissible and must not be dispatched.</summary>
public sealed record ProcedureGraphExport(
    IReadOnlyDictionary<string, ProcedureProfileExport> Profiles,
    IReadOnlyList<ProcedureNodeExport> Nodes,
    IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Authoring bridge between the Spaces collaborative procedure graph
/// (<see cref="CollaborativeProcedureGraph"/> over coordinator assignments) and
/// the durable Dulche Implementation Procedure graph consumed by
/// procedure.py (s4.C.a.ii.6.d-f). This is the format seam a Plan-control
/// editor binds to: it reuses the existing graph validation
/// (<see cref="CollaborativeProcedureGraph.TopologicalOrder"/>), roster and
/// assignment existence checks, and participant model bindings; it invents no
/// scheduler, store or editor of its own. Conversion is all-or-nothing per
/// node: invalid steps are reported in <see cref="ProcedureGraphExport.Errors"/>
/// and omitted, never silently substituted.
/// </summary>
public static class ProcedureAuthoring
{
    public static ProcedureGraphExport ToProcedureGraph(
        CollaborativeProcedureGraph graph,
        CollaborativeConversation collaboration,
        IReadOnlyDictionary<string, string>? roleBindings = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(collaboration);
        var errors = new List<string>();
        IReadOnlyList<CollaborativeProcedureStep> ordered;
        try
        {
            ordered = graph.TopologicalOrder();
        }
        catch (ArgumentException error)
        {
            return new(new Dictionary<string, ProcedureProfileExport>(), [], [error.Message]);
        }

        var roster = collaboration.Participants.ToDictionary(
            participant => participant.ParticipantId, StringComparer.Ordinal);
        var profiles = new Dictionary<string, ProcedureProfileExport>(StringComparer.Ordinal);
        var nodes = new List<ProcedureNodeExport>();

        foreach (var step in ordered)
        {
            if (!roster.TryGetValue(step.ParticipantId, out var participant))
            {
                errors.Add($"Step '{step.StepId}' participant '{step.ParticipantId}' is not on the roster.");
                continue;
            }
            var assignment = collaboration.AssignmentsFor(step.ParticipantId)
                .FirstOrDefault(record => record.TaskId == step.TaskId);
            if (assignment is null)
            {
                errors.Add($"Step '{step.StepId}' names task '{step.TaskId}' for participant '{step.ParticipantId}', who has no such assignment.");
                continue;
            }
            var profileKey = ResolveProfileKey(step, participant, roleBindings, errors, profiles);
            if (profileKey is null) continue;
            var instruction = !string.IsNullOrWhiteSpace(step.Description)
                ? step.Description.Trim()
                : assignment.Description.Trim();
            if (instruction.Length == 0)
            {
                errors.Add($"Step '{step.StepId}' has no instruction text.");
                continue;
            }
            var dependsOn = (step.DependsOnStepIds ?? [])
                .Select(dep => dep.Trim()).Where(dep => dep.Length > 0).ToArray();
            nodes.Add(new(
                step.StepId.Trim(),
                string.Equals(participant.Role?.Trim(), "Review", StringComparison.OrdinalIgnoreCase)
                    ? "review" : "execute",
                profileKey,
                instruction,
                $"Complete assignment '{step.TaskId}': {assignment.Description.Trim()}",
                dependsOn,
                dependsOn,
                participant.Role ?? ""));
        }
        return new(profiles, nodes, errors);
    }

    private static string? ResolveProfileKey(
        CollaborativeProcedureStep step,
        CollaborativeParticipant participant,
        IReadOnlyDictionary<string, string>? roleBindings,
        List<string> errors,
        Dictionary<string, ProcedureProfileExport> profiles)
    {
        var raw = !string.IsNullOrWhiteSpace(participant.ModelId)
            ? participant.ModelId.Trim()
            : roleBindings is not null && !string.IsNullOrWhiteSpace(participant.Role)
                && roleBindings.TryGetValue(participant.Role.Trim(), out var bound) ? bound.Trim() : null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            errors.Add($"Step '{step.StepId}' participant '{step.ParticipantId}' has no model binding (ModelId or role binding).");
            return null;
        }
        var separator = raw.LastIndexOf(':');
        var (model, profile) = separator > 0 && separator < raw.Length - 1
            ? (raw[..separator], raw[(separator + 1)..])
            : (raw, "current");
        var key = $"{model}:{profile}";
        profiles[key] = new(model, profile);
        return key;
    }
}
