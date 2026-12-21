namespace NineToOne.V10.Contracts;

/// <summary>Organisation Resources, billing and shared services: usage/credit
/// pools with distinct labelled values and attributable ledger entries,
/// allocation/ceiling editor with revalidated unspent/reservation state,
/// rollover detail/completion and organisation billing quote/change flow.</summary>
public sealed record OrganisationLedgerEntryInput(
    string EntryId,
    string Metric,
    long Amount,
    string AttributedTo,
    string Reason,
    DateTimeOffset? At = null);

public sealed record OrganisationUsagePoolInput(
    string PoolId,
    string ResourceType,
    string Period,
    string EligibleMemberOrTeam,
    long Allocated,
    long Available,
    long Reserved,
    long Consumed,
    long RolledOver,
    long Expired,
    IReadOnlyList<OrganisationLedgerEntryInput>? LedgerEntries = null,
    DateTimeOffset? ObservationTime = null);

public sealed record OrganisationInvoiceInput(
    string InvoiceId,
    string Amount,
    string Currency,
    string State,
    DateTimeOffset? DueAt = null);

public sealed record OrganisationAllocationInput(
    string RecipientScope,
    long Ceiling,
    long AdmittedWorkAllocation = 0);

public sealed record OrganisationBillingStartRequest(
    string OrganisationId,
    string BilledOrganisationId,
    string AuthorisedPayerScope,
    string CurrentSubscription,
    IReadOnlyList<string> Allocations,
    IReadOnlyList<OrganisationInvoiceInput> Invoices,
    string PaymentState,
    string EstimatedUsage,
    string QuotedCharge,
    string SettledPayment,
    string FailedPayment,
    IReadOnlyList<OrganisationUsagePoolInput> UsagePools,
    bool RolloverContractPermits = false,
    string? RolloverSourceLot = null,
    long RolloverEligibleAmount = 0,
    string? RolloverPolicy = null,
    DateTimeOffset? RolloverExpiry = null,
    long RolloverExpiredCredits = 0,
    IReadOnlyList<OrganisationAllocationInput>? ExistingAdmittedAllocations = null);

public sealed record OrganisationUsageRequest(
    string OrganisationId,
    string? ResourceType = null,
    string? Period = null,
    string? EligibleMemberOrTeam = null);

public sealed record CreditPoolValueView(
    string Label,
    long Value);

public sealed record CreditPoolView(
    string PoolId,
    string ResourceType,
    string Period,
    string EligibleMemberOrTeam,
    IReadOnlyList<CreditPoolValueView> DistinctValues,
    DateTimeOffset ObservationTime);

public sealed record OrganisationUsageView(
    string OrganisationId,
    IReadOnlyList<CreditPoolView> Pools,
    int PoolCount,
    string? ResourceTypeFilter,
    string? PeriodFilter,
    string? EligibleMemberOrTeamFilter,
    bool MissingCommercialData,
    bool MissingCommercialDataBecomesGuessedAllowance,
    bool SeatCountOrRoleLabelCreatesResources,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationUsageLedgerRequest(
    string OrganisationId,
    string PoolId,
    string Metric);

public sealed record UsageLedgerEntryView(
    string EntryId,
    string PoolId,
    string ResourceType,
    string Period,
    string Metric,
    long Amount,
    string AttributedTo,
    string Reason,
    DateTimeOffset At);

public sealed record OrganisationUsageLedgerView(
    string OrganisationId,
    string PoolId,
    string Metric,
    IReadOnlyList<UsageLedgerEntryView> Entries,
    bool AttributableLedgerEntries,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationAllocationPreviewRequest(
    string OrganisationId,
    string SourcePoolId,
    string RecipientScope,
    long ProposedAmount,
    long? ExpectedAvailableBalance = null,
    long? ExpectedReservedAmount = null,
    bool AllowPartial = false);

public sealed record OrganisationAllocationEditorView(
    string OrganisationId,
    string SourcePoolId,
    string RecipientScope,
    long CurrentCeiling,
    long ProposedAmount,
    long UnspentAmount,
    long ReservedAmount,
    long ResultingAvailableBalance,
    bool ReservationStateCurrent,
    bool ExistingAdmittedWorkRetainsRecordedAllocation,
    string ApplyLabel,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationAllocationApplyRequest(
    string OrganisationId,
    string SourcePoolId,
    string RecipientScope,
    long ProposedAmount,
    long ExpectedAvailableBalance,
    long ExpectedReservedAmount,
    bool AllowPartial = false,
    bool Confirmed = true);

public sealed record OrganisationAllocationApplyResultView(
    string OrganisationId,
    string SourcePoolId,
    string RecipientScope,
    bool Applied,
    bool Partial,
    bool Rejected,
    string? Reason,
    long TransferredAmount,
    long UpdatedAvailable,
    long UnspentAmount,
    long ReservedAmount,
    long UpdatedRecipientCeiling,
    bool ExistingAdmittedWorkRetainsRecordedAllocation,
    bool DoubleCountedCredits,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationRolloverRequest(
    string OrganisationId,
    bool Confirmed = true);

public sealed record OrganisationRolloverView(
    string OrganisationId,
    bool ContractPermitsRollover,
    string SourcePeriodOrLot,
    long EligibleAmount,
    string Policy,
    DateTimeOffset? Expiry,
    long CalculatedAmount,
    bool CalculationInspectableSeparatelyFromCompletedCreditOperation,
    bool CompletedCreditOperation,
    bool HardCodedCarryoverDuration,
    long ExpiredCredits,
    bool ExpiredCreditsRemainExpired,
    bool SilentlyConvertsExpiredCredits,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationBillingOpenRequest(
    string OrganisationId);

public sealed record OrganisationBillingLineItemInput(
    string Description,
    long AmountCents);

public sealed record OrganisationBillingChangeRequest(
    string OrganisationId,
    string NewSubscription,
    string Currency,
    string Recurrence,
    DateTimeOffset EffectiveDate,
    IReadOnlyList<OrganisationBillingLineItemInput> LineItems);

public sealed record BillingLineItemView(
    string Description,
    long AmountCents);

public sealed record BillingQuoteView(
    string QuoteId,
    string NewSubscription,
    string Currency,
    string Recurrence,
    DateTimeOffset EffectiveDate,
    IReadOnlyList<BillingLineItemView> LineItems,
    long TotalCents,
    string ChargeConsequences,
    bool CurrentItemisedQuote,
    bool EstimatedUsageQuotedChargeSettledAndFailedSeparate,
    bool PersonalBillingModified,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationBillingView(
    string OrganisationId,
    string BilledOrganisationId,
    string AuthorisedPayerScope,
    string CurrentSubscription,
    IReadOnlyList<string> Allocations,
    IReadOnlyList<OrganisationInvoiceInput> Invoices,
    string PaymentState,
    string EstimatedUsage,
    string QuotedCharge,
    string SettledPayment,
    string FailedPayment,
    bool EstimatedUsageQuotedChargeSettledAndFailedSeparate,
    bool PersonalBillingModifiedByOrganisationAction,
    BillingQuoteView? CurrentQuote,
    string Message,
    DateTimeOffset At);

public sealed record OrganisationBillingApplyRequest(
    string OrganisationId,
    string QuoteId,
    bool Confirmed = true);

public interface IOrganisationBillingService
{
    Task<OrganisationBillingView> StartAsync(OrganisationBillingStartRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationBillingView> OpenBillingAsync(OrganisationBillingOpenRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationUsageView> OpenUsageAsync(OrganisationUsageRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationUsageLedgerView> OpenUsageLedgerAsync(OrganisationUsageLedgerRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAllocationEditorView> PreviewAllocationAsync(OrganisationAllocationPreviewRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationAllocationApplyResultView> ApplyAllocationAsync(OrganisationAllocationApplyRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationRolloverView> OpenRolloverAsync(OrganisationRolloverRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<OrganisationRolloverView> CompleteRolloverAsync(OrganisationRolloverRequest request, RequestContext ctx,
        CancellationToken ct = default);
    Task<BillingQuoteView> PreviewSubscriptionChangeAsync(OrganisationBillingChangeRequest request,
        RequestContext ctx, CancellationToken ct = default);
    Task<OrganisationBillingView> ApplySubscriptionChangeAsync(OrganisationBillingApplyRequest request,
        RequestContext ctx, CancellationToken ct = default);
}
