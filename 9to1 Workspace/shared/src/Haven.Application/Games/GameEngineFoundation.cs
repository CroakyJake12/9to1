namespace Haven.Application.Games;

/// <summary>Engine identity for Games. Unreal Engine 6 is the new-work target
/// (GAMES-UE6-01); Godot remains an explicitly named compatibility engine.
/// An enum is an identity only: availability is always discovered, never
/// inferred from this value or from a specification.</summary>
public enum GameEngineKind
{
    GodotLegacy,
    Unreal
}

/// <summary>What the machine actually has for the pinned UE6 source tree. This is
/// an observation of the checkout, never a build or platform-readiness claim.</summary>
public enum Ue6EngineState
{
    Missing,
    SourceOnly,
    EditorAvailable,
    Incompatible
}

/// <summary>The qualified facts about one UE6 source checkout. An editor is only
/// <see cref="Ue6EngineState.EditorAvailable"/> when the source is at the
/// recorded pin, the engine reports major version 6 and an executable editor
/// binary exists for the requested target. Toolchain, dependencies and a revision
/// that cannot be read remain explicit facts.</summary>
public sealed record Ue6EngineQualification(
    Ue6EngineState State,
    string? Root,
    string? PinnedRevision,
    string? ActualRevision,
    string? EngineVersion,
    bool SourcePresent,
    bool EditorPresent,
    bool ToolchainPresent,
    bool DependenciesPresent,
    string? EditorPath,
    string Detail)
{
    public bool EditorAvailable => State == Ue6EngineState.EditorAvailable;
    public bool SourcePinned => SourcePresent && GameEngineFoundation.IsQualifiedRevision(ActualRevision);
    public string? UnavailableReason => EditorAvailable ? null : Detail;
}

/// <summary>The machine fact source behind the UE6 entry in the engine catalog.
/// The application layer asks; the infrastructure layer reads the file system and
/// never launches an engine or a compiler from discovery.</summary>
public interface IUe6EngineProbe
{
    Ue6EngineQualification Qualify();
}

/// <summary>What is reported when no UE6 source root has been configured.
/// This is the truthful state on a machine that has never been pointed at the
/// 9to1 UE6 checkout; it is not a statement that UE6 lacks the capability.</summary>
public sealed class UnconfiguredUe6EngineProbe : IUe6EngineProbe
{
    public const string SourceEnvironmentVariable = "NINE_TO_ONE_UE6_ROOT";

    public Ue6EngineQualification Qualify() => new(
        Ue6EngineState.Missing,
        null,
        GameEngineFoundation.PinnedUe6Revision,
        null,
        null,
        false,
        false,
        false,
        false,
        null,
        "No Unreal Engine 6 source root is configured. Set " + SourceEnvironmentVariable +
        " to the pinned 9to1 UE6 checkout to inspect it. No qualified UE6 editor, Verse compiler or Play session is available in this build.");
}

/// <summary>The exact upstream facts this build was qualified against. The
/// revision is data, not evidence that the engine has been built or run here.</summary>
public static class GameEngineFoundation
{
    public const string PinnedUe6Repository = "https://github.com/UnrealEngine/UnrealEngine";
    public const string PinnedUe6Branch = "ue6-main";
    public const string PinnedUe6Revision = "8c550612d0b46732436a612bab768486ff220838";
    /// <summary>The local baseline commit on the approved UE6 checkout whose only delta from
    /// <see cref="PinnedUe6Revision"/> is preserving the pre-existing jemalloc build.sh line
    /// endings. It is a qualified equivalent of the pinned upstream revision for this host.</summary>
    public const string PinnedUe6BaselineRevision = "b5b16303dbefe20bb77df34697f6d93541e8f592";
    public const string PinnedUe6EngineVersion = "6.0.0";
    public const string PinnedUe6SourceBranch = "9to1/games-ue6";

    /// <summary>True when an observed checkout revision is the pinned upstream revision or
    /// the approved local baseline commit that preserves only jemalloc build.sh line endings.</summary>
    public static bool IsQualifiedRevision(string? revision) =>
        !string.IsNullOrWhiteSpace(revision) &&
        (string.Equals(revision, PinnedUe6Revision, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(revision, PinnedUe6BaselineRevision, StringComparison.OrdinalIgnoreCase));

    /// <summary>Maximum bytes read from a qualification metadata file. A source
    /// checkout or Build.version is metadata here; project content is never read.</summary>
    public const int MaximumMetadataBytes = 256 * 1024;
}

/// <summary>Classification required by GAMES-UE6-05 before any cross-language
/// operation may participate in Verse transactional semantics. Ordinary native
/// bindings are not transaction-aware merely because they cross AutoRTFM C++.</summary>
public enum GameTransactionOperationClass
{
    DeterministicPureOrSnapshotRead,
    ReversibleAttemptLocalOrEngineOwnedWrite,
    NonRollbackableDeferredOrProhibited
}

/// <summary>Fail-closed transactional bridge. A bridge that has not been
/// qualified for a real Verse commit/abort/replay must reject every operation;
/// this build has no verified UE6/Verse transaction bridge.</summary>
public interface IGameEngineTransactionalBridge
{
    bool IsTransactionActive { get; }
    bool SupportsCommitAbortReplay { get; }
    void RequireOperationClass(GameTransactionOperationClass operationClass, string operationName);
    void FailClosed(string reason);
}

/// <summary>The only transactional bridge this build can safely advertise.
/// It never claims a transaction is active or commit/abort/replay is supported.</summary>
public sealed class UnsupportedGameEngineTransactionalBridge : IGameEngineTransactionalBridge
{
    public bool IsTransactionActive => false;
    public bool SupportsCommitAbortReplay => false;

    public void RequireOperationClass(GameTransactionOperationClass operationClass, string operationName)
        => throw new NotSupportedException(
            "Game engine transactional operation '" + operationName + "' (" + operationClass +
            ") is not qualified for this engine seam and is fail-closed.");

    public void FailClosed(string reason) => throw new NotSupportedException(reason);
}

/// <summary>What capability discovery may truthfully report for one engine.
/// <see cref="SupportedLanguages"/> lists only languages whose runtime and
/// toolchain are verified for this engine in this build; aspirational languages
/// belong in <see cref="PlannedLanguages"/>.</summary>
public sealed record GameEngineCapability(
    GameEngineKind Kind,
    string DisplayName,
    bool IsAvailable,
    string? UnavailableReason,
    bool OwnsViewport,
    bool OwnsSelection,
    bool OwnsTransactions,
    bool OwnsPlay,
    IReadOnlyList<string> SupportedLanguages,
    IReadOnlyList<string> PlannedLanguages,
    bool SupportsVerseTransactions,
    IGameEngineTransactionalBridge TransactionalBridge)
{
    /// <summary>True only for an engine kept for compatible existing projects.
    /// A legacy engine is not a target for new Games development.</summary>
    public bool LegacyCompatibilityOnly { get; init; }

    /// <summary>True only when the 9to1 authoring bridge can create and edit
    /// projects on this engine in this build. An engine binary alone does not
    /// make the authoring workflow available.</summary>
    public bool CanAuthorProjects { get; init; }

    /// <summary>True when the engine-independent canonical .9to1game/.scene
    /// project can be created and staged in this build. This does not allow the
    /// project to open in an engine editor, render or Play.</summary>
    public bool CanCreateCanonicalProject { get; init; }
}

public interface IGameEngineCatalog
{
    IReadOnlyList<GameEngineCapability> Discover();
    GameEngineCapability Get(GameEngineKind kind);
}

/// <summary>The engine catalog observed from this machine. The UE6 entry is
/// never advertised from the specification alone: it is derived from the probe.
/// Godot is kept as an explicit legacy compatibility backend for existing
/// projects and is not described as the new-work target.</summary>
public sealed class DefaultGameEngineCatalog : IGameEngineCatalog
{
    private static readonly IGameEngineTransactionalBridge UnsupportedBridge =
        new UnsupportedGameEngineTransactionalBridge();
    private static readonly string[] PlannedUe6Languages = ["Verse", "C#", "C++", "Rust", "Python"];

    private readonly IReadOnlyList<GameEngineCapability> _capabilities;

    public DefaultGameEngineCatalog(IUe6EngineProbe? ue6 = null)
    {
        var qualification = (ue6 ?? new UnconfiguredUe6EngineProbe()).Qualify();
        Ue6 = qualification;
        var editorBuilt = qualification.EditorAvailable;
        // The real UE6 editor, authenticated bridge, authoring controls and PIE path are
        // implemented and exercised by the Games workspace; authoring is advertised only
        // when the configured editor checkout itself qualifies.
        var authoring = editorBuilt;
        var ue6Reason = qualification.UnavailableReason;

        _capabilities =
        [
            new GameEngineCapability(
                GameEngineKind.GodotLegacy,
                "Godot 4.7 (legacy compatibility)",
                true,
                null,
                true, true, true, true,
                ["C#"],
                [],
                false,
                UnsupportedBridge)
            {
                LegacyCompatibilityOnly = true,
                CanAuthorProjects = true
            },
            new GameEngineCapability(
                GameEngineKind.Unreal,
                "Unreal Engine 6 (development)",
                editorBuilt,
                ue6Reason,
                false, false, false, false,
                [],
                PlannedUe6Languages,
                false,
                UnsupportedBridge)
            {
                LegacyCompatibilityOnly = false,
                // The engine-independent canonical project can be created and staged
                // without a UE6 editor; when the qualified editor is present, the same
                // canonical project opens in the real UE6 editor for authoring and Play.
                CanCreateCanonicalProject = true,
                CanAuthorProjects = authoring
            }
        ];
    }

    /// <summary>The qualified fact about the configured UE6 checkout, including
    /// its pinned and actual revisions, for diagnostics and QA evidence.</summary>
    public Ue6EngineQualification Ue6 { get; }

    public IReadOnlyList<GameEngineCapability> Discover() => _capabilities;

    public GameEngineCapability Get(GameEngineKind kind)
    {
        foreach (var capability in _capabilities)
            if (capability.Kind == kind) return capability;
        throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown game engine kind.");
    }
}

public interface IGameEngineProvider
{
    GameEngineKind EngineKind { get; }
    IGameEngineCatalog EngineCatalog { get; }
}

public sealed class GodotLegacyGameEngineProvider : IGameEngineProvider
{
    public GameEngineKind EngineKind => GameEngineKind.GodotLegacy;
    public IGameEngineCatalog EngineCatalog { get; } = new DefaultGameEngineCatalog();
}
