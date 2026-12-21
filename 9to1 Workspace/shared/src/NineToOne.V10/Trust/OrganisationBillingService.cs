using NineToOne.V10.Contracts;
using NineToOne.V10.Support;

namespace NineToOne.V10.Trust;

/// <summary>Organisation Resources, billing and shared services: usage/credit
/// pools, allocations/ceilings, rollover and billing quote/change state.</summary>
public sealed class OrganisationBillingService : IOrganisationBillingService
{
    private readonly JsonState<OrganisationBillingStore> _state;
    private readonly IAuditService _audit;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public OrganisationBillingService(string rootDirectory, IAuditService audit)
    {
        _state = new JsonState<OrganisationBillingStore>(rootDirectory, "trust.organisation-billing");
        _audit = audit;
    }

    public async Task<OrganisationBillingView> StartAsync(OrganisationBillingStartRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.BilledOrganisationId) ||
            string.IsNullOrWhiteSpace(request.AuthorisedPayerScope) ||
            string.IsNullOrWhiteSpace(request.CurrentSubscription) ||
            request.Allocations is null || request.Invoices is null ||
            string.IsNullOrWhiteSpace(request.PaymentState))
        {
            throw V10Guard.Validation("organisation-billing.start_invalid", "F-TRUST",
                "Organisation billing requires identity, billed organisation, authorised payer scope, current subscription/allocations, invoices and payment state.");
        }

        var orgId = request.OrganisationId.Trim();
        var key = Key(ctx, orgId);
        var org = await MutateStoreAsync(store =>
        {
            if (store.Organisations.ContainsKey(key))
            {
                throw V10Guard.Conflict("organisation-billing.exists", "F-TRUST",
                    "An organisation billing record with this identity already exists.", ctx.TraceId);
            }

            var now = DateTimeOffset.UtcNow;
            var pools = new List<StoredCreditPool>();
            foreach (var input in request.UsagePools ?? [])
            {
                if (input is null || string.IsNullOrWhiteSpace(input.PoolId) ||
                    string.IsNullOrWhiteSpace(input.ResourceType) || string.IsNullOrWhiteSpace(input.Period) ||
                    string.IsNullOrWhiteSpace(input.EligibleMemberOrTeam))
                {
                    throw V10Guard.Validation("organisation-billing.pool_invalid", "F-TRUST",
                        "Every usage pool requires identity, resource type, period and eligible member or team.");
                }

                pools.Add(new StoredCreditPool
                {
                    PoolId = input.PoolId.Trim(),
                    ResourceType = input.ResourceType.Trim(),
                    Period = input.Period.Trim(),
                    EligibleMemberOrTeam = input.EligibleMemberOrTeam.Trim(),
                    Allocated = input.Allocated,
                    Available = input.Available,
                    Reserved = input.Reserved,
                    Consumed = input.Consumed,
                    RolledOver = input.RolledOver,
                    Expired = input.Expired,
                    ObservationTime = input.ObservationTime ?? now,
                    LedgerEntries = (input.LedgerEntries ?? []).Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.EntryId) && !string.IsNullOrWhiteSpace(entry.Metric))
                        .Select(entry => new StoredUsageLedgerEntry
                        {
                            EntryId = entry.EntryId.Trim(),
                            Metric = entry.Metric.Trim(),
                            Amount = entry.Amount,
                            AttributedTo = string.IsNullOrWhiteSpace(entry.AttributedTo) ? input.EligibleMemberOrTeam.Trim() : entry.AttributedTo.Trim(),
                            Reason = string.IsNullOrWhiteSpace(entry.Reason) ? "Attributable ledger entry" : entry.Reason.Trim(),
                            At = entry.At ?? now
                        }).ToList()
                });
            }

            var created = new StoredBillingOrg
            {
                OrganisationId = orgId,
                PrincipalId = ctx.Principal.PrincipalId,
                BilledOrganisationId = request.BilledOrganisationId.Trim(),
                AuthorisedPayerScope = request.AuthorisedPayerScope.Trim(),
                CurrentSubscription = request.CurrentSubscription.Trim(),
                Allocations = request.Allocations.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToList(),
                Invoices = request.Invoices.ToList(),
                PaymentState = request.PaymentState.Trim(),
                EstimatedUsage = request.EstimatedUsage?.Trim() ?? string.Empty,
                QuotedCharge = request.QuotedCharge?.Trim() ?? string.Empty,
                SettledPayment = request.SettledPayment?.Trim() ?? string.Empty,
                FailedPayment = request.FailedPayment?.Trim() ?? string.Empty,
                Pools = pools,
                ExistingAdmittedAllocations = (request.ExistingAdmittedAllocations ?? []).Where(item => item is not null && !string.IsNullOrWhiteSpace(item.RecipientScope))
                    .Select(item => new StoredAllocation { RecipientScope = item.RecipientScope.Trim(), Ceiling = item.Ceiling, AdmittedWorkAllocation = item.AdmittedWorkAllocation }).ToList(),
                RolloverContractPermits = request.RolloverContractPermits,
                RolloverSourceLot = request.RolloverSourceLot?.Trim() ?? string.Empty,
                RolloverEligibleAmount = request.RolloverEligibleAmount,
                RolloverPolicy = request.RolloverPolicy?.Trim() ?? string.Empty,
                RolloverExpiry = request.RolloverExpiry,
                RolloverExpiredCredits = request.RolloverExpiredCredits,
                At = now
            };
            store.Organisations[key] = created;
            return created;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_billing.started", ctx, org.OrganisationId, "created", ct).ConfigureAwait(false);
        return BuildBillingView(org);
    }

    public async Task<OrganisationBillingView> OpenBillingAsync(OrganisationBillingOpenRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-billing.open_invalid", "F-TRUST",
                "Organisation billing requires the selected organisation.");
        }

        return BuildBillingView(await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<OrganisationUsageView> OpenUsageAsync(OrganisationUsageRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-billing.usage_invalid", "F-TRUST",
                "Usage & credits requires the selected organisation.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var pools = org.Pools
            .Where(pool => string.IsNullOrWhiteSpace(request.ResourceType) || string.Equals(pool.ResourceType, request.ResourceType.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(pool => string.IsNullOrWhiteSpace(request.Period) || string.Equals(pool.Period, request.Period.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(pool => string.IsNullOrWhiteSpace(request.EligibleMemberOrTeam) || string.Equals(pool.EligibleMemberOrTeam, request.EligibleMemberOrTeam.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(pool => new CreditPoolView(pool.PoolId, pool.ResourceType, pool.Period, pool.EligibleMemberOrTeam,
                [
                    new("Allocated", pool.Allocated), new("Available", pool.Available), new("Reserved", pool.Reserved),
                    new("Consumed", pool.Consumed), new("Rolled-over", pool.RolledOver), new("Expired", pool.Expired)
                ], pool.ObservationTime)).ToArray();
        var missing = org.Pools.Count == 0;
        return new(
            org.OrganisationId,
            pools,
            pools.Length,
            request.ResourceType?.Trim(),
            request.Period?.Trim(),
            request.EligibleMemberOrTeam?.Trim(),
            MissingCommercialData: missing,
            MissingCommercialDataBecomesGuessedAllowance: false,
            SeatCountOrRoleLabelCreatesResources: false,
            missing
                ? "No commercial usage or credit data is recorded for this organisation; missing commercial data does not become a guessed allowance, and a seat count or role label does not create resources."
                : $"Usage & credits shows {pools.Length} pool(s) with distinct Allocated, Available, Reserved, Consumed, Rolled-over and Expired values and observation time; filters identify resource type, period and eligible member/team; selecting a value opens attributable ledger entries, and a seat count or role label does not create resources.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationUsageLedgerView> OpenUsageLedgerAsync(OrganisationUsageLedgerRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.PoolId) || string.IsNullOrWhiteSpace(request.Metric))
        {
            throw V10Guard.Validation("organisation-billing.ledger_request_invalid", "F-TRUST",
                "Opening a usage ledger value requires organisation, pool and metric.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var pool = org.Pools.FirstOrDefault(item => string.Equals(item.PoolId, request.PoolId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-billing.pool_not_found", "F-TRUST", "The usage pool does not exist.");
        var entries = pool.LedgerEntries.Where(entry => string.Equals(entry.Metric, request.Metric.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(entry => new UsageLedgerEntryView(entry.EntryId, pool.PoolId, pool.ResourceType, pool.Period,
                entry.Metric, entry.Amount, entry.AttributedTo, entry.Reason, entry.At)).ToArray();
        return new(
            org.OrganisationId,
            pool.PoolId,
            request.Metric.Trim(),
            entries,
            AttributableLedgerEntries: true,
            $"Selected value {request.Metric.Trim()} in pool {pool.PoolId} opens {entries.Length} attributable ledger entry/entries with member/team attribution, amount, reason and time.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationAllocationEditorView> PreviewAllocationAsync(
        OrganisationAllocationPreviewRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.SourcePoolId) || string.IsNullOrWhiteSpace(request.RecipientScope) ||
            request.ProposedAmount <= 0)
        {
            throw V10Guard.Validation("organisation-billing.allocation_invalid", "F-TRUST",
                "Allocation editor requires organisation, source pool, recipient scope and a positive proposed amount.");
        }

        var org = await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false);
        var pool = org.Pools.FirstOrDefault(item => string.Equals(item.PoolId, request.SourcePoolId.Trim(), StringComparison.Ordinal))
            ?? throw V10Guard.NotFound("organisation-billing.pool_not_found", "F-TRUST", "The source pool does not exist.");
        var currentCeiling = org.ExistingAdmittedAllocations.FirstOrDefault(item =>
            string.Equals(item.RecipientScope, request.RecipientScope.Trim(), StringComparison.OrdinalIgnoreCase))?.Ceiling ?? 0;
        var reservationCurrent = (request.ExpectedAvailableBalance is null || request.ExpectedAvailableBalance == pool.Available) &&
                                 (request.ExpectedReservedAmount is null || request.ExpectedReservedAmount == pool.Reserved);
        var resulting = Math.Max(0, pool.Available - Math.Min(request.ProposedAmount, pool.Available));
        return new(
            org.OrganisationId,
            pool.PoolId,
            request.RecipientScope.Trim(),
            currentCeiling,
            request.ProposedAmount,
            pool.Available,
            pool.Reserved,
            resulting,
            reservationCurrent,
            ExistingAdmittedWorkRetainsRecordedAllocation: true,
            ApplyLabel: "Apply allocation",
            reservationCurrent
                ? $"Allocation editor: source pool {pool.PoolId} to recipient {request.RecipientScope.Trim()}, current ceiling {currentCeiling}, proposed {request.ProposedAmount}, unspent {pool.Available}, reserved {pool.Reserved} and resulting available balance {resulting}. Existing admitted work retains its recorded allocation."
                : "Allocation editor shows a stale unspent amount or reservation state; Apply will reject the transfer and report the reason without double-counting credits.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationAllocationApplyResultView> ApplyAllocationAsync(
        OrganisationAllocationApplyRequest request, RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.SourcePoolId) || string.IsNullOrWhiteSpace(request.RecipientScope) ||
            request.ProposedAmount <= 0)
        {
            throw V10Guard.Validation("organisation-billing.allocation_invalid", "F-TRUST",
                "Applying an allocation requires organisation, source pool, recipient scope and a positive proposed amount.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-billing.allocation_confirmation_required", "F-TRUST",
                "Applying an allocation requires confirmation.");
        }

        var result = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, org =>
        {
            var pool = org.Pools.FirstOrDefault(item => string.Equals(item.PoolId, request.SourcePoolId.Trim(), StringComparison.Ordinal))
                ?? throw V10Guard.NotFound("organisation-billing.pool_not_found", "F-TRUST", "The source pool does not exist.");
            var allocation = org.ExistingAdmittedAllocations.FirstOrDefault(item =>
                string.Equals(item.RecipientScope, request.RecipientScope.Trim(), StringComparison.OrdinalIgnoreCase));
            var ceiling = allocation?.Ceiling ?? 0;
            if (pool.Available != request.ExpectedAvailableBalance || pool.Reserved != request.ExpectedReservedAmount)
            {
                org.LastAllocationResult = new StoredAllocationResult
                {
                    Applied = false, Partial = false, Rejected = true,
                    Reason = "Stale unspent amount or reservation state; no transfer applied and credits were not double-counted.",
                    TransferredAmount = 0, UpdatedAvailable = pool.Available, ReservedAmount = pool.Reserved,
                    UpdatedRecipientCeiling = ceiling
                };
                return org;
            }

            if (request.ProposedAmount > pool.Available)
            {
                if (!request.AllowPartial)
                {
                    org.LastAllocationResult = new StoredAllocationResult
                    {
                        Applied = false, Partial = false, Rejected = true,
                        Reason = "Proposed amount exceeds the unspent amount; no transfer applied and credits were not double-counted.",
                        TransferredAmount = 0, UpdatedAvailable = pool.Available, ReservedAmount = pool.Reserved,
                        UpdatedRecipientCeiling = ceiling
                    };
                    return org;
                }

                var partialAmount = pool.Available;
                pool.Available -= partialAmount;
                if (allocation is null)
                {
                    allocation = new StoredAllocation { RecipientScope = request.RecipientScope.Trim(), Ceiling = 0 };
                    org.ExistingAdmittedAllocations.Add(allocation);
                }

                allocation.Ceiling += partialAmount;
                pool.LedgerEntries.Add(new StoredUsageLedgerEntry
                {
                    EntryId = $"allocation-{Guid.NewGuid():N}", Metric = "Allocated", Amount = partialAmount,
                    AttributedTo = allocation.RecipientScope, Reason = "Partial allocation of available unspent credits",
                    At = DateTimeOffset.UtcNow
                });
                org.LastAllocationResult = new StoredAllocationResult
                {
                    Applied = true, Partial = true, Rejected = false,
                    Reason = "Partially fulfilled: only the available unspent amount was transferred; no double-counting.",
                    TransferredAmount = partialAmount, UpdatedAvailable = pool.Available, ReservedAmount = pool.Reserved,
                    UpdatedRecipientCeiling = allocation.Ceiling
                };
                return org;
            }

            pool.Available -= request.ProposedAmount;
            if (allocation is null)
            {
                allocation = new StoredAllocation { RecipientScope = request.RecipientScope.Trim(), Ceiling = 0 };
                org.ExistingAdmittedAllocations.Add(allocation);
            }

            allocation.Ceiling += request.ProposedAmount;
            pool.LedgerEntries.Add(new StoredUsageLedgerEntry
            {
                EntryId = $"allocation-{Guid.NewGuid():N}", Metric = "Allocated", Amount = request.ProposedAmount,
                AttributedTo = allocation.RecipientScope, Reason = "Allocation transfer from unspent pool credits",
                At = DateTimeOffset.UtcNow
            });
            org.LastAllocationResult = new StoredAllocationResult
            {
                Applied = true, Partial = false, Rejected = false, Reason = null,
                TransferredAmount = request.ProposedAmount, UpdatedAvailable = pool.Available,
                ReservedAmount = pool.Reserved, UpdatedRecipientCeiling = allocation.Ceiling
            };
            return org;
        }, ct).ConfigureAwait(false);
        var last = result.LastAllocationResult;
        var poolAfter = result.Pools.First(item => string.Equals(item.PoolId, request.SourcePoolId.Trim(), StringComparison.Ordinal));
        await AuditAsync("organisation_billing.allocation_applied", ctx, result.OrganisationId,
            request.RecipientScope.Trim(), ct).ConfigureAwait(false);
        return new(
            result.OrganisationId,
            poolAfter.PoolId,
            request.RecipientScope.Trim(),
            last.Applied,
            last.Partial,
            last.Rejected,
            last.Reason,
            last.TransferredAmount,
            last.UpdatedAvailable,
            last.UpdatedAvailable,
            last.ReservedAmount,
            last.UpdatedRecipientCeiling,
            ExistingAdmittedWorkRetainsRecordedAllocation: true,
            DoubleCountedCredits: false,
            last.Rejected
                ? $"Allocation rejected: {last.Reason}"
                : $"Allocation {(last.Partial ? "partially " : string.Empty)}applied: transferred {last.TransferredAmount}, updated available {last.UpdatedAvailable}, reserved {last.ReservedAmount}, recipient ceiling {last.UpdatedRecipientCeiling}; existing admitted work retains its recorded allocation and credits were not double-counted.",
            DateTimeOffset.UtcNow);
    }

    public async Task<OrganisationRolloverView> OpenRolloverAsync(OrganisationRolloverRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-billing.rollover_request_invalid", "F-TRUST",
                "Rollover requires the selected organisation.");
        }

        return BuildRolloverView(await ReadOwnedAsync(request.OrganisationId.Trim(), ctx, ct).ConfigureAwait(false));
    }

    public async Task<OrganisationRolloverView> CompleteRolloverAsync(OrganisationRolloverRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId))
        {
            throw V10Guard.Validation("organisation-billing.rollover_request_invalid", "F-TRUST",
                "Rollover requires the selected organisation.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-billing.rollover_confirmation_required", "F-TRUST",
                "Completing rollover requires confirmation.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            if (!current.RolloverContractPermits)
            {
                throw V10Guard.Validation("organisation-billing.rollover_not_permitted", "F-TRUST",
                    "The current commercial contract does not permit rollover; expired credits are not converted into available resources.");
            }

            if (!current.RolloverCompleted)
            {
                var amount = current.RolloverEligibleAmount;
                if (current.Pools.Count > 0)
                {
                    var pool = current.Pools[0];
                    pool.RolledOver += amount;
                    pool.LedgerEntries.Add(new StoredUsageLedgerEntry
                    {
                        EntryId = $"rollover-{Guid.NewGuid():N}", Metric = "Rolled-over", Amount = amount,
                        AttributedTo = current.OrganisationId, Reason = "Contract rollover credit operation",
                        At = DateTimeOffset.UtcNow
                    });
                }

                current.RolloverCompleted = true;
            }

            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_billing.rollover_completed", ctx, org.OrganisationId,
            org.RolloverEligibleAmount.ToString(), ct).ConfigureAwait(false);
        return BuildRolloverView(org, "Rollover credit operation completed using the contract-permitted eligible amount; expired credits remain Expired and are not silently converted, and no hard-coded carryover duration is used.");
    }

    public async Task<BillingQuoteView> PreviewSubscriptionChangeAsync(OrganisationBillingChangeRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.NewSubscription) ||
            string.IsNullOrWhiteSpace(request.Currency) || string.IsNullOrWhiteSpace(request.Recurrence) ||
            request.EffectiveDate == default || request.LineItems is null || request.LineItems.Count == 0)
        {
            throw V10Guard.Validation("organisation-billing.quote_required", "F-TRUST",
                "A subscription change requires a current itemised quote with currency, recurrence, effective date and charge consequences.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            var items = request.LineItems.Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Description) && item.AmountCents > 0)
                .Select(item => new StoredBillingLineItem { Description = item.Description.Trim(), AmountCents = item.AmountCents }).ToList();
            if (items.Count == 0)
            {
                throw V10Guard.Validation("organisation-billing.quote_required", "F-TRUST",
                    "A subscription change requires at least one itemised charge line.");
            }

            var total = items.Sum(item => item.AmountCents);
            var quote = new StoredBillingQuote
            {
                QuoteId = $"billing-quote-{Guid.NewGuid():N}",
                NewSubscription = request.NewSubscription.Trim(),
                Currency = request.Currency.Trim(),
                Recurrence = request.Recurrence.Trim(),
                EffectiveDate = request.EffectiveDate,
                LineItems = items,
                TotalCents = total,
                ChargeConsequences = $"{request.Currency.Trim()} {total / 100m:0.00} {request.Recurrence.Trim()} starting {request.EffectiveDate:O}; charge consequences apply from the effective date, while estimated usage, quoted charge, settled payments and failed payments remain separate.",
                At = DateTimeOffset.UtcNow
            };
            current.CurrentQuote = quote;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_billing.quote_previewed", ctx, org.OrganisationId,
            org.CurrentQuote!.QuoteId, ct).ConfigureAwait(false);
        return ToQuoteView(org.CurrentQuote!);
    }

    public async Task<OrganisationBillingView> ApplySubscriptionChangeAsync(OrganisationBillingApplyRequest request,
        RequestContext ctx, CancellationToken ct = default)
    {
        V10Guard.EnsureContext(ctx, ct);
        if (request is null || string.IsNullOrWhiteSpace(request.OrganisationId) ||
            string.IsNullOrWhiteSpace(request.QuoteId))
        {
            throw V10Guard.Validation("organisation-billing.quote_required", "F-TRUST",
                "Applying a billing change requires the current itemised quote identity.");
        }

        if (!request.Confirmed)
        {
            throw V10Guard.Validation("organisation-billing.quote_confirmation_required", "F-TRUST",
                "Applying a billing change requires confirmation of the current itemised quote.");
        }

        var org = await MutateOwnedAsync(request.OrganisationId.Trim(), ctx, current =>
        {
            if (current.CurrentQuote is null || !string.Equals(current.CurrentQuote.QuoteId, request.QuoteId.Trim(), StringComparison.Ordinal))
            {
                throw V10Guard.Conflict("organisation-billing.quote_stale", "F-TRUST",
                    "The billing quote is no longer current; request a fresh itemised quote before changing the subscription.", ctx.TraceId);
            }

            var quote = current.CurrentQuote;
            current.CurrentSubscription = quote.NewSubscription;
            current.QuotedCharge = ToQuoteView(quote).ChargeConsequences;
            current.At = DateTimeOffset.UtcNow;
            return current;
        }, ct).ConfigureAwait(false);
        await AuditAsync("organisation_billing.subscription_changed", ctx, org.OrganisationId,
            org.CurrentSubscription, ct).ConfigureAwait(false);
        return BuildBillingView(org, $"Subscription changed to {org.CurrentSubscription} using current itemised quote {org.CurrentQuote!.QuoteId}; currency {org.CurrentQuote.Currency}, recurrence {org.CurrentQuote.Recurrence}, effective {org.CurrentQuote.EffectiveDate:O} and charge consequences {org.CurrentQuote.ChargeConsequences}. Estimated usage, quoted charge, settled payment and failed payment remain separate; personal billing was not modified.");
    }

    private static BillingQuoteView ToQuoteView(StoredBillingQuote quote) => new(
        quote.QuoteId,
        quote.NewSubscription,
        quote.Currency,
        quote.Recurrence,
        quote.EffectiveDate,
        quote.LineItems.Select(item => new BillingLineItemView(item.Description, item.AmountCents)).ToArray(),
        quote.TotalCents,
        quote.ChargeConsequences,
        CurrentItemisedQuote: true,
        EstimatedUsageQuotedChargeSettledAndFailedSeparate: true,
        PersonalBillingModified: false,
        $"Current itemised quote {quote.QuoteId}: {quote.Currency} {quote.TotalCents / 100m:0.00} {quote.Recurrence} effective {quote.EffectiveDate:O}. Charge consequences: {quote.ChargeConsequences}",
        quote.At);

    private static OrganisationRolloverView BuildRolloverView(StoredBillingOrg org, string? messageOverride = null) => new(
        org.OrganisationId,
        org.RolloverContractPermits,
        string.IsNullOrWhiteSpace(org.RolloverSourceLot) ? "No rollover source lot" : org.RolloverSourceLot,
        org.RolloverEligibleAmount,
        string.IsNullOrWhiteSpace(org.RolloverPolicy) ? "No rollover policy" : org.RolloverPolicy,
        org.RolloverExpiry,
        org.RolloverContractPermits ? org.RolloverEligibleAmount : 0,
        CalculationInspectableSeparatelyFromCompletedCreditOperation: true,
        CompletedCreditOperation: org.RolloverCompleted,
        HardCodedCarryoverDuration: false,
        org.RolloverExpiredCredits,
        ExpiredCreditsRemainExpired: true,
        SilentlyConvertsExpiredCredits: false,
        messageOverride ?? (org.RolloverContractPermits
            ? $"Rollover detail shows source {org.RolloverSourceLot}, eligible amount {org.RolloverEligibleAmount}, policy {org.RolloverPolicy} and expiry {org.RolloverExpiry:O}; calculated amount {org.RolloverEligibleAmount} is inspectable separately from the completed credit operation ({org.RolloverCompleted}). Expired credits ({org.RolloverExpiredCredits}) remain Expired and are not silently converted; carryover duration is never hard-coded."
            : "The current commercial contract does not permit rollover; no calculated rollover is offered, expired credits remain Expired and are not silently converted into available resources."),
        DateTimeOffset.UtcNow);

    private static OrganisationBillingView BuildBillingView(StoredBillingOrg org, string? messageOverride = null) => new(
        org.OrganisationId,
        org.BilledOrganisationId,
        org.AuthorisedPayerScope,
        org.CurrentSubscription,
        org.Allocations,
        org.Invoices,
        org.PaymentState,
        org.EstimatedUsage,
        org.QuotedCharge,
        org.SettledPayment,
        org.FailedPayment,
        EstimatedUsageQuotedChargeSettledAndFailedSeparate: true,
        PersonalBillingModifiedByOrganisationAction: false,
        org.CurrentQuote is null ? null : ToQuoteView(org.CurrentQuote),
        messageOverride ?? $"Organisation billing identifies billed organisation {org.BilledOrganisationId}, authorised payer scope {org.AuthorisedPayerScope}, current subscription {org.CurrentSubscription}, allocations and invoices with payment state {org.PaymentState}. Estimated usage, quoted charge, settled payment and failed payment remain separate; organisation subscription changes never modify personal billing.",
        DateTimeOffset.UtcNow);

    private static string Key(RequestContext ctx, string orgId) => $"{ctx.Principal.PrincipalId}:{orgId}";

    private async Task<StoredBillingOrg> ReadOwnedAsync(string orgId, RequestContext ctx, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.ReadAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-billing.not_found", "F-TRUST", "The organisation billing record does not exist for this principal.");
                }

                return org;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredBillingOrg> MutateOwnedAsync(string orgId, RequestContext ctx,
        Func<StoredBillingOrg, StoredBillingOrg> mutation, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await _state.MutateAsync(store =>
            {
                if (!store.Organisations.TryGetValue(Key(ctx, orgId), out var org) ||
                    !string.Equals(org.PrincipalId, ctx.Principal.PrincipalId, StringComparison.Ordinal))
                {
                    throw V10Guard.NotFound("organisation-billing.not_found", "F-TRUST", "The organisation billing record does not exist for this principal.");
                }

                return mutation(org);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<StoredBillingOrg> MutateStoreAsync(Func<OrganisationBillingStore, StoredBillingOrg> mutation,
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

    private async Task AuditAsync(string action, RequestContext ctx, string orgId, string outcome,
        CancellationToken ct)
    {
        await _audit.AppendAsync(new AuditEvent($"aud-{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ctx.Principal,
            ctx.SessionId, action, new ResourceRef(orgId, "organisation", "billing"),
            ctx.Principal.PrincipalId, ctx.Scope, outcome, null, null,
            new Dictionary<string, string>()), ctx, ct).ConfigureAwait(false);
    }

    private sealed class OrganisationBillingStore
    {
        public Dictionary<string, StoredBillingOrg> Organisations { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class StoredBillingOrg
    {
        public string OrganisationId { get; set; } = string.Empty;
        public string PrincipalId { get; set; } = string.Empty;
        public string BilledOrganisationId { get; set; } = string.Empty;
        public string AuthorisedPayerScope { get; set; } = string.Empty;
        public string CurrentSubscription { get; set; } = string.Empty;
        public List<string> Allocations { get; set; } = [];
        public List<OrganisationInvoiceInput> Invoices { get; set; } = [];
        public string PaymentState { get; set; } = string.Empty;
        public string EstimatedUsage { get; set; } = string.Empty;
        public string QuotedCharge { get; set; } = string.Empty;
        public string SettledPayment { get; set; } = string.Empty;
        public string FailedPayment { get; set; } = string.Empty;
        public List<StoredCreditPool> Pools { get; set; } = [];
        public List<StoredAllocation> ExistingAdmittedAllocations { get; set; } = [];
        public bool RolloverContractPermits { get; set; }
        public string RolloverSourceLot { get; set; } = string.Empty;
        public long RolloverEligibleAmount { get; set; }
        public string RolloverPolicy { get; set; } = string.Empty;
        public DateTimeOffset? RolloverExpiry { get; set; }
        public long RolloverExpiredCredits { get; set; }
        public bool RolloverCompleted { get; set; }
        public StoredBillingQuote? CurrentQuote { get; set; }
        public StoredAllocationResult LastAllocationResult { get; set; } = new();
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredCreditPool
    {
        public string PoolId { get; set; } = string.Empty;
        public string ResourceType { get; set; } = string.Empty;
        public string Period { get; set; } = string.Empty;
        public string EligibleMemberOrTeam { get; set; } = string.Empty;
        public long Allocated { get; set; }
        public long Available { get; set; }
        public long Reserved { get; set; }
        public long Consumed { get; set; }
        public long RolledOver { get; set; }
        public long Expired { get; set; }
        public DateTimeOffset ObservationTime { get; set; }
        public List<StoredUsageLedgerEntry> LedgerEntries { get; set; } = [];
    }

    private sealed class StoredUsageLedgerEntry
    {
        public string EntryId { get; set; } = string.Empty;
        public string Metric { get; set; } = string.Empty;
        public long Amount { get; set; }
        public string AttributedTo { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredAllocation
    {
        public string RecipientScope { get; set; } = string.Empty;
        public long Ceiling { get; set; }
        public long AdmittedWorkAllocation { get; set; }
    }

    private sealed class StoredAllocationResult
    {
        public bool Applied { get; set; }
        public bool Partial { get; set; }
        public bool Rejected { get; set; }
        public string? Reason { get; set; }
        public long TransferredAmount { get; set; }
        public long UpdatedAvailable { get; set; }
        public long ReservedAmount { get; set; }
        public long UpdatedRecipientCeiling { get; set; }
    }

    private sealed class StoredBillingQuote
    {
        public string QuoteId { get; set; } = string.Empty;
        public string NewSubscription { get; set; } = string.Empty;
        public string Currency { get; set; } = string.Empty;
        public string Recurrence { get; set; } = string.Empty;
        public DateTimeOffset EffectiveDate { get; set; }
        public List<StoredBillingLineItem> LineItems { get; set; } = [];
        public long TotalCents { get; set; }
        public string ChargeConsequences { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
    }

    private sealed class StoredBillingLineItem
    {
        public string Description { get; set; } = string.Empty;
        public long AmountCents { get; set; }
    }
}
