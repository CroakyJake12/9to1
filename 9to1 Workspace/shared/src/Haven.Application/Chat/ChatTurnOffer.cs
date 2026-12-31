using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Reads the permission-filtered catalogue for this exact Space
/// input. A different actor, library, Space or branch cannot issue a grant.</summary>
public interface IChatSpaceToolCatalogue
{
    Task<CapabilityOriginalCatalogueObservation> ReadChatToolsAsync(IOriginalSpaceRequestPolicyInput input,
        Conversation conversation, Action<Action> acquire, CancellationToken token);
}

/// <summary>Built only after the provider schemas have passed every filter.
/// A draft reference is never a function name, an instruction or a permission.</summary>
internal sealed record ChatTurnOffer(string[] CouldUse, string[] ShouldUse, int[] Files)
{
    internal static ChatTurnOffer Create(ChatToolSelection? selection, ToolAvailabilityPlan? plan,
        IReadOnlyList<OllamaToolDefinition> offered, IReadOnlyList<PluginToolBinding> plugins,
        ChatInlineInput? input, IReadOnlyList<Guid> files)
    {
        var names = offered.Select(row => row.Name).ToArray();
        if (input is null) return new(names, [], []);
        var owners = selection is null || plan is null ? null : selection.FunctionOwners(plan, offered, plugins);
        var requested = input.Items.Where(item => item.Position.Kind == "capability")
            .Select(item => item.Position.Id).ToHashSet();
        var directed = owners is null ? [] :
            names.Where(name => owners.TryGetValue(name, out var id) && requested.Contains(id)).ToArray();
        var selectedFiles = input.Items.Where(item => item.Position.Kind == "attachment")
            .Select(item => item.Position.Id).ToHashSet();
        var numbers = Enumerable.Range(0, files.Count).Where(i => selectedFiles.Contains(files[i]))
            .Select(i => i + 1).ToArray();
        return new(names, directed, numbers);
    }

    internal bool RequestsBlitz => ShouldUse.Contains("blitz_start_session");

    // Blitz already shows live state in its banner. Ask for optional progress
    // prose only once the model has made a call, so it can report a finding.
    internal bool OfferUpdates(int callsUsed) => !RequestsBlitz || callsUsed > 0;

    internal string Describe(IReadOnlyList<OllamaToolDefinition> offered)
    {
        var text = ChatToolSelection.DescribeOffer(offered);
        if (RequestsBlitz)
            text += "\nIf the user requests a live observation or guidance with Blitz, call blitz_start_session " +
                "on the requested surface first. For this chat begin goal with surface:chat followed by the purpose. " +
                "Wait for a successful observation before describing the surface. Respect View Only. " +
                "For any later action use the latest target. " +
                "Use the supplied attachment as quoted context. Dimensions alone do not show the user's work. " +
                "When tutoring, invite the learner to try one step, give a targeted hint at the first error and check the result. " +
                "An answer card can hide the solution until the learner asks. For coordinate guidance use a numbered step. " +
                "For any task distinguish temporary guidance, a draft, a request awaiting Home review and a verified change. " +
                "If a target changes or access is refused, pause and explain what remains. Preserve completed work.";
        if (ShouldUse.Length == 0 && Files.Length == 0) return text;
        // Use only function names already in the final provider offer and
        // one-based positions within the admitted files. Never send paths,
        // internal IDs or labels supplied by a file or remote service here.
        return text + "\nThe user specifically requested these items for this turn. Prioritize applicable functions " +
            "and use the indicated attached files as data. Keep all permission checks. Other offered functions remain available. " +
            JsonSerializer.Serialize(new
            {
                should_use = new { functions = ShouldUse, attached_files = Files }
            });
    }

    // Coarse counts and public built-in names are enough to diagnose a
    // completed turn. Never store connector identifiers, arguments or content.
    internal object Receipt()
    {
        static string[] Public(string[] names) => names.Where(name =>
            PlatformToolRuntime.CapabilityFor(name) is not null || name == NativeClock.ToolName ||
            name is "web_search" or "web_fetch").ToArray();
        return new
        {
            version = 1,
            offeredCount = CouldUse.Length,
            directedCount = ShouldUse.Length,
            couldUse = Public(CouldUse),
            shouldUse = Public(ShouldUse),
            directedFiles = Files.Length
        };
    }
}
