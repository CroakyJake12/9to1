using Xunit;

namespace Haven.Application.Tests;

// s4.C.a.ii.6.d-f authoring seam: the Spaces collaborative procedure graph
// converts to the durable Dulche procedure.py graph format (execute/review
// nodes, profile keys, typed dependencies + handoff inputs) with roster and
// assignment validation mirroring the executing supervisor's preflight.
public sealed class ProcedureAuthoringTests
{
    private static CollaborativeParticipant Participant(
        string id, string role, string? modelId) =>
        CollaborativeParticipant.Create(id, id, role, "instructions", "scope-" + id, modelId: modelId);

    private static CollaborativeConversation Team(params CollaborativeParticipant[] participants) =>
        new("team-authoring", participants);

    [Fact]
    public void Converts_steps_in_topological_order_with_review_kind_and_handoff_inputs()
    {
        var collaboration = Team(
            Participant("lead", "Coordinator", "qwen4"),
            Participant("dev", "Worker", "work:fast"),
            Participant("rev", "Review", "reviewer"));
        collaboration.AssignTask("t-plan", "lead", CollaborativeConversation.UserAuthorId, "Plan the change");
        collaboration.AssignTask("t-code", "dev", CollaborativeConversation.UserAuthorId, "Implement it");
        collaboration.AssignTask("t-check", "rev", CollaborativeConversation.UserAuthorId, "Review it");
        var graph = new CollaborativeProcedureGraph([
            new("check", "t-check", "rev", "Review the implementation", ["code"]),
            new("plan", "t-plan", "lead", "Plan the change"),
            new("code", "t-code", "dev", "Implement it", ["plan"]),
        ]);

        var export = ProcedureAuthoring.ToProcedureGraph(graph, collaboration);

        Assert.True(export.IsValid, string.Join(" | ", export.Errors));
        Assert.Equal(["plan", "code", "check"], export.Nodes.Select(node => node.Id).ToArray());
        Assert.Equal(["execute", "execute", "review"], export.Nodes.Select(node => node.Kind).ToArray());
        Assert.Equal("qwen4:current", export.Nodes[0].ProfileKey);
        Assert.Equal("work:fast", export.Nodes[1].ProfileKey);
        Assert.Equal(["plan"], export.Nodes[1].DependsOn);
        Assert.Equal(["plan"], export.Nodes[1].InputsFrom);
        Assert.Equal(["code"], export.Nodes[2].InputsFrom);
        Assert.Contains("Complete assignment 't-code': Implement it", export.Nodes[1].Acceptance);
        Assert.Equal(new ProcedureProfileExport("work", "fast"), export.Profiles["work:fast"]);
        Assert.Equal(new ProcedureProfileExport("qwen4", "current"), export.Profiles["qwen4:current"]);
        Assert.All(export.Nodes, node =>
        {
            Assert.False(string.IsNullOrWhiteSpace(node.Instruction));
            Assert.False(string.IsNullOrWhiteSpace(node.Acceptance));
            Assert.Contains(':', node.ProfileKey);
        });
    }

    [Fact]
    public void Missing_assignment_and_missing_model_binding_are_reported_not_substituted()
    {
        var collaboration = Team(
            Participant("dev", "Worker", "work"),
            Participant("quiet", "Worker", null));
        collaboration.AssignTask("t-code", "dev", CollaborativeConversation.UserAuthorId, "Implement it");
        collaboration.AssignTask("t-quiet", "quiet", CollaborativeConversation.UserAuthorId, "Quiet step");
        var graph = new CollaborativeProcedureGraph([
            new("code", "t-code", "dev", "Implement it"),
            new("ghost", "t-ghost", "dev", "Ghost step"),
            new("quiet", "t-quiet", "quiet", "Quiet step"),
        ]);

        var export = ProcedureAuthoring.ToProcedureGraph(graph, collaboration);

        Assert.False(export.IsValid);
        Assert.Equal(["code"], export.Nodes.Select(node => node.Id).ToArray());
        Assert.Contains(export.Errors, error => error.Contains("t-ghost"));
        Assert.Contains(export.Errors, error => error.Contains("no such assignment"));
        Assert.Contains(export.Errors, error => error.Contains("no model binding"));
    }

    [Fact]
    public void Role_binding_supplies_profile_key_when_participant_has_no_model()
    {
        var collaboration = Team(Participant("dev", "Worker", null));
        collaboration.AssignTask("t-code", "dev", CollaborativeConversation.UserAuthorId, "Implement it");
        var graph = new CollaborativeProcedureGraph([new("code", "t-code", "dev", "Implement it")]);

        var export = ProcedureAuthoring.ToProcedureGraph(graph, collaboration,
            new Dictionary<string, string> { ["Worker"] = "alt:main" });

        Assert.True(export.IsValid, string.Join(" | ", export.Errors));
        Assert.Equal("alt:main", Assert.Single(export.Nodes).ProfileKey);
        Assert.Equal(new ProcedureProfileExport("alt", "main"), export.Profiles["alt:main"]);
    }

    [Fact]
    public void Cyclic_graph_reports_topological_error_and_exports_nothing()
    {
        var collaboration = Team(Participant("dev", "Worker", "work"));
        collaboration.AssignTask("t-a", "dev", CollaborativeConversation.UserAuthorId, "A");
        collaboration.AssignTask("t-b", "dev", CollaborativeConversation.UserAuthorId, "B");
        var graph = new CollaborativeProcedureGraph([
            new("a", "t-a", "dev", "A", ["b"]),
            new("b", "t-b", "dev", "B", ["a"]),
        ]);

        var export = ProcedureAuthoring.ToProcedureGraph(graph, collaboration);

        Assert.False(export.IsValid);
        Assert.Empty(export.Nodes);
        Assert.Contains(export.Errors, error => error.Contains("cyclic"));
    }
}
