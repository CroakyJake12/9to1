using System.Text.Json;
using Haven.Application;
using Haven.Core;
using NineToOne.Cui.AI;

namespace HavenOS.Home.Core;

public sealed partial class HomeAppAiServices
{
    // One-use, data-only requests on the existing app turn. Arguments can
    // never supply identifiers, paths, provider settings or an approval.
    public sealed class AssistantBuildTurn(bool patchChecked, bool buildChecked, EffortLevel effort)
    {
        internal EffortLevel Effort => effort;
        public IReadOnlyList<OllamaToolCall> Calls { get; private set; } = [];

        internal IReadOnlyList<OllamaToolDefinition> Definitions
        {
            get
            {
                var tools = new List<OllamaToolDefinition>();
                if (!patchChecked) tools.Add(new("check_patch", "Verify the selected patch against its saved diff and return the changed file count.", new Dictionary<string, object>(), []));
                if (!buildChecked) tools.Add(new("check_publish", "Verify this patch's guarded desktop publish receipt and output files.", new Dictionary<string, object>(), []));
                if (patchChecked && buildChecked)
                    tools.Add(new("suggest_follow_up", "Return the evidence and a concrete proposed Build task for the person to review.",
                        new Dictionary<string, object>(), ["report", "brief"], JsonSerializer.SerializeToElement(new
                        {
                            type = "object", additionalProperties = false, required = new[] { "report", "brief" },
                            properties = new { report = new { type = "string" }, brief = new { type = "string" } }
                        })));
                return tools;
            }
        }

        internal void Receive(OllamaToolResponse response)
        {
            var tools = Definitions;
            var calls = response.ToolCalls;
            if (calls.Count < 1 || calls.Count > tools.Count ||
                calls.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != calls.Count ||
                calls.Any(call => !tools.Any(tool => tool.Name == call.Name) ||
                    (call.Name == "suggest_follow_up" ? call.Arguments.Count != 2 ||
                     !call.Arguments.TryGetValue("report", out var report) || report.ValueKind != JsonValueKind.String ||
                     !call.Arguments.TryGetValue("brief", out var brief) || brief.ValueKind != JsonValueKind.String
                     : call.Arguments.Count != 0)))
                throw new InvalidDataException("The model did not make the requested tool calls.");
            Calls = Array.AsReadOnly(calls.ToArray());
        }
    }

    public FloatingAiBarState CreateAssistantBuildTurn(IAppAiContext context, IAppAiActions actions,
        AppAiModelOption option, string modelName, string reviewedPrompt, Func<CancellationToken, Task<IDisposable>> admit,
        AssistantBuildTurn inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var client = new ReviewedTurn(_providers, option, modelName, reviewedPrompt, admit, 1280, inspection: inspection);
        return new(new AppAiCoordinator(new RegisteringContext(this, context, actions), actions, this,
            client, this, null, this, client, _invocations));
    }
}
