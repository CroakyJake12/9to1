using Haven.Browser;
using Haven.Core;

namespace HavenOS.Apps.Browse;

/// <summary>Requested presentation identity. These values never authenticate a caller.</summary>
public sealed record BrowseAppContentRequest(Guid TabId, AppContentAddress Address,
    string ProfileId, BrowserTabPrivacy Privacy)
{
    /// <summary>Optional navigation metadata only, subject to the original owner's fresh admission.</summary>
    public BoardPageRestoreHint? BoardPageRestoreHint { get; init; }
}

/// <summary>Neutral presentation-only failure for an exact original Home saved Board request.
/// The exception carries no resolved item metadata, content, permission or navigation capability.</summary>
internal sealed class BrowseSavedBoardLinkUnavailable(BrowseAppContentRequest request)
    : InvalidOperationException("This saved Board link cannot be opened.")
{
    internal BrowseAppContentRequest Request { get; } = request;
}

/// <summary>Thread-neutral immutable observation from the exact current Board owner, never a
/// new document read/write or an authority grant. Other native owners do not supply a hint.</summary>
public interface IBrowseBoardPageRestoreSource
{
    BoardPageRestoreHint? BoardPageRestoreHint { get; }
}

/// <summary>
/// The composition owner closes over the genuine shared services and authenticated
/// actor. It synchronously creates an unstarted per-tab owner so acquired work cannot
/// escape if initialization fails. Generic cui:// content uses a separate sandboxed owner.
/// </summary>
public interface IBrowseAppContentFactory
{
    /// <summary>Pure address-bar preflight. No session or permission is acquired.
    /// Factories without a static catalogue still decide at session creation.</summary>
    bool HasNativeBinding(string authority) => true;
    /// <summary>The public name of a registered app, for presentation only.</summary>
    string? RegisteredTitle(string authority) => null;
    /// <summary>Pure preflight of a typed destination in its selected tab. The
    /// current registration must still be checked again when opening.</summary>
    bool RecognizesTypedRequest(BrowseAppContentRequest request) => HasNativeBinding(request.Address.Authority);
    /// <summary>Whether an existing app requires a profile opt-in before a new visit.</summary>
    bool PreviewRequired(string authority) => false;
    IBrowseAppContentSession CreateSession(BrowseAppContentRequest request);
}

/// <summary>
/// Composition-issued proof that the trusted native app-content registry holds no
/// binding for the exact request this chrome minted for one admission. The registry
/// creates it at its binding lookup, strictly before any session, owner, view or
/// subscription exists, so the chrome can treat that one admission as having nothing
/// to retire: the action stays failed and inspectable and only the retirement
/// obligation is withdrawn.
/// The constructor is internal to the composition boundary, so an ordinary factory
/// cannot claim this proof after acquiring effects, and a refusal naming a different
/// request never matches. Every other fault, including a factory that throws after
/// taking an effect, a wrapper that reuses a genuine refusal, an unwitnessed refusal
/// and any mixed fault graph, stays a conservative retirement failure.
/// </summary>
public abstract class BrowseNativeAdmissionRefusal : NotSupportedException
{
    internal BrowseNativeAdmissionRefusal(BrowseAppContentRequest request, IBrowseAppContentFactory issuingFactory)
        : base("This app does not have a registered native surface in the current host.")
    {
        Request = request ?? throw new ArgumentNullException(nameof(request));
        IssuingFactory = issuingFactory ?? throw new ArgumentNullException(nameof(issuingFactory));
    }

    /// <summary>The exact chrome-minted request this refusal answers. Provenance is
    /// per admission, so a captured refusal cannot bless a later or unrelated action.</summary>
    public BrowseAppContentRequest Request { get; }

    /// <summary>The factory instance that issued the proof.</summary>
    public IBrowseAppContentFactory IssuingFactory { get; }
}

/// <summary>Explicit composition for Browse-owned Home and New Tab content only.
/// Invocation is thread-neutral; native owners marshal actual UI operations asynchronously.
/// This contract does not admit native-app or generic CUI namespaces.</summary>
public interface IBrowseInternalContentFactory
{
    /// <summary>Recognizes a composed nested Home or New Tab route before Browse admits a
    /// transition. This pure route check does not authorize a request or acquire an owner.</summary>
    bool RecognizesNestedCanvas(AppContentAddress address) => false;

    IBrowseAppContentSession CreateSession(BrowseAppContentRequest request);
}

/// <summary>A navigation request from an existing content owner. The host retains
/// execution separately from the originating CUI action so retirement cannot join itself.</summary>
public sealed record BrowseNavigationIntent(Guid SourceTabId, AppContentAddress Address, bool OpenInNewTab)
{
    /// <summary>Transient, plain-text context only; never a command or artifact authority.</summary>
    public BrowseNavigationBrief? Brief { get; init; }
    /// <summary>Transient witness from the real Stacks handoff that an exact new read
    /// is still waiting for its destination. It permits retrying an expired view, not
    /// opening any file; the original destination factory still claims and checks it.</summary>
    public Func<bool>? HasPendingOriginalStacksRead { get; init; }
}

public sealed record BrowseNavigationBrief(Guid ConversationId, string Text);

/// <summary>The original conversation owner can restore its own existing presentation.
/// A recreated tab or a new brief cannot impersonate the captured source.</summary>
public interface IBrowseNavigationBriefSource
{
    bool CanRestoreNavigationBrief(Guid conversationId);
    Task<bool> RestoreNavigationBriefAsync(Guid conversationId, CancellationToken cancellationToken);
}

/// <summary>
/// A borrowed-service native app presentation, shared by embedded and standalone
/// entry points. Closing a presentation does not dispose Home Core/shared services.
/// </summary>
public interface IBrowseAppContentSession
{
    AppContentAddress Address { get; }
    /// <summary>Owners with an ephemeral selection can decline a bookmark.</summary>
    bool CanSaveLocation => true;
    string Title { get; }
    string IconKey { get; }
    event EventHandler? StateChanged;
    bool IsPublicationCurrent { get; }
    bool CanRetireOriginalView { get; }
    Task? OriginalInitialization { get; }
    Task? OriginalClose { get; }

    /// <summary>Returns the same retained original initialization task on repeated calls.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves unsaved work/task ownership before retirement. False leaves the owner,
    /// commands and view alive. The exact returned task is retained by the tab owner.
    /// </summary>
    Task<bool> TryPrepareToCloseAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Withdraws admission and drains the actual owner; repeated calls return the same
    /// retained original task. A fault must not detach or replace a still-live view.
    /// </summary>
    Task CloseAndDrainAsync();
}

/// <summary>A Stacks route lost its original admission; neither a saved tab nor its address grants a new one.</summary>
public sealed class BrowseStacksRouteReopenRequired(bool isSourceFile) : UnauthorizedAccessException(
    isSourceFile ? "Reopen this file from Stacks." : "Reopen this Stacks project from Files.")
{
    public bool IsSourceFile { get; } = isSourceFile;
}

/// <summary>Optional plain-language empty state from the actual registered app owner.</summary>
public interface IBrowseAppUnavailableStatus
{
    string? UnavailableStatus { get; }
}

/// <summary>Exact live Stacks file owner, never an address- or status-based inference.</summary>
public interface IBrowseOriginalStacksFilePublication
{
    bool IsOriginalStacksReadRevoked { get; }
}

/// <summary>Optional reversible preparation. Capability is not authorization. Legacy
/// bool participants remain supported without claiming a frozen edit boundary.</summary>
public interface IBrowseAppContentClosePreparationParticipant
{
    bool SupportsReversibleClosePreparation { get; }
    /// <summary>The actual originating command and loader actions must settle before
    /// this task yields a preparation. Null is an ordinary veto. The external caller
    /// owns abort on every path that does not accept irreversible retirement.</summary>
    Task<IBrowseAppContentClosePreparation?> PrepareCloseAsync(CancellationToken cancellationToken = default);
}

public interface IBrowseAppContentClosePreparation
{
    IBrowseAppContentSession Session { get; }
    /// <summary>Checks the actual edit fence from any caller thread. UI-affine owners marshal
    /// before taking their own gates. Callers must release topology gates before observing.</summary>
    bool IsCurrent { get; }
    /// <summary>Idempotent retained restoration task; never reverses an accepted close.</summary>
    Task AbortAsync();
    /// <summary>Synchronously validates the private preparation and seals mutation
    /// admission before returning the SAME Session.OriginalClose task. Stale/foreign/
    /// aborted preparations refuse before caching any irreversible close.</summary>
    Task BeginClose();
}
