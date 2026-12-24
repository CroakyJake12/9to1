using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

/// <summary>Product projection of Organisation composer binding and ACT-01
/// organisation action review. Drafts stay with their owning service, shared
/// policy is reused without redundant approval, exact approvals are explicit,
/// and approved effects dispatch through canonical OperationRuntime and real
/// owning-service handlers.</summary>
internal sealed class V10OrganisationActionService
{
    private static readonly string[] ActionKinds =
        ["file-move", "event-change", "message-submission", "automation-activation", "device-action"];

    private readonly V10FoundationService _foundation;
    private V10Runtime? _capabilitiesRuntime;

    public V10OrganisationActionService(V10FoundationService foundation)
    {
        _foundation = foundation ?? throw new ArgumentNullException(nameof(foundation));
    }

    public async Task<OrganiseConversationView> StartOrganiseConversationAsync(
        OrganiseConversationStartRequest request, CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.StartConversationAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> BindComposerAsync(string conversationId,
        OrganiseComposerBindingRequest request, CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.BindComposerAsync(conversationId, request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> OpenComposerBindingAsync(string conversationId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.OpenComposerBindingAsync(conversationId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> UpdateComposerDraftAsync(string conversationId,
        string unsentDraft, CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.UpdateComposerDraftAsync(conversationId, unsentDraft,
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<OrganiseComposerBindingView> ExpandComposerBindingAsync(string conversationId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganiseContexts.ExpandComposerBindingAsync(conversationId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganisationActionReviewView> DraftActionAsync(OrganisationActionDraftRequest request,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganisationActions.DraftAsync(request, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OrganisationActionReviewView>> ListRecentActionsAsync(
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganisationActions.ListRecentActionsAsync(runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganisationActionReviewView> OpenActionAsync(string actionId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganisationActions.OpenAsync(actionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganisationActionReviewView> ReviewActionAsync(string actionId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        return await runtime.OrganisationActions.ReviewAsync(actionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OrganisationActionReviewView> ApproveExactActionAsync(string actionId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        var action = await runtime.OrganisationActions.OpenAsync(actionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(action.ApprovalRef))
            throw new InvalidOperationException("The action has no exact approval request to decide.");
        await runtime.Permissions.DecideApprovalAsync(action.ApprovalRef, true, null, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        return await runtime.OrganisationActions.ReviewAsync(actionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task<OperationDispatchResult> ExecuteActionAsync(string actionId,
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        var action = await runtime.OrganisationActions.OpenAsync(actionId, runtime.OwnerContext, token)
            .ConfigureAwait(false);
        IOperationHandler handler = action.Kind switch
        {
            "file-move" => new FilesMoveHandler(runtime),
            "message-submission" => new ThreadMessageHandler(runtime),
            _ => new ResourceEffectHandler(runtime)
        };
        return await runtime.OrganisationActions.ExecuteAsync(actionId, handler, runtime.OwnerContext, token)
            .ConfigureAwait(false);
    }

    public async Task GrantSyntheticActionScopesAsync(CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        await runtime.Permissions.IssueGrantAsync(new GrantInput(
            runtime.Owner.PrincipalId, "organisation.*", "*", ["use", "edit", "send"]),
            runtime.OwnerContext, token).ConfigureAwait(false);
    }

    public async Task<(string Target, string ProposedEffect, string Revision)> PrepareFileMoveAsync(
        CancellationToken token = default)
    {
        var runtime = await RuntimeAsync(token).ConfigureAwait(false);
        var owner = runtime.Owner.PrincipalId;
        var rootRef = new ResourceRef("synthetic-act01-root", owner, "folder");
        var resolved = await runtime.Resources.ResolveAsync(rootRef, runtime.OwnerContext, token).ConfigureAwait(false);
        if (resolved.Availability != ResourceAvailability.Available)
        {
            await runtime.Resources.RegisterAsync(new RegisterResourceRequest(
                rootRef, "Synthetic ACT-01 root", "folder", "1.0.0", "folder", Classification.Private, string.Empty),
                runtime.OwnerContext, token).ConfigureAwait(false);
        }

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sourceFolder = await runtime.Files.CreateFolderAsync(rootRef, $"Source {suffix}", runtime.OwnerContext, token)
            .ConfigureAwait(false);
        var destinationFolder = await runtime.Files.CreateFolderAsync(rootRef, $"Reviewed {suffix}", runtime.OwnerContext, token)
            .ConfigureAwait(false);
        var file = await runtime.Files.CreateAsync(sourceFolder.Ref, "Synthetic report.docx", "document",
            "Synthetic report content for ACT-01 file move.", runtime.OwnerContext, token).ConfigureAwait(false);
        return ($"{file.Ref.ResourceId}@{file.Ref.Revision}", $"to={destinationFolder.Ref.ResourceId}",
            file.Ref.Revision ?? "1");
    }

    private async Task<V10Runtime> RuntimeAsync(CancellationToken token)
    {
        var runtime = await _foundation.GetRuntimeAsync(token).ConfigureAwait(false);
        if (!ReferenceEquals(_capabilitiesRuntime, runtime))
        {
            foreach (var capabilityId in new[]
            {
                "organisation.file.move", "organisation.event.change", "organisation.message.submit",
                "organisation.automation.activate", "organisation.device.action"
            })
            {
                await runtime.Permissions.RegisterCapabilityAsync(new CapabilityDescriptor
                {
                    CapabilityId = capabilityId,
                    Version = V10Runtime.RuntimeVersion,
                    Owner = "F-TRUST",
                    Provider = "haven-organise",
                    Consumers = ["F-PLAT", "F-INFO"],
                    EntryPoints = [capabilityId],
                    Effects = [EffectClass.ExternalReversible],
                    RequiredScopes = ["use"],
                    PlatformMatrix = ["linux-x64", "windows-x64", "macos-arm64"],
                    BackendMatrix = ["in-process"],
                    Description = $"Organisation action capability for {capabilityId}."
                }, runtime.OwnerContext, token).ConfigureAwait(false);
            }
            _capabilitiesRuntime = runtime;
        }
        return runtime;
    }

    private sealed class FilesMoveHandler : IOperationHandler
    {
        private readonly V10Runtime _runtime;

        public FilesMoveHandler(V10Runtime runtime) => _runtime = runtime;

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input,
            RequestContext ctx, CancellationToken ct)
        {
            var target = operation.Target.ResourceId;
            var at = target.IndexOf('@');
            if (at <= 0) throw new InvalidOperationException("The file target must name resourceId@revision.");
            var revision = target[(at + 1)..];
            var fileId = target[..at];
            var effect = input ?? operation.ParametersHash ?? string.Empty;
            var marker = effect.IndexOf("to=", StringComparison.Ordinal);
            if (marker < 0) throw new InvalidOperationException("The proposed effect must name the destination folder.");
            var destination = effect[(marker + 3)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            var owner = ctx.Principal.PrincipalId;
            ResourceRecord? found = null;
            foreach (var type in new[] { "folder", "document", "file", "note" })
            {
                var check = await _runtime.Resources.ResolveAsync(new ResourceRef(fileId, owner, type), ctx, ct).ConfigureAwait(false);
                if (check.Availability == ResourceAvailability.Available && check.Resource is not null)
                {
                    found = check.Resource;
                    break;
                }
            }
            if (found is null) throw new InvalidOperationException("The file to move is not available in the Files owning service.");
            var moved = await _runtime.Files.MoveAsync(
                found.Ref,
                new ResourceRef(destination, owner, "folder"),
                string.IsNullOrWhiteSpace(operation.ExpectedRevision) ? revision : operation.ExpectedRevision!,
                ctx, ct).ConfigureAwait(false);
            var reference = moved.Resource is null
                ? $"file:{fileId}>folder:{destination}"
                : $"{moved.Resource.Ref.ResourceId}@{moved.Resource.Ref.Revision}";
            return Pending(operation, reference, moved.Resource?.Title ?? "Moved synthetic file");
        }
    }

    private sealed class ThreadMessageHandler : IOperationHandler
    {
        private readonly V10Runtime _runtime;

        public ThreadMessageHandler(V10Runtime runtime) => _runtime = runtime;

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input,
            RequestContext ctx, CancellationToken ct)
        {
            var target = operation.Target.ResourceId;
            var threadId = target.StartsWith("thread:", StringComparison.Ordinal) ? target[7..] : target;
            var run = await _runtime.Threads.SubmitTurnAsync(threadId, input ?? string.Empty,
                "synthetic-model", "synthetic-engine", "synthetic-provider", null, ctx, ct).ConfigureAwait(false);
            return Pending(operation, $"run:{run.RunId}", run.Detail ?? run.State.ToString());
        }
    }

    private sealed class ResourceEffectHandler : IOperationHandler
    {
        private readonly V10Runtime _runtime;

        public ResourceEffectHandler(V10Runtime runtime) => _runtime = runtime;

        public async Task<OperationDispatchResult> ExecuteAsync(OperationEnvelope operation, string? input,
            RequestContext ctx, CancellationToken ct)
        {
            var target = operation.Target.ResourceId;
            var resourceId = target.Contains(':') ? target[(target.IndexOf(':') + 1)..] : target;
            var reference = new ResourceRef(resourceId, ctx.Principal.PrincipalId, "folder");
            var resolved = await _runtime.Resources.ResolveAsync(reference, ctx, ct).ConfigureAwait(false);
            if (resolved.Availability != ResourceAvailability.Available)
            {
                await _runtime.Resources.RegisterAsync(new RegisterResourceRequest(
                    reference, $"Synthetic {operation.Purpose ?? "owned"} target", "folder", "1.0.0", "folder",
                    Classification.Private, string.Empty), ctx, ct).ConfigureAwait(false);
                resolved = await _runtime.Resources.ResolveAsync(reference, ctx, ct).ConfigureAwait(false);
            }
            var receipt = await _runtime.Resources.CommitAsync(reference, resolved.Resource?.Ref.Revision,
                new ChangeSet($"ACT-01 {operation.Purpose ?? "action"} applied", input,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["act01.kind"] = operation.Purpose ?? "action",
                        ["act01.effect"] = input ?? string.Empty
                    }),
                ctx, ct).ConfigureAwait(false);
            return Pending(operation, $"{resourceId}@{receipt.Revision}", input);
        }
    }

    private static OperationDispatchResult Pending(OperationEnvelope operation, string? resultReference, string? data)
    {
        var receipt = new OperationReceipt($"pending-{operation.OperationId}", operation.OperationId,
            OperationState.Committed, operation.Target.Owner, operation.EffectClass, operation.IdempotencyKey,
            DateTimeOffset.UtcNow);
        return new OperationDispatchResult(receipt, false, resultReference, data);
    }
}
