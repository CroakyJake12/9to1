using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Training;

public sealed partial class TrainPage
{
    internal TrainWorkflowApproval? WorkflowApproval { get; init; }
    private TrainWorkflow? _reviewed;

    private void ShowWorkflow(TrainWorkflow? workflow)
    {
        if (_disposed) return;
        _reviewed = workflow;
        _bindings.Set("Train.Review", workflow is not null);
        _bindings.Set("Train.CanRegister", workflow?.Source is not null);
        _bindings.Set("Train.CanLaunch", workflow is { Source: null });
        Label("workflow-title", workflow is null ? "" : $"{workflow.Model} · {(workflow.Device == "cpu" ? "CPU" : workflow.Device)}");
        Label("workflow-review", workflow?.Details ?? "");
        UpdateActions();
    }

    private async Task ChooseWorkflowAsync(CancellationToken token)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanOpen)
            throw new InvalidOperationException("Enter the full path to the local workflow instead.");
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Dulche workflow", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Workflow JSON") { Patterns = ["*.json"] }]
        });
        try
        {
            if (files.Count != 1 || !_active) return;
            Input("manifest").Text = files[0].TryGetLocalPath() ??
                throw new InvalidDataException("Choose a local workflow file.");
            await InspectWorkflowAsync(token);
        }
        finally { foreach (var file in files) file.Dispose(); }
    }

    private async Task InspectWorkflowAsync(CancellationToken token)
    {
        ShowWorkflow(null);
        var path = Value("manifest");
        var (file, document) = await TrainFileReference.ReadJsonAsync(path, token);
        if (!_active || _page != "workflows" || Value("manifest") != path) return;
        ShowWorkflow(TrainWorkflow.Inspect(document, file.Sha256, file));
        Label("status", "Review the paths and limits. Registration checks the files without starting a run.");
    }

    private async Task<TrainWorkflow> RegisteredAsync(string id, string digest, CancellationToken token)
    {
        if (id.Length is < 1 or > 63 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || !TrainSetup.IsDigest(digest))
            throw new InvalidDataException("Select a registered workflow revision.");
        var record = await _session.GetAsync("workflows/" + id, token);
        if (record["manifest"] is not JsonObject manifest || TrainJson.Text(record, "digest") != digest ||
            TrainJson.Text(manifest, "id") != id)
            throw new InvalidDataException("The registered revision changed. Refresh the workflow list.");
        return TrainWorkflow.Inspect(manifest, digest);
    }

    private async Task InspectRegisteredAsync(CancellationToken token)
    {
        ShowWorkflow(null);
        var choice = Selected("direct-select") ?? throw new InvalidOperationException("Select a workflow to review.");
        var review = await RegisteredAsync(choice.Id, TrainJson.Text(choice.Record, "sha256"), token);
        if (!_active || _page != "workflows" || Selected("direct-select") != choice) return;
        ShowWorkflow(review);
        Label("status", "Dulche will check all files and available resources again at launch.");
    }

    private async Task ReviewCommandAsync(TrainWorkflow review, string route, JsonObject body, CancellationToken token,
        TrainPendingCommand? retry = null)
    {
        if (!_active || WorkflowApproval is null || TopLevel.GetTopLevel(this) is not Window window)
            throw new InvalidOperationException("Open Train in the original Home window to review this action.");
        var generation = _generation;
        await WorkflowApproval.RunAsync(window, review, route, body, async () =>
        {
            if (!Current(generation)) throw new InvalidOperationException("The training view changed. Review it again.");
            if (review.Source is null && await RegisteredAsync(review.Id, review.Digest, token) != review)
                throw new InvalidDataException("Workflow details changed. Review the new revision before starting.");
            var result = await _session.CommandAsync(route, body, token, retry);
            if (route == "workflows/register" && TrainJson.Text(result, "registered") != review.Id)
                throw new IOException("Dulche did not confirm this registration. Refresh the list.");
        }, token);
        if (!Current(generation)) return;
        if (route == "workflows/register")
        {
            ShowWorkflow(null);
            Input("manifest").Text = "";
            await ReadCatalogueAsync(token);
            if (!Current(generation)) return;
            Select("direct-select").SelectedItem = (Select("direct-select").ItemsSource as Choice[])?
                .FirstOrDefault(x => x.Id == review.Id && TrainJson.Text(x.Record, "sha256") == review.Digest);
            if (_page == "workflows" && Selected("direct-select") is not null)
                await InspectRegisteredAsync(token);
            Label("status", "Registered. Choose Start training when you’re ready.");
            return;
        }
        SelectRun(_session.State.SelectedKind, _session.State.SelectedId);
        ShowWorkflow(null);
        ShowPage("run");
        Label("status", "Request accepted. Waiting for the worker to report progress.");
        await ReadCatalogueAsync(token);
        await ReadSelectedAsync(token);
    }

    private async Task SubmitWorkflowAsync(bool register, CancellationToken token)
    {
        if (_page != "workflows" || _dirty || _reviewed is not { } review || register != (review.Source is not null))
            throw new InvalidOperationException("Review the workflow before continuing.");
        if (review.Source is { } file)
        {
            if (file.Path != Path.GetFullPath(Value("manifest"))) throw new InvalidOperationException("Review the selected file again.");
            await ReviewCommandAsync(review, "workflows/register", new JsonObject { ["manifest"] = file.ToJson() }, token);
        }
        else
        {
            if (Selected("direct-select") is not { } choice || choice.Id != review.Id ||
                TrainJson.Text(choice.Record, "sha256") != review.Digest)
                throw new InvalidOperationException("Review the selected workflow again.");
            await ReviewCommandAsync(review, "jobs", new JsonObject
            {
                ["workflow_id"] = review.Id, ["workflow_sha256"] = review.Digest, ["deadline"] = Deadline(review)
            }, token);
        }
    }

    private static string Deadline(TrainWorkflow review) =>
        DateTimeOffset.UtcNow.AddSeconds(review.Seconds).ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private async Task ResumeJobAsync(string id, CancellationToken token, TrainPendingCommand? retry = null)
    {
        var job = await _session.GetAsync("jobs/" + id, token);
        if (TrainJson.Text(job, "id") != id || TrainJson.Text(job, "cycle").Length != 0)
            throw new InvalidDataException("The training owner changed. Refresh this run.");
        var review = await RegisteredAsync(TrainJson.Text(job, "workflow"), TrainJson.Text(job, "workflow_digest"), token);
        var checkpoint = await _session.GetAsync("jobs/" + id + "/checkpoint", token);
        var sha = TrainJson.Text(checkpoint["checkpoint"], "sha256");
        if (TrainJson.Text(checkpoint, "job") != id || !TrainJson.True(checkpoint, "verified_now") ||
            !TrainSetup.IsDigest(sha) || TrainJson.Text(job["checkpoint"], "sha256") != sha)
            throw new InvalidOperationException("Dulche could not verify this checkpoint.");
        var body = retry is null ? new JsonObject { ["checkpoint_sha256"] = sha, ["deadline"] = Deadline(review) }
            : JsonNode.Parse(retry.Body) as JsonObject;
        if (body is null || TrainJson.Text(body, "checkpoint_sha256") != sha)
            throw new InvalidDataException("The recovery checkpoint changed. The pending command is preserved.");
        await ReviewCommandAsync(review, "jobs/" + id + "/resume", body, token, retry);
    }

    private async Task ReviewMissingReceiptAsync(TrainPendingCommand command, CancellationToken token)
    {
        var body = JsonNode.Parse(command.Body) as JsonObject ?? throw new InvalidDataException("Review the saved request.");
        if (command.Route == "workflows/register")
        {
            var (file, document) = await TrainFileReference.ReadJsonAsync(TrainJson.Text(body["manifest"], "path"), token);
            if (!JsonNode.DeepEquals(body["manifest"], file.ToJson())) throw new InvalidDataException("The workflow file changed.");
            await ReviewCommandAsync(TrainWorkflow.Inspect(document, file.Sha256, file), command.Route, body, token, command);
        }
        else if (command.Route == "jobs")
        {
            var review = await RegisteredAsync(TrainJson.Text(body, "workflow_id"), TrainJson.Text(body, "workflow_sha256"), token);
            await ReviewCommandAsync(review, command.Route, body, token, command);
        }
        else if (command.Route.Split('/') is ["jobs", var id, "resume"] && id.Length == 32 && id.All(char.IsAsciiHexDigit))
            await ResumeJobAsync(id, token, command);
        else throw new InvalidDataException("Unrecognised command. The pending receipt is preserved.");
    }
}
