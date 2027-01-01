using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Training;

namespace Haven.Desktop.Tests;

/// <summary>
/// Native Train / local IPC contract qualification. All inference/training replies
/// here are CPU fixtures; these tests do not qualify CUDA, ALORA updates or devices.
/// </summary>
public sealed class TrainWorkspaceTests
{
    private const string ParentJob = "11111111111111111111111111111111";
    private const string ChildJob = "22222222222222222222222222222222";
    private const string Digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData("missing")]
    [InlineData("text")]
    [InlineData("null-result")]
    [InlineData("another-setup")]
    [InlineData("missing-state")]
    public async Task Incomplete_receipts_do_not_release_the_command_or_show_success(string defect)
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var session = rig.Session();
        await session.LoadAsync(token);
        rig.Handler.ReceiptDefect = defect;
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(Setup(), token));
        var pending = Assert.IsType<TrainPendingCommand>(session.State.Pending);
        Assert.Null(session.State.ConfirmedSetup);
        Assert.Null(session.State.LastReceipt);
        var reopened = rig.Session();
        await reopened.LoadAsync(token);
        Assert.Equal(pending, reopened.State.Pending);
        await Assert.ThrowsAsync<IOException>(() => reopened.ReconcileAsync(token));
        Assert.Equal(pending, reopened.State.Pending);
        Assert.Single(rig.Handler.Posts);
    }

    [Theory]
    [InlineData("cycles/a/start", "[]", "train-ok")]
    [InlineData("cycles/a/unknown", "{}", "train-ok")]
    [InlineData("cycles/_/start", "{}", "unsafe key")]
    [InlineData("jobs/attempt/resume", "{}", "train-ok")]
    [InlineData("jobs/attempt/resume", "{\"checkpoint_sha256\":\"" + Digest + "\",\"deadline\":false}", "train-ok")]
    [InlineData("jobs", "{\"workflow_id\":\"local\",\"workflow_sha256\":\"" + Digest + "\",\"extra\":true}", "train-ok")]
    [InlineData("objectives/ref/start", "{}", "train-ok")]
    [InlineData("jobs/wrong id/cancel", "{}", "train-ok")]
    public async Task Unrecognised_pending_commands_are_preserved_without_replay(string route, string body, string key)
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(rig.Root, "Train"));
        var path = Path.Combine(directory.FullName, "workspace-v1.json");
        var original = new JsonObject
        {
            ["Schema"] = 2, ["Revision"] = 4,
            ["Pending"] = new JsonObject { ["Route"] = route, ["Body"] = body, ["Key"] = key }
        }.ToJsonString();
        await File.WriteAllTextAsync(path, original, token);
        var session = rig.Session();
        await Assert.ThrowsAsync<InvalidDataException>(() => session.LoadAsync(token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ReconcileAsync(token));
        Assert.Equal(original, await File.ReadAllTextAsync(path, token));
        Assert.Empty(rig.Handler.Posts);
        Assert.Empty(rig.Handler.Gets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_or_mismatched_fence_cannot_reissue_the_original_start(bool missing)
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(rig.Root, "Train"));
        var path = Path.Combine(directory.FullName, "workspace-v1.json");
        var pending = new TrainPendingCommand("cycles/a/start", "{}", "train-start");
        var cancel = new TrainPendingCancellation(new("cycles/a/cancel", "{}", "train-stop"),
            "cycles", "a", "cycles", "a");
        var state = new TrainWorkspaceState
        {
            Revision = 4, Pending = pending, PendingCancellation = cancel,
            StopFence = missing ? null : new TrainStopFence(pending.Key, "different-stop")
        };
        var original = System.Text.Json.JsonSerializer.Serialize(state);
        await File.WriteAllTextAsync(path, original, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Session().LoadAsync(token));
        Assert.Equal(original, await File.ReadAllTextAsync(path, token));
        Assert.Empty(rig.Handler.Posts);
    }

    [Fact]
    public async Task Invalid_setup_options_and_oversized_state_do_not_displace_saved_metadata()
    {
        var valid = Setup();
        foreach (var setup in new[] { valid with { Id = "" }, valid with { WorkflowSha256 = "" },
                     valid with { DeviceIds = null! }, valid with { DeviceIds = [" GPU0"] },
                     valid with { SavedAt = DateTimeOffset.MaxValue } })
            Assert.Throws<InvalidDataException>(() => setup.ObjectiveRequest());
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var store = new TrainWorkspaceStore(rig.Paths);
        var before = await store.WriteAsync(new TrainWorkspaceState { SelectedKind = "jobs", SelectedId = "one" }, token);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.WriteAsync(before with { LastReceipt = new string('x', 2 * 1024 * 1024) }, token));
        Assert.Equal(before, await store.ReadAsync(token));
    }

    [Fact]
    public async Task Save_captures_typed_limits_and_does_not_start_preparation_or_training()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);

        var request = Assert.Single(rig.Handler.Posts);
        Assert.Equal("/v1/training/objectives", request.Path);
        Assert.Equal(setup.Id, request.Body["id"]!.ToString());
        Assert.Equal("train-setup-v1", request.Body["training_setup"]!["schema"]!.ToString());
        Assert.Equal(68, request.Body["training_setup"]!["resources"]!["max_gpu_temperature_c"]!.GetValue<double>());
        Assert.Equal(16384, request.Body["training_setup"]!["resources"]!["ram_mib"]!.GetValue<int>());
        Assert.Equal("base", request.Body["training_setup"]!["starting_artifact"]!["kind"]!.ToString());
        Assert.Equal("manual", request.Body["training_setup"]!["promotion_policy"]!.ToString());
        Assert.Null(request.Body["training_setup"]!["starting_artifact"]!["sha256"]);
        Assert.True(DateTimeOffset.TryParse(request.Body["deadline"]!.ToString(), out _));
        Assert.Null(session.State.Pending);
        Assert.Equal("saved", rig.Handler.Objectives[setup.Id]["state"]!.ToString());
    }

    [Fact]
    public async Task Lost_acknowledgement_reopens_exact_command_and_reads_receipt_without_duplicate_post()
    {
        using var rig = new Rig();
        rig.Handler.LosePostReply = true;
        rig.Handler.ReceiptsUnavailable = true;
        var original = rig.Session();
        await original.LoadAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => original.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        var pending = Assert.IsType<TrainPendingCommand>(original.State.Pending);
        Assert.Single(rig.Handler.Posts);

        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(pending, reopened.State.Pending);
        rig.Handler.ReceiptsUnavailable = false;
        await reopened.ReconcileAsync(TestContext.Current.CancellationToken);

        Assert.Null(reopened.State.Pending);
        Assert.Single(rig.Handler.Posts);
        Assert.Single(rig.Handler.Objectives);
        Assert.NotNull(reopened.State.LastReceipt);
        Assert.Equal(reopened.State.Setup!.Id, reopened.State.ConfirmedSetup!.Id);
    }

    [Fact]
    public async Task Missing_receipt_replays_same_key_and_exact_payload_after_restart()
    {
        using var rig = new Rig();
        rig.Handler.LosePostReply = true;
        rig.Handler.OmitReceipt = true;
        var original = rig.Session();
        await original.LoadAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => original.SaveAsync(Setup(), TestContext.Current.CancellationToken));

        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        rig.Handler.LosePostReply = false;
        rig.Handler.OmitReceipt = false;
        await reopened.ReconcileAsync(TestContext.Current.CancellationToken);

        var posts = rig.Handler.Posts.ToArray();
        Assert.Equal(2, posts.Length);
        Assert.Equal(posts[0].Key, posts[1].Key);
        Assert.True(JsonNode.DeepEquals(posts[0].Body, posts[1].Body));
        Assert.Single(rig.Handler.Objectives);
        Assert.Null(reopened.State.Pending);
    }

    [Fact]
    public async Task Unknown_dispatch_outcome_stays_pending_and_blocks_a_different_mutation()
    {
        using var rig = new Rig();
        rig.Handler.UnknownOutcome = true;
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        Assert.NotNull(session.State.Pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.CommandAsync("jobs/other/cancel", new JsonObject(), TestContext.Current.CancellationToken));
        Assert.Single(rig.Handler.Posts);
    }

    [Fact]
    public async Task Explicit_cancel_preserves_the_uncertain_start_and_fences_its_replay()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);
        rig.Handler.UnknownOutcome = true;
        var route = "objectives/" + setup.Id + "/start";
        var body = new JsonObject { ["workflow_id"] = setup.WorkflowId, ["workflow_sha256"] = setup.WorkflowSha256 };
        await Assert.ThrowsAsync<IOException>(() => session.CommandAsync(route, body, TestContext.Current.CancellationToken));
        var original = Assert.IsType<TrainPendingCommand>(session.State.Pending);
        rig.Handler.UnknownOutcome = false;

        await session.CancelObservedAsync("objectives", setup.Id, "objectives", setup.Id, TestContext.Current.CancellationToken);
        Assert.Equal(original, session.State.Pending);
        Assert.Null(session.State.PendingCancellation);
        Assert.Equal(original.Key, session.State.StopFence!.PendingKey);
        Assert.Contains("\"stop_confirmed\":false", session.State.LastCancellationReceipt!);
        Assert.Equal("/v1/training/objectives/" + setup.Id + "/cancel", rig.Handler.Posts.Last().Path);
        Assert.NotEqual(original.Key, rig.Handler.Posts.Last().Key);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CommandAsync(route, body, TestContext.Current.CancellationToken));

        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(original, reopened.State.Pending);
        Assert.Equal(session.State.StopFence, reopened.State.StopFence);
        await Assert.ThrowsAsync<IOException>(() => reopened.ReconcileAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, rig.Handler.Posts.Count); // Save, uncertain Start, independent Cancel.
        Assert.Equal(original, reopened.State.Pending);
    }

    [Fact]
    public async Task Missing_cancel_receipt_replays_only_its_exact_request_after_restart()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);
        rig.Handler.LosePostReply = rig.Handler.OmitReceipt = true;
        await Assert.ThrowsAsync<IOException>(() => session.CommandAsync("objectives/" + setup.Id + "/start",
            new JsonObject { ["workflow_id"] = setup.WorkflowId, ["workflow_sha256"] = setup.WorkflowSha256 },
            TestContext.Current.CancellationToken));
        var original = Assert.IsType<TrainPendingCommand>(session.State.Pending);
        await Assert.ThrowsAsync<IOException>(() => session.CancelObservedAsync("objectives", setup.Id,
            "objectives", setup.Id, TestContext.Current.CancellationToken));
        var cancellation = Assert.IsType<TrainPendingCancellation>(session.State.PendingCancellation);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CancelObservedAsync("jobs", "fixture-job",
            "jobs", "fixture-job", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.CommandAsync("jobs/fixture-job/resume",
            new JsonObject { ["checkpoint_sha256"] = Digest }, TestContext.Current.CancellationToken));

        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(cancellation, reopened.State.PendingCancellation);
        Assert.Equal(original, reopened.State.Pending);
        rig.Handler.LosePostReply = rig.Handler.OmitReceipt = false;
        await reopened.ReconcileAsync(TestContext.Current.CancellationToken);
        var cancellations = rig.Handler.Posts.Where(x => x.Path.EndsWith("/cancel", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, cancellations.Length);
        Assert.Equal(cancellations[0].Key, cancellations[1].Key);
        Assert.True(JsonNode.DeepEquals(cancellations[0].Body, cancellations[1].Body));
        Assert.Empty(cancellations[1].Body.AsObject());
        Assert.Null(reopened.State.PendingCancellation);
        Assert.Equal(original, reopened.State.Pending);
        Assert.Equal(original.Key, reopened.State.StopFence!.PendingKey);

        // The original Start receipt is ALSO missing. The stop fence is durable:
        // Reconcile must not resurrect that earlier action under its old key.
        var afterSecondRestart = rig.Session();
        await afterSecondRestart.LoadAsync(TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<IOException>(() => afterSecondRestart.ReconcileAsync(TestContext.Current.CancellationToken));
        Assert.Contains("cancellation fenced its replay", error.Message);
        Assert.Equal(4, rig.Handler.Posts.Count);
        Assert.Single(rig.Handler.Posts, x => x.Path.EndsWith("/start", StringComparison.Ordinal));
        Assert.Equal(original, afterSecondRestart.State.Pending);
    }

    [Fact]
    public async Task Lost_cancel_acknowledgement_reads_its_receipt_without_touching_the_original()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);
        rig.Handler.UnknownOutcome = true;
        await Assert.ThrowsAsync<IOException>(() => session.CommandAsync("objectives/" + setup.Id + "/start",
            new JsonObject { ["workflow_id"] = setup.WorkflowId, ["workflow_sha256"] = setup.WorkflowSha256 },
            TestContext.Current.CancellationToken));
        var original = session.State.Pending;
        rig.Handler.UnknownOutcome = false;
        rig.Handler.LosePostReply = rig.Handler.ReceiptsUnavailable = true;
        await Assert.ThrowsAsync<IOException>(() => session.CancelObservedAsync("objectives", setup.Id,
            "objectives", setup.Id, TestContext.Current.CancellationToken));

        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        rig.Handler.LosePostReply = rig.Handler.ReceiptsUnavailable = false;
        await reopened.ReconcileAsync(TestContext.Current.CancellationToken);
        Assert.Null(reopened.State.PendingCancellation);
        Assert.Equal(original, reopened.State.Pending);
        Assert.NotNull(reopened.State.StopFence);
        Assert.Equal(3, rig.Handler.Posts.Count);
    }

    [Fact]
    public async Task Cancellation_requires_a_fresh_matching_nonterminal_owner_before_journalling()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        rig.Handler.UnknownOutcome = true;
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        var original = session.State.Pending;
        rig.Handler.UnknownOutcome = false;
        rig.Handler.OwnerSelectionFixture = true;

        var changed = await Assert.ThrowsAsync<IOException>(() => session.CancelObservedAsync("jobs", "fixture-job",
            "cycles", "fixture-cycle-stale", TestContext.Current.CancellationToken));
        Assert.Contains("owner changed", changed.Message);
        rig.Handler.CyclePhase = "completed";
        var terminal = await Assert.ThrowsAsync<InvalidOperationException>(() => session.CancelObservedAsync("jobs", "fixture-job",
            "cycles", "fixture-cycle-a", TestContext.Current.CancellationToken));
        Assert.Contains("owner is terminal", terminal.Message);
        rig.Handler.FailSecondJobRead = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => session.CancelObservedAsync("jobs", "fixture-job-b",
            "cycles", "fixture-cycle-b", TestContext.Current.CancellationToken));

        Assert.Null(session.State.PendingCancellation);
        Assert.Null(session.State.StopFence);
        Assert.Equal(original, session.State.Pending);
        Assert.Single(rig.Handler.Posts);
    }

    [Fact]
    public async Task Known_failure_clears_pending_and_keeps_only_a_local_draft_for_repair()
    {
        using var rig = new Rig();
        rig.Handler.FailRequest = "Selected backend cannot enforce the requested power ceiling.";
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup() with { PowerWatts = 100 };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(setup, TestContext.Current.CancellationToken));
        Assert.Contains("power ceiling", error.Message);
        Assert.Null(session.State.Pending);
        Assert.Equal(setup.Id, session.State.Setup!.Id);
        Assert.Contains("failed", session.State.LastReceipt!);
        Assert.Null(session.State.ConfirmedSetup);
        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(setup.Id, reopened.State.Setup!.Id);
        Assert.Null(reopened.State.ConfirmedSetup);
    }

    [Fact]
    public async Task A_receipt_for_a_different_identity_cannot_clear_the_pending_command()
    {
        using var rig = new Rig();
        rig.Handler.WrongReceiptIdentity = true;
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        Assert.Contains("does not match", error.Message);
        Assert.NotNull(session.State.Pending);
        var restored = rig.Session();
        await restored.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(session.State.Pending, restored.State.Pending);
    }

    [Fact]
    public async Task Resume_adopts_the_issued_child_in_the_same_publication_as_its_acknowledgement()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        await session.SelectAsync("jobs", "fixture-job", TestContext.Current.CancellationToken);
        rig.Handler.LargeResultHistory = true;
        await session.CommandAsync("jobs/fixture-job/resume", new JsonObject { ["checkpoint_sha256"] = Digest }, TestContext.Current.CancellationToken);
        // Simulate the page disappearing before it can perform any selection update.
        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("jobs", reopened.State.SelectedKind);
        Assert.Equal(ChildJob, reopened.State.SelectedId);
        Assert.Null(reopened.State.Pending);
        Assert.True(new FileInfo(Path.Combine(rig.Root, "Train", "workspace-v1.json")).Length < 10000);
        Assert.DoesNotContain("history", reopened.State.LastReceipt!);
    }

    [Fact]
    public async Task Missing_metadata_during_acknowledgement_retains_the_in_memory_pending_command()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        rig.Handler.LosePostReply = true;
        rig.Handler.ReceiptsUnavailable = true;
        await Assert.ThrowsAsync<IOException>(() => session.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        var pending = session.State.Pending;
        File.Delete(Path.Combine(rig.Root, "Train", "workspace-v1.json"));
        rig.Handler.ReceiptsUnavailable = false;
        await Assert.ThrowsAsync<IOException>(() => session.ReconcileAsync(TestContext.Current.CancellationToken));
        Assert.Equal(pending, session.State.Pending);
        Assert.Single(rig.Handler.Posts);
    }

    [Fact]
    public async Task Selected_run_and_captured_setup_survive_a_new_session()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);
        await session.SelectAsync("jobs", "retained-attempt", TestContext.Current.CancellationToken);
        var restored = rig.Session();
        await restored.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("jobs", restored.State.SelectedKind);
        Assert.Equal("retained-attempt", restored.State.SelectedId);
        Assert.Equal(setup.Id, restored.State.Setup!.Id);
        Assert.Equal(setup.WorkflowSha256, restored.State.Setup.WorkflowSha256);
    }

    [Fact]
    public async Task Another_window_cannot_overwrite_a_retained_pending_command()
    {
        using var rig = new Rig();
        var first = rig.Session();
        var second = rig.Session();
        await first.LoadAsync(TestContext.Current.CancellationToken);
        await second.LoadAsync(TestContext.Current.CancellationToken);
        rig.Handler.LosePostReply = true;
        rig.Handler.ReceiptsUnavailable = true;
        await Assert.ThrowsAsync<IOException>(() => first.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        var retained = first.State.Pending;
        await Assert.ThrowsAsync<IOException>(() => second.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        Assert.Equal(retained, second.State.Pending);
        Assert.Single(rig.Handler.Posts);
        var restored = rig.Session();
        await restored.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(retained, restored.State.Pending);
    }

    [Fact]
    public async Task Seed_hashing_validates_shape_and_preserves_existing_bytes()
    {
        using var rig = new Rig();
        var path = Path.Combine(rig.Root, "existing.json");
        const string bytes = "{\"rows\":[{\"prompt\":\"Question\",\"response\":\"Answer\"}]}";
        await File.WriteAllTextAsync(path, bytes, TestContext.Current.CancellationToken);
        var reference = await TrainFileReference.InspectSeedAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bytes))), reference.Sha256);
        Assert.Equal(bytes, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(path, "{\"rows\":[{\"prompt\":\"No response\"}]}", TestContext.Current.CancellationToken);
        var invalid = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => TrainFileReference.InspectSeedAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(invalid, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Corrupt_saved_state_is_preserved_and_never_replaced_by_an_empty_workspace()
    {
        using var rig = new Rig();
        var directory = Path.Combine(rig.Root, "Train");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace-v1.json");
        const string original = "a retained, damaged checkpoint";
        await File.WriteAllTextAsync(path, original, TestContext.Current.CancellationToken);
        var session = rig.Session();
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => session.LoadAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(Setup(), TestContext.Current.CancellationToken));
        Assert.Equal(original, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Empty(rig.Handler.Posts);
    }

    [Fact]
    public async Task Legacy_journal_migrates_atomically_without_losing_the_exact_pending_request()
    {
        using var rig = new Rig();
        var directory = Path.Combine(rig.Root, "Train");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "workspace-v1.json");
        var body = "{ \"checkpoint_sha256\" : \"" + Digest + "\" }";
        var legacy = new JsonObject
        {
            ["Schema"] = 1, ["Revision"] = 7, ["SelectedKind"] = "jobs", ["SelectedId"] = "fixture-job",
            ["Pending"] = new JsonObject
            {
                ["Route"] = "jobs/fixture-job/resume", ["Body"] = body, ["Key"] = "train-legacy-exact-key"
            }
        }.ToJsonString();
        await File.WriteAllTextAsync(path, legacy, TestContext.Current.CancellationToken);
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, session.State.Schema);
        Assert.Equal(legacy, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        var original = Assert.IsType<TrainPendingCommand>(session.State.Pending);

        await session.SelectAsync("jobs", "fixture-job", TestContext.Current.CancellationToken);
        var migrated = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
        Assert.Equal(2, migrated["Schema"]!.GetValue<int>());
        Assert.Equal(8, migrated["Revision"]!.GetValue<int>());
        Assert.Equal(body, migrated["Pending"]!["Body"]!.ToString());
        Assert.Equal(original.Key, migrated["Pending"]!["Key"]!.ToString());
        Assert.Empty(rig.Handler.Posts);

        await session.CancelObservedAsync("jobs", "fixture-job", "jobs", "fixture-job", TestContext.Current.CancellationToken);
        var reopened = rig.Session();
        await reopened.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, reopened.State.Schema); // A schema-1 reader now refuses this record.
        Assert.Equal(original, reopened.State.Pending);
        Assert.Equal(original.Key, reopened.State.StopFence!.PendingKey);
        Assert.NotNull(reopened.State.LastCancellationReceipt);
        Assert.Single(rig.Handler.Posts);
    }

    [Fact]
    public async Task Downgraded_intervention_metadata_is_refused_without_rewriting_retained_bytes()
    {
        foreach (var field in new[] { "PendingCancellation", "LastCancellationReceipt", "StopFence" })
        {
            using var rig = new Rig();
            var directory = Path.Combine(rig.Root, "Train");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "workspace-v1.json");
            var downgraded = new JsonObject
            {
                ["Schema"] = 1, ["Revision"] = 9, ["SelectedKind"] = "jobs", ["SelectedId"] = "fixture-job",
                ["Pending"] = new JsonObject
                {
                    ["Route"] = "jobs/fixture-job/resume", ["Body"] = "{}", ["Key"] = "train-original"
                }
            };
            downgraded[field] = field switch
            {
                "PendingCancellation" => new JsonObject
                {
                    ["Command"] = new JsonObject
                    {
                        ["Route"] = "jobs/fixture-job/cancel", ["Body"] = "{}", ["Key"] = "train-cancel"
                    },
                    ["SelectedKind"] = "jobs", ["SelectedId"] = "fixture-job",
                    ["OwnerKind"] = "jobs", ["OwnerId"] = "fixture-job"
                },
                "StopFence" => new JsonObject { ["PendingKey"] = "train-original", ["CancellationKey"] = "train-cancel" },
                _ => JsonValue.Create("{\"state\":\"completed\"}")
            };
            var original = downgraded.ToJsonString();
            await File.WriteAllTextAsync(path, original, TestContext.Current.CancellationToken);
            var session = rig.Session();
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => session.LoadAsync(TestContext.Current.CancellationToken));
            Assert.Contains("Schema 1 cannot carry cancellation", error.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                session.CancelObservedAsync("jobs", "fixture-job", "jobs", "fixture-job", TestContext.Current.CancellationToken));
            Assert.Equal(original, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Empty(rig.Handler.Posts);
        }
    }

    [Theory]
    [InlineData(68.01)]
    [InlineData(95)]
    [InlineData(double.NaN)]
    public void Setup_cannot_raise_the_existing_hard_temperature_guard(double temperature)
    {
        var setup = Setup() with { MaxGpuTemperatureC = temperature };
        Assert.Throws<InvalidDataException>(() => setup.ObjectiveRequest());
    }

    [Fact]
    public void Setup_requires_independent_reviewer_and_exact_continuation_identity()
    {
        Assert.Throws<InvalidDataException>(() => (Setup() with { ReviewerModel = "MENTOR" }).ObjectiveRequest());
        Assert.Throws<InvalidDataException>(() => (Setup() with { StartingKind = "adapter", StartingSha256 = "approximate" }).ObjectiveRequest());
        var valid = (Setup() with { StartingKind = "checkpoint", StartingSha256 = Digest }).ObjectiveRequest();
        Assert.Equal(Digest, valid["training_setup"]!["starting_artifact"]!["sha256"]!.ToString());
        Assert.Throws<InvalidDataException>(() => (Setup() with { InactivitySeconds = 0 }).ObjectiveRequest());
    }

    [AvaloniaFact]
    public async Task Rejected_revision_cannot_inherit_the_previous_saved_label_or_start_after_restart()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var session = rig.Session();
        await session.LoadAsync(token);
        var first = Setup();
        await session.SaveAsync(first, token);
        Assert.Equal(first.Id, session.State.ConfirmedSetup!.Id);
        rig.Handler.FailRequest = "Backend cannot enforce the requested limits.";
        var next = Setup() with { Objective = "Review the selected draft revision." };
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync(next, token));
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(token);
            Click(page, "Resume draft");
            Assert.Equal(next.Objective, Named<TextBox>(page, "Training objective").Text);
            Click(page, "Resources");
            Assert.StartsWith("Local draft", Named<TextBlock>(page, "Saved training setup").Text);
            var start = Named<Button>(page, "Start training workflow");
            Assert.False(start.IsEnabled);
            start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => Named<TextBlock>(page, "Train status").Text?.Contains("Save the configuration revision") == true);
            Assert.Equal(2, rig.Handler.Posts.Count);
            Assert.DoesNotContain(rig.Handler.Posts, request => request.Path.EndsWith("/start", StringComparison.Ordinal));
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Checkpoint_with_no_Home_review_cannot_resume_a_job()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        await new TrainWorkspaceStore(rig.Paths).WriteAsync(new TrainWorkspaceState
        { SelectedKind = "jobs", SelectedId = ParentJob }, token);
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(token);
            Click(page, "View run");
            Click(page, "Resume from checkpoint");
            await UntilAsync(() => Named<TextBlock>(page, "Train status").Text?.Contains("original Home window") == true);
            Assert.Contains("/v1/training/jobs/" + ParentJob + "/checkpoint", rig.Handler.Gets);
            Assert.Empty(rig.Handler.Posts);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Native_setup_saves_separately_then_start_sends_durable_workflow_intent()
    {
        using var rig = new Rig();
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1150, Height = 900, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            FillSetup(page);
            Assert.Equal("CPU test device · 16384 MiB · 35 °C",
                Named<ComboBox>(page, "First training device").SelectedItem?.ToString());
            Assert.False(Named<Button>(page, "Start training workflow").IsEnabled);
            Named<Button>(page, "Save training setup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 1 && Named<Button>(page, "Save training setup").IsEnabled);

            Assert.Single(rig.Handler.Posts);
            Assert.Equal("/v1/training/objectives", rig.Handler.Posts.Single().Path);
            Assert.Contains("No preparation or training has started", Named<TextBlock>(page, "Train status").Text);
            Named<Button>(page, "Start training workflow").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 2 && Named<TextBlock>(page, "Training run progress").Text!.Contains("queued"));
            var start = rig.Handler.Posts.Last();
            Assert.EndsWith("/start", start.Path);
            Assert.Equal("fixture-workflow", start.Body["workflow_id"]!.ToString());
            Assert.Equal(Digest, start.Body["workflow_sha256"]!.ToString());
            Assert.Contains("new-objective corpus", Named<TextBlock>(page, "Training run progress").Text);
            Assert.Contains("Activation profile source: transferred", Named<TextBlock>(page, "Training run progress").Text);
            Assert.Contains("First training use: Fixture bootstrap preserves adapter tensors; resets Adam and RNG", Named<TextBlock>(page, "Training run progress").Text);
            Assert.Contains("Supervisor resume: Fixture native resume validates optimizer, RNG and cursor", Named<TextBlock>(page, "Training run progress").Text);
            Assert.Contains("Fresh activation calibration declared by backend: no", Named<TextBlock>(page, "Training run progress").Text);
            Assert.DoesNotContain(rig.Handler.Posts, x => x.Path == "/v1/training/jobs" || x.Path == "/v1/training/cycles");
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Closing_during_start_detaches_the_view_and_preserves_exact_reconciliation()
    {
        using var rig = new Rig();
        rig.Handler.StartGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1150, Height = 900, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            FillSetup(page);
            Named<Button>(page, "Save training setup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 1 && Named<Button>(page, "Save training setup").IsEnabled);
            var retiredStatus = Named<TextBlock>(page, "Train status");
            Named<Button>(page, "Start training workflow").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await rig.Handler.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            page.Dispose();
            Assert.Null(page.Content);
            var afterClose = retiredStatus.Text;
            rig.Handler.StartGate.SetResult();
            await rig.Handler.StartReturning.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            var reopened = rig.Session();
            await reopened.LoadAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(reopened.State.Pending);
            Assert.EndsWith("/start", reopened.State.Pending!.Route);
            await reopened.ReconcileAsync(TestContext.Current.CancellationToken);
            Assert.Null(reopened.State.Pending);
            Assert.Equal(afterClose, retiredStatus.Text);
            Assert.Equal(2, rig.Handler.Posts.Count);
            Assert.DoesNotContain(rig.Handler.Posts, x => x.Path.EndsWith("/pause") || x.Path.EndsWith("/cancel"));
            Assert.Equal("queued", Assert.Single(rig.Handler.Objectives).Value["state"]!.ToString());
        }
        finally
        {
            rig.Handler.StartGate.TrySetResult();
            page.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Native_checkpoint_resume_uses_fresh_owner_digest_and_closing_never_cancels()
    {
        using var rig = new Rig();
        await new TrainWorkspaceStore(rig.Paths).WriteAsync(new TrainWorkspaceState
        { SelectedKind = "jobs", SelectedId = ParentJob }, TestContext.Current.CancellationToken);
        await using var home = new HomeNativeWindowsComposition(
            new FileHomeCoreStateStore(Path.Combine(rig.Root, "home.json")),
            new OperatingSystemPrincipalSource(), rig.Paths, new("9to1.home.train.test.v1"),
            originalActionPolicies: [new TrainWorkflowApproval.Policy()]);
        await home.StartOriginalAsync();
        var actor = await home.Profiles.GetCurrentAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(actor);
        var approvals = new HomeNativeApprovalWindowOwner(home.Runtime, home.Profiles, home.Permissions);
        var page = new TrainPage(rig.Client, rig.Paths)
        {
            WorkflowApproval = new TrainWorkflowApproval(home, actor, approvals)
        };
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            Click(page, "View run");
            Click(page, "Resume from checkpoint");
            Button? Approval() => window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "approval-accept" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            await UntilAsync(() => Approval() is not null);
            Assert.Empty(rig.Handler.Posts);
            Approval()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 1 && Named<TextBlock>(page, "Train status").Text!.Contains("accepted"));
            var resume = Assert.Single(rig.Handler.Posts);
            Assert.Equal("/v1/training/jobs/" + ParentJob + "/resume", resume.Path);
            Assert.Equal(Digest, resume.Body["checkpoint_sha256"]!.ToString());
            Assert.Contains("/v1/training/jobs/" + ParentJob + "/checkpoint", rig.Handler.Gets);
            page.Dispose();
            Assert.DoesNotContain(rig.Handler.Posts, x => x.Path.EndsWith("/pause") || x.Path.EndsWith("/cancel"));
        }
        finally { page.Dispose(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Cycle_owned_attempt_uses_owner_phase_and_owner_resume_route()
    {
        using var rig = new Rig();
        rig.Handler.OwnerSelectionFixture = true;
        rig.Handler.OwnerJobPhase = "failed";
        rig.Handler.CyclePhase = "paused";
        await new TrainWorkspaceStore(rig.Paths).WriteAsync(new TrainWorkspaceState
        { SelectedKind = "jobs", SelectedId = "fixture-job" }, TestContext.Current.CancellationToken);
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            Assert.True(Named<Button>(page, "Resume training from checkpoint").IsEnabled);
            Click(page, "View run");
            window.UpdateLayout();
            Assert.Contains(Named<TextBlock>(page, "Training run progress"), page.GetVisualDescendants());
            Assert.Contains("Attempt's recorded phase: failed", Named<TextBlock>(page, "Training run progress").Text);
            Named<Button>(page, "Resume training from checkpoint").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 1 &&
                Named<TextBlock>(page, "Training run progress").Text!.StartsWith("plan", StringComparison.Ordinal));
            var request = Assert.Single(rig.Handler.Posts);
            Assert.Equal("/v1/training/cycles/fixture-cycle-a/resume", request.Path);
            Assert.Empty(request.Body.AsObject());
            Assert.DoesNotContain("/v1/training/jobs/fixture-job/checkpoint", rig.Handler.Gets);
            Assert.False(Named<Button>(page, "Resume training from checkpoint").IsEnabled);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Uncertain_start_keeps_run_selection_and_exact_cycle_cancellation_available()
    {
        using var rig = new Rig();
        var session = rig.Session();
        await session.LoadAsync(TestContext.Current.CancellationToken);
        var setup = Setup();
        await session.SaveAsync(setup, TestContext.Current.CancellationToken);
        rig.Handler.UnknownOutcome = true;
        await Assert.ThrowsAsync<IOException>(() => session.CommandAsync("objectives/" + setup.Id + "/start",
            new JsonObject { ["workflow_id"] = setup.WorkflowId, ["workflow_sha256"] = setup.WorkflowSha256 },
            TestContext.Current.CancellationToken));
        var original = session.State.Pending;
        rig.Handler.UnknownOutcome = false;
        rig.Handler.OwnerSelectionFixture = true;
        rig.Handler.OwnerJobPhase = "running";
        rig.Handler.CyclePhase = "plan";
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            var runs = Named<ComboBox>(page, "Open a saved objective or run");
            Assert.True(runs.IsEnabled);
            Assert.False(Named<Button>(page, "Start training workflow").IsEnabled);
            runs.SelectedItem = runs.ItemsSource!.Cast<object>().Single(x => x.ToString()!.StartsWith("other-workflow", StringComparison.Ordinal));
            await UntilAsync(() => Named<Button>(page, "Cancel training run").IsEnabled);
            Assert.Contains("/v1/training/cycles/fixture-cycle-b", rig.Handler.Gets);

            Named<Button>(page, "Cancel training run").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => rig.Handler.Posts.Count == 3 &&
                Named<TextBlock>(page, "Train status").Text?.Contains("acknowledgement is not proof of process exit", StringComparison.Ordinal) == true);
            var cancellation = rig.Handler.Posts.Last();
            Assert.Equal("/v1/training/cycles/fixture-cycle-b/cancel", cancellation.Path);
            Assert.Empty(cancellation.Body.AsObject());
            Assert.True(rig.Handler.Gets.Count(x => x == "/v1/training/jobs/fixture-job-b") >= 2);
            Assert.True(rig.Handler.Gets.Count(x => x == "/v1/training/cycles/fixture-cycle-b") >= 2);
            Assert.DoesNotContain(rig.Handler.Posts, x => x.Path == "/v1/training/jobs/fixture-job-b/cancel");
            Assert.False(Named<Button>(page, "Resume training from checkpoint").IsEnabled);

            var reopened = rig.Session();
            await reopened.LoadAsync(TestContext.Current.CancellationToken);
            Assert.Equal(original, reopened.State.Pending);
            Assert.Equal(original!.Key, reopened.State.StopFence!.PendingKey);
            Assert.Null(reopened.State.PendingCancellation);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Terminal_cycle_does_not_offer_attempt_resume_or_emit_a_noop_resume_request()
    {
        foreach (var terminal in new[] { "completed", "failed", "final_failed", "no_training" })
        {
            using var rig = new Rig();
            rig.Handler.OwnerSelectionFixture = true;
            rig.Handler.OwnerJobPhase = "paused";
            rig.Handler.CyclePhase = terminal;
            await new TrainWorkspaceStore(rig.Paths).WriteAsync(new TrainWorkspaceState
            { SelectedKind = "jobs", SelectedId = "fixture-job" }, TestContext.Current.CancellationToken);
            using var page = new TrainPage(rig.Client, rig.Paths);
            var window = new Window { Width = 1100, Height = 850, Content = page };
            window.Show();
            try
            {
                await page.ActivateAsync(TestContext.Current.CancellationToken);
                Assert.False(Named<Button>(page, "Resume training from checkpoint").IsEnabled);
                Assert.False(Named<Button>(page, "Cancel training run").IsEnabled);
                Named<Button>(page, "Resume training from checkpoint").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await UntilAsync(() => Named<TextBlock>(page, "Train status").Text?.Contains("cycle is terminal", StringComparison.Ordinal) == true);
                Assert.Empty(rig.Handler.Posts);
            }
            finally { page.Deactivate(); window.Close(); }
        }
    }

    [AvaloniaFact]
    public Task Failed_selection_persistence_cannot_borrow_the_previous_cycle_owner() =>
        CheckSelectionOwnerFailureAsync(persistenceFailure: true);

    [AvaloniaFact]
    public Task Failed_selected_run_read_cannot_borrow_the_previous_cycle_owner() =>
        CheckSelectionOwnerFailureAsync(persistenceFailure: false);

    private static async Task CheckSelectionOwnerFailureAsync(bool persistenceFailure)
    {
        using var rig = new Rig();
        rig.Handler.OwnerSelectionFixture = true;
        await new TrainWorkspaceStore(rig.Paths).WriteAsync(new TrainWorkspaceState
        { SelectedKind = "jobs", SelectedId = "fixture-job" }, TestContext.Current.CancellationToken);
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            Assert.True(Named<Button>(page, "Cancel training run").IsEnabled);
            if (persistenceFailure)
            {
                // Another window advances the shared journal while this page retains
                // its earlier revision; the next selection write must be rejected.
                var other = new TrainWorkspaceStore(rig.Paths);
                var state = await other.ReadAsync(TestContext.Current.CancellationToken);
                await other.WriteAsync(state, TestContext.Current.CancellationToken);
            }
            else rig.Handler.FailSecondJobRead = true;
            var runs = Named<ComboBox>(page, "Open a saved objective or run");
            runs.SelectedItem = runs.ItemsSource!.Cast<object>().Single(x => x.ToString()!.StartsWith("other-workflow", StringComparison.Ordinal));
            await UntilAsync(() => Named<TextBlock>(page, "Train status").Text?.Contains(
                persistenceFailure ? "another window" : "503", StringComparison.Ordinal) == true);

            Assert.False(Named<Button>(page, "Cancel training run").IsEnabled);
            Click(page, "View run");
            Assert.Contains("fixture-job-b", page.GetVisualDescendants().OfType<TextBlock>()
                .Single(x => x.Name == "train-run-identity" || x.Text?.Contains("jobs · fixture-job-b", StringComparison.Ordinal) == true).Text);
            Assert.False(Named<Button>(page, "Cancel training run").IsEnabled);
            // A stale programmatic activation also has to fail closed, independently
            // of the visual IsEnabled state. No request may target cycle A under B.
            Named<Button>(page, "Cancel training run").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => Named<TextBlock>(page, "Train status").Text?.Contains("matching owner observation", StringComparison.Ordinal) == true);
            Assert.Empty(rig.Handler.Posts);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Native_layout_stacks_the_resource_columns_on_narrow_windows()
    {
        using var rig = new Rig();
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1150, Height = 900, Content = page };
        window.Show();
        try
        {
            await page.ActivateAsync(TestContext.Current.CancellationToken);
            Click(page, "New setup");
            Click(page, "Resources");
            window.UpdateLayout();
            var target = page.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Text == "First device");
            var data = page.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Text == "Second device · optional");
            var wideTarget = target.TranslatePoint(default, page)!.Value;
            var wideData = data.TranslatePoint(default, page)!.Value;
            Assert.True(wideData.X > wideTarget.X + 100);

            window.Width = 520;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var narrowTarget = target.TranslatePoint(default, page)!.Value;
            var narrowData = data.TranslatePoint(default, page)!.Value;
            Assert.InRange(Math.Abs(narrowData.X - narrowTarget.X), 0, 3);
            Assert.True(narrowData.Y > narrowTarget.Y + 100);
            foreach (var step in new[] { "Goal", "Models", "Data", "Resources" })
                Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                    button => button.IsEffectivelyVisible && button.Content?.ToString() == step);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_late_catalogue_response_does_not_publish_after_deactivation()
    {
        using var rig = new Rig();
        rig.Handler.StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var page = new TrainPage(rig.Client, rig.Paths);
        var window = new Window { Width = 1100, Height = 850, Content = page };
        window.Show();
        try
        {
            var activation = page.ActivateAsync(TestContext.Current.CancellationToken);
            await rig.Handler.StatusEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            page.Deactivate();
            rig.Handler.StatusGate.SetResult();
            await activation;
            Assert.Null(Named<ComboBox>(page, "Training mentor model").ItemsSource);
            Assert.Empty(rig.Handler.Posts);
        }
        finally { page.Deactivate(); window.Close(); }
    }

    private static void FillSetup(Control page)
    {
        Click(page, "New setup");
        Named<TextBox>(page, "Training objective").Text = "Teach precise software change reviews";
        Named<TextBox>(page, "Training instructions").Text = "Use independent held-out evidence and preserve source data.";
        Click(page, "Choose models");
        Named<ComboBox>(page, "Training mentor model").SelectedIndex = 0;
        Named<ComboBox>(page, "Training target").SelectedIndex = 2;
        Named<ComboBox>(page, "Independent training review model").SelectedIndex = 1;
        Named<ComboBox>(page, "Training backend").SelectedIndex = 0;
        Named<ComboBox>(page, "Registered training workflow").SelectedIndex = 0;
        Click(page, "Add examples");
        Named<TextBox>(page, "Training constraints").Text = "Use the selected device within all declared hard limits.";
        Click(page, "Set limits");
        Named<ComboBox>(page, "First training device").SelectedIndex = 0;
    }

    private static TrainSetup Setup() => new()
    {
        Objective = "Prepare an exact software review training objective.",
        Instructions = "Use independent evaluation and preserve all existing source data.",
        Constraints = "Respect all selected resource limits and hard thermal guards.",
        MentorModel = "mentor", ReviewerModel = "reviewer", TargetModel = "target",
        BackendId = "fixture-alora", WorkflowId = "fixture-workflow", WorkflowSha256 = Digest,
        DeviceIds = ["GPU-CPU-FIXTURE"], MaxGpuTemperatureC = 68
    };

    // CUI retains authored controls while hidden sections are removed from native
    // layout. Inspect that SAME maintained control graph for state/lifetime tests;
    // layout/visibility assertions still use the actual visual tree above.
    private static T Named<T>(Control root, string name) where T : Control =>
        AuthoredCuiControls.Enumerate(root).OfType<T>().Single(x => AutomationProperties.GetName(x) == name);

    private static void Click(Control root, string content)
    {
        root.UpdateLayout();
        var button = Assert.Single(root.GetVisualDescendants().OfType<Button>(),
            x => x.IsEffectivelyVisible && x.Content?.ToString() == content);
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.UpdateLayout();
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "train-native-tests-" + Guid.NewGuid().ToString("N"));
        public Paths Paths { get; }
        public FixtureHandler Handler { get; } = new();
        public DulcheLocalClient Client { get; }
        public Rig()
        {
            Directory.CreateDirectory(Root);
            Paths = new Paths(Root);
            Client = new DulcheLocalClient(new UserPreferencesService(Paths), Handler);
        }
        public TrainServiceSession Session() => new(Client, new TrainWorkspaceStore(Paths));
        public void Dispose() { Handler.Dispose(); Directory.Delete(Root, recursive: true); }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "store.db");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy.json");
    }

    private sealed record Recorded(string Path, string Key, JsonNode Body);

    private sealed class FixtureHandler : HttpMessageHandler
    {
        public ConcurrentQueue<Recorded> Posts { get; } = new();
        public ConcurrentQueue<string> Gets { get; } = new();
        public ConcurrentDictionary<string, JsonNode> Objectives { get; } = new();
        private readonly ConcurrentDictionary<string, string> _receipts = new();
        public bool LosePostReply, ReceiptsUnavailable, OmitReceipt, UnknownOutcome, WrongReceiptIdentity, LargeResultHistory, OwnerSelectionFixture, FailSecondJobRead;
        public string? FailRequest, ReceiptDefect;
        public string OwnerJobPhase = "paused", CyclePhase = "paused";
        public TaskCompletionSource? StatusGate, StartGate;
        public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StartReturning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource StatusEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
                var key = Assert.Single(request.Headers.GetValues("Idempotency-Key"));
                Posts.Enqueue(new Recorded(path, key, body.DeepClone()));
                var rid = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                if (_receipts.TryGetValue(rid, out var retained)) return Reply(retained);
                JsonNode result = new JsonObject();
                if (path == "/v1/training/objectives")
                {
                    var id = body["id"]!.ToString();
                    result = body.DeepClone(); result["state"] = "saved"; result["history"] = new JsonArray();
                    Objectives.TryAdd(id, result.DeepClone());
                }
                else if (path.EndsWith("/start") && path.Contains("/objectives/"))
                {
                    var id = path.Split('/')[4];
                    result = Objectives[id].DeepClone(); result["state"] = "queued";
                    Objectives[id] = result.DeepClone();
                }
                else if (path.StartsWith("/v1/training/cycles/") && path.EndsWith("/resume"))
                {
                    CyclePhase = "plan";
                    result = new JsonObject { ["id"] = path.Split('/')[4], ["phase"] = CyclePhase, ["requested_action"] = "resume" };
                }
                else if (path.EndsWith("/resume")) result = new JsonObject { ["id"] = ChildJob, ["phase"] = "queued" };
                else if (path.EndsWith("/cancel"))
                {
                    var id = path.Split('/')[4];
                    result = new JsonObject { ["id"] = id, ["requested_action"] = "cancel", ["stop_confirmed"] = false };
                    if (path.Contains("/objectives/") && Objectives.TryGetValue(id, out var cancelObjective))
                    {
                        var updated = cancelObjective.DeepClone(); updated["state"] = "cancelling";
                        Objectives[id] = updated;
                        result["state"] = "cancelling";
                    }
                    else if (path.Contains("/cycles/"))
                    {
                        CyclePhase = "paused";
                        result["phase"] = CyclePhase;
                    }
                    else result["phase"] = "stopping";
                }
                if (LargeResultHistory) result["history"] = new string('x', 2200000);
                var receipt = new JsonObject
                {
                    ["id"] = WrongReceiptIdentity ? new string('b', 64) : rid,
                    ["route"] = new JsonArray(path.Split('/').Skip(3).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
                    ["state"] = FailRequest is null && !UnknownOutcome ? "completed" : "failed",
                    ["outcome_unknown"] = UnknownOutcome, ["result"] = result,
                    ["error"] = FailRequest ?? (UnknownOutcome ? "Dispatch result unknown." : null)
                };
                if (ReceiptDefect == "missing") receipt.Remove("outcome_unknown");
                if (ReceiptDefect == "text") receipt["outcome_unknown"] = "false";
                if (ReceiptDefect == "null-result") receipt["result"] = null;
                if (ReceiptDefect == "another-setup") result["id"] = "different";
                if (ReceiptDefect == "missing-state") result.AsObject().Remove("state");
                if (!OmitReceipt) _receipts[rid] = receipt.ToJsonString();
                if (StartGate is not null && path.Contains("/objectives/") && path.EndsWith("/start"))
                {
                    StartEntered.TrySetResult();
                    await StartGate.Task; // Exercise a late service acknowledgement after view disposal.
                    StartReturning.TrySetResult();
                }
                if (LosePostReply) throw new HttpRequestException("Injected acknowledgement loss.");
                return Reply(new JsonObject { ["request"] = receipt }.ToJsonString(),
                    UnknownOutcome ? HttpStatusCode.ServiceUnavailable : FailRequest is null ? HttpStatusCode.OK : HttpStatusCode.UnprocessableEntity);
            }
            Gets.Enqueue(path);
            if (path == "/v1/status")
            {
                StatusEntered.TrySetResult();
                if (StatusGate is not null) await StatusGate.Task; // Deliberately late transport witness.
                return Reply("""{"models":[{"id":"mentor","name":"Mentor"},{"id":"reviewer","name":"Reviewer"},{"id":"target","name":"Target"}],"resources":{"gpus":[{"uuid":"GPU-CPU-FIXTURE","name":"CPU test device","total_mib":16384,"temperature_c":35}]}}""");
            }
            if (path.StartsWith("/v1/training/requests/"))
            {
                if (ReceiptsUnavailable) throw new HttpRequestException("Injected receipt outage.");
                return _receipts.TryGetValue(path.Split('/').Last(), out var receipt) ? Reply(receipt) : Reply("{}", HttpStatusCode.NotFound);
            }
            if (path == "/v1/training/capabilities")
                return Reply("""{"backends":[{"id":"fixture-alora","hardware_qualification":"CPU fixture only"}],"multi_gpu_training":{"supported":false,"reason":"No hardware qualification in this fixture."}}""");
            if (path == "/v1/training/workflows")
                return Reply(new JsonObject { ["items"] = new JsonArray(new JsonObject
                { ["id"] = "fixture-workflow", ["model"] = "target", ["device"] = "GPU-CPU-FIXTURE", ["sha256"] = Digest }) }.ToJsonString());
            if (path == "/v1/training/workflows/fixture-workflow")
                return Reply(new JsonObject
                {
                    ["digest"] = Digest,
                    ["manifest"] = new JsonObject
                    {
                        ["id"] = "fixture-workflow", ["schema"] = "dulche-independent-workflow-v1",
                        ["purpose"] = "real_training", ["worker_protocol"] = "checkpoint-yield-v1",
                        ["device"] = "cpu", ["model"] = "target",
                        ["limits"] = new JsonObject { ["wall_seconds"] = 600, ["ram_mib"] = 1024 },
                        ["executable"] = new JsonObject { ["sha256"] = Digest, ["path"] = "/cpu-fixture/worker" },
                        ["dataset_manifest"] = new JsonObject { ["sha256"] = Digest, ["path"] = "/cpu-fixture/dataset.json" },
                        ["cwd"] = "/cpu-fixture", ["dataset_root"] = "/cpu-fixture"
                    }
                }.ToJsonString());
            if (path == "/v1/training/objectives")
                return Reply(new JsonObject { ["items"] = new JsonArray(Objectives.Values.Select(x => x.DeepClone()).ToArray()) }.ToJsonString());
            if (path == "/v1/training/cycles") return Reply("""{"items":[]}""");
            if (path.StartsWith("/v1/training/cycles/"))
            {
                if (path.EndsWith("/events")) return Reply("""{"items":[],"has_more":false}""");
                if (path.EndsWith("/gate")) return Reply("""{"request":null,"reason":"No fixture gate."}""");
                return Reply(new JsonObject { ["id"] = path.Split('/').Last(), ["phase"] = CyclePhase,
                    ["reason"] = "CPU owner-state fixture", ["event_count"] = 0 }.ToJsonString());
            }
            if (path == "/v1/training/jobs")
                return Reply(OwnerSelectionFixture
                    ? """{"items":[{"id":"fixture-job","phase":"paused","workflow":"fixture-workflow"},{"id":"fixture-job-b","phase":"paused","workflow":"other-workflow"}]}"""
                    : new JsonObject { ["items"] = new JsonArray(new JsonObject
                    { ["id"] = ParentJob, ["phase"] = "paused", ["workflow"] = "fixture-workflow" }) }.ToJsonString());
            if (path.EndsWith("/admission"))
            {
                var admission = JsonNode.Parse("""{"schema":"train-admission-v1","ready":false,"blockers":["The new-objective corpus is not bound to this historical workflow."],"ticket":null,"cycle_id":null,"automatic_intent":{"state":"blocked"},"hardware_qualified":false}""")!;
                admission["objective_id"] = path.Split('/')[4];
                admission["profile_provenance"] = "transferred";
                admission["initialization_policy"] = new JsonObject
                {
                    ["seed_native_updates"] = 466,
                    ["first_run"] = "Fixture bootstrap preserves adapter tensors; resets Adam and RNG",
                    ["supervisor_resume"] = "Fixture native resume validates optimizer, RNG and cursor",
                    ["fresh_calibration"] = false
                };
                return Reply(admission.ToJsonString());
            }
            if (path.EndsWith("/checkpoint"))
                return Reply(new JsonObject { ["job"] = path.Split('/')[4], ["verified_now"] = true, ["checkpoint"] = new JsonObject { ["sha256"] = Digest, ["path"] = "/cpu-fixture/checkpoint" } }.ToJsonString());
            if (path.StartsWith("/v1/training/jobs/"))
            {
                if (FailSecondJobRead && path.EndsWith("fixture-job-b"))
                    return Reply("""{"error":"Injected selected-run observation failure."}""", HttpStatusCode.ServiceUnavailable);
                var job = new JsonObject { ["id"] = path.Split('/').Last(), ["phase"] = path.EndsWith(ChildJob) ? "queued" : OwnerSelectionFixture ? OwnerJobPhase : "paused",
                    ["workflow"] = "fixture-workflow", ["workflow_digest"] = Digest,
                    ["checkpoint"] = new JsonObject { ["sha256"] = Digest } };
                if (OwnerSelectionFixture) job["cycle"] = path.EndsWith("fixture-job-b") ? "fixture-cycle-b" : "fixture-cycle-a";
                return Reply(job.ToJsonString());
            }
            if (path.StartsWith("/v1/training/objectives/") && Objectives.TryGetValue(path.Split('/').Last(), out var objective))
                return Reply(objective.ToJsonString());
            return Reply("{}", HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Reply(string content, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    }
}
