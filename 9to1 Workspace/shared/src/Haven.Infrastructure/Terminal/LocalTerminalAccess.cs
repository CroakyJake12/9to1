using Haven.Application;

namespace Haven.Infrastructure.Terminal;

/// <summary>Host composition supplies the revocable direct-input authority and the
/// working-directory decision. No grant is inferred from an app route or file path.</summary>
public sealed class LocalTerminalAccess : ITerminalDesktopAccess
{
    private readonly PtyTerminalSessionFactory _factory;
    private readonly Func<bool> _direct;
    private readonly Func<TerminalSessionStartRequest, CancellationToken, Task<bool>> _authorize;

    public LocalTerminalAccess(TerminalEnvironmentDescriptor environment,
        IReadOnlyList<TerminalShellProfile> approvedProfiles,
        string? preferredProfileId, string terminalFontFamily,
        CancellationToken revocation, Func<bool> direct,
        Func<TerminalSessionStartRequest, CancellationToken, Task<bool>> authorize, IPlatformShellService? clipboard = null)
    {
        if (!revocation.CanBeCanceled || environment.Kind != TerminalEnvironmentKind.LocalHost ||
            environment.State != TerminalEnvironmentConnectionState.Ready || environment.IsElevated)
            throw new ArgumentException("A revocable standard local terminal is required.");
        Revocation = revocation;
        EnvironmentId = environment.Id;
        PreferredProfileId = preferredProfileId;
        TerminalFontFamily = terminalFontFamily;
        Clipboard = clipboard;
        _direct = direct;
        _authorize = authorize;
        var adapter = new DesktopLinuxPtyFactory();
        var profiles = approvedProfiles.Where(p => adapter.IsSupported &&
            p.ProviderId == environment.ProviderId && p.State == TerminalEnvironmentConnectionState.Ready &&
            Path.IsPathFullyQualified(p.Executable) && File.Exists(p.Executable))
            .Select(p => p with { Arguments = Array.AsReadOnly(p.Arguments.ToArray()) }).ToArray();
        Profiles = Array.AsReadOnly(profiles);
        _factory = new PtyTerminalSessionFactory(environment, adapter, Profiles);
    }

    public CancellationToken Revocation { get; }
    public TerminalEnvironmentId EnvironmentId { get; }
    public bool HasDirectUserControl => !Revocation.IsCancellationRequested && _direct();
    public IPlatformShellService? Clipboard { get; }
    public string? PreferredProfileId { get; }
    public string TerminalFontFamily { get; }
    public IReadOnlyList<TerminalShellProfile> Profiles { get; }

    public async Task<ITerminalInteractiveSession> OpenAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Revocation, cancellationToken);
        stop.Token.ThrowIfCancellationRequested();
        if (!HasDirectUserControl || request.EnvironmentId != EnvironmentId ||
            !Path.IsPathFullyQualified(request.WorkingDirectory) || !Profiles.Any(p => p.Id == request.ShellProfileId) ||
            !await _authorize(request, stop.Token) || !HasDirectUserControl)
            throw new UnauthorizedAccessException();
        var session = await _factory.CreateAsync(request, stop.Token);
        if (HasDirectUserControl && !stop.IsCancellationRequested) return session;
        await session.DisposeAsync();
        throw new OperationCanceledException();
    }
}
