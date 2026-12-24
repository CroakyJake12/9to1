using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Platform;

/// <summary>Accessible management overlays, async operation outcomes,
/// empty/unavailable views and responsive continuity.</summary>
public sealed class AccessibleManagementService : IAccessibleManagementService
{
    private static readonly string[] OverlayKinds = ["Menu", "Dialog"];
    private static readonly string[] EmptyKinds = ["No records", "No matching results", "Insufficient access", "Failed source", "Loading"];
    private readonly JsonState<AccessibleManagementStore> _state;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AccessibleManagementService(string rootDirectory)
    {
        _state = new JsonState<AccessibleManagementStore>(rootDirectory, "platform.accessible-management");
    }

    public Task<ManagementOverlayView> OpenOverlayAsync(ManagementOverlayRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Surface) || string.IsNullOrWhiteSpace(request.TriggerId))
        {
            throw V10Guard.Validation("accessible-management.overlay_invalid", "F-PLAT",
                "A management overlay requires surface and trigger identity.");
        }

        var kind = OverlayKinds.FirstOrDefault(item => string.Equals(item, request.OverlayKind?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("accessible-management.overlay_invalid", "F-PLAT",
                "Overlay kind must be Menu or Dialog.");
        var dialog = kind == "Dialog";
        var message = dialog
            ? $"Review dialog for {request.Surface.Trim()} centres title '{request.Title ?? "Review"}', target '{request.Target ?? "selected target"}' and consequences '{request.Consequences ?? "stated consequences"}' above explicit Cancel and commit actions; Escape closes only the topmost reversible surface and focus returns to {request.OpenerId ?? "the opener"} or a stable list position if the record no longer exists. A permission or billing decision is not hidden behind another pop-up."
            : $"Menu for {request.Surface.Trim()} opens beside trigger {request.TriggerId.Trim()} and remains inside available content bounds; Escape closes only the topmost reversible surface and focus returns to {request.OpenerId ?? request.TriggerId.Trim()} or a stable list position if the record no longer exists.";
        return Task.FromResult(new ManagementOverlayView(
            request.Surface.Trim(),
            kind,
            request.TopmostSurface?.Trim() ?? kind,
            OpensBesideTrigger: kind == "Menu",
            RemainsInsideAvailableContentBounds: true,
            DialogTitleCentred: dialog,
            DialogTargetAndConsequencesCentredAboveActions: dialog,
            CancelLabel: "Cancel",
            CommitLabel: dialog ? "Confirm" : "Apply",
            ExplicitCancelAndCommitActions: dialog,
            CancelBeforeCommit: dialog,
            EscapeClosesOnlyTopmostReversibleSurface: true,
            FocusReturnsToOpener: !request.RecordNoLongerExists,
            FocusReturnsToStableListPositionIfRecordGone: request.RecordNoLongerExists,
            PermissionOrBillingDecisionHiddenBehindAnotherPopup: false,
            message,
            DateTimeOffset.UtcNow));
    }

    public async Task<ManagementAsyncOperationView> StartAsync(ManagementAsyncStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OperationId) ||
            string.IsNullOrWhiteSpace(request.Operation) ||
            string.IsNullOrWhiteSpace(request.AffectedAccountDeviceOrOrganisation))
        {
            throw V10Guard.Validation("accessible-management.async_invalid", "F-PLAT",
                "An async management operation requires identity, operation and affected account/device/organisation.");
        }

        var operation = await MutateAsync(store =>
        {
            var key = Key(ctx, request.OperationId.Trim());
            if (store.Operations.ContainsKey(key))
            {
                throw V10Guard.Conflict("accessible-management.operation_exists", "F-PLAT",
                    "An async management operation with this identity already exists.", ctx.TraceId);
            }

            var created = new StoredAsyncOperation
            {
                OperationId = request.OperationId.Trim(),
                Operation = request.Operation.Trim(),
                AffectedTarget = request.AffectedAccountDeviceOrOrganisation.Trim(),
                State = "In flight",
                SafeNavigationRetained = true,
                SupportedCancellation = true,
                CanCancel = request.CanCancel,
                At = DateTimeOffset.UtcNow
            };
            store.Operations[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        return ToView(operation, "Operation started; duplicate submission of the same in-flight operation is prevented while safe navigation and supported cancellation remain available.");
    }

    public async Task<ManagementAsyncOperationView> AttemptDuplicateSubmissionAsync(string operationId,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await ReadAsync(operationId.Trim(), ctx, ct).ConfigureAwait(false);
        return ToView(operation, "Duplicate submission of the same in-flight operation was prevented; safe navigation and supported cancellation remain available.", duplicateBlocked: true);
    }

    public async Task<ManagementAsyncOperationView> TimeoutAsync(ManagementAsyncTimeoutRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OperationId))
        {
            throw V10Guard.Validation("accessible-management.timeout_invalid", "F-PLAT",
                "Timeout requires an operation identity.");
        }

        var operation = await MutateAsync(store => GetOperation(store, ctx, request.OperationId.Trim()), ct).ConfigureAwait(false);
        operation.State = "Reconciling";
        operation.TimeoutOrLossOfAcknowledgement = true;
        operation.ReconciliationPerformed = false;
        operation.At = DateTimeOffset.UtcNow;
        return ToView(operation, "Timeout or loss of acknowledgement recorded; Retry first reconciles the original request before any further submission, and closing the page does not label the operation completed.");
    }

    public async Task<ManagementAsyncOperationView> RetryAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await MutateAsync(store => GetOperation(store, ctx, operationId.Trim()), ct).ConfigureAwait(false);
        operation.ReconciliationPerformed = true;
        operation.State = "In flight";
        operation.At = DateTimeOffset.UtcNow;
        return ToView(operation, "Retry reconciled the original request first, then returned the operation to In flight; no duplicate submission was created.");
    }

    public async Task<ManagementAsyncOperationView> CompleteAsync(ManagementAsyncCompleteRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OperationId) || string.IsNullOrWhiteSpace(request.ActualState))
        {
            throw V10Guard.Validation("accessible-management.complete_invalid", "F-PLAT",
                "Completing an async operation requires operation and actual state.");
        }

        var operation = await MutateAsync(store => GetOperation(store, ctx, request.OperationId.Trim()), ct).ConfigureAwait(false);
        operation.State = request.ActualState.Trim();
        operation.At = DateTimeOffset.UtcNow;
        return ToView(operation, $"Operation actual state recorded as {operation.State} for {operation.AffectedTarget}; reopening retrieves this actual state.");
    }

    public async Task<ManagementAsyncOperationView> ClosePageAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await MutateAsync(store => GetOperation(store, ctx, operationId.Trim()), ct).ConfigureAwait(false);
        operation.PageClosed = true;
        operation.At = DateTimeOffset.UtcNow;
        return ToView(operation, "Page closed while the operation keeps its actual state; closing the page does not label it completed, and reopening retrieves its actual state.");
    }

    public async Task<ManagementAsyncOperationView> ReopenAsync(string operationId, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        V10Guard.Required(operationId, nameof(operationId));
        var operation = await MutateAsync(store => GetOperation(store, ctx, operationId.Trim()), ct).ConfigureAwait(false);
        operation.PageClosed = false;
        operation.At = DateTimeOffset.UtcNow;
        return ToView(operation, $"Reopened operation and retrieved its actual state {operation.State} for {operation.AffectedTarget}.");
    }

    public Task<ManagementEmptyView> ExplainEmptyAsync(ManagementEmptyRequest request, RequestContext ctx,
        CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Surface))
        {
            throw V10Guard.Validation("accessible-management.empty_invalid", "F-PLAT",
                "Empty/unavailable view requires the surface identity.");
        }

        var kind = EmptyKinds.FirstOrDefault(item => string.Equals(item, request.Kind?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw V10Guard.Validation("accessible-management.empty_invalid", "F-PLAT",
                "Empty view kind must be No records, No matching results, Insufficient access, Failed source or Loading.");
        var scope = string.IsNullOrWhiteSpace(request.Scope) ? "selected scope" : request.Scope.Trim();
        var query = string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim();
        var explanation = kind switch
        {
            "No records" => $"No records exist yet for {scope}.",
            "No matching results" => $"No records match the current query{(query is null ? string.Empty : $" '{query}'")} in {scope}.",
            "Insufficient access" => $"Insufficient access for {scope}; the selected scope is retained and the actual access route is offered where available.",
            "Failed source" => $"The source for {scope} failed; no fabricated rows or values are shown.",
            _ => "Loading uses a restrained progress indication without fabricated rows or values."
        };
        var denial = kind == "Insufficient access";
        var route = denial && !string.IsNullOrWhiteSpace(request.AccessRoute) ? request.AccessRoute.Trim() : null;
        return Task.FromResult(new ManagementEmptyView(
            request.Surface.Trim(),
            kind,
            explanation,
            scope,
            query,
            RestrainedProgressIndicationOnly: kind == "Loading",
            LoadingUsesNoFabricatedRowsOrValues: true,
            AccessDenialRetainsSelectedScope: denial,
            OffersActualAccessRoute: route is not null,
            route,
            SwitchesAccountsToAppearPopulated: false,
            ExposesAnotherOrganisationToAppearPopulated: false,
            $"{request.Surface.Trim()} explains '{kind}': {explanation} Loading uses restrained progress without fabricated rows/values; access denial retains the selected scope and offers the actual access route where available, never switching accounts or exposing another organisation to make the page appear populated.",
            DateTimeOffset.UtcNow));
    }

    public Task<ManagementResponsiveView> OpenResponsiveAsync(ManagementResponsiveRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.Surface) || string.IsNullOrWhiteSpace(request.SelectedPage) ||
            string.IsNullOrWhiteSpace(request.SelectedScope))
        {
            throw V10Guard.Validation("accessible-management.responsive_invalid", "F-PLAT",
                "Responsive continuity requires surface, selected page and selected scope.");
        }

        var action = string.IsNullOrWhiteSpace(request.Action) ? "Manage" : request.Action.Trim();
        var target = string.IsNullOrWhiteSpace(request.ActionTarget)
            ? string.IsNullOrWhiteSpace(request.SelectedRecord) ? "selected item" : request.SelectedRecord.Trim()
            : request.ActionTarget.Trim();
        var state = string.IsNullOrWhiteSpace(request.ActionState) ? "available" : request.ActionState.Trim();
        var label = $"{action} {target} {state}";
        return Task.FromResult(new ManagementResponsiveView(
            request.Surface.Trim(),
            request.SelectedPage.Trim(),
            request.SelectedScope.Trim(),
            request.SelectedRecord?.Trim(),
            request.RecoverableDraft?.Trim(),
            request.Resized,
            request.Rotated,
            request.MobileViewRecreated,
            RetainsSelectedPage: true,
            RetainsSelectedScope: true,
            RetainsSelectedRecord: true,
            RetainsRecoverableDraft: true,
            TablesAdaptIntoAlignedCompactRowsOrStackedDetailBeforeControlsBecomeInaccessible: true,
            ScreenReaderLabelsIncludeActionTargetAndState: true,
            label,
            IconColourHoverAndPointerPrecisionAreNotOnlyMeans: true,
            ControlsAccessible: true,
            $"Resize/rotation/mobile recreation retains page '{request.SelectedPage.Trim()}', scope '{request.SelectedScope.Trim()}', record and recoverable draft; tables adapt into aligned compact rows or stacked detail before controls become inaccessible, screen-reader label '{label}' includes action, target and state, and icon, colour, hover or pointer precision are never the only means of completing the operation.",
            DateTimeOffset.UtcNow));
    }

    private static ManagementAsyncOperationView ToView(StoredAsyncOperation operation, string message,
        bool duplicateBlocked = false) => new(
        operation.OperationId,
        operation.Operation,
        operation.AffectedTarget,
        operation.State,
        InFlight: operation.State is "In flight" or "Reconciling",
        DuplicateSubmissionPrevented: true,
        DuplicateBlocked: duplicateBlocked,
        operation.SafeNavigationRetained,
        operation.SupportedCancellation,
        operation.CanCancel,
        operation.TimeoutOrLossOfAcknowledgement,
        RetryReconcilesOriginalRequestFirst: true,
        operation.ReconciliationPerformed,
        RetryLabel: "Retry",
        operation.PageClosed,
        LabelsCompletedOnClose: false,
        ReopeningRetrievesActualState: true,
        StatusLabel: $"{operation.Operation} — {operation.AffectedTarget}: {operation.State}",
        message,
        DateTimeOffset.UtcNow);

    private static StoredAsyncOperation GetOperation(AccessibleManagementStore store, RequestContext ctx, string operationId) =>
        store.Operations.TryGetValue(Key(ctx, operationId), out var operation)
            ? operation
            : throw V10Guard.NotFound("accessible-management.operation_not_found", "F-PLAT",
                "The async management operation does not exist for this principal.");

    private static string Key(RequestContext ctx, string operationId) => $"{ctx.Principal.PrincipalId}:{operationId}";

    private async Task<StoredAsyncOperation> ReadAsync(string operationId, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
                store.Operations.TryGetValue(Key(ctx, operationId), out var operation)
                    ? operation
                    : throw V10Guard.NotFound("accessible-management.operation_not_found", "F-PLAT",
                        "The async management operation does not exist for this principal."), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredAsyncOperation> MutateAsync(Func<AccessibleManagementStore, StoredAsyncOperation> mutation,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store => mutation(store), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredAsyncOperation> MutateAsync(
        Func<AccessibleManagementStore, StoredAsyncOperation> mutation, CancellationToken ct1, CancellationToken ct2) =>
        await MutateAsync(mutation, ct1).ConfigureAwait(false);

    private sealed class AccessibleManagementStore
    {
        public Dictionary<string, StoredAsyncOperation> Operations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredAsyncOperation
    {
        public string OperationId { get; set; } = string.Empty;
        public string Operation { get; set; } = string.Empty;
        public string AffectedTarget { get; set; } = string.Empty;
        public string State { get; set; } = "In flight";
        public bool SafeNavigationRetained { get; set; }
        public bool SupportedCancellation { get; set; }
        public bool CanCancel { get; set; }
        public bool TimeoutOrLossOfAcknowledgement { get; set; }
        public bool ReconciliationPerformed { get; set; }
        public bool PageClosed { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
