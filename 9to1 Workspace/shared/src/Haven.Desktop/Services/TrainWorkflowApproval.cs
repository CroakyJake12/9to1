using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Risk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Services;

/// <summary>Review the exact standalone recipe. Only Dulche can validate or run its executable.</summary>
internal sealed record TrainWorkflow(string Id, string Model, string Device, string Digest,
    string Program, int Seconds, int Memory, string Details, TrainFileReference? Source)
{
    internal static TrainWorkflow Inspect(JsonObject manifest, string sha, TrainFileReference? source = null)
    {
        static string Value(JsonNode? node, string key) =>
            node is JsonObject obj && obj[key] is JsonValue value && value.TryGetValue<string>(out var text) &&
            !string.IsNullOrWhiteSpace(text) && text.Length <= 4096 && !text.Any(char.IsControl)
                ? text : throw new InvalidDataException($"Check the workflow field ‘{key}’.");
        static int Limit(JsonNode limits, string key, int maximum) =>
            limits[key] is JsonValue number && number.TryGetValue<int>(out var n) && n > 0 && n <= maximum
                ? n : throw new InvalidDataException($"Check the workflow limit ‘{key}’.");
        static string PathOf(JsonNode? node, string key)
        {
            var path = Value(node, key);
            if (!Path.IsPathFullyQualified(path) || path.Split('/').Contains(".."))
                throw new InvalidDataException("The workflow requires absolute paths.");
            return path;
        }
        static string PinnedPath(JsonNode? record)
        {
            if (!TrainSetup.IsDigest(Value(record, "sha256")))
                throw new InvalidDataException("Pin each file with a SHA-256 digest.");
            return PathOf(record, "path");
        }
        if (Value(manifest, "schema") != "dulche-independent-workflow-v1" ||
            Value(manifest, "purpose") != "real_training" || Value(manifest, "worker_protocol") != "checkpoint-yield-v1" ||
            !TrainSetup.IsDigest(sha) || manifest["limits"] is not JsonObject limits)
            throw new InvalidDataException("Choose a Dulche training workflow with checkpoint support.");
        var id = Value(manifest, "id");
        var model = Value(manifest, "model");
        var device = Value(manifest, "device");
        if (!Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{0,62}$") || model.Length > 160 ||
            device != "cpu" && !(device.StartsWith("GPU-", StringComparison.Ordinal) && Guid.TryParseExact(device[4..], "D", out _)))
            throw new InvalidDataException("Check the workflow ID, model name and CPU or GPU selection.");
        var seconds = Limit(limits, "wall_seconds", 86400);
        var memory = Limit(limits, "ram_mib", 1048576);
        var program = PinnedPath(manifest["executable"]);
        var dataset = PinnedPath(manifest["dataset_manifest"]);
        var details = new List<string>
        {
            $"Worker   {program}", $"Working folder   {PathOf(manifest, "cwd")}",
            $"Dataset   {dataset}", $"Data folder   {PathOf(manifest, "dataset_root")}",
            $"Limits   {seconds:N0} s · {memory:N0} MiB RAM · {TrainJson.Text(limits, "vram_mib")} MiB VRAM",
            $"Workflow   {id}", $"SHA-256   {sha}"
        };
        if (manifest["arguments"] is { } args) details.Add("Arguments   " + args.ToJsonString());
        foreach (var input in TrainJson.Rows(manifest["inputs"])) details.Add("Input   " + PinnedPath(input));
        if (manifest["read_only_roots"] is { } roots) details.Add("Additional read access   " + roots.ToJsonString());
        var summary = string.Join("\n", details);
        if (summary.Length > 16384)
            throw new InvalidDataException("This workflow is too large for a complete in-app review.");
        return new(id, model, device, sha, program, seconds, memory, summary, source);
    }
}

internal sealed class TrainWorkflowApproval(HomeNativeWindowsComposition home, AuthenticatedResourceActor actor,
    HomeNativeApprovalWindowOwner approvals)
{
    private const string Register = "train.workflow.register", Start = "train.workflow.start", Resume = "train.workflow.resume";
    internal sealed class Policy : IHomeActionPolicySource
    {
        public HomePermissionActionPolicy? TryGet(string appId, string actionId) =>
            appId == "train" && actionId is Register or Start or Resume
                ? new(Risk.High, true, false, RequiresPerActionApproval: true) : null;
    }

    internal async Task RunAsync(Window window, TrainWorkflow workflow, string route, JsonObject body,
        Func<Task> dispatch, CancellationToken token)
    {
        var action = route switch
        {
            "workflows/register" => Register,
            "jobs" => Start,
            _ when Regex.IsMatch(route, "^jobs/[0-9a-f]{32}/resume$") => Resume,
            _ => throw new InvalidOperationException("Unknown training action.")
        };
        if (await home.Profiles.GetCurrentAsync(token) != actor) throw new UnauthorizedAccessException();
        var digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { route, body, workflow.Digest, workflow.Details })));
        var target = new HomeObjectReference("train.workflow", digest);
        var caller = new HomePermissionCallerIdentity(actor.ActorId, "Train", actor.ProfileId, actor.AuthenticationRevision, true);
        var description = action == Register ? "Read the declared files and save the workflow. No worker will start."
            : $"Run a trusted local program with access to its declared files. It can keep running when you close Train.\n" +
              $"{workflow.Memory:N0} MiB RAM · up to {workflow.Seconds:N0} s" +
              (action == Resume ? "\nCheckpoint " + TrainJson.Text(body, "checkpoint_sha256")[..12] : "");
        var preview = $"{workflow.Id} · {workflow.Device}\n{description}\nWorker {Path.GetFileName(workflow.Program)} · recipe {workflow.Digest[..12]}";
        var auth = await home.Permissions.AuthorizeAsync(new(null, caller, "train-" + Guid.NewGuid().ToString("N"),
            new("train", action, [target]), new(["train.workflow"], 1, [target], false, preview, null, digest)), token);
        if (auth.State != HomePermissionRequestState.PendingApproval)
            throw new UnauthorizedAccessException("Home could not open a one-time training review. No command was sent.");
        await approvals.PresentInlineOriginalAsync(window, auth.RequestId, token);
        var request = await home.Permissions.ReadRequestObservationAsync(auth.RequestId, token);
        if (request is not { State: HomePermissionRequestState.Approved, AppliedGrantId: null,
                Policy: { Risk: Risk.High, RequiresPerActionApproval: true } } ||
            request.Caller != caller || request.Scope.TargetAppId != "train" || request.Scope.ActionName != action ||
            request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 || request.Scope.Objects[0] != target ||
            request.Impact.ArgumentsDigest != digest || await home.Profiles.GetCurrentAsync(token) != actor ||
            !(await home.Permissions.BeginExecutionAsync(auth.RequestId, token)).IsAllowed)
            throw new UnauthorizedAccessException("Review closed. No training command was sent.");
        var state = HomePermissionRequestState.Failed;
        try
        {
            token.ThrowIfCancellationRequested();
            await dispatch();
            state = HomePermissionRequestState.Succeeded;
        }
        catch (OperationCanceledException) { state = HomePermissionRequestState.Cancelled; throw; }
        finally
        {
            var ack = await home.Permissions.RecordExecutionAsync(auth.RequestId, new(state, "TRAIN_" + state,
                state == HomePermissionRequestState.Succeeded ? "Dulche accepted the reviewed request." : "Command receipt unconfirmed.",
                state == HomePermissionRequestState.Succeeded ? [target] : []), CancellationToken.None);
            if (!ack.Succeeded) throw new IOException("Home could not record the receipt. Check saved runs before retrying.");
        }
    }
}
