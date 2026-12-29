using System.Diagnostics;
using Haven.Application;

namespace HavenOS.Files.NativeHost;

public sealed partial class FilesNativeBrowserService
{
    private static readonly TimeSpan HavenCutLifetime = TimeSpan.FromMinutes(15);
    private readonly object _havenCutGate = new();
    private HavenCutIntent? _havenCut;
    private HavenMoveReservation? _havenMove;
    private long _havenCutRequestVersion;

    // An observer learns only that presentation may need refreshing. No item, actor,
    // grant, path or commit authority is sent to another view in this notification.
    public event Action? HavenCutChanged;

    /// <summary>An opaque, ephemeral cut observation issued by this actual Files owner.
    /// It is not a file read, write or execution capability and cannot be deserialized.</summary>
    public sealed class HavenCutIntent
    {
        internal readonly FilesNativeBrowserService Issuer;
        internal readonly FilesNativeBrowserPage Source;
        internal readonly HostedItemMetadata Row;
        internal readonly AuthenticatedResourceActor Actor;
        internal readonly NativeFilesWorkspace Workspace;
        internal readonly string SourceSession;
        internal readonly CancellationToken SourceLifetime;
        internal readonly Func<bool> SourceAlive;
        internal readonly Func<CancellationToken, ValueTask<bool>> SourceCurrent;
        internal readonly Guid Generation = Guid.NewGuid();
        internal readonly long RequestVersion;
        internal readonly long Created = Stopwatch.GetTimestamp();
        internal int Published;
        internal int SourceRetired;
        internal int Committed;

        internal HavenCutIntent(FilesNativeBrowserService issuer, FilesNativeBrowserPage source, HostedItemMetadata row,
            AuthenticatedResourceActor actor, NativeFilesWorkspace workspace, string sourceSession,
            CancellationToken sourceLifetime, Func<bool> sourceAlive, Func<CancellationToken, ValueTask<bool>> sourceCurrent,
            long requestVersion)
        {
            Issuer = issuer; Source = source; Row = row; Actor = actor; Workspace = workspace;
            RequestVersion = requestVersion;
            SourceSession = sourceSession; SourceLifetime = sourceLifetime; SourceAlive = sourceAlive; SourceCurrent = sourceCurrent;
            ExpiresAt = DateTimeOffset.UtcNow + HavenCutLifetime;
        }

        public string Name => Row.Name;
        public DateTimeOffset ExpiresAt { get; }
        public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAt || Stopwatch.GetElapsedTime(Created) >= HavenCutLifetime;
        internal bool IsSourceLive() => Volatile.Read(ref SourceRetired) == 0 &&
            !SourceLifetime.IsCancellationRequested && SourceAlive();
    }

    internal sealed class HavenMoveReservation(HavenCutIntent intent, FilesNativeBrowserPage destination,
        string destinationSession, CancellationToken destinationLifetime, Func<bool> destinationAlive)
    {
        internal readonly HavenCutIntent Intent = intent;
        internal readonly FilesNativeBrowserPage Destination = destination;
        internal readonly string DestinationSession = destinationSession;
        internal readonly CancellationToken DestinationLifetime = destinationLifetime;
        internal readonly Func<bool> DestinationAlive = destinationAlive;
        internal PreparedMutation? Prepared;
        internal Func<CancellationToken, ValueTask<bool>>? DestinationCurrent;
        // An outcome whose provider publication cannot be determined is never retryable.
        internal bool Uncertain;
    }

    public sealed record HavenCutMovePreparation(PreparedMutation? Mutation, string? Refusal);

    private bool SameHavenScope(HavenCutIntent intent, FilesNativeBrowserPage page, AuthenticatedResourceActor actor)
        => ReferenceEquals(intent.Issuer, this) && intent.Actor == actor && intent.Source.StoreID == page.StoreID &&
            _originalPages.TryGetValue(page, out var issued) && issued.Actor == actor &&
            issued.Workspace.Configuration.StoreId == page.StoreID &&
            ReferenceEquals(issued.Workspace.Provider, intent.Workspace.Provider);

    private void NotifyHavenCutChanged()
    {
        // Notifications cannot change a completed provider observation or execute a move.
        // Each native observer posts back to its own guarded dispatcher and retains its own faults.
        var handlers = HavenCutChanged;
        if (handlers is null) return;
        foreach (Action handler in handlers.GetInvocationList())
            try { handler(); }
            catch (Exception error) { Trace.TraceError("Files cut presentation notification failed: {0}", error); }
    }

    public bool CanCaptureHavenCut(FilesNativeBrowserPage page, HostedItemMetadata row, AuthenticatedResourceActor actor)
    {
        if (!CanMoveNativeSelection(page, row) || !_originalPages.TryGetValue(page, out var issued) || issued.Actor != actor)
            return false;
        lock (_havenCutGate)
            return _havenMove is null && (_havenCut is null || SameHavenScope(_havenCut, page, actor));
    }

    // Capture is an observation only, including a real owner recheck. The caller
    // publishes this opaque candidate only after its exact selected row is still current.
    public async Task<HavenCutIntent?> CaptureHavenCutAsync(FilesNativeBrowserPage page, HostedItemMetadata row,
        AuthenticatedResourceActor actor, string session, CancellationToken sourceLifetime,
        Func<bool> sourceAlive, CancellationToken token)
    {
        if (!sourceLifetime.CanBeCanceled || string.IsNullOrWhiteSpace(session) || session.Length > 256)
            throw new ArgumentException("Retain the actual original Files view lifetime.");
        ArgumentNullException.ThrowIfNull(sourceAlive);
        if (sourceLifetime.IsCancellationRequested || !sourceAlive() || !CanCaptureHavenCut(page, row, actor))
            return null;
        long request;
        lock (_havenCutGate)
        {
            if (_havenMove is not null || (_havenCut is { } currentCut && !SameHavenScope(currentCut, page, actor)))
                return null;
            request = ++_havenCutRequestVersion;
        }
        if (!await IsListingCurrentAsync(page, actor, token).ConfigureAwait(false)) return null;
        if (!_originalPages.TryGetValue(page, out var original) || original.Actor != actor ||
            !CanMoveNativeSelection(page, row)) return null;
        var current = await CaptureOriginalPageReadCheckAsync(page, actor, sourceAlive, token).ConfigureAwait(false);
        if (sourceLifetime.IsCancellationRequested || !sourceAlive() || !await current(token).ConfigureAwait(false)) return null;
        token.ThrowIfCancellationRequested();
        return new(this, page, row, actor, original.Workspace, session, sourceLifetime, sourceAlive, current, request);
    }

    public bool PublishHavenCut(HavenCutIntent candidate)
    {
        if (!ReferenceEquals(candidate.Issuer, this) || !candidate.IsSourceLive() || candidate.IsExpired) return false;
        lock (_havenCutGate)
        {
            if (_havenMove is not null || candidate.RequestVersion != _havenCutRequestVersion ||
                (_havenCut is { } existing && !SameHavenScope(existing, candidate.Source, candidate.Actor)) ||
                candidate.SourceLifetime.IsCancellationRequested || Volatile.Read(ref candidate.SourceRetired) != 0 ||
                Interlocked.Exchange(ref candidate.Published, 1) != 0) return false;
            _havenCut = candidate;
        }
        // A concurrent original view retirement is not a new source grant.
        if (!candidate.IsSourceLive())
        {
            RetireHavenCutView(candidate.SourceSession, candidate.Actor, candidate.SourceLifetime);
            return false;
        }
        NotifyHavenCutChanged();
        return true;
    }

    public HavenCutIntent? ObserveHavenCut(FilesNativeBrowserPage page, AuthenticatedResourceActor actor)
    {
        HavenCutIntent? cut;
        lock (_havenCutGate) cut = _havenCut;
        if (cut is null || !SameHavenScope(cut, page, actor)) return null;
        // Never show a previous actor's/source's stale metadata after its original view retires.
        if (!cut.IsSourceLive()) return null;
        lock (_havenCutGate) return ReferenceEquals(_havenCut, cut) ? cut : null;
    }

    // The actual source may have navigated away (including a different provider
    // pane). Only its exact native session and actor can observe its expiry clock.
    public HavenCutIntent? ObserveHavenCutSource(string session, AuthenticatedResourceActor actor,
        CancellationToken sourceLifetime)
    {
        lock (_havenCutGate)
            return _havenCut is { } cut && cut.Actor == actor && cut.SourceSession == session &&
                cut.SourceLifetime == sourceLifetime ? cut : null;
    }

    public bool HasHavenCutSource(string session, AuthenticatedResourceActor actor, CancellationToken sourceLifetime) =>
        ObserveHavenCutSource(session, actor, sourceLifetime) is not null;

    public bool CanClearHavenCut(HavenCutIntent cut, FilesNativeBrowserPage page, AuthenticatedResourceActor actor)
    {
        if (!SameHavenScope(cut, page, actor)) return false;
        lock (_havenCutGate) return ReferenceEquals(_havenCut, cut) && _havenMove is null;
    }

    public bool ClearHavenCut(HavenCutIntent cut, FilesNativeBrowserPage page, AuthenticatedResourceActor actor)
    {
        if (!SameHavenScope(cut, page, actor)) return false;
        lock (_havenCutGate)
        {
            if (!ReferenceEquals(_havenCut, cut) || _havenMove is not null) return false;
            _havenCut = null;
            ++_havenCutRequestVersion;
        }
        NotifyHavenCutChanged();
        return true;
    }

    public void ExpireHavenCut(HavenCutIntent cut)
    {
        if (!ReferenceEquals(cut.Issuer, this) || !cut.IsExpired) return;
        lock (_havenCutGate)
        {
            if (!ReferenceEquals(_havenCut, cut) || _havenMove is not null) return;
            _havenCut = null;
            ++_havenCutRequestVersion;
        }
        NotifyHavenCutChanged();
    }

    // Closing a source revokes its future use immediately. An executing reservation
    // remains owned until its exact operation settles; never admit a second move.
    public void RetireHavenCutView(string session, AuthenticatedResourceActor actor, CancellationToken sourceLifetime)
    {
        lock (_havenCutGate)
        {
            if (_havenCut is not { } cut || cut.Actor != actor || cut.SourceSession != session ||
                cut.SourceLifetime != sourceLifetime) return;
            Volatile.Write(ref cut.SourceRetired, 1);
            ++_havenCutRequestVersion;
            if (_havenMove is null) _havenCut = null;
        }
        NotifyHavenCutChanged();
    }

    // Presentation-only notice for the exact original source view's still-held
    // listing. It neither removes metadata locally nor refreshes an unrelated view.
    public bool HasCommittedHavenCutFromPage(HavenCutIntent cut, FilesNativeBrowserPage page,
        AuthenticatedResourceActor actor, string sourceSession, CancellationToken sourceLifetime)
        => Volatile.Read(ref cut.Committed) != 0 && cut.SourceSession == sourceSession &&
            cut.SourceLifetime == sourceLifetime && SameHavenScope(cut, page, actor) &&
            cut.Source.ParentID == page.ParentID && cut.Source.StoreRevision == page.StoreRevision;

    public bool CanPasteHavenCut(HavenCutIntent cut, FilesNativeBrowserPage destination, AuthenticatedResourceActor actor)
    {
        if (!SameHavenScope(cut, destination, actor) || cut.IsExpired || !cut.IsSourceLive() ||
            !CanPrepareNativeMove(cut.Source, cut.Row, destination)) return false;
        lock (_havenCutGate) return ReferenceEquals(_havenCut, cut) && _havenMove is null;
    }

    public string DescribeHavenCut(HavenCutIntent cut, FilesNativeBrowserPage page, AuthenticatedResourceActor actor)
    {
        if (!SameHavenScope(cut, page, actor) || !cut.IsSourceLive()) return "";
        lock (_havenCutGate)
        {
            if (!ReferenceEquals(_havenCut, cut)) return "";
            if (_havenMove is { } move)
                return move.Uncertain ? "The original move outcome is unresolved. Inspect its Home record before further work."
                    : $"Reviewing the move of ‘{cut.Name}’. Finish or cancel the original review.";
        }
        if (cut.IsExpired) return "Cut expired. Select and cut the item again.";
        if (cut.Source.StoreRevision != page.StoreRevision) return "Files changed. Select and cut the original item again.";
        return CanPrepareNativeMove(cut.Source, cut.Row, page)
            ? $"Move ‘{cut.Name}’ here?" : $"‘{cut.Name}’ cut. Choose another folder.";
    }

    private bool HavenReservationAlive(HavenMoveReservation reservation)
    {
        var cut = reservation.Intent;
        if (cut.IsExpired || !cut.IsSourceLive() || reservation.DestinationLifetime.IsCancellationRequested ||
            !reservation.DestinationAlive()) return false;
        lock (_havenCutGate)
            return ReferenceEquals(_havenCut, cut) && ReferenceEquals(_havenMove, reservation) && !reservation.Uncertain;
    }

    public async Task<HavenCutMovePreparation> PrepareHavenCutMoveAsync(HavenCutIntent cut,
        FilesNativeBrowserPage destination, AuthenticatedResourceActor actor, string destinationSession,
        CancellationToken destinationLifetime, Func<bool> destinationAlive, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(destinationAlive);
        if (!destinationLifetime.CanBeCanceled || string.IsNullOrWhiteSpace(destinationSession) || destinationSession.Length > 256)
            throw new ArgumentException("Retain the actual original Files destination lifetime.");
        if (!CanPasteHavenCut(cut, destination, actor) || destinationLifetime.IsCancellationRequested || !destinationAlive())
            return new(null, "The original cut or destination changed. Choose the current Files item again.");
        var reservation = new HavenMoveReservation(cut, destination, destinationSession, destinationLifetime, destinationAlive);
        lock (_havenCutGate)
        {
            if (_havenMove is not null || !ReferenceEquals(_havenCut, cut))
                return new(null, "Another move is already being reviewed. Inspect the original review.");
            _havenMove = reservation;
            ++_havenCutRequestVersion; // No pending older capture may replace this reserved cut.
        }
        NotifyHavenCutChanged();
        PreparedMutation? prepared = null;
        try
        {
            if (!HavenReservationAlive(reservation) || !await cut.SourceCurrent(token).ConfigureAwait(false) ||
                !await IsListingCurrentAsync(cut.Source, actor, token).ConfigureAwait(false) ||
                !await IsListingCurrentAsync(destination, actor, token).ConfigureAwait(false))
            {
                ReleaseHavenReservation(reservation, committed: false, uncertain: false);
                return new(null, "Files changed. Select and cut the original item again.");
            }
            var destinationCurrent = await CaptureOriginalPageReadCheckAsync(destination, actor, destinationAlive, token).ConfigureAwait(false);
            if (!HavenReservationAlive(reservation) || !await destinationCurrent(token).ConfigureAwait(false))
            {
                ReleaseHavenReservation(reservation, committed: false, uncertain: false);
                return new(null, "The original Files destination changed.");
            }
            // The existing native move owner still performs the same actual two-page
            // authorization, parent revision/ancestry checks, Home review and commit.
            reservation.DestinationCurrent = destinationCurrent;
            prepared = await PrepareNativeMoveAsync(cut.Source, cut.Row, destination, actor,
                () => HavenReservationAlive(reservation), destinationSession, token).ConfigureAwait(false);
            if (!HavenReservationAlive(reservation) || !await cut.SourceCurrent(token).ConfigureAwait(false) ||
                !await destinationCurrent(token).ConfigureAwait(false))
            {
                RetireNativeMutationReview(prepared);
                ReleaseHavenReservation(reservation, committed: false, uncertain: false);
                return new(null, "The original move changed before execution. No move was admitted.");
            }
            prepared.HavenCutMove = reservation;
            lock (_havenCutGate) reservation.Prepared = prepared;
            return new(prepared, null);
        }
        catch
        {
            // Preparation never begins execution. Retire the exact unclaimed
            // request if it was issued; preserve any actual admission fault.
            try { if (prepared is not null) RetireNativeMutationReview(prepared); }
            finally { ReleaseHavenReservation(reservation, committed: false, uncertain: false); }
            throw;
        }
    }

    public bool IsHavenCutMoveCurrent(PreparedMutation mutation, string destinationSession,
        CancellationToken destinationLifetime)
    {
        DemandNativeMutation(mutation);
        return mutation.HavenCutMove is { } reservation &&
            reservation.DestinationSession == destinationSession && reservation.DestinationLifetime == destinationLifetime &&
            ReferenceEquals(reservation.Prepared, mutation) &&
            HavenReservationAlive(reservation);
    }

    public bool IsHavenCutMove(PreparedMutation mutation) =>
        ReferenceEquals(mutation.Issuer, this) && mutation.HavenCutMove is not null;

    // Destination close after the actual view ledger drained can retire only its
    // own unclaimed review. A claimed/uncertain operation retains the existing owner.
    public void RetireHavenMoveAfterClose(PreparedMutation mutation, string session, CancellationToken destinationLifetime)
    {
        DemandNativeMutation(mutation);
        if (mutation.HavenCutMove is not { } reservation || reservation.DestinationSession != session ||
            reservation.DestinationLifetime != destinationLifetime) return;
        lock (mutation.Gate)
            if (mutation.Capability is not null || mutation.ActualApply is { IsCompleted: false } || mutation.Retired) return;
        RetireNativeMutationReview(mutation);
    }

    private void ReleaseHavenReservation(HavenMoveReservation reservation, bool committed, bool uncertain)
    {
        var intent = reservation.Intent;
        // Do not invoke view lifetime callbacks while holding the shared service gate.
        var discard = committed || intent.IsExpired || !intent.IsSourceLive();
        lock (_havenCutGate)
        {
            if (!ReferenceEquals(_havenMove, reservation) || _havenCut is not { } current ||
                !ReferenceEquals(current, intent) || current.Generation != intent.Generation) return;
            ++_havenCutRequestVersion;
            if (uncertain) reservation.Uncertain = true;
            else
            {
                _havenMove = null;
                if (committed) Volatile.Write(ref intent.Committed, 1);
                if (discard || intent.SourceLifetime.IsCancellationRequested ||
                    Volatile.Read(ref intent.SourceRetired) != 0) _havenCut = null;
            }
        }
        NotifyHavenCutChanged();
    }

    private async Task<FilesNativeBrowserMutationOutcome> ApplyHavenMoveAndSettleAsync(Task start,
        PreparedMutation original, CancellationToken token)
    {
        var reservation = original.HavenCutMove ?? throw new InvalidOperationException("Retain the original cut review.");
        FilesNativeBrowserMutationOutcome? outcome = null;
        try
        {
            await start.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // This is an explicit no-effect observation before the original Home
            // owner begins a capability. Genuine exceptions and later fences still
            // retain their actual faults; this is not a catch/retry around execution.
            if (!HavenReservationAlive(reservation) ||
                !await reservation.Intent.SourceCurrent(token).ConfigureAwait(false) ||
                reservation.DestinationCurrent is not { } current ||
                !await current(token).ConfigureAwait(false) ||
                !await IsListingCurrentAsync(reservation.Intent.Source, original.Actor, token).ConfigureAwait(false) ||
                !await IsListingCurrentAsync(reservation.Destination, original.Actor, token).ConfigureAwait(false) ||
                !HavenReservationAlive(reservation))
            {
                outcome = new(null, false, false, "The original cut or destination changed. No move was admitted.")
                    { RefusedBeforeAdmission = true };
                return outcome;
            }
            outcome = await ApplyAfterPublicationAsync(start, original, token).ConfigureAwait(false);
            return outcome;
        }
        finally
        {
            if (outcome?.AwaitingHomeReview != true)
            {
                // The original provider receipt is captured before cleanup and Home
                // terminal audit. Only an exact committed Move consumes this intent.
                var observed = ReadObservedOperation(original);
                var committed = observed is { IsSuccess: true, Value: { State: FilesOperationState.Committed } returned } &&
                    returned.Id == original.OriginalOperation.Id && returned.Operation == "Move" &&
                    returned.ActorId == original.Actor.ActorId && returned.ResultRevisionId is not null &&
                    returned.ItemId == reservation.Intent.Row.Id &&
                    returned.BaseRevisionId == reservation.Intent.Row.CurrentRevisionId &&
                    returned.SourceParentId == reservation.Intent.Row.ParentId &&
                    returned.DestinationParentId?.Value == reservation.Destination.ParentID;
                bool capabilityAcquired;
                lock (original.Gate) capabilityAcquired = original.Capability is not null;
                // A structured failure is a known no-effect provider return. A
                // missing or contradictory receipt after acquisition stays quarantined.
                var uncertain = !committed && (observed is { IsSuccess: true } ||
                    observed is null && capabilityAcquired);
                ReleaseHavenReservation(reservation, committed, uncertain);
            }
        }
    }
}
