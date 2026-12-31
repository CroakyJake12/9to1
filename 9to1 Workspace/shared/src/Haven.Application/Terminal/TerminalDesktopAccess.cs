namespace Haven.Application;

/// <summary>Profile-scoped capability issued by the local host. Never supplied to
/// agent tools or restored from tab metadata. A profile change, permission change
/// or loss of local control must revoke the token.</summary>
public interface ITerminalDesktopAccess
{
    CancellationToken Revocation { get; }
    bool HasDirectUserControl { get; }
    // Only set when an authorised, functioning shared clipboard is available.
    IPlatformShellService? Clipboard { get; }
    string? PreferredProfileId { get; }
    string TerminalFontFamily { get; }
    TerminalEnvironmentId EnvironmentId { get; }
    IReadOnlyList<TerminalShellProfile> Profiles { get; }
    Task<ITerminalInteractiveSession> OpenAsync(TerminalSessionStartRequest request, CancellationToken cancellationToken);
}
