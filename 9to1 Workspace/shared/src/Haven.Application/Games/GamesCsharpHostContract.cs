namespace Haven.Application.Games;

/// <summary>Error codes required by TIB-06. Each one is a truthful refusal; an
/// unclassified call, an illegal phase, an escaped attempt handle, an
/// unqualified engine write, an uncertain deferred effect and an unverified
/// toolchain are never reported as success.</summary>
public enum GamesInteropErrorCode
{
    UnclassifiedSymbol,
    IllegalPhase,
    EscapedHandle,
    UnqualifiedWrite,
    DeferredEffectUncertain,
    ToolchainIncompatible
}

public sealed class GamesInteropException : Exception
{
    public GamesInteropException(GamesInteropErrorCode code, string message, Exception? inner = null)
        : base(message, inner) { Code = code; }
    public GamesInteropErrorCode Code { get; }
}

/// <summary>Transaction phases a declared cross-language entry may be called
/// in. "InsideAttempt" is a Verse attempt; "AfterCommit" is only for effects
/// dispatched through the target owner's post-commit route.</summary>
public enum GamesTransactionPhase
{
    None,
    InsideAttempt,
    OutermostCommit,
    AfterCommit
}

/// <summary>TIB-01: one declared imported symbol. A symbol absent from the
/// manifest is unclassified and fails closed inside a Verse transaction. The
/// manifest is data, not permission; Guardian and engine ownership still apply.</summary>
public sealed record GamesInteropEntry(
    string Symbol,
    string Owner,
    string CallingConvention,
    GameTransactionOperationClass Class,
    GamesTransactionPhase[] AllowedPhases,
    bool Verified);

/// <summary>The signed/versioned interop manifest. Version 1 is the only
/// supported schema; a bridge with a different version must fail at load. Every
/// entry names an owner, a calling convention, its classification and the phases
/// it may be called in. This build's production manifest is deliberately empty:
/// no function/method/type has been qualified against the pinned UE6 toolchain.</summary>
public sealed class GamesInteropManifest
{
    public const int CurrentVersion = 1;

    public GamesInteropManifest(int version, string owner, IEnumerable<GamesInteropEntry> entries)
    {
        if (version != CurrentVersion)
            throw new GamesInteropException(GamesInteropErrorCode.ToolchainIncompatible,
                "The interop manifest uses schema " + version + "; this host supports schema " + CurrentVersion + ".");
        if (string.IsNullOrWhiteSpace(owner))
            throw new ArgumentException("The interop manifest needs an owner.", nameof(owner));
        Version = version;
        Owner = owner;
        var list = new List<GamesInteropEntry>();
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Symbol) || string.IsNullOrWhiteSpace(entry.Owner)
                || string.IsNullOrWhiteSpace(entry.CallingConvention) || entry.AllowedPhases is null)
                throw new ArgumentException("Every interop manifest entry needs a symbol, owner, calling convention and allowed phases.", nameof(entries));
            if (!symbols.Add(entry.Symbol))
                throw new ArgumentException("The interop manifest declares " + entry.Symbol + " twice.", nameof(entries));
            list.Add(entry);
        }
        Entries = list;
    }

    public int Version { get; }
    public string Owner { get; }
    public IReadOnlyList<GamesInteropEntry> Entries { get; }

    /// <summary>The only production manifest for this build: nothing has been
    /// verified against the exact UE6 and Epic toolchain (TIB-05).</summary>
    public static GamesInteropManifest Unqualified { get; } =
        new(CurrentVersion, "9to1 Games", Array.Empty<GamesInteropEntry>());

    public GamesInteropEntry Declare(string symbol)
    {
        foreach (var entry in Entries)
            if (string.Equals(entry.Symbol, symbol, StringComparison.Ordinal)) return entry;
        throw new GamesInteropException(GamesInteropErrorCode.UnclassifiedSymbol,
            "Interop symbol '" + symbol + "' is not in the versioned interop manifest. An unlisted symbol fails closed inside a Verse transaction.");
    }
}

public enum GamesDeferredStatus
{
    Pending,
    Dispatched,
    Failed,
    Discarded,
    Uncertain
}

/// <summary>TIB-04: an external effect requested inside a transaction. It has a
/// stable operation id, target owner, purpose and idempotency key. It is only
/// dispatched after the outermost commit is confirmed; abort discards it; an
/// uncertain acknowledgement must be reconciled by operation id. No atomic
/// external delivery is claimed from a commit callback alone.</summary>
public sealed class GamesDeferredEffect
{
    public string OperationId { get; } = Guid.NewGuid().ToString("N");
    public string TargetOwner { get; }
    public string Purpose { get; }
    public string IdempotencyKey { get; }
    public GamesDeferredStatus Status { get; internal set; } = GamesDeferredStatus.Pending;
    public string? Receipt { get; internal set; }

    internal GamesDeferredEffect(string targetOwner, string purpose, string idempotencyKey)
    {
        TargetOwner = targetOwner;
        Purpose = purpose;
        IdempotencyKey = idempotencyKey;
    }
}

/// <summary>TIB-02: a handle created inside an attempt. It is attempt-scoped
/// and must not be passed to another thread/session/store or used after
/// commit/abort. Only declared value types may cross commit/abort boundaries.</summary>
public sealed class GamesAttemptHandle
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string AttemptId { get; }
    public string Identity { get; }

    internal GamesAttemptHandle(string attemptId, string identity)
    {
        AttemptId = attemptId;
        Identity = identity;
    }
}

/// <summary>Engine-independent C# gameplay host contract for TIB-01..06. This is
/// a contract and classification boundary, not a C# runtime for UE6 and not a
/// qualified Verse transactional bridge. In this build the only registered
/// bridge is UnsupportedGameEngineTransactionalBridge, so every engine-owned
/// write, block commit and deferred dispatch fails closed.</summary>
public sealed class GamesCsharpHostContract
{
    private readonly GamesInteropManifest _manifest;
    private readonly IGameEngineTransactionalBridge _bridge;

    public GamesCsharpHostContract(GamesInteropManifest manifest, IGameEngineTransactionalBridge bridge)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
    }

    public GamesInteropManifest Manifest => _manifest;
    public bool BridgeQualified => _bridge.SupportsCommitAbortReplay && _bridge.IsTransactionActive;
    public string BridgeState => BridgeQualified
        ? "The registered bridge reports commit/abort/replay support and an active transaction."
        : "No qualified Verse transactional bridge is registered in this build; engine writes and deferred effects fail closed.";

    public GamesCsharpAttempt BeginAttempt(string purpose)
    {
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Length > 128)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "An attempt needs a bounded purpose.");
        return new GamesCsharpAttempt(this, _manifest, _bridge, purpose);
    }

    internal bool IsBridgeQualified => BridgeQualified;
    internal IGameEngineTransactionalBridge Bridge => _bridge;
}

public sealed class GamesCsharpAttempt
{
    private readonly GamesCsharpHostContract _host;
    private readonly GamesInteropManifest _manifest;
    private readonly IGameEngineTransactionalBridge _bridge;
    private readonly List<GamesDeferredEffect> _effects = [];
    private readonly List<GamesAttemptHandle> _handles = [];
    private bool _active = true;

    internal GamesCsharpAttempt(GamesCsharpHostContract host, GamesInteropManifest manifest,
        IGameEngineTransactionalBridge bridge, string purpose)
    {
        _host = host;
        _manifest = manifest;
        _bridge = bridge;
        Purpose = purpose;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Purpose { get; }
    public bool IsActive => _active;
    public IReadOnlyList<GamesDeferredEffect> DeferredEffects => _effects;
    public bool IsCommitted { get; private set; }
    public bool IsAborted { get; private set; }
    public bool OutermostCommitConfirmed { get; private set; }

    /// <summary>TIB-01..03 classification. A pure read is allowed in its declared
    /// phases. An engine-owned write needs a declared symbol and the qualified
    /// bridge; here that bridge is absent, so it fails closed. A non-rollbackable
    /// effect inside an attempt must use DeferEffect and is never executed here.</summary>
    public void Call(string symbol, GamesTransactionPhase phase)
    {
        if (!_active)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "The attempt is no longer active; no call can be made.");
        var entry = _manifest.Declare(symbol);
        if (!entry.Verified)
            throw new GamesInteropException(GamesInteropErrorCode.ToolchainIncompatible,
                "Interop symbol '" + symbol + "' is declared but not verified against the exact pinned UE6 and Epic toolchain.");
        if (!entry.AllowedPhases.Contains(phase))
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase,
                "Interop symbol '" + symbol + "' is not allowed in phase " + phase + ".");
        switch (entry.Class)
        {
            case GameTransactionOperationClass.DeterministicPureOrSnapshotRead:
                return;
            case GameTransactionOperationClass.ReversibleAttemptLocalOrEngineOwnedWrite:
                if (!_host.IsBridgeQualified)
                    throw new GamesInteropException(GamesInteropErrorCode.UnqualifiedWrite,
                        "Interop symbol '" + symbol + "' is a reversible attempt-local or engine-owned write, but no qualified Verse transactional bridge is registered. Ordinary P/Invoke, FFI and C ABI are not transaction-aware.");
                try { _bridge.RequireOperationClass(entry.Class, symbol); }
                catch (NotSupportedException error)
                {
                    throw new GamesInteropException(GamesInteropErrorCode.UnqualifiedWrite,
                        "The registered bridge refused the write '" + symbol + "'.", error);
                }
                return;
            case GameTransactionOperationClass.NonRollbackableDeferredOrProhibited:
                throw new GamesInteropException(GamesInteropErrorCode.DeferredEffectUncertain,
                    "Interop symbol '" + symbol + "' is a non-rollbackable effect. It must be captured with DeferEffect and dispatched only after the outermost commit is confirmed; it is not executed inside the attempt.");
            default:
                throw new GamesInteropException(GamesInteropErrorCode.UnclassifiedSymbol,
                    "Interop symbol '" + symbol + "' has no supported classification.");
        }
    }

    /// <summary>TIB-02: creates an attempt-local handle. It is invalid after
    /// commit or abort and cannot be passed into another attempt.</summary>
    public GamesAttemptHandle CreateHandle(string identity)
    {
        if (!_active)
            throw new GamesInteropException(GamesInteropErrorCode.EscapedHandle, "A new handle cannot be created after the attempt ended.");
        if (string.IsNullOrWhiteSpace(identity) || identity.Length > 128)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "A handle needs a bounded identity.");
        var handle = new GamesAttemptHandle(Id, identity);
        _handles.Add(handle);
        return handle;
    }

    /// <summary>TIB-02: use of a handle after the attempt or in another attempt
    /// is rejected with a transaction-lifetime diagnostic.</summary>
    public void RequireHandle(GamesAttemptHandle handle)
    {
        if (handle is null) throw new GamesInteropException(GamesInteropErrorCode.EscapedHandle, "A null handle cannot cross the attempt boundary.");
        if (!_active || handle.AttemptId != Id || !_handles.Contains(handle))
            throw new GamesInteropException(GamesInteropErrorCode.EscapedHandle,
                "Handle '" + handle.Identity + "' escaped its attempt lifetime. Attempt-local references are invalid after abort or commit and in another attempt.");
    }

    /// <summary>TIB-02: only declared value types may cross abort/commit. A
    /// handle or an attempt-local deferred record is not a value.</summary>
    public void RequireDeclaredValue(object? value)
    {
        if (value is GamesAttemptHandle or GamesDeferredEffect || value is GamesCsharpAttempt)
            throw new GamesInteropException(GamesInteropErrorCode.EscapedHandle,
                "An attempt-local handle or effect record cannot be retained across the attempt boundary. Only declared value types may cross abort/commit.");
    }

    /// <summary>TIB-04: captures an external effect without dispatching it.
    /// Abort discards it; an unqualified bridge never dispatches it even after
    /// Commit is attempted.</summary>
    public GamesDeferredEffect DeferEffect(string targetOwner, string purpose, string idempotencyKey)
    {
        if (!_active)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "A deferred effect can only be requested inside an active attempt.");
        if (string.IsNullOrWhiteSpace(targetOwner) || string.IsNullOrWhiteSpace(purpose)
            || string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase,
                "A deferred effect needs a target owner, a purpose and a bounded idempotency key.");
        var effect = new GamesDeferredEffect(targetOwner, purpose, idempotencyKey);
        _effects.Add(effect);
        return effect;
    }

    /// <summary>TIB-04: dispatch is only attempted after the outermost commit
    /// is confirmed through a qualified bridge. This build has no qualified
    /// bridge, so the effect becomes Uncertain and nothing is dispatched.</summary>
    public void DispatchDeferred(GamesDeferredEffect effect, bool outermostCommitConfirmed)
    {
        if (effect is null || !_effects.Contains(effect))
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "The deferred effect does not belong to this attempt.");
        if (effect.Status != GamesDeferredStatus.Pending)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase,
                "The deferred effect is " + effect.Status + " and cannot be dispatched again.");
        if (!outermostCommitConfirmed || !_host.IsBridgeQualified)
        {
            effect.Status = GamesDeferredStatus.Uncertain;
            throw new GamesInteropException(GamesInteropErrorCode.DeferredEffectUncertain,
                "The outermost commit is not confirmed through a qualified bridge. The deferred effect was not dispatched and its delivery is uncertain.");
        }
        effect.Status = GamesDeferredStatus.Dispatched;
        effect.Receipt = "contract-route:" + effect.TargetOwner + ":" + effect.OperationId;
    }

    public void Abort()
    {
        if (!_active)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "The attempt has already ended.");
        foreach (var effect in _effects)
            if (effect.Status == GamesDeferredStatus.Pending) effect.Status = GamesDeferredStatus.Discarded;
        _handles.Clear();
        _active = false;
        IsAborted = true;
    }

    /// <summary>TIB-04/05: in this build the bridge is not qualified, so commit
    /// cannot be confirmed, nothing is dispatched, and pending effects become
    /// uncertain. A real Verse commit/abort/retry qualification is still required.</summary>
    public void Commit()
    {
        if (!_active)
            throw new GamesInteropException(GamesInteropErrorCode.IllegalPhase, "The attempt has already ended.");
        if (!_host.IsBridgeQualified)
        {
            foreach (var effect in _effects)
                if (effect.Status == GamesDeferredStatus.Pending) effect.Status = GamesDeferredStatus.Uncertain;
            _handles.Clear();
            _active = false;
            throw new GamesInteropException(GamesInteropErrorCode.DeferredEffectUncertain,
                "No qualified Verse transactional bridge is registered, so the outermost commit cannot be confirmed. No deferred effect was dispatched and each pending effect is uncertain.");
        }
        _active = false;
        IsCommitted = true;
        OutermostCommitConfirmed = true;
    }
}
