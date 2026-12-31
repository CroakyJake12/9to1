using System.Collections.Immutable;
using System.Text.Json;
using Haven.Application;
using Haven.Application.Canvas;
using HavenOS.Files;
using HavenOS.Home.Core;

namespace HavenOS.Apps.Canvas;

/// <summary>Captured operation data. Actor identity and authority are never accepted from these arguments.</summary>
public sealed class CanvasStrokeWriteIntent
{
    private readonly ImmutableArray<RnotePointerSample> _samples;
    private readonly JsonElement _arguments;
    private CanvasStrokeWriteIntent(HostedItemId fileId, FilesRevisionId expectedFilesRevision, Guid artifactId,
        Guid expectedArtifactRevision, Guid operationId, ImmutableArray<RnotePointerSample> samples, CanvasRnoteInkStyle style,Guid expectedStoreId = default)
    {
        ExpectedStoreId=expectedStoreId;FileId = fileId; ExpectedFilesRevision = expectedFilesRevision; ArtifactId = artifactId;
        ExpectedArtifactRevision = expectedArtifactRevision; OperationId = operationId; _samples = samples; Style = style;
        _arguments = JsonSerializer.SerializeToElement(new
        {
            operation = "stroke.draw", expectedStoreId, fileId = fileId.Value, expectedFilesRevision = expectedFilesRevision.Value,
            artifactId, expectedArtifactRevision, operationId, samples, style
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Scopes = Array.AsReadOnly(new[] { new ResourceScope("files.item", fileId.ToString(), expectedFilesRevision.ToString(), ResourceAccess.Write) });
    }
    public const string TargetAppId = "canvas";
    public const string ActionId = "canvas.file.save";
    public Guid ExpectedStoreId {get;}
    public HostedItemId FileId { get; }
    public FilesRevisionId ExpectedFilesRevision { get; }
    public Guid ArtifactId { get; }
    public Guid ExpectedArtifactRevision { get; }
    public Guid OperationId { get; }
    public CanvasRnoteInkStyle Style { get; }
    public IReadOnlyList<ResourceScope> Scopes { get; }
    public JsonElement Arguments => _arguments.Clone();
    internal IReadOnlyList<RnotePointerSample> Samples => _samples;

    /// <summary>Explicit original-store-bound successor. Never infers the store from the current save provider.</summary>
    public static CanvasStrokeWriteIntent Capture(HostedItemId fileId,FilesRevisionId expectedFilesRevision,Guid artifactId,
        Guid expectedArtifactRevision,Guid operationId,Guid expectedStoreId,IReadOnlyList<RnotePointerSample> samples,CanvasRnoteInkStyle? style=null)
    {
        if(expectedStoreId==Guid.Empty)throw new ArgumentException("The original Files store identity is required.",nameof(expectedStoreId));
        var detached=Capture(fileId,expectedFilesRevision,artifactId,expectedArtifactRevision,operationId,samples,style);
        return new(fileId,expectedFilesRevision,artifactId,expectedArtifactRevision,operationId,detached._samples,detached.Style,expectedStoreId);
    }
    public static CanvasStrokeWriteIntent Capture(HostedItemId fileId, FilesRevisionId expectedFilesRevision, Guid artifactId,
        Guid expectedArtifactRevision, Guid operationId, IReadOnlyList<RnotePointerSample> samples, CanvasRnoteInkStyle? style = null)
    {
        if (fileId.Value == Guid.Empty || expectedFilesRevision.Value == Guid.Empty || artifactId == Guid.Empty ||
            expectedArtifactRevision == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("Canvas writes require exact committed Files and artifact identities/revisions.");
        var captured = RnoteCanvasEngine.CaptureSamples(samples);
        var resolvedStyle = style ?? CanvasRnoteInkStyle.Default;
        resolvedStyle.BrushSnapshot(); // validate the actual native-supported immutable style
        return new(fileId, expectedFilesRevision, artifactId, expectedArtifactRevision, operationId, captured, resolvedStyle);
    }
}

/// <summary>One explicit save of locally composed strokes, frozen to the
/// single Files revision they were drawn against. No change is authorised
/// merely by staging a pen gesture in the viewport.</summary>
public sealed class CanvasStrokeBatch
{
    private readonly JsonElement _arguments;
    private CanvasStrokeBatch(ImmutableArray<CanvasStrokeWriteIntent> strokes)
    {
        Strokes = strokes;
        _arguments = JsonSerializer.SerializeToElement(new
        {
            operation = "stroke.drawBatch",
            strokes = strokes.Select(stroke => stroke.Arguments).ToArray()
        });
    }

    internal ImmutableArray<CanvasStrokeWriteIntent> Strokes { get; }
    public IReadOnlyList<ResourceScope> Scopes => Strokes[0].Scopes;
    public JsonElement Arguments => _arguments.Clone();
    public int Count => Strokes.Length;
    public string Description => Count == 1
        ? "one " + CanvasShapeOutline.Label(Strokes[0].Style.ToolId).ToLowerInvariant()
        : Strokes.All(stroke => stroke.Style.IsShape) ? $"{Count} shapes"
        : Strokes.Any(stroke => stroke.Style.IsShape) ? $"{Count} drawing items" : $"{Count} strokes";

    /// <summary>Paint only the frozen draft. This creates no Files revision or mutation grant.</summary>
    public CanvasPaintFrame PaintDraft(int edge, CancellationToken cancellationToken)
    {
        using var ink = RnoteCanvasEngine.Create();
        foreach (var stroke in Strokes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ink.DrawStroke(stroke.Samples, stroke.Style);
        }
        using var durable = RnoteCanvasEngine.Open(ink.Save());
        cancellationToken.ThrowIfCancellationRequested();
        return durable.Paint(edge, inkOnly: true);
    }

    public static CanvasStrokeBatch Capture(IEnumerable<CanvasStrokeWriteIntent> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        var strokes = ImmutableArray.CreateBuilder<CanvasStrokeWriteIntent>();
        var identities = new HashSet<Guid>();
        var count = 0;
        foreach (var edit in edits)
        {
            ArgumentNullException.ThrowIfNull(edit);
            if (edit.ExpectedStoreId == Guid.Empty || !identities.Add(edit.OperationId))
                throw new ArgumentException("Strokes require an original store and distinct identities.");
            if (strokes.Count >= CanvasStructuredStrokeTransactionLimits.MaximumEntriesPerSet ||
                edit.Samples.Count > CanvasStructuredStrokeTransactionLimits.MaximumAggregateSampleAndSegmentEntries - count)
                throw new ArgumentException("The captured strokes exceed the Canvas transaction limit.");
            if (strokes.Count > 0)
            {
                var target = strokes[0];
                if (target.ExpectedStoreId != edit.ExpectedStoreId || target.FileId != edit.FileId ||
                    target.ExpectedFilesRevision != edit.ExpectedFilesRevision || target.ArtifactId != edit.ArtifactId ||
                    target.ExpectedArtifactRevision != edit.ExpectedArtifactRevision)
                    throw new ArgumentException("Save only strokes from the same drawing and revision.");
            }
            count += edit.Samples.Count;
            strokes.Add(edit);
        }
        if (strokes.Count == 0) throw new ArgumentException("There are no strokes to save.");
        return new(strokes.ToImmutable());
    }
}

public sealed record CanvasHomeStrokeCommit(HostedItemId FileId, CanvasArtifact Artifact, FilesRevision FilesRevision, Guid StrokeId);

/// <summary>
/// Owning native draw transaction: prepare a private candidate, claim the canonical issuer-bound Home handle,
/// then publish through Files CAS. No active document is mutated before the durable commit acknowledgement.
/// Callers must treat a thrown save/IO error as requiring recovery; this port never fabricates a successful result.
/// </summary>
public sealed class CanvasHomeStrokeOperation(CanvasFilesArtifactBridge files, HomeResourceOperationBroker home,
    IAuthenticatedResourceActorSource actors)
{
    public Task<CanvasHomeStrokeCommit> ExecuteAsync(CanvasStrokeWriteIntent intent, HomeResourceExecutionCapability capability,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return ExecuteCoreAsync(CanvasDrawingBatch.Target.For(intent), [intent], intent.Arguments, capability, cancellationToken);
    }

    public Task<CanvasHomeStrokeCommit> ExecuteBatchAsync(CanvasStrokeBatch batch, HomeResourceExecutionCapability capability,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return ExecuteCoreAsync(CanvasDrawingBatch.Target.For(batch.Strokes[0]), batch.Strokes, batch.Arguments, capability, cancellationToken);
    }

    public Task<CanvasHomeStrokeCommit> ExecuteDrawingAsync(CanvasDrawingBatch batch, HomeResourceExecutionCapability capability,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return ExecuteCoreAsync(batch.Destination, batch.Ink?.Strokes ?? [], batch.Arguments, capability, cancellationToken, batch);
    }

    private async Task<CanvasHomeStrokeCommit> ExecuteCoreAsync(CanvasDrawingBatch.Target intent,
        IReadOnlyList<CanvasStrokeWriteIntent> strokes, JsonElement arguments, HomeResourceExecutionCapability capability,
        CancellationToken cancellationToken, CanvasDrawingBatch? batch = null)
    {
        ArgumentNullException.ThrowIfNull(capability);
        var actor = await actors.GetCurrentAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("No current authenticated Home actor is available.");
        var opened = intent.ExpectedStoreId==Guid.Empty
            ? await files.OpenAsync(intent.FileId,cancellationToken).ConfigureAwait(false)
            : await files.OpenAsync(intent.FileId,intent.ExpectedStoreId,cancellationToken).ConfigureAwait(false);
        if (opened.CasRevisionId != intent.ExpectedFilesRevision || opened.Artifact.ArtifactId != intent.ArtifactId ||
            opened.Artifact.RevisionId != intent.ExpectedArtifactRevision)
            throw new InvalidOperationException("The canonical Canvas target changed before draw preparation.");
        using var candidate = CanvasRnoteDocument.Open(CanvasArtifactCodec.Serialize(opened.Artifact));
        var author = new CanvasActorContext(actor.ActorId, actor.ActorId, "Home resource operation");
        var stroke = Guid.Empty;
        foreach (var item in strokes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stroke = candidate.DrawStroke(item.Samples, new CanvasMutationRequest(
                candidate.Identity.RevisionId, item.OperationId, author), item.Style);
        }
        if (batch is not null) candidate.ApplyWorkChanges(batch, author, cancellationToken);
        var snapshot = candidate.Snapshot;
        var claimed = await home.ClaimExecutionAsync(capability, CanvasStrokeWriteIntent.TargetAppId, CanvasStrokeWriteIntent.ActionId,
            intent.Scopes, arguments, cancellationToken).ConfigureAwait(false);
        if (claimed is null || claimed != actor)
            throw new UnauthorizedAccessException("Home did not grant this exact current Canvas write transaction.");
        // The bridge rechecks live actor/ACL/read-only state and metadata CAS
        // before and after immutable candidate IO. Only this acknowledged
        // revision can replace the host's active document.
        var committed = intent.ExpectedStoreId==Guid.Empty
            ? await files.SaveOriginalAsync(intent.FileId,snapshot,intent.ExpectedFilesRevision,claimed,capability,cancellationToken).ConfigureAwait(false)
            : await files.SaveOriginalAsync(intent.FileId,snapshot,intent.ExpectedFilesRevision,intent.ExpectedStoreId,claimed,capability,cancellationToken).ConfigureAwait(false);
        return new(intent.FileId, snapshot, committed, stroke);
    }
}
