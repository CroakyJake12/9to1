using System.Text.Json;
using System.Text.Json.Nodes;
using Haven.Application;

namespace Haven.Infrastructure;

public sealed partial class WorkspaceToolService
{
    // Not a READ grant or a substitute for validating the original stage, Files mapping and root.
    internal static void DemandFirstPublishedGitSuccessor(JsonElement originalEnvelope, JsonElement ordinaryEnvelope,
        DeveloperRootPublication marker)
    {
        static void Demand(bool condition)
        {
            if (!condition) throw new UnauthorizedAccessException("The saved metadata is not the first Git connection for this published project.");
        }
        Demand(originalEnvelope.GetProperty("schemaVersion").GetInt32() == 1 &&
            ordinaryEnvelope.GetProperty("schemaVersion").GetInt32() == 1 &&
            originalEnvelope.GetProperty("setupId").GetGuid() == marker.SetupId);
        var before = originalEnvelope.GetProperty("workspace");
        var after = ordinaryEnvelope.GetProperty("workspace");
        Demand(before.GetProperty("workspaceId").GetGuid() == marker.WorkspaceId &&
            after.GetProperty("workspaceId").GetGuid() == marker.WorkspaceId);
        Demand(before.GetProperty("revision").GetInt64() == 1 && after.GetProperty("revision").GetInt64() == 2);
        var oldProject = before.GetProperty("projects").EnumerateArray().Single();
        var nextProject = after.GetProperty("projects").EnumerateArray().Single();
        Demand(oldProject.GetProperty("projectId").GetGuid() == marker.ProjectId &&
            nextProject.GetProperty("projectId").GetGuid() == marker.ProjectId &&
            oldProject.GetProperty("revision").GetInt64() == 1 && nextProject.GetProperty("revision").GetInt64() == 2);
        var root = before.GetProperty("roots").EnumerateArray().Single();
        Demand(root.GetProperty("rootId").GetGuid() == marker.RootId &&
            root.GetProperty("environmentId").GetString() == "local" &&
            root.GetProperty("location").GetString() == marker.CanonicalRoot &&
            oldProject.GetProperty("rootIds").EnumerateArray().Single().GetGuid() == marker.RootId);
        Demand(before.GetProperty("sourceControlBindings").GetArrayLength() == 0 &&
            after.GetProperty("sourceControlBindings").GetArrayLength() == 1);
        var binding = after.GetProperty("sourceControlBindings")[0];
        Demand(binding.EnumerateObject().Count() == 4 &&
            binding.GetProperty("providerId").GetString() == "git" &&
            binding.GetProperty("rootId").GetGuid() == marker.RootId &&
            binding.GetProperty("bindingId").GetString() == "native-git-root:" + marker.RootId.ToString("N") &&
            binding.GetProperty("canonicalRepositoryId").GetString() is { Length: 75 } id &&
            id.StartsWith("native-git:", StringComparison.Ordinal) &&
            id["native-git:".Length..].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'));
        Demand(after.GetProperty("modifiedAt").TryGetDateTimeOffset(out _));
        var projected = JsonNode.Parse(after.GetRawText())!.AsObject();
        projected["sourceControlBindings"] = new JsonArray();
        projected["modifiedAt"] = JsonNode.Parse(before.GetProperty("modifiedAt").GetRawText());
        projected["revision"] = 1;
        projected["projects"]![0]!["revision"] = 1;
        Demand(JsonNode.DeepEquals(projected, JsonNode.Parse(before.GetRawText())));
    }
}
