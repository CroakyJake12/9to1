using HavenOS.Apps.MiniComputer;
using NineToOne.V10.Contracts;

namespace Haven.Desktop.Views.Pages.MiniComputer;

/// <summary>Only the trusted MIP dispatcher holds this binding. It binds the
/// original actor, isolated guest, device and live session. The issuer revokes
/// it on takeover, loss of control, capability change or expiry. A historical
/// receipt or session ID is never sufficient to authorise an input.</summary>
internal interface IBlitzGuestAdmission
{
    RequestContext Context { get; }
    BlitzSessionHandle Original { get; }
    SubComputerSession Compute { get; }
    CancellationToken Revoked { get; }
    bool KeyboardEnabled { get; }
    void DemandObservation(BlitzSessionHandle current);
    // Called inside the actual Guardian dispatch. Must verify and consume the
    // exact operation, payload, actor, observation, revision and guest once.
    void ConsumeInput(BlitzSessionHandle current, TypedAction operation, GuestInput input);
}

internal abstract record GuestInput(long Frame);
internal sealed record GuestKey(long Frame, uint KeySym, bool Down) : GuestInput(Frame);
internal sealed record GuestPointer(long Frame, int X, int Y, byte Buttons) : GuestInput(Frame);

/// <summary>MIP-03 guest-only endpoint. No host desktop, application launch,
/// files, shell or clipboard channel. The dispatcher records actual I/O results.</summary>
internal sealed class BlitzGuestTarget : IAsyncDisposable
{
    private readonly IBlitzSessionService _blitz;
    private readonly ISubComputerService _computers;
    private readonly IBlitzGuestAdmission _grant;
    private readonly BlitzSessionHandle _original;
    private readonly RequestContext _context;
    private readonly SubComputerSession _compute;
    private readonly CancellationTokenSource _stop;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private GuestFramebuffer? _display;
    private long _frame;
    private int _width, _height, _closing;

    private BlitzGuestTarget(IBlitzSessionService blitz, ISubComputerService computers, IBlitzGuestAdmission grant,
        CancellationToken revoked)
    {
        _blitz = blitz;
        _computers = computers;
        _grant = grant;
        _original = grant.Original;
        _context = grant.Context;
        _compute = grant.Compute;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(grant.Revoked, revoked);
    }

    public static async Task<BlitzGuestTarget> AttachAsync(IBlitzSessionService blitz, ISubComputerService computers,
        IBlitzGuestAdmission grant, IGuestConsoleReservation reservation, CancellationToken token)
    {
        var endpoint = new BlitzGuestTarget(blitz, computers, grant, reservation.Revoked);
        var handedOff = false;
        try
        {
            var vm = reservation.Machine;
            if (!grant.Revoked.CanBeCanceled || !reservation.Revoked.CanBeCanceled ||
                grant.Original.Target.Kind != "subcomputer_vm" || vm.ProviderID != QemuKvmProvider.Identity ||
                !Guid.TryParse(grant.Original.Target.TargetId, out var vmId) || vmId != vm.VMID.Value ||
                grant.Original.Target.Revision != vm.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                !Guid.TryParse(grant.Compute.ComputerId, out var computerId) || computerId != vmId ||
                grant.Context.Scope.DeviceId != grant.Original.Target.DeviceId ||
                string.IsNullOrWhiteSpace(grant.Context.Scope.DeviceId) ||
                string.IsNullOrWhiteSpace(grant.Original.LeaseId))
                throw new UnauthorizedAccessException();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, endpoint._stop.Token);
            var session = await endpoint.CurrentAsync(linked.Token).ConfigureAwait(false);
            grant.DemandObservation(session);
            handedOff = true;
            endpoint._display = await GuestFramebuffer.ConnectAsync(reservation, linked.Token).ConfigureAwait(false);
            return endpoint;
        }
        catch
        {
            await endpoint.DisposeAsync().ConfigureAwait(false);
            if (!handedOff) await reservation.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task<BlitzSessionHandle> CurrentAsync(CancellationToken token)
    {
        if (_original != _grant.Original || _context != _grant.Context || _compute != _grant.Compute)
            throw new UnauthorizedAccessException();
        var bound = _original;
        var compute = await _computers.GetSessionAsync(_compute.SessionId, _context, token).ConfigureAwait(false);
        var session = await _blitz.InspectAsync(bound.SessionId, _context, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (session.SessionId != bound.SessionId || session.LeaseId != bound.LeaseId ||
            session.Target != bound.Target || session.Revision != bound.Revision || session.ParticipantId != bound.ParticipantId ||
            session.ThreadId != bound.ThreadId || session.EffectiveModelId != bound.EffectiveModelId ||
            session.State != "active" || session.RecordingEnabled || session.FallbackStatus is not ("native" or "none") ||
            compute.SessionId != _compute.SessionId || compute.ComputerId != _compute.ComputerId ||
            compute.OwnerPrincipalId != _context.Principal.PrincipalId || string.IsNullOrWhiteSpace(compute.ComputeLeaseId) ||
            compute.ComputeLeaseId != _compute.ComputeLeaseId || compute.State != "running" ||
            compute.ExpiresAt <= DateTimeOffset.UtcNow || compute.ReleasedAt is not null)
            throw new UnauthorizedAccessException();
        return session;
    }

    public async Task ObserveAsync(Action<long, int, int, ReadOnlyMemory<byte>> consume, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            _width = _height = 0;
            _grant.DemandObservation(await CurrentAsync(linked.Token).ConfigureAwait(false));
            byte[]? pixels = null;
            try
            {
                await _display!.ReadFrameAsync((width, height, data) =>
                {
                    _width = width;
                    _height = height;
                    pixels = data.ToArray();
                }, linked.Token, incremental: false).ConfigureAwait(false);
                _grant.DemandObservation(await CurrentAsync(linked.Token).ConfigureAwait(false));
                if (pixels is null) { _width = _height = 0; return; }
                consume(++_frame, _width, _height, pixels);
            }
            catch
            {
                _width = _height = 0;
                throw;
            }
            finally { if (pixels is not null) Array.Clear(pixels); }
        }
        finally { _gate.Release(); }
    }

    public async Task DispatchAsync(TypedAction operation, GuestInput input, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var session = await CurrentAsync(linked.Token).ConfigureAwait(false);
            if (_display is not { CanControl: true } viewer || _width == 0 || _frame == 0 || input.Frame != _frame ||
                operation.TargetRevision != session.Revision || string.IsNullOrWhiteSpace(operation.ActionId) ||
                string.IsNullOrWhiteSpace(operation.PayloadDigest) ||
                (operation.RequiresReview && string.IsNullOrWhiteSpace(operation.ApprovalRef)))
                throw new UnauthorizedAccessException();
            switch (input)
            {
                case GuestPointer p when p.X >= 0 && p.Y >= 0 && p.X < _width && p.Y < _height && p.Buttons <= 31:
                    _grant.ConsumeInput(session, operation, p);
                    await viewer.PointerAsync(p.X, p.Y, p.Buttons, linked.Token).ConfigureAwait(false);
                    break;
                case GuestKey k when _grant.KeyboardEnabled && k.KeySym != 0:
                    _grant.ConsumeInput(session, operation, k);
                    await viewer.KeyAsync(k.KeySym, k.Down, linked.Token).ConfigureAwait(false);
                    break;
                default: throw new UnauthorizedAccessException();
            }
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0) return;
        _stop.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try { if (_display is not null) await _display.DisposeAsync().ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }
}
