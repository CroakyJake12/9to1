using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Dev;

/// <summary>Identifies one open editor buffer. This is not an execution grant.</summary>
public sealed record DeveloperToolTarget(DeveloperProjectReference Project, string RelativePath, Guid BufferId, long Revision);

/// <summary>
/// Supplied by the original Build host. Availability is a local capability observation only.
/// Acquisition must resolve the original registered file, request normal Home/process admission,
/// bind project, revision and session lifetime, and return a fresh revocable lease. No tool
/// definition, command, root, credentials or permission decision is supplied by the editor.
/// </summary>
public interface IDeveloperToolOwner
{
    bool HasLanguageServer(DeveloperToolTarget target);
    bool HasDebugAdapter(DeveloperToolTarget target);
    Task<IDeveloperLanguageLease> OpenLanguageAsync(DeveloperToolTarget target, CancellationToken token);
    Task<IDeveloperDebugLease> OpenDebuggerAsync(DeveloperToolTarget target, CancellationToken token);
}

public interface IDeveloperLanguageLease : IAsyncDisposable
{
    CancellationToken Revocation { get; }
    DeveloperToolTarget Target { get; }
    string DocumentUri { get; }
    string WorkspaceRoot { get; }
    string LanguageId { get; }
    ILanguageServerClient Client { get; }
    bool SupportsHover { get; }
    Task<string?> HoverAsync(CodePosition position, CancellationToken token);
}

/// <summary>One dedicated adapter after authenticated launch, initialization and configuration.
/// SourcePath is the owner's validated adapter path for Target. The owner exclusively delegates
/// line breakpoints for this file. Dispose joins the adapter and its original process custody.</summary>
public interface IDeveloperDebugLease : IAsyncDisposable
{
    DeveloperToolTarget Target { get; }
    CancellationToken Revocation { get; }
    string SourcePath { get; }
    Stream Requests { get; }
    Stream Responses { get; }
}
