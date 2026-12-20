using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Canonical editable output cards, source/calculation/layout evidence
/// links and multi-item change tracking. Opening preserves the native result's
/// sections, objects and relationships; the card distinguishes saved native
/// items from previews, exports and shared versions; completed changes remain
/// available when another item in the task fails.</summary>
public sealed class EditableOutputService : IEditableOutputService
{
    private static readonly string[] ClaimKinds = ["source", "calculation", "layout-check"];
    private static readonly string[] ClaimStatuses = ["linked", "outstanding-limitation"];
    private static readonly string[] ChangeStates = ["completed", "failed"];

    private readonly JsonState<EditableOutputStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public EditableOutputService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<EditableOutputStore>(rootDirectory, "platform.editable-outputs");
        _audit = audit;
    }

    public async Task<EditableOutputCardView> OpenEditableResultAsync(EditableOutputOpenRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OutputId) ||
            string.IsNullOrWhiteSpace(request.NativeApp) || string.IsNullOrWhiteSpace(request.Title) ||
            string.IsNullOrWhiteSpace(request.NativeItemReference) ||
            string.IsNullOrWhiteSpace(request.NativeFormat))
        {
            throw V10Guard.Validation("editable-output.open_invalid", "F-PLAT",
                "Opening an editable result requires output identity, native app, title, saved native item reference and format.");
        }

        ValidateNativeStructure(request.Sections, request.Objects, request.Relationships);
        ValidateRepresentation(request.Preview, "preview");
        ValidateRepresentation(request.ExportedFile, "exported file");
        ValidateRepresentation(request.SharedVersion, "shared version");

        var outputId = request.OutputId.Trim();
        StoredEditableOutput? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.Outputs.ContainsKey(outputId))
                {
                    throw V10Guard.Conflict("editable-output.exists", "F-PLAT",
                        "An editable output card with this identity already exists.", ctx.TraceId);
                }

                var native = new StoredArtifact
                {
                    ArtifactId = $"native-{outputId}",
                    Kind = "saved-native-item",
                    Label = request.Title.Trim(),
                    Reference = request.NativeItemReference.Trim(),
                    Format = request.NativeFormat.Trim()
                };
                var output = new StoredEditableOutput
                {
                    OutputId = outputId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    TaskId = string.IsNullOrWhiteSpace(request.TaskId) ? null : request.TaskId.Trim(),
                    NativeApp = request.NativeApp.Trim(),
                    Title = request.Title.Trim(),
                    NativeItemReference = request.NativeItemReference.Trim(),
                    NativeFormat = request.NativeFormat.Trim(),
                    Sections = request.Sections.Select(section => new StoredSection
                    {
                        SectionId = section.SectionId.Trim(),
                        Title = section.Title.Trim(),
                        ObjectIds = section.ObjectIds.Select(id => id.Trim()).ToList()
                    }).ToList(),
                    Objects = request.Objects.Select(item => new StoredObject
                    {
                        ObjectId = item.ObjectId.Trim(),
                        Kind = item.Kind.Trim(),
                        Label = item.Label.Trim()
                    }).ToList(),
                    Relationships = request.Relationships.Select(relationship => new StoredRelationship
                    {
                        RelationshipId = relationship.RelationshipId.Trim(),
                        Kind = relationship.Kind.Trim(),
                        FromObjectId = relationship.FromObjectId.Trim(),
                        ToObjectId = relationship.ToObjectId.Trim()
                    }).ToList(),
                    CardArtifacts = BuildCardArtifacts(outputId, native, request),
                    ConversationId = string.IsNullOrWhiteSpace(request.ConversationId)
                        ? $"conversation-{ctx.Principal.PrincipalId}-{outputId}"
                        : request.ConversationId.Trim(),
                    ConversationPosition = "beside-output-card",
                    OpenedInNativeApp = true,
                    Message =
                        $"Opened requested editable result {request.Title.Trim()} in native app {request.NativeApp.Trim()} with " +
                        $"{request.Sections.Count} section(s), {request.Objects.Count} object(s) and " +
                        $"{request.Relationships.Count} relationship(s) intact; the saved native item is distinct from " +
                        $"{DescribeRepresentations(request)}.",
                    At = DateTimeOffset.UtcNow
                };
                persisted.Outputs[outputId] = output;
                return output;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("editable_output.opened_in_native_app", ctx, created!, created!.OutputId, ct).ConfigureAwait(false);
        return ToCardView(created!);
    }

    public async Task<EditableOutputCardView> OpenOutputCardAsync(string outputId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(outputId, nameof(outputId));
        return ToCardView(await ReadOwnedOutputAsync(outputId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<EditableOutputClaimLinkView> LinkClaimAsync(string outputId,
        EditableOutputEvidenceRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(outputId, nameof(outputId));
        if (request is null || string.IsNullOrWhiteSpace(request.LinkId) ||
            string.IsNullOrWhiteSpace(request.Kind) || string.IsNullOrWhiteSpace(request.Claim))
        {
            throw V10Guard.Validation("editable-output.claim_invalid", "F-PLAT",
                "An output claim link requires identity, kind and claim text.");
        }

        var kind = NormalizeChoice(request.Kind, ClaimKinds, "editable-output.claim_kind_invalid",
            "Output claim kind must be source, calculation or layout-check.");
        var status = NormalizeChoice(request.Status, ClaimStatuses, "editable-output.claim_status_invalid",
            "Output claim status must be linked or outstanding-limitation.");
        var target = string.IsNullOrWhiteSpace(request.Target) ? null : request.Target.Trim();
        var limitation = string.IsNullOrWhiteSpace(request.Limitation) ? null : request.Limitation.Trim();
        if (kind == "source" && (target is null || status != "linked"))
        {
            throw V10Guard.Validation("editable-output.source_link_required", "F-PLAT",
                "A source-backed claim must link to its source; an outstanding limitation cannot replace source evidence.");
        }

        if (kind != "source" && status == "linked" && target is null)
        {
            throw V10Guard.Validation("editable-output.evidence_link_required", "F-PLAT",
                "A linked calculation or layout check must identify its evidence.");
        }

        if (status == "outstanding-limitation" && limitation is null)
        {
            throw V10Guard.Validation("editable-output.limitation_required", "F-PLAT",
                "A calculation or layout check with an outstanding limitation must state that limitation.");
        }

        var linkId = request.LinkId.Trim();
        StoredClaimLink? stored = null;
        var updated = await MutateOwnedOutputAsync(outputId.Trim(), ctx, output =>
        {
            if (output.Claims.Any(link => string.Equals(link.LinkId, linkId, StringComparison.Ordinal)))
            {
                throw V10Guard.Conflict("editable-output.claim_exists", "F-PLAT",
                    "An output claim link with this identity already exists.", ctx.TraceId);
            }

            stored = new StoredClaimLink
            {
                LinkId = linkId,
                Kind = kind,
                Claim = request.Claim.Trim(),
                Target = target,
                Status = status,
                Limitation = limitation,
                Message = kind == "source"
                    ? $"Source-backed claim '{request.Claim.Trim()}' links to source {target}."
                    : status == "linked"
                        ? $"{KindLabel(kind)} claim '{request.Claim.Trim()}' links to evidence {target}."
                        : $"{KindLabel(kind)} claim '{request.Claim.Trim()}' shows outstanding limitation: {limitation}.",
                At = DateTimeOffset.UtcNow
            };
            output.Claims.Add(stored);
            output.Message = $"{stored.Message} The output card remains available for review.";
            output.At = DateTimeOffset.UtcNow;
            return output;
        }, ct).ConfigureAwait(false);
        await AuditAsync("editable_output.claim_linked", ctx, updated, stored!.LinkId, ct).ConfigureAwait(false);
        return ToClaimView(updated.OutputId, stored!);
    }

    public async Task<EditableOutputChangeSetView> StartChangeSetAsync(EditableOutputChangeSetRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.ChangeSetId) ||
            string.IsNullOrWhiteSpace(request.TaskId) || string.IsNullOrWhiteSpace(request.Title) ||
            request.Items is null || request.Items.Count == 0)
        {
            throw V10Guard.Validation("editable-output.change_set_invalid", "F-PLAT",
                "A multi-item change task requires identity, task identity, title and at least one related item.");
        }

        var items = new List<StoredChangeItem>();
        foreach (var item in request.Items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ItemId) || string.IsNullOrWhiteSpace(item.Kind) ||
                string.IsNullOrWhiteSpace(item.Description) || string.IsNullOrWhiteSpace(item.Target))
            {
                throw V10Guard.Validation("editable-output.change_item_invalid", "F-PLAT",
                    "Each related change item requires identity, kind, description and target.");
            }

            var itemId = item.ItemId.Trim();
            if (items.Any(existing => string.Equals(existing.ItemId, itemId, StringComparison.Ordinal)))
            {
                throw V10Guard.Validation("editable-output.change_item_duplicate", "F-PLAT",
                    "Related change items must have distinct identities so each is listed separately.");
            }

            items.Add(new StoredChangeItem
            {
                ItemId = itemId,
                Kind = item.Kind.Trim(),
                Description = item.Description.Trim(),
                Target = item.Target.Trim(),
                State = "pending",
                Message = $"Change item {itemId} is listed separately and awaiting its own result.",
                At = DateTimeOffset.UtcNow
            });
        }

        var changeSetId = request.ChangeSetId.Trim();
        StoredChangeSet? created = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            created = await _state.MutateAsync(persisted =>
            {
                if (persisted.ChangeSets.ContainsKey(changeSetId))
                {
                    throw V10Guard.Conflict("editable-output.change_set_exists", "F-PLAT",
                        "A change task with this identity already exists.", ctx.TraceId);
                }

                var set = new StoredChangeSet
                {
                    ChangeSetId = changeSetId,
                    PrincipalId = ctx.Principal.PrincipalId,
                    TaskId = request.TaskId.Trim(),
                    Title = request.Title.Trim(),
                    Items = items,
                    Message =
                        $"Task {request.TaskId.Trim()} lists {items.Count} related change item(s) separately; " +
                        "each item reports its own state and completed changes remain available if another item fails.",
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                persisted.ChangeSets[changeSetId] = set;
                return set;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await AuditAsync("editable_output.change_set_started", ctx, created!, created!.ChangeSetId, ct).ConfigureAwait(false);
        return ToChangeSetView(created!);
    }

    public async Task<EditableOutputChangeSetView> OpenChangeSetAsync(string changeSetId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(changeSetId, nameof(changeSetId));
        return ToChangeSetView(await ReadOwnedChangeSetAsync(changeSetId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<EditableOutputChangeItemView> RecordChangeResultAsync(string changeSetId, string itemId,
        EditableOutputChangeResultRequest result, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(changeSetId, nameof(changeSetId));
        V10Guard.Required(itemId, nameof(itemId));
        if (result is null || string.IsNullOrWhiteSpace(result.State))
        {
            throw V10Guard.Validation("editable-output.change_result_invalid", "F-PLAT",
                "A change item result requires its resulting state.");
        }

        var state = NormalizeChoice(result.State, ChangeStates, "editable-output.change_state_invalid",
            "A change item result state must be completed or failed.");
        var resultReference = string.IsNullOrWhiteSpace(result.ResultReference) ? null : result.ResultReference.Trim();
        var failureReason = string.IsNullOrWhiteSpace(result.FailureReason) ? null : result.FailureReason.Trim();
        if (state == "completed" && resultReference is null)
        {
            throw V10Guard.Validation("editable-output.change_result_reference_required", "F-PLAT",
                "A completed change item must identify its result reference.");
        }

        if (state == "failed" && failureReason is null)
        {
            throw V10Guard.Validation("editable-output.change_failure_reason_required", "F-PLAT",
                "A failed change item must state its failure reason.");
        }

        StoredChangeItem? stored = null;
        var updated = await MutateOwnedChangeSetAsync(changeSetId.Trim(), ctx, set =>
        {
            var item = set.Items.FirstOrDefault(candidate =>
                string.Equals(candidate.ItemId, itemId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("editable-output.change_item_not_found", "F-PLAT",
                    "The related change item does not exist in this task.");
            if (string.Equals(item.State, "completed", StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("editable-output.change_item_already_completed", "F-PLAT",
                    "A completed change cannot be overwritten or removed by a later item result.", ctx.TraceId);
            }

            var completedCount = set.Items.Count(candidate =>
                candidate.ItemId != item.ItemId && string.Equals(candidate.State, "completed", StringComparison.Ordinal));
            if (state == "completed")
            {
                item.State = "completed";
                item.ResultReference = resultReference;
                item.FailureReason = null;
                item.Message =
                    $"Change item {item.ItemId} completed with result {resultReference}; " +
                    $"{completedCount + 1} completed change(s) remain available.";
            }
            else
            {
                item.State = "failed";
                item.ResultReference = null;
                item.FailureReason = failureReason;
                item.Message =
                    $"Change item {item.ItemId} failed: {failureReason}; {completedCount} completed change(s) remain available.";
            }

            item.At = DateTimeOffset.UtcNow;
            set.Message = BuildChangeSetMessage(set);
            set.UpdatedAt = DateTimeOffset.UtcNow;
            stored = item;
            return set;
        }, ct).ConfigureAwait(false);
        await AuditAsync("editable_output.change_item_recorded", ctx, updated, stored!.ItemId, ct).ConfigureAwait(false);
        return ToChangeItemView(updated.ChangeSetId, stored!);
    }

    private static void ValidateNativeStructure(IReadOnlyList<EditableOutputSection> sections,
        IReadOnlyList<EditableOutputObject> objects, IReadOnlyList<EditableOutputRelationship> relationships)
    {
        if (sections is null || sections.Count == 0 || objects is null || objects.Count == 0 || relationships is null)
        {
            throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                "A native editable result requires its sections, objects and relationships to be supplied intact.");
        }

        var objectIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in objects)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ObjectId) ||
                string.IsNullOrWhiteSpace(item.Kind) || string.IsNullOrWhiteSpace(item.Label))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Each native object requires identity, kind and label.");
            }

            if (string.Equals(item.Kind.Trim(), "preview", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Kind.Trim(), "exported-file", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Kind.Trim(), "shared-version", StringComparison.OrdinalIgnoreCase))
            {
                throw V10Guard.Validation("editable-output.native_object_kind_invalid", "F-PLAT",
                    "Native objects identify editable sections, not preview, exported-file or shared-version cards.");
            }

            if (!objectIds.Add(item.ObjectId.Trim()))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Native objects must have distinct identities.");
            }
        }

        var sectionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            if (section is null || string.IsNullOrWhiteSpace(section.SectionId) ||
                string.IsNullOrWhiteSpace(section.Title) || section.ObjectIds is null ||
                section.ObjectIds.Count == 0)
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Each native section requires identity, title and at least one object.");
            }

            if (!sectionIds.Add(section.SectionId.Trim()))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Native sections must have distinct identities.");
            }

            foreach (var objectId in section.ObjectIds)
            {
                if (string.IsNullOrWhiteSpace(objectId) || !objectIds.Contains(objectId.Trim()))
                {
                    throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                        "Every section object must exist in the native result so relationships and layout stay intact.");
                }
            }
        }

        var relationshipIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relationship in relationships)
        {
            if (relationship is null || string.IsNullOrWhiteSpace(relationship.RelationshipId) ||
                string.IsNullOrWhiteSpace(relationship.Kind) ||
                string.IsNullOrWhiteSpace(relationship.FromObjectId) ||
                string.IsNullOrWhiteSpace(relationship.ToObjectId) ||
                !objectIds.Contains(relationship.FromObjectId.Trim()) ||
                !objectIds.Contains(relationship.ToObjectId.Trim()))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Every relationship requires identity, kind and existing native objects at both ends.");
            }

            if (string.Equals(relationship.FromObjectId.Trim(), relationship.ToObjectId.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "A native relationship must connect two distinct objects.");
            }

            if (!relationshipIds.Add(relationship.RelationshipId.Trim()))
            {
                throw V10Guard.Validation("editable-output.structure_invalid", "F-PLAT",
                    "Native relationships must have distinct identities.");
            }
        }
    }

    private static void ValidateRepresentation(EditableOutputRepresentation? representation, string kind)
    {
        if (representation is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(representation.Reference) || string.IsNullOrWhiteSpace(representation.Format))
        {
            throw V10Guard.Validation("editable-output.representation_invalid", "F-PLAT",
                $"The {kind} representation requires its own reference and format, distinct from the saved native item.");
        }
    }

    private static List<StoredArtifact> BuildCardArtifacts(string outputId, StoredArtifact native,
        EditableOutputOpenRequest request)
    {
        var artifacts = new List<StoredArtifact> { native };
        AddOptionalArtifact(artifacts, outputId, "preview", "Preview", request.Preview);
        AddOptionalArtifact(artifacts, outputId, "exported-file", "Exported file", request.ExportedFile);
        AddOptionalArtifact(artifacts, outputId, "shared-version", "Shared version", request.SharedVersion);
        return artifacts;
    }

    private static void AddOptionalArtifact(List<StoredArtifact> artifacts, string outputId, string kind,
        string defaultLabel, EditableOutputRepresentation? representation)
    {
        if (representation is null)
        {
            return;
        }

        artifacts.Add(new StoredArtifact
        {
            ArtifactId = $"{kind}-{outputId}",
            Kind = kind,
            Label = string.IsNullOrWhiteSpace(representation.Label) ? defaultLabel : representation.Label.Trim(),
            Reference = representation.Reference.Trim(),
            Format = representation.Format.Trim()
        });
    }

    private static string DescribeRepresentations(EditableOutputOpenRequest request)
    {
        var kinds = new List<string>();
        if (request.Preview is not null)
        {
            kinds.Add("preview");
        }

        if (request.ExportedFile is not null)
        {
            kinds.Add("exported file");
        }

        if (request.SharedVersion is not null)
        {
            kinds.Add("shared version");
        }

        return kinds.Count == 0 ? "no preview/export/shared representation" : string.Join("/", kinds);
    }

    private async Task<StoredEditableOutput> ReadOwnedOutputAsync(string outputId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.Outputs.TryGetValue(outputId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("editable-output.not_found", "F-PLAT",
                "The editable output card does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredEditableOutput> MutateOwnedOutputAsync(string outputId, RequestContext ctx,
        Func<StoredEditableOutput, StoredEditableOutput> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.Outputs.TryGetValue(outputId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("editable-output.not_found", "F-PLAT",
                        "The editable output card does not exist for this principal.");
                }

                var updated = update(current);
                persisted.Outputs[outputId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredChangeSet> ReadOwnedChangeSetAsync(string changeSetId, RequestContext ctx,
        CancellationToken ct)
    {
        var current = await _state.ReadAsync(persisted =>
            persisted.ChangeSets.TryGetValue(changeSetId, out var found) ? found : null, ct).ConfigureAwait(false);
        if (current is null || !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
        {
            throw V10Guard.NotFound("editable-output.change_set_not_found", "F-PLAT",
                "The related change task does not exist for this principal.");
        }

        return current;
    }

    private async Task<StoredChangeSet> MutateOwnedChangeSetAsync(string changeSetId, RequestContext ctx,
        Func<StoredChangeSet, StoredChangeSet> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(persisted =>
            {
                if (!persisted.ChangeSets.TryGetValue(changeSetId, out var current) ||
                    !string.Equals(current.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("editable-output.change_set_not_found", "F-PLAT",
                        "The related change task does not exist for this principal.");
                }

                var updated = update(current);
                persisted.ChangeSets[changeSetId] = updated;
                return updated;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string NormalizeChoice(string? value, string[] allowed, string code, string message)
    {
        var match = allowed.FirstOrDefault(item =>
            string.Equals(item, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw V10Guard.Validation(code, "F-PLAT", message);
        }

        return match;
    }

    private static string KindLabel(string kind) => kind == "calculation" ? "Calculation" : "Layout check";

    private static string BuildChangeSetMessage(StoredChangeSet set)
    {
        var completed = set.Items.Count(item => string.Equals(item.State, "completed", StringComparison.Ordinal));
        var failed = set.Items.Count(item => string.Equals(item.State, "failed", StringComparison.Ordinal));
        var pending = set.Items.Count(item => string.Equals(item.State, "pending", StringComparison.Ordinal));
        var state = CurrentChangeSetState(set);
        return state switch
        {
            "completed" => $"Task {set.TaskId} completed all {completed} related change item(s); each remains listed separately.",
            "completed-with-failures" => $"Task {set.TaskId} has {failed} failed change item(s); {completed} completed change(s) remain available.",
            "failed" => $"Task {set.TaskId} has {failed} failed change item(s); {completed} completed change(s) remain available.",
            _ => $"Task {set.TaskId} has {completed} completed, {failed} failed and {pending} pending change item(s); each is listed separately."
        };
    }

    private static string CurrentChangeSetState(StoredChangeSet set)
    {
        var completed = set.Items.Count(item => string.Equals(item.State, "completed", StringComparison.Ordinal));
        var failed = set.Items.Count(item => string.Equals(item.State, "failed", StringComparison.Ordinal));
        if (completed == set.Items.Count)
        {
            return "completed";
        }

        if (failed > 0)
        {
            return completed > 0 ? "completed-with-failures" : "failed";
        }

        return "in-progress";
    }

    private static EditableOutputArtifactView ToArtifactView(string outputId, StoredArtifact artifact)
    {
        var isNative = artifact.Kind == "saved-native-item";
        var isPreview = artifact.Kind == "preview";
        var isExport = artifact.Kind == "exported-file";
        var isShared = artifact.Kind == "shared-version";
        var distinction = isNative
            ? $"Saved native item in {artifact.Format}; editable in its native app and distinct from preview, exported file and shared version."
            : isPreview
                ? $"Preview ({artifact.Format}) for inspection only; not the saved native item."
                : isExport
                    ? $"Exported file ({artifact.Format}); a separate output, not the saved native item."
                    : $"Shared version ({artifact.Format}); a separate shared output, not the saved native item.";
        return new(
            $"{outputId}:{artifact.ArtifactId}",
            artifact.Kind,
            artifact.Label,
            artifact.Reference,
            artifact.Format,
            Editable: isNative,
            IsSavedNativeItem: isNative,
            IsPreview: isPreview,
            IsExportedFile: isExport,
            IsSharedVersion: isShared,
            distinction);
    }

    private static EditableOutputClaimLinkView ToClaimView(string outputId, StoredClaimLink link) =>
        new(outputId, link.LinkId, link.Kind, link.Claim, link.Target, link.Status, link.Limitation,
            link.Message, link.At);

    private static EditableOutputCardView ToCardView(StoredEditableOutput current)
    {
        var sections = current.Sections.Select(section =>
            new EditableOutputSection(section.SectionId, section.Title, section.ObjectIds.ToArray())).ToArray();
        var objects = current.Objects.Select(item =>
            new EditableOutputObject(item.ObjectId, item.Kind, item.Label)).ToArray();
        var relationships = current.Relationships.Select(relationship =>
            new EditableOutputRelationship(relationship.RelationshipId, relationship.Kind,
                relationship.FromObjectId, relationship.ToObjectId)).ToArray();
        var artifacts = current.CardArtifacts.Select(artifact =>
            ToArtifactView(current.OutputId, artifact)).ToArray();
        var claims = current.Claims.Select(link => ToClaimView(current.OutputId, link)).ToArray();
        var intact = current.OpenedInNativeApp && sections.Length > 0 && objects.Length > 0 &&
            sections.All(section => section.ObjectIds.Count > 0 && section.ObjectIds.All(id =>
                objects.Any(item => string.Equals(item.ObjectId, id, StringComparison.Ordinal))));
        return new(
            current.OutputId,
            current.PrincipalId,
            current.TaskId,
            current.NativeApp,
            current.Title,
            current.NativeItemReference,
            current.NativeFormat,
            sections,
            objects,
            relationships,
            artifacts,
            current.OpenedInNativeApp,
            intact,
            claims,
            current.ConversationId,
            current.ConversationPosition,
            current.Message,
            current.At);
    }

    private static EditableOutputChangeItemView ToChangeItemView(string changeSetId, StoredChangeItem item) =>
        new(changeSetId, item.ItemId, item.Kind, item.Description, item.Target, item.State,
            item.ResultReference, item.FailureReason, CanRetry: item.State == "failed", item.Message, item.At);

    private static EditableOutputChangeSetView ToChangeSetView(StoredChangeSet current)
    {
        var items = current.Items.Select(item => ToChangeItemView(current.ChangeSetId, item)).ToArray();
        return new(
            current.ChangeSetId,
            current.TaskId,
            current.Title,
            items,
            items.Where(item => item.State == "completed").ToArray(),
            items.Where(item => item.State == "failed").ToArray(),
            items.Where(item => item.State == "pending").ToArray(),
            CurrentChangeSetState(current),
            current.Message,
            current.UpdatedAt);
    }

    private async Task AuditAsync(string action, RequestContext ctx, object resource, string outcome,
        CancellationToken ct)
    {
        var resourceId = resource switch
        {
            StoredEditableOutput output => output.OutputId,
            StoredChangeSet set => set.ChangeSetId,
            _ => outcome
        };
        var resourceType = resource is StoredChangeSet ? "editable-output.change-set" : "editable-output.card";
        await _audit.AppendAsync(
            new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal, ctx.SessionId, action,
                new ResourceRef(resourceId, ctx.Principal.PrincipalId, resourceType),
                ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
                new Dictionary<string, string>()),
            ctx, ct).ConfigureAwait(false);
    }

    private sealed class EditableOutputStore
    {
        public Dictionary<string, StoredEditableOutput> Outputs { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, StoredChangeSet> ChangeSets { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredArtifact
    {
        public string ArtifactId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Reference { get; set; } = string.Empty;
        public string Format { get; set; } = string.Empty;
    }

    private sealed class StoredEditableOutput
    {
        public string OutputId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string? TaskId { get; set; }
        public string NativeApp { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string NativeItemReference { get; set; } = string.Empty;
        public string NativeFormat { get; set; } = string.Empty;
        public List<StoredSection> Sections { get; set; } = [];
        public List<StoredObject> Objects { get; set; } = [];
        public List<StoredRelationship> Relationships { get; set; } = [];
        public List<StoredArtifact> CardArtifacts { get; set; } = [];
        public List<StoredClaimLink> Claims { get; set; } = [];
        public string ConversationId { get; set; } = string.Empty;
        public string? ConversationPosition { get; set; }
        public bool OpenedInNativeApp { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredSection
    {
        public string SectionId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public List<string> ObjectIds { get; set; } = [];
    }

    private sealed class StoredObject
    {
        public string ObjectId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
    }

    private sealed class StoredRelationship
    {
        public string RelationshipId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string FromObjectId { get; set; } = string.Empty;
        public string ToObjectId { get; set; } = string.Empty;
    }

    private sealed class StoredClaimLink
    {
        public string LinkId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Claim { get; set; } = string.Empty;
        public string? Target { get; set; }
        public string Status { get; set; } = string.Empty;
        public string? Limitation { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredChangeSet
    {
        public string ChangeSetId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string TaskId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public List<StoredChangeItem> Items { get; set; } = [];
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class StoredChangeItem
    {
        public string ItemId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string State { get; set; } = "pending";
        public string? ResultReference { get; set; }
        public string? FailureReason { get; set; }
        public string Message { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }
}
