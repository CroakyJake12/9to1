using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>
/// Owns a private trusted renderer project and its bounded loopback protocol. Authentication is a random
/// per-session secret held in private staging, not a claim of TCP peer process identity. The page owns the
/// exact engine run/native-window lease and must bind that run before publishing any scene data.
/// </summary>
public sealed class GodotAuthoringBridge : IAsyncDisposable
{
    internal const int MaximumFrameBytes = 1024 * 1024;
    private const int MaximumAssetBytes = 16 * 1024 * 1024;
    private const long MaximumTotalAssetBytes = 32 * 1024 * 1024;
    private const long MaximumTotalAssetPixels = 16_000_000;
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(8);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly object _gate = new();
    private readonly TcpListener _listener;
    private readonly string _secret;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _server;
    private readonly Dictionary<string, string> _textures;
    private long _admittedBytes, _admittedPixels;
    private TcpClient? _client;
    private Task? _ownedRun;
    private Task? _executionObserver;
    private Action? _stopOwnedRun;
    private bool _stopRequested;
    private bool _hadAuthenticatedClient;
    private bool _disposing;
    private Exception? _fault;
    private Task? _disposal;
    private long _lastSequence;
    private PendingState? _pending;
    private GodotAuthoringState? _applied;
    private GodotAuthoringAppliedLayout? _lastAppliedLayout;

    private GodotAuthoringBridge(string stageRoot, Dictionary<string, string> texturePaths,
        long admittedBytes, long admittedPixels, TcpListener listener, string secret)
    {
        StageRoot = stageRoot;
        _textures = texturePaths;
        _admittedBytes = admittedBytes;
        _admittedPixels = admittedPixels;
        _listener = listener;
        _secret = secret;
        _server = ServeAsync();
    }

    public string StageRoot { get; }
    /// <summary>
    /// Bounded copy of the textures admitted to this private session, keyed by protocol identity.
    /// A newly dropped PNG joins the same session through <see cref="AdmitAsync"/>; the mapping stays
    /// immutable to callers so a publish can never observe a half-written admission.
    /// </summary>
    public IReadOnlyDictionary<string, string> TexturePaths
    {
        get { lock (_gate) return new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(_textures, StringComparer.Ordinal)); }
    }
    public Task Ready => _ready.Task;
    /// <summary>Settles on transport shutdown; faults are also reported through Faulted. This is not the engine run task.</summary>
    public Task Completion => _completion.Task;
    public string? EngineVersion { get; private set; }
    /// <summary>Immutable actual engine geometry for the exact applied state; null while publishing, failed or disposed.</summary>
    public GodotAuthoringAppliedLayout? LastAppliedLayout { get { lock (_gate) return _lastAppliedLayout; } }
    /// <summary>Runs on the transport thread. Observers must marshal to their UI and recheck source/session identity.</summary>
    public event Action<GodotAuthoringProposal>? ProposalReceived;
    public event Action<Exception>? Faulted;

    public static async Task<GodotAuthoringBridge> CreateAsync(string stagingParent,
        IReadOnlyList<GodotAuthoringAsset> assets, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        if (!Path.IsPathFullyQualified(stagingParent))
            throw new InvalidDataException("Authoring staging requires an absolute private parent directory.");
        if (assets.Count > 512) throw new InvalidDataException("Authoring supports at most 512 admitted textures.");
        var parent = Path.GetFullPath(stagingParent);
        DemandUnlinkedAncestors(parent, allowMissing: true);
        Directory.CreateDirectory(parent);
        DemandUnlinkedAncestors(parent);
        var stage = Path.Combine(parent, "authoring-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        TcpListener? listener = null;
        var madeStage = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(stage) || File.Exists(stage)) throw new IOException("The generated authoring directory already exists.");
            Directory.CreateDirectory(stage);
            madeStage = true;
            DemandUnlinkedAncestors(stage);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            // Finish the tiny ownership marker even if cancellation arrives immediately after directory creation.
            await WriteNewAsync(Path.Combine(stage, ".bridge-owner"), StrictUtf8.GetBytes(secret), CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            foreach (var name in new[] { "project.godot", "Bridge.tscn", "Bridge.gd" })
            {
                await using var resource = typeof(GodotAuthoringBridge).Assembly.GetManifestResourceStream(
                    "Haven.Infrastructure.Games.EngineBridge." + name)
                    ?? throw new InvalidOperationException("The trusted authoring renderer is missing from this build: " + name);
                if (resource.Length is <= 0 or > MaximumFrameBytes)
                    throw new InvalidDataException("The trusted renderer bundle has an invalid size.");
                var content = new byte[checked((int)resource.Length)];
                await resource.ReadExactlyAsync(content, token).ConfigureAwait(false);
                await WriteNewAsync(Path.Combine(stage, name), content, token).ConfigureAwait(false);
            }
            var textures = new Dictionary<string, string>(StringComparer.Ordinal);
            long encodedBytes = 0, pixels = 0;
            var workspace = new LocalGodotProjectWorkspace();
            foreach (var asset in assets)
            {
                token.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(asset);
                GodotAuthoringStateCodec.DemandOpaqueId(asset.Id, "texture identity");
                if (!textures.TryAdd(asset.Id, "")) throw new InvalidDataException("Admitted texture identities must be unique.");
                if (asset.PngBytes.Length is <= 0 or > MaximumAssetBytes
                    || (encodedBytes += asset.PngBytes.Length) > MaximumTotalAssetBytes)
                    throw new InvalidDataException("Admitted PNG textures exceed the 16 MiB per-file or 32 MiB session limit.");
                // Take ownership of the caller's bytes before hashing/writing; no caller directory is accepted.
                var bytes = asset.PngBytes.ToArray();
                var relative = "assets/" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png";
                Directory.CreateDirectory(Path.Combine(stage, "assets"));
                var path = Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) await WriteNewAsync(path, bytes, token).ConfigureAwait(false);
                var preview = await workspace.ReadAssetPreviewAsync(stage, relative, token).ConfigureAwait(false);
                pixels += (long)preview.Width * preview.Height;
                if (pixels > MaximumTotalAssetPixels)
                    throw new InvalidDataException("Admitted PNG textures exceed the session's 16-megapixel decoded limit.");
                textures[asset.Id] = relative;
            }
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(8);
            var config = JsonSerializer.SerializeToUtf8Bytes(new
            {
                protocol = 1,
                port = ((IPEndPoint)listener.LocalEndpoint).Port,
                token = secret
            });
            await WriteNewAsync(Path.Combine(stage, "bridge-config.json"), config, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new GodotAuthoringBridge(stage, textures, encodedBytes, pixels, listener, secret);
        }
        catch
        {
            listener?.Stop();
            if (madeStage) DeleteOwnedStage(stage, secret);
            throw;
        }
    }

    /// <summary>
    /// Bind exactly once to the run started for StageRoot. stopOwnedRun must cancel only that captured run/CTS,
    /// never a mutable 'current runner' slot; a delayed protocol fault must not stop a later game.
    /// </summary>
    public void BindExecution(Task ownedRun, Action stopOwnedRun)
    {
        ArgumentNullException.ThrowIfNull(ownedRun);
        ArgumentNullException.ThrowIfNull(stopOwnedRun);
        lock (_gate)
        {
            if (_disposing) throw new ObjectDisposedException(nameof(GodotAuthoringBridge));
            if (_ownedRun is not null) throw new InvalidOperationException("The authoring session already owns an engine run.");
            _ownedRun = ownedRun;
            _stopOwnedRun = stopOwnedRun;
            // A task that already completed must not invoke view observers synchronously while holding _gate.
            _executionObserver = Task.Run(() => ObserveExecutionAsync(ownedRun));
        }
        if (_fault is not null) RequestOwnedStop();
    }

    /// <summary>Publishes a validated immutable snapshot and waits for the exact engine-applied acknowledgement.</summary>
    public async Task PublishAsync(GodotAuthoringState state, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        await _publishGate.WaitAsync(token).ConfigureAwait(false);
        var reserved = false;
        try
        {
            // Freeze and encode under the same gate that admits new textures, so a publish
            // never captures half of an admission and never decodes an unadmitted path.
            var textures = TexturePaths;
            var snapshot = GodotAuthoringStateCodec.Freeze(state, textures);
            var frame = GodotAuthoringStateCodec.Encode(snapshot, textures);
            await Ready.WaitAsync(OperationTimeout, token).ConfigureAwait(false);
            NetworkStream stream;
            PendingState pending;
            lock (_gate)
            {
                DemandOpen();
                if (_ownedRun is null) throw new InvalidOperationException("Bind the exact owned engine run before publishing authoring data.");
                if (snapshot.Sequence <= _lastSequence)
                    throw new InvalidDataException("Authoring sequence must increase for every published snapshot.");
                if (_applied is { } prior && prior.SceneId == snapshot.SceneId && snapshot.Revision < prior.Revision)
                    throw new InvalidDataException("A scene revision cannot move backwards within the same scene identity.");
                _lastSequence = snapshot.Sequence;
                _pending = pending = new PendingState(snapshot);
                _applied = null; // No gesture is admitted while the engine may be between two snapshots.
                _lastAppliedLayout = null;
                stream = _client!.GetStream();
                reserved = true;
            }
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
            bound.CancelAfter(OperationTimeout);
            await stream.WriteAsync(frame, bound.Token).ConfigureAwait(false);
            await stream.FlushAsync(bound.Token).ConfigureAwait(false);
            await pending.Applied.Task.WaitAsync(bound.Token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // Once dispatched, cancellation/timeout makes the applied engine state uncertain; retire this session.
            if (reserved)
            {
                Fail(error);
                // Fail stores the cause before cancelling transport. A pending TCS
                // runs its continuations asynchronously, so WaitAsync's cancellation
                // (or the closed stream) can win that race. Report the first terminal
                // cause, retaining its stack, rather than its shutdown side effect.
                Exception? cause;
                lock (_gate) { cause = _fault; }
                if (cause is not null && !ReferenceEquals(cause, error))
                    ExceptionDispatchInfo.Capture(cause).Throw();
            }
            throw;
        }
        finally { _publishGate.Release(); }
    }

    /// <summary>
    /// Admits PNG bytes a live scene newly references into this same private session. The
    /// caller's memory is copied, the hash-named file is written through the existing
    /// new-file path, and the per-file, session-byte, texture-count and decoded-pixel
    /// bounds are re-applied before the identity becomes visible to <see cref="PublishAsync"/>.
    /// </summary>
    public async Task AdmitAsync(IReadOnlyList<GodotAuthoringAsset> assets, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(assets);
        if (assets.Count == 0) return;
        await _publishGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            lock (_gate) DemandOpen();
            foreach (var asset in assets)
            {
                token.ThrowIfCancellationRequested();
                await AdmitCoreAsync(asset, token).ConfigureAwait(false);
            }
        }
        finally { _publishGate.Release(); }
    }

    private async Task AdmitCoreAsync(GodotAuthoringAsset asset, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(asset);
        GodotAuthoringStateCodec.DemandOpaqueId(asset.Id, "texture identity");
        var bytes = asset.PngBytes.ToArray();
        if (bytes.Length is <= 0 or > MaximumAssetBytes)
            throw new InvalidDataException("An admitted PNG texture exceeds the 16 MiB per-file limit.");
        var relative = "assets/" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + ".png";
        lock (_gate)
        {
            if (_textures.TryGetValue(asset.Id, out var existing))
            {
                // A live identity is immutable: the same identity can never be rebound to other bytes.
                if (!string.Equals(existing, relative, StringComparison.Ordinal))
                    throw new InvalidDataException("An admitted texture identity cannot be rebound to different bytes.");
                return;
            }
            if (_textures.Count >= 512) throw new InvalidDataException("Authoring supports at most 512 admitted textures.");
            if (_admittedBytes + bytes.Length > MaximumTotalAssetBytes)
                throw new InvalidDataException("Admitted PNG textures exceed the 32 MiB session limit.");
        }
        var path = Path.Combine(StageRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            var directory = Path.GetDirectoryName(path)!;
            // The stage was created private; a live drop may be the first asset. A
            // replaced assets directory is a link and is refused before any write.
            DemandUnlinkedAncestors(StageRoot);
            Directory.CreateDirectory(directory);
            DemandUnlinkedAncestors(directory);
            await WriteNewAsync(path, bytes, token).ConfigureAwait(false);
        }
        // Decode through the same admitted workspace used at session creation, so per-image
        // bounds are enforced against the exact file the renderer will load.
        var preview = await new LocalGodotProjectWorkspace().ReadAssetPreviewAsync(StageRoot, relative, token).ConfigureAwait(false);
        lock (_gate)
        {
            DemandOpen();
            if (_textures.ContainsKey(asset.Id)) return;
            if (_admittedPixels + (long)preview.Width * preview.Height > MaximumTotalAssetPixels)
                throw new InvalidDataException("Admitted PNG textures exceed the session's 16-megapixel decoded limit.");
            _textures.Add(asset.Id, relative);
            _admittedBytes += bytes.Length;
            _admittedPixels += (long)preview.Width * preview.Height;
        }
    }

    private async Task ServeAsync()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var candidate = await _listener.AcceptTcpClientAsync(_shutdown.Token).ConfigureAwait(false);
                candidate.NoDelay = true;
                var reader = new FrameReader(candidate.GetStream());
                var accepted = false;
                try
                {
                    using var admission = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                    admission.CancelAfter(TimeSpan.FromSeconds(2));
                    using var hello = await reader.ReadAsync(4096, admission.Token).ConfigureAwait(false);
                    var message = hello.RootElement;
                    if (message.ValueKind != JsonValueKind.Object
                        || !message.TryGetProperty("type", out var type) || type.GetString() != "hello"
                        || !message.TryGetProperty("protocol", out var protocol) || !protocol.TryGetInt32(out var version) || version != 1
                        || !message.TryGetProperty("token", out var supplied) || supplied.ValueKind != JsonValueKind.String
                        || !TokenMatches(supplied.GetString())) continue;
                    var engineVersion = GodotAuthoringStateCodec.String(message, "engineVersion", 256);
                    lock (_gate)
                    {
                        DemandOpen();
                        _client = candidate;
                        _hadAuthenticatedClient = true;
                        EngineVersion = engineVersion;
                        accepted = true;
                    }
                    _ready.TrySetResult();
                }
                catch (Exception error) when (error is IOException or SocketException or JsonException
                    or InvalidOperationException or OperationCanceledException or DecoderFallbackException)
                {
                    if (_shutdown.IsCancellationRequested) break;
                    // A failed/slow unauthenticated client never occupies the sole engine slot.
                }
                finally { if (!accepted) candidate.Dispose(); }
                if (!accepted) continue;
                while (!_shutdown.IsCancellationRequested)
                {
                    using var frame = await reader.ReadAsync(MaximumFrameBytes, _shutdown.Token).ConfigureAwait(false);
                    HandleMessage(frame.RootElement);
                }
                break; // Authentication is single-use; a dropped renderer cannot be silently replaced.
            }
        }
        catch (Exception error)
        {
            if (!_shutdown.IsCancellationRequested) Fail(error);
        }
        finally
        {
            CloseTransport();
            Exception? error;
            lock (_gate) { error = _fault; }
            if (error is not null)
            {
                _ready.TrySetException(error);
                _completion.TrySetException(error);
            }
            else
            {
                _ready.TrySetCanceled();
                _completion.TrySetResult();
            }
        }
    }

    private void HandleMessage(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object) throw new InvalidDataException("An authoring frame must be an object.");
        var type = GodotAuthoringStateCodec.String(message, "type", 16);
        if (type == "bye") throw new EndOfStreamException("The authoring renderer closed its connection.");
        if (type is not ("applied" or "error" or "select" or "edit" or "camera" or "pointer-down"))
            throw new InvalidDataException("The authoring renderer sent an unsupported message.");
        var sceneId = GodotAuthoringStateCodec.String(message, "sceneId", 128);
        GodotAuthoringStateCodec.DemandOpaqueId(sceneId, "scene identity");
        var sequence = GodotAuthoringStateCodec.Integer(message, "sequence", 1);
        var revision = GodotAuthoringStateCodec.Integer(message, "revision", 0);
        GodotAuthoringProposal? proposal = null;
        lock (_gate)
        {
            if (_disposing || _fault is not null) return;
            if (type == "applied")
            {
                if (_pending is not { } pending || !Matches(pending.State, sceneId, sequence, revision))
                    throw new InvalidDataException("The engine acknowledged a snapshot that is not pending.");
                var layout = GodotAuthoringStateCodec.ReadLayout(message, pending.State);
                _applied = pending.State;
                _lastAppliedLayout = layout;
                _pending = null;
                pending.Applied.TrySetResult();
                return;
            }
            if (type == "error")
            {
                if ((_pending is { } pending && Matches(pending.State, sceneId, sequence, revision))
                    || (_applied is { } applied && Matches(applied, sceneId, sequence, revision)))
                    throw new InvalidDataException("The authoring renderer rejected the snapshot: "
                        + GodotAuthoringStateCodec.String(message, "message", 4096));
                return;
            }
            if (_applied is not { } current || !Matches(current, sceneId, sequence, revision)) return;
            proposal = GodotAuthoringStateCodec.ReadProposal(message, type, current);
        }
        if (proposal is null) return;
        foreach (var observer in ProposalReceived?.GetInvocationList() ?? [])
        {
            try { ((Action<GodotAuthoringProposal>)observer)(proposal); }
            catch (Exception) { /* A view observer cannot strand the transport or its owned process. */ }
        }
    }

    private static bool Matches(GodotAuthoringState state, string sceneId, long sequence, long revision) =>
        state.SceneId == sceneId && state.Sequence == sequence && state.Revision == revision;

    private bool TokenMatches(string? supplied)
    {
        if (supplied is null || supplied.Length != _secret.Length || supplied.Any(c => !char.IsAsciiHexDigit(c))) return false;
        return CryptographicOperations.FixedTimeEquals(StrictUtf8.GetBytes(supplied), StrictUtf8.GetBytes(_secret));
    }

    private async Task ObserveExecutionAsync(Task ownedRun)
    {
        Exception? failure = null;
        GodotRunResult? result = null;
        try
        {
            await ownedRun.ConfigureAwait(false);
            if (ownedRun is Task<GodotRunResult> run) result = await run.ConfigureAwait(false);
        }
        catch (Exception error) { failure = error; }
        lock (_gate) { if (_disposing || _shutdown.IsCancellationRequested) return; }
        // Surface the real attachment failure instead of misdiagnosing a still
        // running/failed native-window handshake as an unexplained engine exit.
        var detail = failure is not null ? " " + failure.Message
            : result is not null ? $" Process exit code {result.ExitCode}." : "";
        Fail(new IOException("The owned authoring engine exited before the session was closed." + detail, failure));
    }

    private void Fail(Exception error)
    {
        PendingState? pending;
        lock (_gate)
        {
            if (_fault is not null || _disposing) return;
            _fault = error;
            pending = _pending;
            _pending = null;
            _applied = null;
            _lastAppliedLayout = null;
        }
        pending?.Applied.TrySetException(error);
        _ready.TrySetException(error);
        _shutdown.Cancel();
        CloseTransport();
        RequestOwnedStop();
        foreach (var observer in Faulted?.GetInvocationList() ?? [])
        {
            try { ((Action<Exception>)observer)(error); }
            catch (Exception) { }
        }
    }

    private void RequestOwnedStop()
    {
        Action? stop;
        lock (_gate)
        {
            if (_stopRequested || _ownedRun is null || _ownedRun.IsCompleted) return;
            _stopRequested = true;
            stop = _stopOwnedRun;
        }
        try { stop?.Invoke(); }
        catch (Exception error)
        {
            // Joining the exact task during disposal remains mandatory even if the caller's stop hook failed.
            lock (_gate) { _fault ??= new IOException("The owned authoring stop callback failed.", error); }
        }
    }

    private void CloseTransport()
    {
        _listener.Stop();
        TcpClient? client;
        lock (_gate) { client = _client; }
        client?.Dispose();
    }

    private void DemandOpen()
    {
        if (_disposing) throw new ObjectDisposedException(nameof(GodotAuthoringBridge));
        if (_fault is not null) throw new IOException("The authoring session has failed.", _fault);
        _shutdown.Token.ThrowIfCancellationRequested();
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposal is null)
            {
                _disposing = true;
                _disposal = DisposeCoreAsync();
            }
            return new ValueTask(_disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        _shutdown.Cancel();
        CloseTransport();
        PendingState? pending;
        Task? execution, observer;
        bool unboundClient;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
            _applied = null;
            _lastAppliedLayout = null;
            execution = _ownedRun;
            observer = _executionObserver;
            unboundClient = execution is null && _hadAuthenticatedClient;
        }
        pending?.Applied.TrySetCanceled();
        _ready.TrySetCanceled();
        RequestOwnedStop();
        await _server.WaitAsync(OperationTimeout).ConfigureAwait(false);
        if (execution is not null)
        {
            try { await execution.WaitAsync(OperationTimeout).ConfigureAwait(false); }
            catch (TimeoutException) when (!execution.IsCompleted)
            {
                throw new TimeoutException("The owned authoring engine has not exited; its private staging files were retained.");
            }
            catch (Exception) when (execution.IsCompleted) { /* A faulted/cancelled owned task is still settled. */ }
        }
        if (observer is not null) await observer.WaitAsync(OperationTimeout).ConfigureAwait(false);
        if (unboundClient)
            throw new InvalidOperationException("An authenticated renderer was never bound to an owned run; private staging was retained.");
        // Do not dispose the publish semaphore while a cancelled publisher still has to release it.
        if (!await _publishGate.WaitAsync(OperationTimeout).ConfigureAwait(false))
            throw new TimeoutException("An authoring publisher has not settled; private staging files were retained.");
        try { DeleteOwnedStage(StageRoot, _secret); }
        finally { _publishGate.Release(); _shutdown.Dispose(); }
    }

    private static async Task WriteNewAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await output.WriteAsync(bytes, token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private static void DemandUnlinkedAncestors(string path, bool allowMissing = false)
    {
        for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
        {
            if (!current.Exists)
            {
                // File.GetAttributes also observes dangling links, which DirectoryInfo.Exists may hide.
                try
                {
                    if ((File.GetAttributes(current.FullName) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Authoring staging cannot pass through symbolic links.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                if (!allowMissing) throw new IOException("The authoring staging directory is missing.");
                continue;
            }
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Authoring staging cannot pass through symbolic links.");
        }
    }

    private static void DeleteOwnedStage(string stage, string secret)
    {
        if (!Directory.Exists(stage)) return;
        DemandUnlinkedAncestors(stage);
        var marker = Path.Combine(stage, ".bridge-owner");
        if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0
            || new FileInfo(marker).Length != secret.Length || File.ReadAllText(marker, StrictUtf8) != secret)
            throw new IOException("Private authoring staging ownership changed; files were retained.");
        DeleteDirectoryWithoutFollowingLinks(new DirectoryInfo(stage), 0);
    }

    private static void DeleteDirectoryWithoutFollowingLinks(DirectoryInfo directory, int depth)
    {
        if (depth > 64) throw new IOException("Private authoring staging has an unexpected directory depth; files were retained.");
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo child && (entry.Attributes & FileAttributes.ReparsePoint) == 0)
                DeleteDirectoryWithoutFollowingLinks(child, depth + 1);
            else entry.Delete();
        }
        directory.Delete();
    }

    private sealed record PendingState(GodotAuthoringState State)
    {
        public TaskCompletionSource Applied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class FrameReader(NetworkStream stream)
    {
        private readonly byte[] _buffer = new byte[8192];
        private int _start, _end;

        public async Task<JsonDocument> ReadAsync(int maximumBytes, CancellationToken token)
        {
            using var frame = new MemoryStream();
            while (true)
            {
                if (_start == _end)
                {
                    _start = 0;
                    _end = await stream.ReadAsync(_buffer, token).ConfigureAwait(false);
                    if (_end == 0) throw new EndOfStreamException("The authoring renderer disconnected.");
                }
                var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
                var count = (newline >= 0 ? newline : _end) - _start;
                if (frame.Length + count > maximumBytes) throw new InvalidDataException("The authoring protocol frame exceeds its size limit.");
                frame.Write(_buffer, _start, count);
                _start += count + (newline >= 0 ? 1 : 0);
                if (newline < 0) continue;
                if (frame.Length == 0) throw new InvalidDataException("An empty authoring frame is not supported.");
                var document = JsonDocument.Parse(StrictUtf8.GetString(frame.GetBuffer(), 0, checked((int)frame.Length)),
                    new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                { document.Dispose(); throw new InvalidDataException("An authoring frame must be an object."); }
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (names.Add(property.Name)) continue;
                    document.Dispose();
                    throw new InvalidDataException("Duplicate authoring frame fields are not supported.");
                }
                return document;
            }
        }
    }
}
