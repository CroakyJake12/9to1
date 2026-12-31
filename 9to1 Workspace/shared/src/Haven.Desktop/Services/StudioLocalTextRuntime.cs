#if !ANDROID
using System.Diagnostics;
using System.Text.Json;
using HavenOS.AIStudio;

namespace Haven.Desktop.Services;

/// <summary>Text-only subset of the shared harness contract. A project
/// requiring other dependencies cannot silently run as a different project.</summary>
internal sealed class StudioLocalTextRuntime(SelectedLocalText text) : IStudioRuntimeAdapter
{
    public string RunScope => "Use the selected local model for the instructions and input only. " +
        "Tools, files, persistent memory and remote models are excluded.";

    public Task<StudioResult<StudioRun>> RunHarnessAsync(StudioProject project, string input,
        string? runProfileId, CancellationToken token)
    {
        if (project.ProjectType != StudioProjectType.Harness || project.IsDeleted || project.Version < 1 ||
            project.OwnerScope != "user" || project.Dependencies is not { Count: 0 } ||
            project.PermissionMetadata is not { Count: 0 } || project.ProjectFiles is { Count: > 0 } ||
            runProfileId is not null || project.ReadDefinition<HarnessDefinition>() is not
            {
                ModelPolicy: "universal-default", ToolIds.Count: 0, PersistentAgentIds.Count: 0,
                SubagentRoles.Count: 0, SkillIds.Count: 0, PluginIds.Count: 0, McpCapabilityIds.Count: 0,
                ContextReferences.Count: 0, RunProfileId: null, RequireApprovalForExternalEffects: true,
                MaxSteps: > 0, MaxSubagents: 0
            } definition || !EmptyObject(definition.GraphJson) || !EmptyObject(definition.OutputSchemaJson))
            return Unsupported();
        return RunAsync(project.ProjectId.ToString("D"), project.Version, definition.Prompt, input, token);
    }

    public Task<StudioResult<StudioRun>> RunPlaygroundAsync(PlaygroundConfiguration config, string input,
        CancellationToken token) =>
        config is { ModelId: null, AgentId: null, SkillIds.Count: 0, PluginIds.Count: 0,
            ContextReferences.Count: 0, RunProfileId: null }
            ? RunAsync("playground", null, config.Instructions, input, token) : Unsupported();

    public Task<StudioResult<InstallReceipt>> InstallToolAsync(StudioProject project, CancellationToken token) =>
        new UnavailableStudioRuntimeAdapter().InstallToolAsync(project, token);

    private static bool EmptyObject(string json)
    {
        using var value = JsonDocument.Parse(json);
        return value.RootElement.ValueKind == JsonValueKind.Object && !value.RootElement.EnumerateObject().Any();
    }

    private static Task<StudioResult<StudioRun>> Unsupported() =>
        Task.FromResult(StudioResult<StudioRun>.Failure("CapabilityUnavailable",
            "This definition needs more than a local text response. Review its model, dependencies, graph and permissions."));

    private async Task<StudioResult<StudioRun>> RunAsync(string target, int? version, string instructions, string input,
        CancellationToken token)
    {
        var selected = await text.ResolveAsync(token).ConfigureAwait(false);
        if (selected is null)
            return StudioResult<StudioRun>.Failure("LocalModelRequired",
                "Choose an available local model in the top bar, then try again.", retryable: true);
        var started = Stopwatch.GetTimestamp();
        var reply = await text.CompleteAsync(selected, instructions, input, token).ConfigureAwait(false);
        if (reply is null)
            return StudioResult<StudioRun>.Failure("IncompleteRun",
                "The selected model did not finish on the original profile. Review the selection and try again.", retryable: true);
        var context = JsonSerializer.Serialize(new { selected.RouteRevision, reply.Reasoning, local = true });
        var activity = JsonSerializer.Serialize(new { operation = "text", completed = true });
        var permissions = JsonSerializer.Serialize(new { tools = false, persistentMemory = false, remote = false });
        return StudioResult<StudioRun>.Success(new(Guid.NewGuid(), target, "Completed", reply.Text,
            reply.Model.ModelId, reply.Model.ProviderId, context, activity, "[]", permissions, null, null,
            Stopwatch.GetElapsedTime(started), null, null, version, null)
        {
            ModelLabel = selected.DisplayName
        });
    }
}
#endif
