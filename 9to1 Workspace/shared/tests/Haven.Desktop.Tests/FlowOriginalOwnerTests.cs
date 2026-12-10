using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using HavenOS.Apps.Flow;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using HomePermissionRequest = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest;
using Xunit;

namespace Haven.Desktop.Tests;

/// <summary>Independent native selected-run journeys through the SAME original Home
/// composition, its one productivity engine, registered Files authority and real local
/// metadata/byte owners. The explicit small fixture budget is not a production capacity
/// claim. These tests do not register a visible Flow hub or an installed peer app.</summary>
public sealed class FlowOriginalOwnerTests
{
    private static readonly FlowArtifactByteBudget FixtureBudget = new(1024 * 1024,
        "This disposable acceptance fixture contains a bounded handful of shared objects; it does not establish production Flow capacity.");

    public sealed class OriginalFlowFactAttribute : FactAttribute
    {
        public OriginalFlowFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux original Home/Files physical owners.";
        }
    }

    [OriginalFlowFact]
    public Task Native_typing_before_first_creation_is_saved_only_as_the_reviewed_copy_and_later_input_is_retained() => Run(async rig =>
    {
        var blank = FlowArtifact.CreateBlank("First native Flow draft");
        var owner = await rig.DraftAsync(blank);
        Assert.Null(owner.FileId); Assert.Null(owner.CasRevisionId); Assert.Null(owner.ContentRevision);
        var paragraph = Assert.Single(blank.Content.Objects);
        var originalRun = Assert.Single(HomeNotesSharedObjects.Read(paragraph).Runs);
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, originalRun.Id);
        rig.ReplaceText("First typed draft — नमस्ते 👩‍💻");
        Assert.True(editor.IsDirty);
        Assert.Equal(blank.RevisionId, owner.Artifact.RevisionId);
        Assert.Equal(string.Empty, HomeNotesSharedObjects.Read(owner.Artifact.Content.Objects[0]).PlainText);
        Assert.Empty(await rig.FlowItemsAsync());

        var intent = await rig.Keep(owner.PrepareCreateAsync(rig.Token));
        Assert.True(intent.IsCreate); Assert.Equal(blank.ArtifactId, intent.ArtifactId);
        Assert.NotEqual(blank.RevisionId, intent.RevisionId);
        var captured = intent.Arguments.GetRawText();
        var beforeReview = await rig.DriveBytesAsync();
        var review = await rig.ReviewAndAcceptAsync(owner, intent);
        var afterReview = await rig.DriveBytesAsync(); Assert.Equal(beforeReview, afterReview);
        rig.Append(" plus an unreviewed continuation");
        var later = editor.DraftText;
        Assert.Same(intent, await rig.Keep(owner.PrepareCreateAsync(rig.Token)));
        Assert.Equal(captured, intent.Arguments.GetRawText());

        var created = Committed(await rig.Keep(owner.FinishAsync(intent, rig.Token)));
        Assert.Equal(intent.FileId, created.FileId); Assert.Equal(blank.ArtifactId, created.Artifact.ArtifactId);
        Assert.Equal(intent.RevisionId, created.Artifact.RevisionId);
        Assert.Equal(blank.Title, created.Artifact.Title);
        Assert.Equal(intent.ContentHash, created.Revision.ContentHash); Assert.Equal(intent.SizeBytes, created.Revision.SizeBytes);
        Assert.Null(created.Revision.ParentRevisionId);
        var savedParagraph = Assert.Single(created.Artifact.Content.Objects);
        Assert.Equal(paragraph.ObjectId, savedParagraph.ObjectId);
        var savedRun = Assert.Single(HomeNotesSharedObjects.Read(savedParagraph).Runs);
        Assert.Equal(originalRun.Id, savedRun.Id); Assert.Equal("First typed draft — नमस्ते 👩‍💻", savedRun.Text);
        Assert.Equal(later, editor.DraftText); Assert.True(editor.IsDirty);
        Assert.Single(await rig.FlowItemsAsync()); await rig.AssertOneTerminalAuditAsync(review.RequestId);

        await rig.CloseNormallyAsync(owner);
        var reopened = await rig.OpenAsync(created.FileId, created.CasRevisionId, created.StoreId);
        Assert.Equal(created.Artifact.ArtifactId, reopened.Artifact.ArtifactId);
        Assert.Equal(created.Artifact.RevisionId, reopened.Artifact.RevisionId);
        var fresh = await rig.MountAsync(reopened, paragraph.ObjectId, originalRun.Id);
        Assert.Equal("First typed draft — नमस्ते 👩‍💻", fresh.DraftText); Assert.False(fresh.IsDirty);
        Assert.Equal(created.Artifact.OwnerRevision, fresh.Context.CanonicalRevision);
    });

    [OriginalFlowFact]
    public Task Native_run_edit_uses_the_single_Home_engine_and_reopens_only_the_reviewed_snapshot() => Run(async rig =>
    {
        var original = RichArtifact();
        var (owner, created) = await rig.CreateCommittedAsync(original);
        Assert.Equal(original.ArtifactId, created.Artifact.ArtifactId);
        Assert.Equal(original.RevisionId, created.Artifact.RevisionId);
        Assert.Equal(FlowArtifactCodec.Serialize(original, FixtureBudget), FlowArtifactCodec.Serialize(created.Artifact, FixtureBudget));
        var selected = original.Content.Objects[0];
        var runId = selected.Content.GetProperty("Runs")[1].GetProperty("Id").GetGuid();
        var editor = await rig.MountAsync(owner, selected.ObjectId, runId);
        rig.ReplaceText("नमस्ते 👩‍💻 — reviewed");
        Assert.True(editor.IsDirty);
        Assert.Equal("flow", editor.Context.AppId);
        Assert.Equal(original.OwnerRevision, editor.Context.CanonicalRevision);
        Assert.Null(editor.Context.CanonicalRevision.Sequence);

        // The genuine registered provider refuses a public engine call without its private
        // reviewed original invocation; registration alone cannot grant a Files write.
        var beforeDirect = await rig.DriveBytesAsync();
        var unapproved = await rig.Home.Productivity.Engine.ApplyActionAsync(editor.Context, editor.CaptureTextProposal(), rig.Token);
        Assert.False(unapproved.Succeeded);
        Assert.Equal(HomeProductivityArtifactOutcome.Rejected, unapproved.Outcome);
        Assert.Equal("FlowReviewedOwnerRequired", unapproved.Code);
        var afterDirect = await rig.DriveBytesAsync();
        Assert.Equal(beforeDirect, afterDirect);

        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        Assert.False(intent.IsCreate);
        Assert.Equal(created.FileId, intent.FileId);
        Assert.Equal(original.ArtifactId, intent.ArtifactId);
        Assert.NotEqual(original.RevisionId, intent.RevisionId);
        var capturedArguments = intent.Arguments.GetRawText();
        var review = await rig.ReviewAndAcceptAsync(owner, intent);
        rig.Append(" plus later unsaved input");
        var laterDraft = editor.DraftText;
        Assert.Equal(capturedArguments, intent.Arguments.GetRawText());
        var saved = Committed(await rig.Keep(owner.FinishAsync(intent, rig.Token)));
        Assert.Equal(intent.RevisionId, saved.Artifact.RevisionId);
        Assert.Equal(intent.FileId, saved.FileId);
        Assert.NotEqual(created.Revision.Id, saved.Revision.Id);
        Assert.Equal(created.CasRevisionId, saved.Revision.ParentRevisionId);
        Assert.Equal(intent.ContentHash, saved.Revision.ContentHash);
        Assert.Equal(intent.SizeBytes, saved.Revision.SizeBytes);
        Assert.Equal(laterDraft, editor.DraftText);
        Assert.True(editor.IsDirty);
        AssertSelectedEdit(original, saved.Artifact, runId, "नमस्ते 👩‍💻 — reviewed");
        await rig.AssertOneTerminalAuditAsync(review.RequestId);

        await rig.CloseNormallyAsync(owner);
        var reopened = await rig.OpenAsync(saved.FileId, saved.CasRevisionId, saved.StoreId);
        Assert.Equal(saved.FileId, reopened.FileId);
        Assert.Equal(saved.CasRevisionId, reopened.CasRevisionId);
        var reopenedContent = Assert.IsType<FilesArtifactContentRevision>(reopened.ContentRevision);
        Assert.Equal(saved.Revision.Id, reopenedContent.Revision.Id);
        Assert.Equal(saved.Artifact.RevisionId, Guid.Parse(reopenedContent.Revision.OwningAppRevisionId!));
        Assert.Equal(FlowArtifactCodec.Serialize(saved.Artifact, FixtureBudget), FlowArtifactCodec.Serialize(reopened.Artifact, FixtureBudget));
        var freshEditor = await rig.MountAsync(reopened, selected.ObjectId, runId);
        Assert.Equal("नमस्ते 👩‍💻 — reviewed", freshEditor.DraftText);
        Assert.False(freshEditor.IsDirty);
        Assert.Equal(saved.Artifact.OwnerRevision, freshEditor.Context.CanonicalRevision);
        Assert.Single(await rig.FlowItemsAsync());
    });

    [OriginalFlowFact]
    public Task Two_reviewed_saves_cannot_overwrite_the_winner_or_erase_the_stale_native_draft() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Competing Flow revisions");
        var (_, created) = await rig.CreateCommittedAsync(original);
        var first = await rig.OpenAsync(created.FileId, created.CasRevisionId, created.StoreId);
        var second = await rig.OpenAsync(created.FileId, created.CasRevisionId, created.StoreId);
        var paragraph = original.Content.Objects[0];
        var runId = paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid();
        await rig.MountAsync(first, paragraph.ObjectId, runId); rig.ReplaceText("Winner revision");
        var winnerIntent = await rig.Keep(first.PrepareSaveAsync(rig.Token));
        await rig.ReviewAndAcceptAsync(first, winnerIntent);
        var staleEditor = await rig.MountAsync(second, paragraph.ObjectId, runId); rig.ReplaceText("Retained losing draft");
        var staleIntent = await rig.Keep(second.PrepareSaveAsync(rig.Token));
        await rig.ReviewAndAcceptAsync(second, staleIntent);
        var winner = Committed(await rig.Keep(first.FinishAsync(winnerIntent, rig.Token)));
        var beforeRefusal = await rig.DriveBytesAsync();
        var refused = await rig.Keep(second.FinishAsync(staleIntent, rig.Token));
        Assert.Equal(FlowOriginalOperationOutcome.Rejected, refused.Outcome);
        Assert.Null(refused.Commit);
        Assert.Equal("Retained losing draft", staleEditor.DraftText);
        Assert.True(staleEditor.IsDirty);
        var afterRefusal = await rig.DriveBytesAsync();
        Assert.Equal(beforeRefusal, afterRefusal);
        var reopened = await rig.OpenAsync(winner.FileId, winner.CasRevisionId, winner.StoreId);
        Assert.Equal(winner.Artifact.RevisionId, reopened.Artifact.RevisionId);
        Assert.Equal("Winner revision", HomeNotesSharedObjects.Read(reopened.Artifact.Content.Objects[0]).PlainText);
        Assert.Single(await rig.FlowItemsAsync());
    });

    [OriginalFlowFact]
    public Task Declined_save_keeps_the_actual_native_draft_usable_and_does_not_change_Files() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Declined Flow edit");
        var (owner, created) = await rig.CreateCommittedAsync(original);
        var paragraph = original.Content.Objects[0];
        var runId = paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid();
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, runId);
        rig.ReplaceText("Unapproved local draft");
        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        var request = await rig.Keep(owner.ReviewAsync(intent, rig.Token));
        Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
        var before = await rig.DriveBytesAsync();
        Assert.True((await rig.Keep(rig.Home.Permissions.DecideAsync(request.RequestId,
            HomeApprovalChoice.Decline, cancellationToken: rig.Token))).Succeeded);
        var result = await rig.Keep(owner.FinishAsync(intent, rig.Token));
        Assert.Equal(FlowOriginalOperationOutcome.Rejected, result.Outcome);
        Assert.Null(result.Commit);
        Assert.Equal(created.Artifact.RevisionId, owner.Artifact.RevisionId);
        Assert.Equal(created.CasRevisionId, owner.CasRevisionId);
        var after = await rig.DriveBytesAsync();
        Assert.Equal(before, after);
        Assert.Equal("Unapproved local draft", editor.DraftText);
        rig.Append(" remains editable");
        Assert.Equal("Unapproved local draft remains editable", editor.DraftText);
        Assert.True(editor.IsDirty);
        Assert.Equal(HomePermissionRequestState.Denied,
            (await rig.Keep(rig.Home.Permissions.ReadRequestObservationAsync(request.RequestId, rig.Token)))!.State);
    });

    [OriginalFlowFact]
    public Task Files_metadata_rename_keeps_the_native_content_revision_and_the_next_save_uses_current_CAS() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Flow content title");
        var (createdOwner, created) = await rig.CreateCommittedAsync(original);
        await rig.CloseNormallyAsync(createdOwner);
        // A genuine mutation in the same disposable Files provider supplies the concurrent
        // metadata change. This does not simulate a Files UI prompt or a new content receipt.
        var renamed = await rig.RenameMetadataAsync(created.FileId, "Renamed native Flow.9to1flow");
        var metadataRevision = Assert.IsType<FilesRevisionId>(renamed.CurrentRevisionId);
        Assert.NotEqual(created.CasRevisionId, metadataRevision);
        var reopened = await rig.OpenAsync(created.FileId, metadataRevision, created.StoreId);
        Assert.Equal(metadataRevision, reopened.CasRevisionId);
        var content = Assert.IsType<FilesArtifactContentRevision>(reopened.ContentRevision);
        Assert.Equal(created.Revision.Id, content.Revision.Id);
        Assert.NotEqual(metadataRevision, content.Revision.Id);
        Assert.Equal(created.Artifact.RevisionId, Guid.Parse(content.Revision.OwningAppRevisionId!));
        Assert.Equal(original.ArtifactId, reopened.Artifact.ArtifactId);
        Assert.Equal(original.Title, reopened.Artifact.Title);
        Assert.Equal(FlowArtifactCodec.Serialize(original, FixtureBudget), FlowArtifactCodec.Serialize(reopened.Artifact, FixtureBudget));

        var paragraph = original.Content.Objects[0];
        var runId = paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid();
        await rig.MountAsync(reopened, paragraph.ObjectId, runId); rig.ReplaceText("Edited after the metadata rename");
        var intent = await rig.Keep(reopened.PrepareSaveAsync(rig.Token));
        Assert.Equal(metadataRevision.Value, intent.Arguments.GetProperty("expectedFilesRevision").GetGuid());
        Assert.Equal(original.RevisionId, intent.Arguments.GetProperty("expectedArtifactRevision").GetGuid());
        await rig.ReviewAndAcceptAsync(reopened, intent);
        var saved = Committed(await rig.Keep(reopened.FinishAsync(intent, rig.Token)));
        Assert.Equal(metadataRevision, saved.Revision.ParentRevisionId);
        Assert.NotEqual(original.RevisionId, saved.Artifact.RevisionId);
        Assert.Equal(original.ArtifactId, saved.Artifact.ArtifactId);
        Assert.Equal("Edited after the metadata rename", HomeNotesSharedObjects.Read(saved.Artifact.Content.Objects[0]).PlainText);
        Assert.Single(await rig.FlowItemsAsync());
    });

    [OriginalFlowFact]
    public Task Lost_terminal_Home_acknowledgement_reconciles_the_exact_saved_effect_without_a_second_revision() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Flow audit acknowledgement");
        var (owner, created) = await rig.CreateCommittedAsync(original);
        var paragraph = original.Content.Objects[0];
        var runId = paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid();
        await rig.MountAsync(owner, paragraph.ObjectId, runId); rig.ReplaceText("Exactly one durable edit");
        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        var request = await rig.ReviewAndAcceptAsync(owner, intent);
        var lost = new IOException("Lost acknowledgement after the exact Flow terminal Home audit persisted.");
        rig.Observer.Arm(request.RequestId, lost, hold: false);

        var uncertain = await rig.Keep(owner.FinishAsync(intent, rig.Token));
        Assert.Equal(FlowOriginalOperationOutcome.NeedsRecovery, uncertain.Outcome);
        Assert.False(uncertain.AuditRecorded);
        var actualCommit = Assert.IsType<FlowOriginalFileCommit>(uncertain.Commit);
        Assert.Equal(intent.RevisionId, actualCommit.Artifact.RevisionId);
        Assert.Equal(created.CasRevisionId, actualCommit.Revision.ParentRevisionId);
        Assert.Equal(1, rig.Observer.Matches);
        Assert.Same(intent, owner.PendingIntent);
        Assert.Equal(request.RequestId, owner.PendingAuthorization!.RequestId);
        Assert.Contains(AllLeaves(owner.OriginalErrors), cause => ReferenceEquals(lost, cause));
        await rig.AssertOneTerminalAuditAsync(request.RequestId);
        var beforeRecovery = await rig.DriveBytesAsync();

        var settled = await rig.Keep(owner.ReconcileAsync(intent, rig.Token));
        var known = Committed(settled);
        Assert.Equal(actualCommit.FileId, known.FileId);
        Assert.Equal(actualCommit.Revision.Id, known.Revision.Id);
        Assert.Equal(actualCommit.Artifact.RevisionId, known.Artifact.RevisionId);
        var afterRecovery = await rig.DriveBytesAsync();
        Assert.Equal(beforeRecovery, afterRecovery);
        Assert.Equal(1, rig.Observer.Matches);
        await rig.AssertOneTerminalAuditAsync(request.RequestId);
        Assert.Single(await rig.FlowItemsAsync());
        var reopened = await rig.OpenAsync(known.FileId, known.CasRevisionId, known.StoreId);
        Assert.Equal("Exactly one durable edit", HomeNotesSharedObjects.Read(reopened.Artifact.Content.Objects[0]).PlainText);
        // Successful reconciliation does not erase the original failed source receipt.
        await rig.AttestFaultedCloseAsync(owner, lost);
    });

    [OriginalFlowFact]
    public Task Close_joins_the_actual_held_terminal_audit_and_never_repeats_the_committed_write() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Flow joined settlement");
        var (owner, created) = await rig.CreateCommittedAsync(original);
        var paragraph = original.Content.Objects[0];
        var runId = paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid();
        await rig.MountAsync(owner, paragraph.ObjectId, runId); rig.ReplaceText("Committed before its Home acknowledgement");
        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        var request = await rig.ReviewAndAcceptAsync(owner, intent);
        rig.Observer.Arm(request.RequestId, failure: null, hold: true);
        var finish = rig.Keep(owner.FinishAsync(intent, rig.Token));
        Task? close = null, callback = null;
        byte[]? beforeRelease = null;
        FilesArtifactSnapshot? knownEffect = null;
        var failures = new List<Exception>();
        try
        {
            // This timeout bounds only entry observation. Actual owner, callback and close
            // tasks are released and joined below; the maintained UI pump is never cancelled.
            using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            callback = await rig.Observer.MatchedOriginalTaskAsync(entry.Token);
            Assert.False(callback.IsCompleted);
            Assert.False(finish.IsCompleted);
            knownEffect = await rig.ObserveSavedSnapshotAsync(created.FileId);
            Assert.Equal(intent.RevisionId, Guid.Parse(knownEffect.Content.Revision.OwningAppRevisionId!));
            Assert.Equal(intent.ContentHash, knownEffect.Content.Revision.ContentHash);
            Assert.Equal(intent.SizeBytes, knownEffect.Content.Revision.SizeBytes);
            beforeRelease = await rig.DriveBytesAsync();
            close = owner.CloseAndDrainAsync();
            Assert.Same(close, owner.CloseAndDrainAsync());
            Assert.False(close.IsCompleted);
            Assert.False(finish.IsCompleted);
            Assert.Contains(owner.OriginalTasks, actual => !actual.IsCompleted);
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Observer.Release(); }

        FlowOriginalOperationResult? observed = null;
        try { if (callback is not null) await callback; } catch (Exception error) { failures.Add(error); }
        try { observed = await finish; } catch (Exception error) { failures.Add(error); }
        close ??= owner.CloseAndDrainAsync();
        try { await close; } catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0)
            throw new AggregateException("The held real Home acknowledgement and every actual Flow owner were joined.", failures);

        Assert.True(close.IsCompletedSuccessfully);
        Assert.NotNull(observed);
        Assert.Equal(FlowOriginalOperationOutcome.NeedsRecovery, observed.Outcome);
        Assert.True(observed.AuditRecorded);
        Assert.Null(observed.Commit); // Retirement publishes no private artifact payload.
        Assert.NotNull(knownEffect);
        Assert.Equal(created.FileId, knownEffect.Metadata.Id);
        Assert.Equal(created.CasRevisionId, knownEffect.Content.Revision.ParentRevisionId);
        var afterClose = await rig.DriveBytesAsync();
        Assert.Equal(beforeRelease, afterClose);
        Assert.Equal(1, rig.Observer.Matches);
        Assert.Empty(owner.OriginalErrors);
        await rig.AssertOneTerminalAuditAsync(request.RequestId);
        var reopened = await rig.OpenAsync(knownEffect.Metadata.Id,
            Assert.IsType<FilesRevisionId>(knownEffect.Metadata.CurrentRevisionId), created.StoreId);
        Assert.Equal(intent.RevisionId, reopened.Artifact.RevisionId);
        Assert.Equal("Committed before its Home acknowledgement", HomeNotesSharedObjects.Read(reopened.Artifact.Content.Objects[0]).PlainText);
        Assert.Single(await rig.FlowItemsAsync());
    });

    [OriginalFlowFact]
    public Task A_profile_change_during_the_actual_terminal_ack_refuses_private_publication_and_preserves_exact_recovery() => Run(async rig =>
    {
        var original = FlowArtifact.CreateBlank("Flow private publication");
        var (owner, created) = await rig.CreateCommittedAsync(original);
        var paragraph = Assert.Single(original.Content.Objects);
        var runId = Assert.Single(HomeNotesSharedObjects.Read(paragraph).Runs).Id;
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, runId);
        rig.ReplaceText("A's reviewed private text");
        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        var request = await rig.ReviewAndAcceptAsync(owner, intent);
        rig.Append(" and A's later retained draft");
        var retainedDraft = editor.DraftText;
        rig.Observer.Arm(request.RequestId, failure: null, hold: true);
        var finish = rig.Keep(owner.FinishAsync(intent, rig.Token));
        Task? callback = null;
        FilesArtifactSnapshot? saved = null;
        byte[]? committedBytes = null;
        HomeCoreStateRecord? originalProfile = null, changedProfile = null;
        var failures = new List<Exception>();
        try
        {
            using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            callback = await rig.Observer.MatchedOriginalTaskAsync(entry.Token);
            Assert.False(callback.IsCompleted); Assert.False(finish.IsCompleted);
            // The observer is invoked only AFTER the actual Home writer has released its
            // leases. These are real current-owner observations, followed by a separate
            // genuine profile CAS; no synthetic actor or permission result is supplied.
            saved = await rig.ObserveSavedSnapshotAsync(created.FileId);
            Assert.Equal(intent.RevisionId, Guid.Parse(saved.Content.Revision.OwningAppRevisionId!));
            Assert.Equal(intent.ContentHash, saved.Content.Revision.ContentHash);
            Assert.Equal(created.CasRevisionId, saved.Content.Revision.ParentRevisionId);
            committedBytes = await rig.DriveBytesAsync();
            originalProfile = await rig.ReadProfileAsync();
            var profile = Assert.IsType<HomeLocalProfile>(originalProfile.Payload.Deserialize<HomeLocalProfile>());
            changedProfile = await rig.RewriteProfileAsync(originalProfile,
                JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }));
            var other = await rig.Keep(rig.Home.Profiles.GetCurrentAsync(rig.Token).AsTask());
            Assert.NotNull(other); Assert.NotEqual(rig.Workspace.Actor, other);
            Assert.False(finish.IsCompleted);
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Observer.Release(); }
        try { if (callback is not null) await callback; } catch (Exception error) { failures.Add(error); }
        var observedFailure = await Record.ExceptionAsync(() => finish);
        if (failures.Count != 0)
        {
            if (observedFailure is not null) failures.Add(observedFailure);
            throw new AggregateException("The actual private-publication source and its settlement were joined.", failures);
        }
        Assert.NotNull(observedFailure); Assert.True(finish.IsFaulted);
        var cause = Assert.Single(AllLeaves(finish.Exception!.InnerExceptions).Distinct<Exception>(ReferenceEqualityComparer.Instance));
        Assert.IsAssignableFrom<UnauthorizedAccessException>(cause);
        rig.AttestFailedOperation(finish, cause);
        Assert.True(callback!.IsCompletedSuccessfully);
        Assert.Equal(1, rig.Observer.Matches);
        Assert.Equal(created.Artifact.RevisionId, owner.Artifact.RevisionId);
        Assert.Equal(created.CasRevisionId, owner.CasRevisionId);
        Assert.Same(editor, owner.Editor); Assert.Equal(retainedDraft, editor.DraftText);
        Assert.Equal(original.OwnerRevision, editor.Context.CanonicalRevision);
        Assert.Same(intent, owner.PendingIntent); Assert.Equal(request.RequestId, owner.PendingAuthorization!.RequestId);
        Assert.Contains(AllLeaves(owner.OriginalErrors), error => ReferenceEquals(cause, error));
        var afterRefusal = await rig.DriveBytesAsync(); Assert.Equal(committedBytes, afterRefusal);
        await rig.AssertOneTerminalAuditAsync(request.RequestId);

        // Returning the real disposable Home profile to A permits observation of this SAME
        // known effect. It does not mint another review, repeat Files or erase the failed source.
        await rig.RewriteProfileAsync(changedProfile!, originalProfile!.Payload);
        Assert.Equal(rig.Workspace.Actor, await rig.Keep(rig.Home.Profiles.GetCurrentAsync(rig.Token).AsTask()));
        var recovered = Committed(await rig.Keep(owner.ReconcileAsync(intent, rig.Token)));
        Assert.Equal(saved!.Content.Revision.Id, recovered.Revision.Id);
        Assert.Equal(intent.RevisionId, recovered.Artifact.RevisionId);
        Assert.Equal(intent.FileId, recovered.FileId);
        Assert.Equal(retainedDraft, editor.DraftText); Assert.True(editor.IsDirty);
        Assert.Null(owner.PendingIntent);
        var afterRecovery = await rig.DriveBytesAsync(); Assert.Equal(committedBytes, afterRecovery);
        Assert.Equal(1, rig.Observer.Matches); await rig.AssertOneTerminalAuditAsync(request.RequestId);
        await rig.AttestFaultedCloseAsync(owner, cause);
    });

    [OriginalFlowFact]
    public Task Retained_later_revert_to_the_old_baseline_cannot_be_discarded_by_ordinary_run_selection() => Run(async rig =>
    {
        var original = RichArtifact();
        var (owner, created) = await rig.CreateCommittedAsync(original);
        var paragraph = original.Content.Objects[0];
        var originalRun = HomeNotesSharedObjects.Read(paragraph).Runs[1];
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, originalRun.Id);
        Assert.Equal(originalRun.Text, editor.DraftText); Assert.False(editor.IsDirty);

        // The actual native input returns to A after B has been reviewed. A is clean only
        // against this old input's baseline; it is unsaved against the acknowledged B.
        var reviewedText = originalRun.Text + " — reviewed B";
        rig.ReplaceText(reviewedText);
        var intent = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        var request = await rig.ReviewAndAcceptAsync(owner, intent);
        rig.ReplaceText(originalRun.Text);
        Assert.False(editor.IsDirty); Assert.Equal(originalRun.Text, editor.DraftText);

        var saved = Committed(await rig.Keep(owner.FinishAsync(intent, rig.Token)));
        AssertSelectedEdit(original, saved.Artifact, originalRun.Id, reviewedText);
        Assert.NotEqual(created.Artifact.RevisionId, saved.Artifact.RevisionId);
        Assert.Equal(created.CasRevisionId, saved.Revision.ParentRevisionId);
        Assert.Same(editor, owner.Editor); Assert.False(editor.IsDirty);
        Assert.NotNull(editor.RetiredReason); Assert.Equal(original.OwnerRevision, editor.Context.CanonicalRevision);
        Assert.Equal(originalRun.Text, editor.DraftText); Assert.Null(owner.PendingIntent);
        var savedBytes = await rig.DriveBytesAsync();

        // This existing selection API must refuse even when the old binder reports clean.
        // No continuation API or new owner property is used, so this case runs on the old owner.
        var selection = rig.Keep(owner.SelectRunAsync(paragraph.ObjectId, originalRun.Id, rig.Token));
        var refusal = await Record.ExceptionAsync(() => selection);
        Assert.NotNull(refusal); Assert.True(selection.IsFaulted);
        var cause = Assert.Single(AllLeaves(selection.Exception!.InnerExceptions)
            .Distinct<Exception>(ReferenceEqualityComparer.Instance));
        Assert.IsType<InvalidOperationException>(cause);
        rig.AttestFailedOperation(selection, cause);
        Assert.Same(editor, owner.Editor); Assert.Equal(originalRun.Text, editor.DraftText);
        Assert.False(editor.IsDirty); Assert.Equal(original.OwnerRevision, editor.Context.CanonicalRevision);
        Assert.Equal(saved.Artifact.RevisionId, owner.Artifact.RevisionId);
        Assert.Equal(saved.CasRevisionId, owner.CasRevisionId); Assert.Null(owner.PendingIntent);
        var afterSelection = await rig.DriveBytesAsync(); Assert.Equal(savedBytes, afterSelection);
        Assert.Single(await rig.FlowItemsAsync()); await rig.AssertOneTerminalAuditAsync(request.RequestId);
        await rig.AttestFaultedCloseAsync(owner, cause);
        Assert.Equal(originalRun.Text, editor.DraftText);
    });

    // Independent continuation cases. The preceding baseline-compatible RED case remains exact.
    public sealed class OriginalFlowTheoryAttribute : TheoryAttribute
    {
        public OriginalFlowTheoryAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = 0)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                Skip = "Requires the actual Windows or Linux original Home/Files physical owners.";
        }
    }

    [OriginalFlowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Retained_first_create_text_continues_dirty_against_the_saved_baseline_and_saves_through_Home_again(bool reverted)
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted);
        var owner = retained.Owner;
        var beforeContinuation = await rig.DriveBytesAsync();
        var fresh = await rig.Keep(owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        Assert.NotSame(retained.Editor, fresh); Assert.Same(fresh, owner.Editor);
        Assert.False(owner.HasRetainedRunDraft); Assert.Null(owner.PendingIntent);
        Assert.Equal(retained.Draft, fresh.DraftText); Assert.True(fresh.IsDirty);
        Assert.Equal(retained.Commit.Artifact.OwnerRevision, fresh.Context.CanonicalRevision);
        Assert.Equal(retained.ObjectId, fresh.ObjectId); Assert.Equal(retained.RunId, fresh.RunId);
        var baseline = HomeNotesSharedObjects.Read(fresh.CaptureOriginalParagraph());
        Assert.Equal(retained.ReviewedText, Assert.Single(baseline.Runs).Text);
        Assert.Equal(retained.Draft, fresh.CaptureTextProposal().Arguments.GetProperty("text").GetString());
        var oldClose = retained.Editor.CloseAndDrainAsync();
        Assert.Same(oldClose, retained.Editor.CloseAndDrainAsync()); await oldClose;
        Assert.True(oldClose.IsCompletedSuccessfully); Assert.Equal(retained.Draft, retained.Editor.DraftText);
        Assert.Throws<ObjectDisposedException>(() => retained.Editor.View);
        var afterContinuation = await rig.DriveBytesAsync(); Assert.Equal(beforeContinuation, afterContinuation);
        await rig.MountExistingEditorAsync(fresh);

        var second = await rig.Keep(owner.PrepareSaveAsync(rig.Token));
        Assert.False(second.IsCreate); Assert.Equal(retained.Commit.FileId, second.FileId);
        Assert.NotEqual(retained.Intent.OperationId, second.OperationId);
        Assert.NotEqual(retained.Commit.Artifact.RevisionId, second.RevisionId);
        var review = await rig.ReviewAndAcceptAsync(owner, second);
        var saved = Committed(await rig.Keep(owner.FinishAsync(second, rig.Token)));
        Assert.Equal(second.RevisionId, saved.Artifact.RevisionId);
        Assert.Equal(retained.Commit.Artifact.ArtifactId, saved.Artifact.ArtifactId);
        Assert.Equal(retained.Commit.CasRevisionId, saved.Revision.ParentRevisionId);
        Assert.NotEqual(retained.Commit.Revision.Id, saved.Revision.Id);
        Assert.Equal(retained.Draft, Assert.Single(HomeNotesSharedObjects.Read(Assert.Single(saved.Artifact.Content.Objects)).Runs).Text);
        Assert.Null(owner.Editor); Assert.False(owner.HasRetainedRunDraft);
        await rig.AssertOneTerminalAuditAsync(retained.Request.RequestId);
        await rig.AssertOneTerminalAuditAsync(review.RequestId);
        Assert.Single(await rig.FlowItemsAsync());

        await rig.CloseNormallyAsync(owner);
        var reopened = await rig.OpenAsync(saved.FileId, saved.CasRevisionId, saved.StoreId);
        var reopenedEditor = await rig.MountAsync(reopened, retained.ObjectId, retained.RunId);
        Assert.Equal(retained.Draft, reopenedEditor.DraftText); Assert.False(reopenedEditor.IsDirty);
        Assert.Equal(saved.Artifact.OwnerRevision, reopenedEditor.Context.CanonicalRevision);
        Assert.Equal(saved.Revision.Id, reopened.ContentRevision!.Revision.Id);
        Assert.Equal(FlowArtifactCodec.Serialize(saved.Artifact, FixtureBudget), FlowArtifactCodec.Serialize(reopened.Artifact, FixtureBudget));
    });

    [OriginalFlowFact]
    public Task Retained_continuation_vetoes_actual_native_preedit_before_acquisition_and_can_resume_after_it_is_cancelled()
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted: false);
        var input = Assert.IsType<TextBox>(retained.Editor.View);
        var presenter = Assert.Single(input.GetVisualDescendants().OfType<CuiFormattedTextPresenter>());
        // This is the genuine native presenter's composition state, not a claim that a
        // headless fixture drove an operating-system IME service or revived retired typing.
        presenter.PreeditText = "未確定";
        Assert.True(retained.Editor.HasActiveComposition);
        var before = await rig.DriveBytesAsync(); var originals = retained.Owner.OriginalTasks.ToArray();
        Task<HomeProductivityCuiNotesRunSession>? unexpected = null;
        Exception? refusal;
        try
        {
            refusal = Record.Exception((Action)(() =>
            { unexpected = rig.Keep(retained.Owner.ContinueRetainedRunAsync(retained.Editor, rig.Token)); }));
        }
        finally { if (unexpected is not null) await unexpected; }
        Assert.IsType<InvalidOperationException>(refusal); Assert.Null(unexpected);
        Assert.Equal(originals, retained.Owner.OriginalTasks);
        Assert.Same(retained.Editor, retained.Owner.Editor); Assert.True(retained.Owner.HasRetainedRunDraft);
        Assert.Equal(retained.Draft, retained.Editor.DraftText); Assert.True(retained.Editor.HasActiveComposition);
        var after = await rig.DriveBytesAsync(); Assert.Equal(before, after);

        presenter.PreeditText = null;
        var fresh = await rig.Keep(retained.Owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        Assert.False(fresh.HasActiveComposition); Assert.True(fresh.IsDirty);
        Assert.Equal(retained.Draft, fresh.DraftText); Assert.Equal(retained.Commit.Artifact.OwnerRevision, fresh.Context.CanonicalRevision);
        await rig.MountExistingEditorAsync(fresh);
        await rig.CloseNormallyAsync(retained.Owner);
        Assert.Equal(retained.Draft, fresh.DraftText);
    });

    [OriginalFlowTheory]
    [InlineData("profile")]
    [InlineData("content")]
    [InlineData("retirement")]
    public Task Retained_continuation_joins_the_actual_held_principal_and_refuses_changed_authority_source_or_lifetime(string change)
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted: false);
        var owner = retained.Owner;
        FlowOriginalFileSession? competingOwner = null;
        FlowHomeFileIntent? competingIntent = null;
        FlowOriginalFileCommit? competingCommit = null;
        if (change == "content")
        {
            competingOwner = await rig.OpenAsync(retained.Commit.FileId, retained.Commit.CasRevisionId, retained.Commit.StoreId);
            await rig.MountAsync(competingOwner, retained.ObjectId, retained.RunId);
            rig.ReplaceText("A separately reviewed, genuinely saved competing revision");
            competingIntent = await rig.Keep(competingOwner.PrepareSaveAsync(rig.Token));
            await rig.ReviewAndAcceptAsync(competingOwner, competingIntent);
        }
        HomeCoreStateRecord? originalProfile = change == "profile" ? await rig.ReadProfileAsync() : null;
        HomeCoreStateRecord? changedProfile = null;
        var bytesAfterChange = await rig.DriveBytesAsync();
        rig.Principal.Arm();
        var continuing = rig.Keep(owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        Task<string?>? principal = null; Task? close = null;
        var failures = new List<Exception>();
        try
        {
            using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            principal = await rig.Principal.HeldTaskAsync(entry.Token);
            Assert.False(principal.IsCompleted); Assert.False(continuing.IsCompleted);
            Assert.Contains(owner.OriginalTasks, value => ReferenceEquals(principal, value));
            if (change == "profile")
            {
                var profile = Assert.IsType<HomeLocalProfile>(originalProfile!.Payload.Deserialize<HomeLocalProfile>());
                changedProfile = await rig.RewriteProfileAsync(originalProfile,
                    JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }));
                Assert.NotEqual(rig.Workspace.Actor, await rig.Keep(rig.Home.Profiles.GetCurrentAsync(rig.Token).AsTask()));
            }
            else if (change == "content")
            {
                competingCommit = Committed(await rig.Keep(competingOwner!.FinishAsync(competingIntent!, rig.Token)));
                Assert.NotEqual(retained.Commit.Artifact.RevisionId, competingCommit.Artifact.RevisionId);
                Assert.Equal(retained.Commit.CasRevisionId, competingCommit.Revision.ParentRevisionId);
            }
            else
            {
                Assert.Equal("retirement", change);
                close = owner.CloseAndDrainAsync(); Assert.Same(close, owner.CloseAndDrainAsync());
                Assert.False(close.IsCompleted); Assert.False(continuing.IsCompleted);
            }
            bytesAfterChange = await rig.DriveBytesAsync();
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var observedFailure = await Record.ExceptionAsync(() => continuing);
        var closeFailure = close is null ? null : await Record.ExceptionAsync(() => close);
        if (failures.Count != 0)
        {
            if (observedFailure is not null) failures.Add(observedFailure);
            if (closeFailure is not null) failures.Add(closeFailure);
            throw new AggregateException("The actual continuation admission and all issued terminal tasks were joined.", failures);
        }
        Assert.NotNull(observedFailure); Assert.True(continuing.IsFaulted); Assert.True(principal!.IsCompletedSuccessfully);
        var cause = Assert.Single(AllLeaves(continuing.Exception!.InnerExceptions).Distinct<Exception>(ReferenceEqualityComparer.Instance));
        Assert.IsType<UnauthorizedAccessException>(cause);
        rig.AttestFailedOperation(continuing, cause);
        Assert.Same(retained.Editor, owner.Editor); Assert.True(owner.HasRetainedRunDraft);
        Assert.Equal(retained.Draft, retained.Editor.DraftText); Assert.Null(owner.PendingIntent);
        Assert.Equal(retained.Commit.Artifact.OwnerRevision, owner.Artifact.OwnerRevision);
        Assert.Equal(retained.Commit.CasRevisionId, owner.CasRevisionId);
        var after = await rig.DriveBytesAsync(); Assert.Equal(bytesAfterChange, after);
        if (changedProfile is not null) await rig.RewriteProfileAsync(changedProfile, originalProfile!.Payload);
        var current = await rig.ObserveSavedSnapshotAsync(retained.Commit.FileId);
        Assert.Equal((competingCommit ?? retained.Commit).Revision, current.Content.Revision);
        await rig.AssertOneTerminalAuditAsync(retained.Request.RequestId);
        await rig.AttestFaultedCloseAsync(owner, cause);
        Assert.Equal(retained.Draft, retained.Editor.DraftText);
    });

    [OriginalFlowFact]
    public Task Retained_continuation_source_failure_after_actual_remount_joins_that_replacement_and_preserves_the_old_draft()
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted: false);
        var observation = new ContinuationInputObservation(retained.Owner, retained.Editor);
        var failure = new IOException("The mounting owner refused its actual acquired continuation input.");
        var before = await rig.DriveBytesAsync();
        rig.AfterSource = () =>
        {
            if (observation.Capture() is not { } observed) return;
            _ = rig.Keep(observed); Assert.True(observed.IsCompletedSuccessfully);
            rig.AfterSource = null;
            throw failure;
        };
        var continuing = rig.Keep(retained.Owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        try { Assert.NotNull(await Record.ExceptionAsync(() => continuing)); }
        finally { rig.AfterSource = null; }
        Assert.True(continuing.IsFaulted);
        Assert.All(AllLeaves(continuing.Exception!.InnerExceptions), cause => Assert.Same(failure, cause));
        rig.AttestFailedOperation(continuing, failure);
        await AssertFailedContinuationCustodyAsync(rig, retained, observation, before, retained.Draft);
        Assert.Same(retained.Editor.View, rig.MountedInput);
        await rig.AttestFaultedCloseAsync(retained.Owner, failure);
    });

    [OriginalFlowFact]
    public Task Retained_continuation_original_input_cleanup_fault_preserves_its_exact_task_and_every_draft()
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted: false);
        var input = Assert.IsType<TextBox>(retained.Editor.View); Assert.False(input.IsReadOnly);
        var observation = new ContinuationInputObservation(retained.Owner, retained.Editor);
        var failure = new IOException("The actual retained native input failed its read-only close notification.");
        var notifications = 0;
        void FailingClose(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TextBox.IsReadOnlyProperty && input.IsReadOnly &&
                Interlocked.Increment(ref notifications) == 1) throw failure;
        }
        var before = await rig.DriveBytesAsync();
        input.PropertyChanged += FailingClose;
        rig.AfterSource = () => { if (observation.Capture() is { } observed) _ = rig.Keep(observed); };
        var continuing = rig.Keep(retained.Owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        try { Assert.NotNull(await Record.ExceptionAsync(() => continuing)); }
        finally { input.PropertyChanged -= FailingClose; rig.AfterSource = null; }
        Assert.Equal(1, notifications); Assert.True(input.IsReadOnly); Assert.True(continuing.IsFaulted);
        Assert.All(AllLeaves(continuing.Exception!.InnerExceptions), cause => Assert.Same(failure, cause));
        rig.AttestFailedOperation(continuing, failure);
        var oldClose = retained.Editor.CloseAndDrainAsync(); Assert.Same(oldClose, retained.Editor.CloseAndDrainAsync());
        Assert.NotNull(await Record.ExceptionAsync(() => oldClose)); Assert.True(oldClose.IsFaulted);
        Assert.Contains(retained.Owner.OriginalTasks, value => ReferenceEquals(oldClose, value));
        Assert.All(AllLeaves(oldClose.Exception!.InnerExceptions), cause => Assert.Same(failure, cause));
        await AssertFailedContinuationCustodyAsync(rig, retained, observation, before, retained.Draft);
        await rig.AttestFaultedCloseAsync(retained.Owner, failure);
        Assert.Equal(retained.Draft, retained.Editor.DraftText);
    });

    [OriginalFlowFact]
    public Task Retained_continuation_detects_real_replacement_input_during_admission_and_keeps_its_latest_text_in_original_custody()
        => Run(async rig =>
    {
        var retained = await RetainedFirstCreateAsync(rig, reverted: false);
        var observation = new ContinuationInputObservation(retained.Owner, retained.Editor);
        var before = await rig.DriveBytesAsync();
        rig.AfterSource = () =>
        {
            if (observation.Capture() is not { } observed) return;
            _ = rig.Keep(observed); Assert.True(observed.IsCompletedSuccessfully);
            rig.AfterSource = null; rig.Principal.Arm();
        };
        var continuing = rig.Keep(retained.Owner.ContinueRetainedRunAsync(retained.Editor, rig.Token));
        Task<string?>? principal = null;
        var failures = new List<Exception>();
        var latest = retained.Draft + " — native input while the replacement awaits admission";
        try
        {
            using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            principal = await rig.Principal.HeldTaskAsync(entry.Token);
            Assert.False(principal.IsCompleted); Assert.False(continuing.IsCompleted);
            var candidate = Assert.IsType<HomeProductivityCuiNotesRunSession>(observation.Value);
            Assert.NotSame(retained.Editor, candidate); Assert.Same(retained.Editor, retained.Owner.Editor);
            // The old input is retired. Only this genuine newly acquired input receives
            // keyboard input; a source callback cannot fabricate a successful Home/Files grant.
            await rig.MountExistingEditorAsync(candidate);
            rig.Append(" — native input while the replacement awaits admission");
            Assert.Equal(latest, candidate.DraftText); Assert.Equal(retained.Draft, retained.Editor.DraftText);
            Assert.Contains(retained.Owner.OriginalTasks, value => ReferenceEquals(observation.Actual, value));
            Assert.Contains(retained.Owner.OriginalTasks, value => ReferenceEquals(principal, value));
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.AfterSource = null; rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var refusal = await Record.ExceptionAsync(() => continuing);
        if (failures.Count != 0)
        {
            if (refusal is not null) failures.Add(refusal);
            throw new AggregateException("The original candidate input, held admission and continuation all settled.", failures);
        }
        Assert.NotNull(refusal); Assert.True(continuing.IsFaulted); Assert.True(principal!.IsCompletedSuccessfully);
        var cause = Assert.Single(AllLeaves(continuing.Exception!.InnerExceptions).Distinct<Exception>(ReferenceEqualityComparer.Instance));
        Assert.IsType<InvalidOperationException>(cause);
        rig.AttestFailedOperation(continuing, cause);
        await AssertFailedContinuationCustodyAsync(rig, retained, observation, before, latest);
        // The exact successful acquisition Task remains the recovery receipt for the newer
        // candidate text even after its view closes. No product recovery route is implied.
        Assert.Equal(latest, (await observation.Actual!).DraftText);
        await rig.AttestFaultedCloseAsync(retained.Owner, cause);
        Assert.Equal(latest, observation.Value!.DraftText); Assert.Equal(retained.Draft, retained.Editor.DraftText);
    });

    private sealed record RetainedFirstCreate(FlowOriginalFileSession Owner, HomeProductivityCuiNotesRunSession Editor,
        FlowOriginalFileCommit Commit, FlowHomeFileIntent Intent, HomePermissionAuthorization Request,
        Guid ObjectId, Guid RunId, string ReviewedText, string Draft);

    private static async Task<RetainedFirstCreate> RetainedFirstCreateAsync(Rig rig, bool reverted)
    {
        var original = FlowArtifact.CreateBlank("Retained first native Flow draft");
        var owner = await rig.DraftAsync(original);
        var paragraph = Assert.Single(original.Content.Objects);
        var run = Assert.Single(HomeNotesSharedObjects.Read(paragraph).Runs);
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, run.Id);
        Assert.Equal(string.Empty, editor.DraftText); Assert.False(editor.IsDirty);
        const string reviewed = "Reviewed native text B — नमस्ते";
        rig.ReplaceText(reviewed);
        var intent = await rig.Keep(owner.PrepareCreateAsync(rig.Token));
        var request = await rig.ReviewAndAcceptAsync(owner, intent);
        if (reverted) rig.ReplaceText(string.Empty); else rig.Append(" plus a later unsaved continuation 👩‍💻");
        var later = editor.DraftText; Assert.NotEqual(reviewed, later);
        Assert.Equal(!reverted, editor.IsDirty);
        var commit = Committed(await rig.Keep(owner.FinishAsync(intent, rig.Token)));
        Assert.Equal(reviewed, Assert.Single(HomeNotesSharedObjects.Read(Assert.Single(commit.Artifact.Content.Objects)).Runs).Text);
        Assert.Same(editor, owner.Editor); Assert.NotNull(editor.RetiredReason);
        Assert.Equal(original.OwnerRevision, editor.Context.CanonicalRevision); Assert.Equal(later, editor.DraftText);
        Assert.Equal(!reverted, editor.IsDirty); Assert.True(owner.HasRetainedRunDraft); Assert.Null(owner.PendingIntent);
        Assert.False(Assert.IsType<TextBox>(editor.View).IsEffectivelyEnabled);
        await rig.AssertOneTerminalAuditAsync(request.RequestId);
        return new(owner, editor, commit, intent, request, paragraph.ObjectId, run.Id, reviewed, later);
    }

    private static async Task AssertFailedContinuationCustodyAsync(Rig rig, RetainedFirstCreate retained,
        ContinuationInputObservation observation, byte[] expectedDrive, string candidateText)
    {
        var actual = Assert.IsAssignableFrom<Task<HomeProductivityCuiNotesRunSession>>(observation.Actual);
        Assert.True(actual.IsCompletedSuccessfully);
        var candidate = await actual; Assert.Same(observation.Value, candidate);
        Assert.NotSame(retained.Editor, candidate);
        Assert.Contains(retained.Owner.OriginalTasks, value => ReferenceEquals(actual, value));
        var close = candidate.CloseAndDrainAsync(); Assert.Same(close, candidate.CloseAndDrainAsync());
        await close; Assert.True(close.IsCompletedSuccessfully);
        Assert.Contains(retained.Owner.OriginalTasks, value => ReferenceEquals(close, value));
        Assert.Throws<ObjectDisposedException>(() => candidate.View);
        Assert.True(observation.Input!.IsReadOnly); Assert.Equal(candidateText, candidate.DraftText);
        Assert.Same(retained.Editor, retained.Owner.Editor); Assert.Equal(retained.Draft, retained.Editor.DraftText);
        Assert.True(retained.Owner.HasRetainedRunDraft); Assert.Null(retained.Owner.PendingIntent);
        Assert.Equal(retained.Commit.Artifact.OwnerRevision, retained.Owner.Artifact.OwnerRevision);
        Assert.Equal(retained.Commit.CasRevisionId, retained.Owner.CasRevisionId);
        var after = await rig.DriveBytesAsync(); Assert.Equal(expectedDrive, after);
        var saved = await rig.ObserveSavedSnapshotAsync(retained.Commit.FileId);
        Assert.Equal(retained.Commit.Revision, saved.Content.Revision);
        var known = Committed(await rig.Keep(retained.Owner.ReconcileAsync(retained.Intent, rig.Token)));
        Assert.Equal(retained.Commit.FileId, known.FileId); Assert.Equal(retained.Commit.CasRevisionId, known.CasRevisionId);
        Assert.Equal(retained.Commit.Revision, known.Revision); Assert.Equal(retained.Commit.Artifact.OwnerRevision, known.Artifact.OwnerRevision);
        var afterReceipt = await rig.DriveBytesAsync(); Assert.Equal(expectedDrive, afterReceipt);
        Assert.Same(retained.Editor, retained.Owner.Editor); Assert.Equal(retained.Draft, retained.Editor.DraftText);
        await rig.AssertOneTerminalAuditAsync(retained.Request.RequestId);
    }

    private sealed class ContinuationInputObservation
    {
        private readonly FlowOriginalFileSession _owner;
        private readonly HashSet<Task> _before;
        private int _captured;
        internal Task<HomeProductivityCuiNotesRunSession>? Actual;
        internal HomeProductivityCuiNotesRunSession? Value;
        internal TextBox? Input;
        internal ContinuationInputObservation(FlowOriginalFileSession owner, HomeProductivityCuiNotesRunSession previous)
        {
            Assert.Same(previous, owner.Editor);
            _owner = owner; _before = new(owner.OriginalTasks, ReferenceEqualityComparer.Instance);
        }
        internal Task? Capture()
        {
            if (Volatile.Read(ref _captured) != 0) return null;
            var actual = _owner.OriginalTasks.OfType<Task<HomeProductivityCuiNotesRunSession>>().FirstOrDefault(value =>
                !_before.Contains(value) && value.IsCompletedSuccessfully);
            if (actual is null || Interlocked.Exchange(ref _captured, 1) != 0) return null;
            Actual = actual;
            return ObserveAsync(actual);
        }
        private async Task ObserveAsync(Task<HomeProductivityCuiNotesRunSession> actual)
        {
            // Await only the exact already-completed creation. The observer task is kept
            // by the fixture too; no blocking task read or successful source substitute.
            Value = await actual; Input = Assert.IsType<TextBox>(Value.View);
        }
    }

    // Confirmed-destination acceptance. All preceding eighteen cases remain byte-identical.
    [OriginalFlowFact]
    public Task Confirmed_destination_creates_only_in_the_selected_original_workspace_and_uses_its_real_Home_save() => Run(async rig =>
    {
        var pair = await rig.CreateAlternativeWorkspaceAsync();
        var selected = pair.Selected;
        var otherBefore = await rig.CaptureDestinationAsync(pair.Alternative);
        var originalMap = selected.Configuration.AppFolders.ToArray();
        Assert.Equal(9, originalMap.Length); Assert.DoesNotContain("flow", selected.Configuration.AppFolders.Keys);
        var draft = FlowArtifact.CreateBlank("The explicitly selected original destination");
        var actual = rig.StartChosenDraft(draft, selected);
        var opened = await rig.JoinChosenDraftAsync(actual);
        Assert.Null(opened.Failure);
        var owner = Assert.IsType<FlowOriginalFileSession>(opened.Owner);
        await rig.RefreshChosenWorkspaceAsync(selected);
        Assert.Equal(selected.Configuration.StoreId, rig.Workspace.Configuration.StoreId);
        Assert.Equal(selected.Configuration.RootDirectory, rig.Workspace.Configuration.RootDirectory);
        Assert.Equal(selected.Configuration.LocationId, rig.Workspace.Configuration.LocationId);
        Assert.Equal(selected.Actor, rig.Workspace.Actor);
        Assert.Equal(10, rig.Workspace.Configuration.AppFolders.Count);
        Assert.All(originalMap, item => Assert.Equal(item.Value, rig.Workspace.Configuration.AppFolders[item.Key]));
        Assert.Null(owner.FileId); Assert.Null(owner.CasRevisionId); Assert.Null(owner.ContentRevision);
        var flowDirectory = Path.Combine(selected.Configuration.RootDirectory, "Flow");
        Assert.True(Directory.Exists(flowDirectory)); Assert.Empty(Directory.EnumerateFileSystemEntries(flowDirectory));
        Assert.Empty(await rig.FlowItemsAsync());
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));

        var paragraph = Assert.Single(draft.Content.Objects); var run = Assert.Single(HomeNotesSharedObjects.Read(paragraph).Runs);
        var editor = await rig.MountAsync(owner, paragraph.ObjectId, run.Id);
        rig.ReplaceText("Saved through the same Home engine into the confirmed original destination");
        var intendedText = editor.DraftText;
        var intent = await rig.Keep(owner.PrepareCreateAsync(rig.Token));
        var review = await rig.ReviewAndAcceptAsync(owner, intent);
        Assert.Empty(Directory.EnumerateFiles(flowDirectory, "*" + FlowArtifactCodec.FileExtension, SearchOption.AllDirectories));
        var saved = Committed(await rig.Keep(owner.FinishAsync(intent, rig.Token)));
        Assert.Equal(selected.Configuration.StoreId, saved.StoreId);
        var row = await rig.Keep(rig.Workspace.Provider.GetForOriginalStoreAsync(saved.StoreId, saved.FileId, rig.Token));
        Assert.True(row.IsSuccess, row.Error?.Message);
        Assert.Equal(rig.Workspace.Configuration.AppFolders["flow"], row.Value!.ParentId);
        Assert.Single(Directory.EnumerateFiles(flowDirectory, "*" + FlowArtifactCodec.FileExtension, SearchOption.AllDirectories));
        Assert.Equal(intendedText, Assert.Single(HomeNotesSharedObjects.Read(Assert.Single(saved.Artifact.Content.Objects)).Runs).Text);
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));
        await rig.AssertOneTerminalAuditAsync(review.RequestId); await rig.CloseNormallyAsync(owner);
        var reopened = await rig.OpenAsync(saved.FileId, saved.CasRevisionId, selected.Configuration.StoreId);
        var native = await rig.MountAsync(reopened, paragraph.ObjectId, run.Id);
        Assert.Equal(intendedText, native.DraftText); Assert.False(native.IsDirty);
    });

    [OriginalFlowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Confirmed_destination_refuses_a_real_profile_and_store_switch_without_setting_up_the_new_current_destination(bool duringAdmission)
        => Run(async rig =>
    {
        var pair = await rig.CreateAlternativeWorkspaceAsync();
        var selectedBefore = await rig.CaptureDestinationAsync(pair.Selected);
        var otherBefore = await rig.CaptureDestinationAsync(pair.Alternative);
        HomeCoreStateRecord? changedProfile = null;
        if (!duringAdmission) changedProfile = await rig.SwitchToAlternativeAsync(pair);
        else rig.Principal.Arm();
        var actual = rig.StartChosenDraft(FlowArtifact.CreateBlank("Selection cannot follow another profile"), pair.Selected);
        Task<string?>? principal = null;
        var failures = new List<Exception>();
        try
        {
            if (duringAdmission)
            {
                using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                principal = await rig.Principal.HeldTaskAsync(entry.Token);
                Assert.False(principal.IsCompleted); Assert.False(actual.IsCompleted);
                AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
                changedProfile = await rig.SwitchToAlternativeAsync(pair);
            }
            var current = await rig.Keep(rig.Authority.GetCurrentAsync(rig.Token));
            Assert.NotNull(current); Assert.Equal(pair.Alternative.Configuration.StoreId, current.Configuration.StoreId);
            Assert.Equal(pair.Alternative.Actor, current.Actor);
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var outcome = await rig.JoinChosenDraftAsync(actual);
        if (changedProfile is not null)
            try { await rig.RewriteProfileAsync(changedProfile, pair.OriginalProfilePayload); }
            catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0)
        {
            if (outcome.Failure is not null) failures.Add(outcome.Failure);
            throw new AggregateException("The real selected/current workspaces and issued draft acquisition settled.", failures);
        }
        AssertChosenAuthorityRefusal(rig, actual, outcome);
        if (principal is not null) Assert.True(principal.IsCompletedSuccessfully);
        AssertDestinationUnchanged(selectedBefore, await rig.CaptureDestinationAsync(pair.Selected));
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));
        AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
    });

    [OriginalFlowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Confirmed_destination_refuses_a_genuine_same_payload_configuration_CAS_before_lazy_setup(bool duringAdmission)
        => Run(async rig =>
    {
        var pair = await rig.CreateAlternativeWorkspaceAsync();
        var selectedBefore = await rig.CaptureDestinationAsync(pair.Selected);
        var otherBefore = await rig.CaptureDestinationAsync(pair.Alternative);
        if (!duringAdmission) await rig.AdvanceWorkspaceConfigurationAsync(pair.Selected);
        else rig.Principal.Arm();
        var actual = rig.StartChosenDraft(FlowArtifact.CreateBlank("The selected original configuration is fixed"), pair.Selected);
        Task<string?>? principal = null;
        var failures = new List<Exception>();
        try
        {
            if (duringAdmission)
            {
                using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                principal = await rig.Principal.HeldTaskAsync(entry.Token);
                Assert.False(principal.IsCompleted); Assert.False(actual.IsCompleted);
                AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
                await rig.AdvanceWorkspaceConfigurationAsync(pair.Selected);
            }
            var current = await rig.Keep(rig.Authority.GetCurrentAsync(rig.Token));
            Assert.NotNull(current); Assert.Equal(pair.Selected.Configuration.StoreId, current.Configuration.StoreId);
            AssertJson(JsonSerializer.SerializeToElement(pair.Selected.Configuration), JsonSerializer.SerializeToElement(current.Configuration));
            Assert.NotSame(pair.Selected.Provider, current.Provider);
            Assert.NotSame(pair.Selected.Directories, current.Directories);
            Assert.NotSame(pair.Selected.Materializations, current.Materializations);
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var outcome = await rig.JoinChosenDraftAsync(actual);
        if (failures.Count != 0)
        {
            if (outcome.Failure is not null) failures.Add(outcome.Failure);
            throw new AggregateException("The actual configuration revision and retained draft acquisition settled.", failures);
        }
        AssertChosenAuthorityRefusal(rig, actual, outcome);
        if (principal is not null) Assert.True(principal.IsCompletedSuccessfully);
        AssertDestinationUnchanged(selectedBefore, await rig.CaptureDestinationAsync(pair.Selected));
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));
        AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
    });

    [OriginalFlowFact]
    public Task Confirmed_destination_captures_the_callers_map_before_await_without_mutating_the_genuine_original_owner() => Run(async rig =>
    {
        var pair = await rig.CreateAlternativeWorkspaceAsync();
        var originalMap = pair.Selected.Configuration.AppFolders.ToArray();
        var callerMap = originalMap.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var observation = pair.Selected with { Configuration = pair.Selected.Configuration with { AppFolders = callerMap } };
        var otherBefore = await rig.CaptureDestinationAsync(pair.Alternative);
        rig.Principal.Arm();
        var actual = rig.StartChosenDraft(FlowArtifact.CreateBlank("Confirmed map snapshot"), observation);
        Task<string?>? principal = null;
        var failures = new List<Exception>();
        try
        {
            using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            principal = await rig.Principal.HeldTaskAsync(entry.Token);
            Assert.False(principal.IsCompleted); Assert.False(actual.IsCompleted);
            // Only this caller-owned map changes. Altering the genuine cached map would
            // withdraw original authority and would not test synchronous input capture.
            callerMap["boards"] = HostedItemId.New(); callerMap.Remove("write");
            callerMap.Add("not-a-configured-app", HostedItemId.New());
            Assert.All(originalMap, item => Assert.Equal(item.Value, pair.Selected.Configuration.AppFolders[item.Key]));
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var outcome = await rig.JoinChosenDraftAsync(actual);
        if (failures.Count != 0)
        {
            if (outcome.Failure is not null) failures.Add(outcome.Failure);
            throw new AggregateException("The original destination snapshot and its actual source acknowledgement settled.", failures);
        }
        Assert.Null(outcome.Failure); Assert.True(principal!.IsCompletedSuccessfully);
        var owner = Assert.IsType<FlowOriginalFileSession>(outcome.Owner);
        await rig.RefreshChosenWorkspaceAsync(pair.Selected);
        Assert.All(originalMap, item => Assert.Equal(item.Value, rig.Workspace.Configuration.AppFolders[item.Key]));
        Assert.Equal(10, rig.Workspace.Configuration.AppFolders.Count);
        Assert.DoesNotContain("not-a-configured-app", rig.Workspace.Configuration.AppFolders.Keys);
        Assert.NotEqual(callerMap["boards"], rig.Workspace.Configuration.AppFolders["boards"]);
        Assert.Null(owner.FileId); Assert.Empty(await rig.FlowItemsAsync());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(pair.Selected.Configuration.RootDirectory, "Flow")));
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));
        await rig.CloseNormallyAsync(owner);
    });

    [OriginalFlowTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Confirmed_destination_cancellation_before_setup_joins_the_original_ack_and_leaves_both_workspaces_unchanged(bool duringAdmission)
        => Run(async rig =>
    {
        var pair = await rig.CreateAlternativeWorkspaceAsync();
        var selectedBefore = await rig.CaptureDestinationAsync(pair.Selected);
        var otherBefore = await rig.CaptureDestinationAsync(pair.Alternative);
        using var requested = new CancellationTokenSource();
        if (duringAdmission) rig.Principal.Arm(); else requested.Cancel();
        var actual = rig.StartChosenDraft(FlowArtifact.CreateBlank("Cancelled confirmed destination"), pair.Selected, requested.Token);
        Task<string?>? principal = null;
        var failures = new List<Exception>();
        try
        {
            if (duringAdmission)
            {
                using var entry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                principal = await rig.Principal.HeldTaskAsync(entry.Token);
                Assert.False(principal.IsCompleted); Assert.False(actual.IsCompleted);
                AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
                requested.Cancel();
                Assert.False(actual.IsCompleted); Assert.False(principal.IsCompleted);
            }
        }
        catch (Exception error) { failures.Add(error); }
        finally { rig.Principal.Release(); }
        try { if (principal is not null) await principal; } catch (Exception error) { failures.Add(error); }
        var outcome = await rig.JoinChosenDraftAsync(actual);
        if (failures.Count != 0)
        {
            if (outcome.Failure is not null) failures.Add(outcome.Failure);
            throw new AggregateException("The cancelled admission still joined its exact original source.", failures);
        }
        Assert.Null(outcome.Owner); Assert.NotNull(outcome.Failure);
        rig.AttestChosenDraftCancellation(actual, outcome.Failure, requested.Token);
        if (principal is not null) Assert.True(principal.IsCompletedSuccessfully);
        AssertDestinationUnchanged(selectedBefore, await rig.CaptureDestinationAsync(pair.Selected));
        AssertDestinationUnchanged(otherBefore, await rig.CaptureDestinationAsync(pair.Alternative));
        AssertNoFlowDestination(pair.Selected); AssertNoFlowDestination(pair.Alternative);
    });

    private sealed record DestinationPair(NativeFilesWorkspace Selected, NativeFilesWorkspace Alternative,
        JsonElement OriginalProfilePayload, JsonElement AlternativeProfilePayload);
    private sealed record DestinationSnapshot(byte[] Drive, byte[] Bindings, string[] RootEntries, string[] Artifacts,
        JsonElement Configuration);
    private sealed record ChosenDraftOutcome(FlowOriginalFileSession? Owner, Exception? Failure);

    private static void AssertDestinationUnchanged(DestinationSnapshot expected, DestinationSnapshot actual)
    {
        Assert.Equal(expected.Drive, actual.Drive); Assert.Equal(expected.Bindings, actual.Bindings);
        Assert.Equal(expected.RootEntries, actual.RootEntries); Assert.Equal(expected.Artifacts, actual.Artifacts);
        AssertJson(expected.Configuration, actual.Configuration);
    }
    private static void AssertNoFlowDestination(NativeFilesWorkspace workspace)
    {
        Assert.DoesNotContain("flow", workspace.Configuration.AppFolders.Keys);
        Assert.False(Directory.Exists(Path.Combine(workspace.Configuration.RootDirectory, "Flow")));
        Assert.Empty(Directory.EnumerateFiles(workspace.Configuration.RootDirectory, "*" + FlowArtifactCodec.FileExtension, SearchOption.AllDirectories));
    }
    private static void AssertChosenAuthorityRefusal(Rig rig, Task<FlowOriginalFileSession> actual, ChosenDraftOutcome outcome)
    {
        Assert.Null(outcome.Owner); Assert.NotNull(outcome.Failure); Assert.True(actual.IsFaulted);
        var cause = Assert.Single(AllLeaves(actual.Exception!.InnerExceptions).Distinct<Exception>(ReferenceEqualityComparer.Instance));
        Assert.IsType<UnauthorizedAccessException>(cause);
        rig.AttestFailedOperation(actual, cause);
    }

    private static FlowOriginalFileCommit Committed(FlowOriginalOperationResult result)
    {
        Assert.Equal(FlowOriginalOperationOutcome.Committed, result.Outcome);
        Assert.True(result.AuditRecorded);
        return Assert.IsType<FlowOriginalFileCommit>(result.Commit);
    }

    private static FlowArtifact RichArtifact()
    {
        var block = new NotesBlock
        {
            Kind = NotesBlockKind.Paragraph, StyleId = string.Empty, PlainText = "before middle after",
            Runs = [new() { Text = "before " }, new() { Text = "middle", Bold = true, Italic = true,
                Foreground = "#FF112233", Language = "en-GB" }, new() { Text = " after", Link = "https://example.test/retained" }],
            Paragraph = new() { IndentLeft = 12, KeepWithNext = true, LineSpacing = 1.5 }
        };
        var paragraph = HomeNotesSharedObjects.Project(block);
        var content = JsonNode.Parse(paragraph.Content.GetRawText())!;
        content["FutureParagraph"] = JsonNode.Parse("{\"preserve\":[1,2,3]}");
        content["Runs"]![1]!["FutureRun"] = "opaque selected-run extension";
        paragraph = paragraph with
        {
            Content = JsonSerializer.SerializeToElement(content), Formatting = Json("{\"custom\":\"retained\"}"),
            Accessibility = Json("{\"label\":\"original paragraph\"}"), Layout = Json("{\"customLayout\":17}"),
            AssetReferences = ["asset:retained"], Extensions = new Dictionary<string, JsonElement> { ["futureObject"] = Json("{\"v\":3}") }
        };
        var empty = Json("{}");
        var opaque = new HomeProductivityObject(Guid.NewGuid(), "future.flow.object", 7,
            Json("{\"children\":[{\"opaqueId\":\"uninterpreted\"}],\"value\":42}"), empty, empty, [], empty);
        var bundle = new HomeProductivityObjectBundle(1, [paragraph, opaque],
            [new("retained-style", 1, "Retained shared style", "shared", Json("{\"fontSize\":18}"), Json("{\"flow\":\"retained\"}"))],
            ["asset:retained"], Json("{\"label\":\"original Flow\"}"), Json("{\"text\":\"portable original\"}"))
        { Extensions = new Dictionary<string, JsonElement> { ["futureBundle"] = Json("{\"preserve\":true}") } };
        return new(Guid.NewGuid(), Guid.NewGuid(), "Original Flow review", bundle,
            new Dictionary<string, JsonElement> { ["futureEnvelope"] = Json("{\"preserve\":9}") });
    }

    private static void AssertSelectedEdit(FlowArtifact before, FlowArtifact after, Guid runId, string text)
    {
        Assert.Equal(before.ArtifactId, after.ArtifactId);
        Assert.Equal(before.Title, after.Title);
        Assert.Equal(before.Content.Objects.Select(value => value.ObjectId), after.Content.Objects.Select(value => value.ObjectId));
        var old = before.Content.Objects[0]; var changed = after.Content.Objects[0];
        var oldRuns = old.Content.GetProperty("Runs"); var newRuns = changed.Content.GetProperty("Runs");
        Assert.Equal(3, newRuns.GetArrayLength());
        Assert.Equal(runId, newRuns[1].GetProperty("Id").GetGuid());
        Assert.Equal(text, newRuns[1].GetProperty("Text").GetString());
        var expectedSelected = JsonNode.Parse(oldRuns[1].GetRawText())!;
        expectedSelected["Text"] = text;
        AssertJson(JsonSerializer.SerializeToElement(expectedSelected), newRuns[1]);
        AssertJson(oldRuns[0], newRuns[0]); AssertJson(oldRuns[2], newRuns[2]);
        Assert.Equal("before " + text + " after", changed.Content.GetProperty("PlainText").GetString());
        foreach (var property in old.Content.EnumerateObject().Where(value => value.Name is not ("Runs" or "PlainText")))
            AssertJson(property.Value, changed.Content.GetProperty(property.Name));
        AssertJson(old.Formatting, changed.Formatting); AssertJson(old.Layout, changed.Layout);
        AssertJson(old.Accessibility, changed.Accessibility); Assert.Equal(old.AssetReferences, changed.AssetReferences);
        AssertJson(JsonSerializer.SerializeToElement(old.Extensions), JsonSerializer.SerializeToElement(changed.Extensions));
        AssertJson(JsonSerializer.SerializeToElement(before.Content.Objects[1]), JsonSerializer.SerializeToElement(after.Content.Objects[1]));
        AssertJson(JsonSerializer.SerializeToElement(before.Content.Styles), JsonSerializer.SerializeToElement(after.Content.Styles));
        Assert.Equal(before.Content.AssetReferences, after.Content.AssetReferences);
        AssertJson(before.Content.Accessibility, after.Content.Accessibility);
        AssertJson(before.Content.PortableFallback, after.Content.PortableFallback);
        AssertJson(JsonSerializer.SerializeToElement(before.Content.Extensions), JsonSerializer.SerializeToElement(after.Content.Extensions));
        AssertJson(JsonSerializer.SerializeToElement(before.Extensions), JsonSerializer.SerializeToElement(after.Extensions));
    }

    private static JsonElement Json(string text)
    { using var document = JsonDocument.Parse(text); return document.RootElement.Clone(); }
    private static void AssertJson(JsonElement expected, JsonElement actual) => Assert.True(JsonElement.DeepEquals(expected, actual));
    private static IEnumerable<Exception> AllLeaves(IEnumerable<Exception> errors)
    {
        foreach (var error in errors)
            if (error is AggregateException group)
                foreach (var cause in AllLeaves(group.InnerExceptions)) yield return cause;
            else yield return error;
    }

    private static async Task Run(Func<Rig, Task> body)
    {
        var native = HeadlessUnitTestSession.StartNew(typeof(FlowOriginalOwnerTestApplication));
        try
        {
            await native.Dispatch<bool>(async () =>
            {
                var rig = await Rig.CreateAsync();
                try { await body(rig); }
                catch (Exception original)
                {
                    try { await rig.DisposeAsync(); }
                    catch (Exception cleanup)
                    { throw new AggregateException("The Flow journey and its actual owner cleanup both failed.", original, cleanup); }
                    throw;
                }
                await rig.DisposeAsync(); return true;
            }, CancellationToken.None);
        }
        catch (Exception original)
        {
            try { await native.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("The Flow journey and maintained native dispatcher both failed.", original, cleanup); }
            throw;
        }
        await native.DisposeAsync();
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "9to1-flow-original-owner-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(90)), _process = new();
        private readonly List<CancellationTokenSource> _presentations = [];
        private readonly List<Task> _tasks = [];
        private readonly List<FlowOriginalFileSession> _sessions = [];
        private readonly Dictionary<FlowOriginalFileSession, Exception[]> _attestedClose = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Task, Exception> _attestedOperations = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Task, Exception[]> _chosenDraftFaults = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Task, CancellationToken> _chosenDraftCancellations = new(ReferenceEqualityComparer.Instance);
        private Window? _window;
        private TextBox? _input;
        internal CancellationToken Token => _deadline.Token;
        internal HomeNativeWindowsComposition Home = null!;
        internal NativeFilesWorkspaceService Files = null!;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal FilesArtifactResourceResolver Resolver = null!;
        internal FlowHomeRunActionProvider Actions = null!;
        internal FlowOriginalFileFactory Factory = null!;
        internal readonly PersistedAuditObserver Observer = new();
        internal readonly HeldContinuationPrincipal Principal = new(new OperatingSystemPrincipalSource());
        internal TextBox? MountedInput => _input;
        internal Action? AfterSource;

        internal static async Task<Rig> CreateAsync()
        {
            var rig = new Rig();
            try
            {
                var store = new FileHomeCoreStateStore(Path.Combine(rig._root, "Home", "home.json"), rig.Observer);
                rig.Observer.Bind(store);
                rig.Home = new(store, rig.Principal, new Paths(rig._root),
                    new("flow.original.test." + Guid.NewGuid().ToString("N")), originalActionPolicies: [new FlowNativeActionPolicies()],
                    configureOriginalStores: originals =>
                    {
                        rig.Files = new(originals.StateStore, originals.Profiles);
                        return new([rig.Files], new Dictionary<Type, object> { [typeof(NativeFilesWorkspaceService)] = rig.Files });
                    },
                    configureOriginalResolvers: originals =>
                    {
                        rig.Authority = new(rig.Files, originals.Identity.Profiles, originals.Ownership);
                        rig.Resolver = new(rig.Authority);
                        return new([rig.Resolver], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceAuthority)] = rig.Authority, [typeof(FilesArtifactResourceResolver)] = rig.Resolver });
                    },
                    configureOriginalProductivity: originals =>
                    {
                        rig.Actions = new(originals);
                        return new([rig.Actions], new Dictionary<Type, object> { [typeof(FlowHomeRunActionProvider)] = rig.Actions });
                    });
                await rig.Keep(rig.Home.StartOriginalAsync());
                var selected = Path.Combine(rig._root, "explicit-empty-Files"); Directory.CreateDirectory(selected);
                await rig.Keep(rig.Files.ConfigureNewAsync(selected, rig.Home.LocalStoreOwnership, rig.Token));
                rig.Workspace = await rig.Keep(rig.Authority.GetCurrentAsync(rig.Token)) ?? throw new InvalidOperationException("The original Files workspace was not bound.");
                Assert.DoesNotContain("flow", rig.Workspace.Configuration.AppFolders.Keys);
                Assert.Same(rig.Actions, rig.Home.Services.GetService(typeof(FlowHomeRunActionProvider)));
                Assert.Same(rig.Authority, rig.Home.Services.GetService(typeof(NativeFilesWorkspaceAuthority)));
                Assert.Same(rig.Resolver, rig.Home.Services.GetService(typeof(FilesArtifactResourceResolver)));
                rig.Factory = new(rig.Home, rig.Files, rig.Authority, rig.Resolver, rig.Actions, rig._process.Token);
                return rig;
            }
            catch (Exception original)
            {
                try { await rig.DisposeAsync(); }
                catch (Exception cleanup)
                { throw new AggregateException("The genuine Flow fixture construction and acquired cleanup both failed.", original, cleanup); }
                throw;
            }
        }

        internal Task<T> Keep<T>(Task<T> actual) { _tasks.Add(actual); return actual; }
        internal Task Keep(Task actual) { _tasks.Add(actual); return actual; }
        private CancellationToken Presentation()
        { var lifetime = new CancellationTokenSource(); _presentations.Add(lifetime); return lifetime.Token; }
        private void Source(Action body) { body(); AfterSource?.Invoke(); }
        internal async Task<FlowOriginalFileSession> DraftAsync(FlowArtifact artifact)
        {
            var actual = Keep(Factory.CreateDraftAsync(artifact, FixtureBudget, Presentation(), Source, Token));
            var owner = await actual; _sessions.Add(owner);
            Workspace = await Keep(Authority.GetCurrentAsync(Token)) ?? throw new InvalidOperationException("The first-use Flow workspace was not retained.");
            Assert.Contains("flow", Workspace.Configuration.AppFolders.Keys);
            return owner;
        }
        internal async Task<FlowOriginalFileSession> OpenAsync(HostedItemId fileId, FilesRevisionId revision, Guid storeId)
        {
            var actual = Keep(Factory.OpenAsync(fileId, revision, storeId, FixtureBudget, Presentation(), Source, Token));
            var owner = await actual; _sessions.Add(owner); return owner;
        }
        internal async Task<(FlowOriginalFileSession Owner, FlowOriginalFileCommit Commit)> CreateCommittedAsync(FlowArtifact artifact)
        {
            var owner = await DraftAsync(artifact);
            var intent = await Keep(owner.PrepareCreateAsync(Token));
            Assert.True(intent.IsCreate); Assert.Equal(artifact.ArtifactId, intent.ArtifactId);
            await ReviewAndAcceptAsync(owner, intent);
            var committed = Committed(await Keep(owner.FinishAsync(intent, Token)));
            Assert.Equal(intent.FileId, committed.FileId);
            return (owner, committed);
        }
        internal async Task<HomePermissionAuthorization> ReviewAndAcceptAsync(FlowOriginalFileSession owner, FlowHomeFileIntent intent)
        {
            var request = await Keep(owner.ReviewAsync(intent, Token));
            Assert.Equal(HomePermissionRequestState.PendingApproval, request.State);
            Assert.Same(intent, owner.PendingIntent);
            Assert.Equal(request.RequestId, owner.PendingAuthorization!.RequestId);
            Assert.True((await Keep(Home.Permissions.DecideAsync(request.RequestId, HomeApprovalChoice.Accept,
                cancellationToken: Token))).Succeeded);
            return request;
        }
        internal Task<FlowOriginalFileSession> StartChosenDraft(FlowArtifact draft, NativeFilesWorkspace selected,
            CancellationToken? operationToken = null) => Keep(Factory.CreateDraftAsync(draft, FixtureBudget, selected,
                Presentation(), Source, operationToken ?? Token));

        internal async Task<ChosenDraftOutcome> JoinChosenDraftAsync(Task<FlowOriginalFileSession> actual)
        {
            try
            {
                var acquired = await actual;
                // An unexpected success is still an acquired original owner. Retain it
                // before the assertion so a failing refusal case cannot abandon its cleanup.
                _sessions.Add(acquired);
                return new(acquired, null);
            }
            catch (Exception original) { return new(null, original); }
        }

        internal async Task RefreshChosenWorkspaceAsync(NativeFilesWorkspace selected)
        {
            Workspace = await Keep(Authority.GetCurrentAsync(Token))
                ?? throw new UnauthorizedAccessException("The confirmed original Files workspace was not retained.");
            Assert.Equal(selected.Actor, Workspace.Actor);
            Assert.Equal(selected.Configuration.StoreId, Workspace.Configuration.StoreId);
            Assert.Equal(selected.Configuration.RootDirectory, Workspace.Configuration.RootDirectory);
        }

        internal async Task<DestinationPair> CreateAlternativeWorkspaceAsync()
        {
            var selected = Workspace;
            var originalRecord = await ReadProfileAsync();
            var profile = Assert.IsType<HomeLocalProfile>(originalRecord.Payload.Deserialize<HomeLocalProfile>());
            var changed = await RewriteProfileAsync(originalRecord,
                JsonSerializer.SerializeToElement(profile with { ProfileId = Guid.NewGuid() }));
            NativeFilesWorkspace? alternative = null; Exception? failure = null;
            try
            {
                var root = Path.Combine(_root, "another-explicit-empty-Files"); Directory.CreateDirectory(root);
                await Keep(Files.ConfigureNewAsync(root, Home.LocalStoreOwnership, Token));
                alternative = await Keep(Authority.GetCurrentAsync(Token))
                    ?? throw new UnauthorizedAccessException("The second real disposable Files workspace was not bound.");
                Assert.NotEqual(selected.Actor, alternative.Actor);
                Assert.NotEqual(selected.Configuration.StoreId, alternative.Configuration.StoreId);
                Assert.NotSame(selected.Provider, alternative.Provider);
                Assert.Equal(root, alternative.Configuration.RootDirectory);
                Assert.Equal(9, alternative.Configuration.AppFolders.Count);
                Assert.DoesNotContain("flow", alternative.Configuration.AppFolders.Keys);
            }
            catch (Exception original) { failure = original; }
            try { await RewriteProfileAsync(changed, originalRecord.Payload); }
            catch (Exception restoration)
            {
                if (failure is not null) throw new AggregateException("Alternative original workspace creation and profile restoration failed.", failure, restoration);
                throw;
            }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            var current = await Keep(Authority.GetCurrentAsync(Token)); Assert.NotNull(current);
            Assert.Equal(selected.Actor, current.Actor); Assert.Same(selected.Provider, current.Provider);
            Assert.Same(selected.Directories, current.Directories); Assert.Same(selected.Materializations, current.Materializations);
            return new(selected, alternative!, originalRecord.Payload.Clone(), changed.Payload.Clone());
        }

        internal async Task<HomeCoreStateRecord> SwitchToAlternativeAsync(DestinationPair pair)
        {
            var current = await ReadProfileAsync();
            AssertJson(pair.OriginalProfilePayload, current.Payload);
            return await RewriteProfileAsync(current, pair.AlternativeProfilePayload);
        }

        internal async Task AdvanceWorkspaceConfigurationAsync(NativeFilesWorkspace selected)
        {
            var read = await Keep(Home.StateStore.ReadAsync(Token)); Assert.True(read.IsSuccess, read.Failure?.Message);
            var original = Assert.Single(read.State!.Records, value => value.RecordId == "files.native-workspace:" + selected.Actor.ProfileId);
            AssertJson(JsonSerializer.SerializeToElement(selected.Configuration), original.Payload);
            var actor = await Keep(Home.Profiles.GetCurrentAsync(Token).AsTask()); Assert.Equal(selected.Actor, actor);
            var written = await Keep(Home.StateStore.WriteGuardedAsync(original with { Payload = original.Payload.Clone() },
                original.Revision, actor!, Home.Profiles, Token));
            Assert.True(written.IsSuccess, written.Failure?.Message);
            var current = Assert.Single(written.State!.Records, value => value.RecordId == original.RecordId);
            Assert.Equal(original.Revision + 1, current.Revision); AssertJson(original.Payload, current.Payload);
        }

        internal async Task<DestinationSnapshot> CaptureDestinationAsync(NativeFilesWorkspace workspace)
        {
            var root = workspace.Configuration.RootDirectory;
            var drive = await Keep(File.ReadAllBytesAsync(Path.Combine(root, ".9to1-files", "drive.json"), Token));
            var bindings = await Keep(File.ReadAllBytesAsync(Path.Combine(root, ".9to1-files", "bindings.json"), Token));
            var entries = Directory.GetFileSystemEntries(root)
                .Select(value => Path.GetFileName(value) ?? throw new InvalidDataException("A disposable workspace entry has no leaf name."))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var artifacts = Directory.GetFiles(root, "*" + FlowArtifactCodec.FileExtension, SearchOption.AllDirectories)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var read = await Keep(Home.StateStore.ReadAsync(Token)); Assert.True(read.IsSuccess, read.Failure?.Message);
            var configuration = Assert.Single(read.State!.Records,
                value => value.RecordId == "files.native-workspace:" + workspace.Actor.ProfileId).Payload.Clone();
            return new(drive, bindings, entries, artifacts, configuration);
        }

        internal void AttestChosenDraftCancellation(Task actual, Exception observed, CancellationToken requested)
        {
            Assert.True(requested.IsCancellationRequested);
            Assert.False(Token.IsCancellationRequested); Assert.False(_process.IsCancellationRequested);
            Assert.All(_presentations, lifetime => Assert.False(lifetime.IsCancellationRequested));
            Assert.Null(Home.OriginalCloseTask);
            if (actual.IsFaulted)
            {
                var causes = AllLeaves(actual.Exception!.InnerExceptions).Distinct<Exception>(ReferenceEqualityComparer.Instance).ToArray();
                Assert.NotEmpty(causes);
                Assert.All(causes, cause => Assert.True(Assert.IsAssignableFrom<OperationCanceledException>(cause).CancellationToken.IsCancellationRequested));
                _chosenDraftFaults.Add(actual, causes);
            }
            else
            {
                Assert.True(actual.IsCanceled);
                var cancellation = Assert.IsAssignableFrom<OperationCanceledException>(observed);
                Assert.True(cancellation.CancellationToken.IsCancellationRequested);
                _chosenDraftCancellations.Add(actual, cancellation.CancellationToken);
            }
        }

        private bool IsAttestedChosenDraftFailure(Task actual, Exception observed) =>
            actual.IsFaulted && _chosenDraftFaults.TryGetValue(actual, out var causes) &&
                AllLeaves(actual.Exception!.InnerExceptions).All(cause => causes.Any(known => ReferenceEquals(known, cause))) ||
            actual.IsCanceled && observed is OperationCanceledException cancellation &&
                _chosenDraftCancellations.TryGetValue(actual, out var token) && cancellation.CancellationToken == token;

        internal async Task<HomeProductivityCuiNotesRunSession> MountAsync(FlowOriginalFileSession owner, Guid objectId, Guid runId)
        {
            var editor = await Keep(owner.SelectRunAsync(objectId, runId, Token));
            var window = _window ??= new Window { Width = 720, Height = 220 };
            window.Content = editor.View;
            var input = _input = Assert.IsType<TextBox>(editor.View);
            if (!window.IsVisible) window.Show();
            input.Focus(); window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(input.IsEffectivelyVisible); Assert.True(input.IsEffectivelyEnabled);
            return editor;
        }
        internal async Task MountExistingEditorAsync(HomeProductivityCuiNotesRunSession editor)
        {
            var window = _window ??= new Window { Width = 720, Height = 220 };
            window.Content = editor.View;
            var input = _input = Assert.IsType<TextBox>(editor.View);
            if (!window.IsVisible) window.Show();
            input.Focus(); window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(input.IsEffectivelyVisible); Assert.True(input.IsEffectivelyEnabled);
            Assert.Equal(editor.DraftText, input.Text);
        }
        internal void ReplaceText(string text)
        {
            var input = _input ?? throw new InvalidOperationException("No actual Flow input is mounted.");
            var window = _window ?? throw new InvalidOperationException("No actual Flow input window is mounted.");
            input.Focus(); input.SelectAll();
            if (text.Length == 0)
            {
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
            }
            else window.KeyTextInput(text);
            window.UpdateLayout(); Assert.Equal(text, input.Text);
        }
        internal void Append(string text)
        {
            var input = _input ?? throw new InvalidOperationException("No actual Flow input is mounted.");
            var window = _window ?? throw new InvalidOperationException("No actual Flow input window is mounted.");
            input.Focus(); input.CaretIndex = input.Text?.Length ?? 0;
            input.SelectionStart = input.CaretIndex; input.SelectionEnd = input.CaretIndex;
            window.KeyTextInput(text); window.UpdateLayout();
        }
        internal Task<byte[]> DriveBytesAsync() => Keep(File.ReadAllBytesAsync(
            Path.Combine(Workspace.Configuration.RootDirectory, ".9to1-files", "drive.json"), Token));
        internal async Task<FilesArtifactSnapshot> ObserveSavedSnapshotAsync(HostedItemId fileId)
        {
            var row = await Keep(Workspace.Provider.GetForOriginalStoreAsync(Workspace.Configuration.StoreId, fileId, Token));
            Assert.True(row.IsSuccess, row.Error?.Message);
            var revision = Assert.IsType<FilesRevisionId>(row.Value!.CurrentRevisionId);
            var snapshot = await Keep(Workspace.Provider.GetArtifactSnapshotForOriginalStoreAsync(
                Workspace.Configuration.StoreId, fileId, revision, Token));
            Assert.True(snapshot.IsSuccess, snapshot.Error?.Message);
            return Assert.IsType<FilesArtifactSnapshot>(snapshot.Value);
        }
        internal async Task<HomeCoreStateRecord> ReadProfileAsync()
        {
            var read = await Keep(Home.StateStore.ReadAsync(Token)); Assert.True(read.IsSuccess, read.Failure?.Message);
            return Assert.Single(read.State!.Records, value => value.RecordId == "home.local-profile");
        }
        internal async Task<HomeCoreStateRecord> RewriteProfileAsync(HomeCoreStateRecord expected, JsonElement payload)
        {
            var current = await Keep(Home.Profiles.GetCurrentAsync(Token).AsTask()); Assert.NotNull(current);
            var written = await Keep(Home.StateStore.WriteGuardedAsync(expected with { Payload = payload.Clone() },
                expected.Revision, current, Home.Profiles, Token));
            Assert.True(written.IsSuccess, written.Failure?.Message);
            var actual = Assert.Single(written.State!.Records, value => value.RecordId == expected.RecordId);
            Assert.Equal(expected.Revision + 1, actual.Revision); AssertJson(payload, actual.Payload);
            return actual;
        }
        internal async Task<IReadOnlyList<HostedItemMetadata>> FlowItemsAsync() =>
            (await Keep(Workspace.Provider.ListAsync(Workspace.Configuration.AppFolders["flow"], new("", Limit: 100), null, Token))).Items;
        internal async Task<HostedItemMetadata> RenameMetadataAsync(HostedItemId fileId, string name)
        {
            var before = await Keep(Workspace.Provider.GetForOriginalStoreAsync(Workspace.Configuration.StoreId, fileId, Token));
            Assert.True(before.IsSuccess);
            var metadata = before.Value!; var now = DateTimeOffset.UtcNow;
            var operation = new FilesOperation(new(Guid.NewGuid()), Workspace.Actor.ActorId, fileId,
                metadata.ParentId, null, "Rename", metadata.CurrentRevisionId, null, FilesOperationState.Pending, now, now, null, null);
            Assert.True((await Keep(Workspace.Provider.MutateAsync(operation, name, Token))).IsSuccess);
            var after = await Keep(Workspace.Provider.GetForOriginalStoreAsync(Workspace.Configuration.StoreId, fileId, Token));
            Assert.True(after.IsSuccess); Assert.Equal(name, after.Value!.Name);
            return after.Value;
        }
        internal async Task AssertOneTerminalAuditAsync(string requestId)
        {
            var read = await Keep(Home.StateStore.ReadAsync(Token)); Assert.True(read.IsSuccess);
            var record = Assert.Single(read.State!.Records, value => value.RecordId == "home.permissions-trust");
            var request = Assert.Single(record.Payload.GetProperty("Requests").EnumerateArray(),
                value => value.GetProperty("RequestId").GetString() == requestId).Deserialize<HomePermissionRequest>()!;
            Assert.Equal(HomePermissionRequestState.Succeeded, request.State);
            Assert.Equal("FlowFileCommitted", request.ResultCode);
            Assert.Single(record.Payload.GetProperty("Audit").EnumerateArray(), value =>
                value.GetProperty("RequestId").GetString() == requestId &&
                value.GetProperty("ResultCode").GetString() == "FlowFileCommitted");
        }
        internal async Task CloseNormallyAsync(FlowOriginalFileSession owner)
        {
            var close = owner.CloseAndDrainAsync(); Assert.Same(close, owner.CloseAndDrainAsync());
            await close; Assert.True(close.IsCompletedSuccessfully);
        }
        internal async Task AttestFaultedCloseAsync(FlowOriginalFileSession owner, Exception expected)
        {
            var close = owner.CloseAndDrainAsync();
            Assert.NotNull(await Record.ExceptionAsync(() => close));
            Assert.True(close.IsFaulted);
            var leaves = AllLeaves(close.Exception!.InnerExceptions).ToArray(); Assert.NotEmpty(leaves);
            Assert.All(leaves, cause => Assert.Same(expected, cause));
            Assert.Contains(AllLeaves(owner.OriginalErrors), cause => ReferenceEquals(expected, cause));
            Assert.Contains(owner.OriginalTasks, task => task.IsFaulted && AllLeaves(task.Exception!.InnerExceptions).Any(cause => ReferenceEquals(expected, cause)));
            _attestedClose.Add(owner, leaves);
        }
        internal void AttestFailedOperation(Task operation, Exception expected)
        {
            Assert.True(operation.IsFaulted);
            var leaves = AllLeaves(operation.Exception!.InnerExceptions).ToArray(); Assert.NotEmpty(leaves);
            Assert.All(leaves, cause => Assert.Same(expected, cause));
            _attestedOperations.Add(operation, expected);
        }

        public async ValueTask DisposeAsync()
        {
            AfterSource = null; Observer.Release(); Principal.Release();
            var failures = new List<Exception>();
            foreach (var owner in _sessions.AsEnumerable().Reverse())
            {
                var close = owner.CloseAndDrainAsync();
                try { await close; }
                catch (Exception error)
                {
                    if (!_attestedClose.TryGetValue(owner, out var known) || !close.IsFaulted ||
                        AllLeaves(close.Exception!.InnerExceptions).Any(cause => !known.Any(value => ReferenceEquals(value, cause))))
                        failures.Add(error);
                }
            }
            foreach (var actual in _tasks)
                try { await actual; }
                catch (Exception error)
                {
                    if ((!_attestedOperations.TryGetValue(actual, out var known) || !actual.IsFaulted ||
                        AllLeaves(actual.Exception!.InnerExceptions).Any(cause => !ReferenceEquals(known, cause))) &&
                        !IsAttestedChosenDraftFailure(actual, error))
                        failures.Add(error);
                }
            try { _window?.Close(); } catch (Exception error) { failures.Add(error); }
            try { foreach (var lifetime in _presentations) lifetime.Cancel(); _process.Cancel(); }
            catch (Exception error) { failures.Add(error); }
            try { if (Home is not null) await Home.CloseAndDrainAsync(); } catch (Exception error) { failures.Add(error); }
            try { await Observer.JoinAsync(); } catch (Exception error) { failures.Add(error); }
            try { await Principal.JoinAsync(); } catch (Exception error) { failures.Add(error); }
            foreach (var lifetime in _presentations)
                try { lifetime.Dispose(); } catch (Exception error) { failures.Add(error); }
            _process.Dispose(); _deadline.Dispose();
            if (failures.Count != 0)
                throw new AggregateException("Actual Flow owners did not drain; disposable evidence retained at " + _root, failures);
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class HeldContinuationPrincipal(ITrustedHostPrincipalSource original) : ITrustedHostPrincipalSource
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed, _everArmed;
        private Task<string?>? _actual;
        internal void Arm()
        {
            if (Interlocked.Exchange(ref _everArmed, 1) != 0)
                throw new InvalidOperationException("This disposable fixture holds one actual principal acknowledgement only.");
            Volatile.Write(ref _armed, 1);
        }
        public ValueTask<string?> GetPrincipalAsync(CancellationToken token)
        {
            // Ordinary fixture cases receive the original provider's exact ValueTask.
            // The one armed read delays only a genuine completed principal observation.
            if (Interlocked.Exchange(ref _armed, 0) == 0) return original.GetPrincipalAsync(token);
            var actual = ReadHeldAsync(token);
            _actual = actual; _published.TrySetResult();
            return new(actual);
        }
        private async Task<string?> ReadHeldAsync(CancellationToken token)
        {
            var principal = await original.GetPrincipalAsync(token);
            _entered.TrySetResult();
            // Retirement cannot substitute cancellation for this already acquired source
            // acknowledgement. Its actual Task is released and joined by every test path.
            await _release.Task;
            return principal;
        }
        internal async Task<Task<string?>> HeldTaskAsync(CancellationToken token)
        {
            await _entered.Task.WaitAsync(token); await _published.Task.WaitAsync(token);
            return _actual ?? throw new InvalidOperationException("The original principal task was not retained.");
        }
        internal void Release() => _release.TrySetResult();
        internal async Task JoinAsync() { if (_actual is { } actual) await actual; }
    }

    private sealed class PersistedAuditObserver : IHomePersistedWriteObserver
    {
        private sealed class Observation
        {
            internal Task Actual = null!;
            internal readonly TaskCompletionSource Published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private readonly object _gate = new();
        private readonly List<Task> _originalTasks = [];
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private FileHomeCoreStateStore? _store;
        private string? _requestId;
        private Exception? _failure;
        private bool _hold;
        private int _matches;
        private Observation? _matched;
        internal int Matches => Volatile.Read(ref _matches);
        internal Task Entered => _entered.Task;
        internal void Bind(FileHomeCoreStateStore store) => _store = store;
        internal void Arm(string requestId, Exception? failure, bool hold)
        {
            Assert.Null(_requestId); _requestId = requestId; _failure = failure; _hold = hold;
        }
        public Task OnPersistedWriteAsync(string recordId, long actualRecordRevision, CancellationToken cancellationToken)
        {
            var observation = new Observation();
            var actual = ObserveAsync(observation, recordId, actualRecordRevision, cancellationToken);
            observation.Actual = actual;
            lock (_gate) _originalTasks.Add(actual);
            observation.Published.TrySetResult();
            return actual;
        }
        private async Task ObserveAsync(Observation observation, string recordId, long actualRecordRevision, CancellationToken token)
        {
            if (recordId != "home.permissions-trust" || _requestId is null || Matches != 0) return;
            var store = _store ?? throw new InvalidOperationException("The actual Home store was not bound.");
            var read = await store.ReadAsync(token);
            if (!read.IsSuccess) throw new IOException("Could not observe the actual persisted Home audit record.");
            var record = read.State!.Records.SingleOrDefault(value => value.RecordId == recordId && value.Revision == actualRecordRevision);
            if (record is null) throw new IOException("The exact persisted Home callback revision changed before inspection.");
            var request = record.Payload.GetProperty("Requests").EnumerateArray()
                .SingleOrDefault(value => value.GetProperty("RequestId").GetString() == _requestId);
            if (request.ValueKind == JsonValueKind.Undefined) return;
            var saved = request.Deserialize<HomePermissionRequest>()!;
            if (saved.State != HomePermissionRequestState.Succeeded || saved.ResultCode != "FlowFileCommitted") return;
            Assert.Single(record.Payload.GetProperty("Audit").EnumerateArray(), value =>
                value.GetProperty("RequestId").GetString() == _requestId && value.GetProperty("ResultCode").GetString() == "FlowFileCommitted");
            if (Interlocked.CompareExchange(ref _matches, 1, 0) != 0) return;
            _matched = observation;
            _entered.TrySetResult();
            if (_hold) await _release.Task;
            if (_failure is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
        internal async Task<Task> MatchedOriginalTaskAsync(CancellationToken token)
        {
            await _entered.Task.WaitAsync(token);
            var observation = _matched ?? throw new InvalidOperationException("No actual persisted callback was captured.");
            await observation.Published.Task.WaitAsync(token);
            return observation.Actual;
        }
        internal void Release() => _release.TrySetResult();
        internal async Task JoinAsync()
        {
            Task[] actual; lock (_gate) actual = _originalTasks.ToArray();
            foreach (var source in actual)
            {
                try { await source; }
                catch when (_failure is not null && source.IsFaulted &&
                    AllLeaves(source.Exception!.InnerExceptions).All(error => ReferenceEquals(_failure, error)))
                { /* Only the exact injected post-persist acknowledgement cause is expected here. */ }
            }
        }
    }

    private sealed class Paths(string root) : IAppPaths
    {
        public string DataDirectory => root;
        public string DatabasePath => Path.Combine(root, "database");
        public string BrowserProfileDirectory => Path.Combine(root, "browser");
        public string AttachmentsDirectory => Path.Combine(root, "attachments");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string LegacyStatePath => Path.Combine(root, "legacy");
    }
}

public sealed class FlowOriginalOwnerTestApplication : Avalonia.Application
{
    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);
    public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(AppBuilder.Configure<FlowOriginalOwnerTestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
}
