using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Dev.Autonomous;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using HomePermissionRisk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Services;

/// <summary>The drawer has the same actor, registry, permission owner and MCP
/// tool runtime as the host. A method selected here receives no lasting grant.</summary>
internal sealed class DesktopConnectors(IServiceProvider services, HomeNativeWindowsComposition home,
    AuthenticatedResourceActor owner, Window window, CancellationToken lifetime)
{
    private const string Invoke = "home.connector.invoke";
    internal sealed class Policy : IHomeActionPolicySource
    {
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
            appId == "home" && actionId == Invoke
                ? new(HomePermissionRisk.High, true, false, RequiresPerActionApproval: true) : null;
    }

    internal ExternalConnectionRegistryService Registry => services.GetRequiredService<ExternalConnectionRegistryService>();
    internal AuthenticatedResourceActor Owner => owner;
    internal CancellationToken Lifetime => lifetime;
    private IExternalConnectionRepository Repository => services.GetRequiredService<IExternalConnectionRepository>();

    private async Task DemandAsync(ExternalConnection item, CancellationToken token)
    {
        lifetime.ThrowIfCancellationRequested();
        if (await home.Profiles.GetCurrentAsync(token) != owner || !item.IsEnabled ||
            item.State != ExternalConnectionState.Ready || await Repository.GetAsync(item.Id, token) != item ||
            !ConnectorCatalogue.Check(item, owner.ProfileId).IsLocal &&
            services.GetRequiredService<IPrivacyPreferenceStore>().Current.LocalOnlyMode)
            throw new UnauthorizedAccessException();
    }

    private sealed class OneTool(DesktopConnectors host, ExternalConnection selected, string tool, string input)
        : IMcpInvocationAuthorizer
    {
        private int _used;
        public async ValueTask<bool> AuthorizeAsync(ExternalConnection connection, string name, JsonElement arguments,
            CancellationToken token)
        {
            if (Interlocked.Exchange(ref _used, 1) != 0 || selected != connection || name != tool ||
                arguments.GetRawText() != input) return false;
            await host.DemandAsync(connection, token);
            return true;
        }
    }

    internal async Task<string> RunAsync(ExternalConnection item, string tool, string json, CancellationToken token)
    {
        await DemandAsync(item, token);
        if (!ConnectorCatalogue.ToolSelected(item, tool, item.CapabilitySnapshotVersion ?? "") ||
            json.Length > 4096 || DeveloperWorkforceRedaction.ContainsSecret(json))
            throw new InvalidDataException("Choose an enabled tool and enter arguments without credentials.");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Enter a JSON object with the fields shown above.");
        var arguments = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var field in document.RootElement.EnumerateObject())
            if (!arguments.TryAdd(field.Name, field.Value.Clone()))
                throw new InvalidDataException("Use each argument name once.");
        var input = JsonSerializer.Serialize(arguments);
        var scope = ExternalConnectionNaming.CapabilityKey(item.Id);
        if (services.GetRequiredService<IPermissionDecisionEngine>().Evaluate(scope, McpToolRuntime.RiskClassFor(tool),
                true, "Run the selected connector tool.").Kind == PermissionDecisionKind.Denied)
            throw new UnauthorizedAccessException();
        var approvals = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        if (!approvals.IsBoundToOriginalComposition(home)) throw new UnauthorizedAccessException();
        var endpoint = JsonSerializer.Deserialize<McpConnectionConfiguration>(item.ConfigurationJson)!.Endpoint;
        var digest = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { item.Id, item.UpdatedAt, endpoint, item.CapabilitySnapshotVersion, tool, input }))).ToLowerInvariant();
        var target = new HomeObjectReference("home.connector", digest);
        var caller = new HomePermissionCallerIdentity(owner.ActorId, owner.ActorId, owner.ProfileId, owner.AuthenticationRevision, true);
        var preview = $"Send the reviewed input to {item.Name}?\n{endpoint}\n{tool}\n" +
            $"This tool can access or change external data. Approval covers this call only.\nReview ID {digest[..12]}";
        var decision = await home.Permissions.AuthorizeAsync(new(null, caller, "connector-" + Guid.NewGuid().ToString("N"),
            new("home", Invoke, [target]), new(["home.connector"], 1, [target], false, preview, null, digest)), token);
        if (decision.State != HomePermissionRequestState.PendingApproval)
            return decision.Code switch
            {
                "HOME_CALLER_BLOCKED" => "Home blocked this caller. Check permissions before retrying.",
                "HOME_ACTION_NOT_REGISTERED" => "This window cannot review connector calls. No tool was run.",
                _ => "Home did not approve a review. No tool was run."
            };
        await approvals.PresentInlineOriginalAsync(window, decision.RequestId, token);
        var request = await home.Permissions.ReadRequestObservationAsync(decision.RequestId, token);
        if (request is not { State: HomePermissionRequestState.Approved, AppliedGrantId: null,
                Policy: { Risk: HomePermissionRisk.High, RequiresPerActionApproval: true } } ||
            request.Caller != caller || request.Scope.ActionName != Invoke || request.Scope.TargetAppId != "home" ||
            request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 || request.Scope.Objects[0] != target ||
            request.Impact.ArgumentsDigest != digest) return "Declined. No tool was called.";
        await DemandAsync(item, token);
        if (!(await home.Permissions.BeginExecutionAsync(decision.RequestId, token)).IsAllowed)
            throw new UnauthorizedAccessException();
        var state = HomePermissionRequestState.Failed;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var ct = deadline.Token;
            ActiveCapability[] selected = [new(scope, item.Name, "plug", "", "connection.mcp", "haven.connections")];
            var runtime = new McpToolRuntime(Repository, services.GetRequiredService<IMcpConnectionClient>(),
                new OneTool(this, item, tool, input));
            var definitions = await runtime.GetDefinitionsAsync(selected, ct);
            var name = McpToolRuntime.LocalToolName(item.Id, tool);
            if (definitions.Count(d => d.Name == name) != 1)
                return "The tool or its schema changed. Reconnect and review its current definition.";
            // The one-call authorizer above is bound to the approved arguments
            // and revision. No global permission mode or scope is changed.
            var response = await runtime.ExecuteAsync(new OllamaToolCall(name, arguments), selected, PermissionMode.FullAccess, ct);
            await DemandAsync(item, ct);
            if (!response.Activity.Succeeded) return "This call failed. Check the arguments and service access before retrying.";
            state = HomePermissionRequestState.Succeeded;
            using var output = JsonDocument.Parse(response.Output);
            var value = output.RootElement.GetProperty("text").GetString() ?? "";
            if (DeveloperWorkforceRedaction.ContainsSecret(value)) return "The response may contain credentials. Output hidden.";
            if (item.PresetKey == "learn" && tool == "microsoft_docs_search")
            {
                if (output.RootElement.TryGetProperty("structured", out var structured) &&
                    structured.ValueKind == JsonValueKind.Object && structured.TryGetProperty("results", out _))
                    return structured.GetRawText();
                return value;
            }
            return value.Length == 0 ? "The tool returned no text." : value.Length > 6000 ? value[..6000] + "…" : value;
        }
        catch (OperationCanceledException) { state = HomePermissionRequestState.Cancelled; throw; }
        finally
        {
            var ack = await home.Permissions.RecordExecutionAsync(decision.RequestId, new(state, "CONNECTOR_" + state,
                "One reviewed connector request.", state == HomePermissionRequestState.Succeeded ? [target] : []),
                CancellationToken.None);
            if (!ack.Succeeded) throw new InvalidDataException("Check Home activity before retrying this request.");
        }
    }
}
