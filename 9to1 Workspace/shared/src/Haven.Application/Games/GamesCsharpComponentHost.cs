using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Haven.Application.Games;

/// <summary>A C# host refusal. Compilation, property binding, method lookup or the
/// component method itself failed; nothing is reported as a completed event.</summary>
public sealed class GamesCsharpHostException : Exception
{
    public GamesCsharpHostException(string code, string message) : base(message) { Code = code; }
    public GamesCsharpHostException(string code, string message, Exception inner) : base(message, inner) { Code = code; }
    public string Code { get; }
}

/// <summary>The observable public scalar state of a C# component after one host
/// invocation. <see cref="Transactional"/> is always false: this is an ordinary
/// non-transactional 9to1 host, not the UE6/Verse transactional runtime.</summary>
public sealed record GamesCsharpRunResult(
    string TypeName,
    string Method,
    IReadOnlyDictionary<string, JsonElement> Values)
{
    public bool Transactional => false;
    /// <summary>True when this invocation reused a live component instance in the same session.</summary>
    public bool ReusedInstance { get; init; }
    /// <summary>Number of method invocations on this session's component instance, including this one.</summary>
    public int SessionInvocations { get; init; } = 1;
    /// <summary>True when this session already invoked the declared OnReady lifecycle method.</summary>
    public bool ReadyInvoked { get; init; }
    /// <summary>True when this session restored saved runtime state before its first invocation.</summary>
    public bool StateRestored { get; init; }
    /// <summary>True when a saved state record existed but was ignored because the script or
    /// canonical exposed-property fingerprint no longer matched.</summary>
    public bool StateStale { get; init; }
}

/// <summary>One live component instance in the 9to1 C# host. Start it once,
/// invoke the component's declared methods repeatedly, then dispose it to unload
/// the collectible assembly. It is ordinary non-transactional C# state, not a
/// UE6/Verse runtime session and not transaction-aware (TIB-01..06 stay fail-closed).</summary>
public sealed class GamesCsharpComponentSession : IDisposable
{
    private readonly AssemblyLoadContext _context;
    private readonly Type _type;
    private readonly object _instance;
    private readonly HashSet<string> _methods;
    private readonly GamesCsharpStateStore? _stateStore;
    private readonly string? _projectId;
    private readonly string? _componentId;
    private readonly string? _script;
    private readonly string? _scriptSha256;
    private readonly string? _canonicalHash;
    private int _invocations;
    private bool _disposed;
    private bool _readyInvoked;
    private bool _exitInvoked;
    private bool _stateRestored;
    private bool _stateStale;
    private string? _exitError;
    private string? _stateSaveError;
    private IReadOnlyDictionary<string, JsonElement>? _exitValues;

    internal GamesCsharpComponentSession(AssemblyLoadContext context, Type type, object instance, IEnumerable<string> methods,
        GamesCsharpStateStore? stateStore = null, string? projectId = null, string? componentId = null,
        string? script = null, string? scriptSha256 = null, string? canonicalHash = null)
    {
        _context = context;
        _type = type;
        _instance = instance;
        _methods = new HashSet<string>(methods, StringComparer.Ordinal);
        _stateStore = stateStore;
        _projectId = projectId;
        _componentId = componentId;
        _script = script;
        _scriptSha256 = scriptSha256;
        _canonicalHash = canonicalHash;
    }

    public string TypeName => _type.FullName ?? _type.Name;
    public bool Transactional => false;
    public int Invocations => _invocations;
    public bool IsDisposed => _disposed;
    /// <summary>True when this session called the declared OnReady lifecycle method once at startup.</summary>
    public bool ReadyInvoked => _readyInvoked;
    /// <summary>True when Dispose called the declared OnExit lifecycle method once.</summary>
    public bool ExitInvoked => _exitInvoked;
    /// <summary>The structured error if OnExit failed during Dispose; null otherwise.</summary>
    public string? ExitError => _exitError;
    /// <summary>Public scalar values read after OnExit when ExitInvoked is true.</summary>
    public IReadOnlyDictionary<string, JsonElement>? ExitValues => _exitValues;
    /// <summary>True when saved runtime state was restored before OnReady/first invocation.</summary>
    public bool StateRestored => _stateRestored;
    /// <summary>True when saved runtime state existed but was stale and ignored.</summary>
    public bool StateStale => _stateStale;
    /// <summary>A state-save failure during Dispose (never thrown from Dispose); null otherwise.</summary>
    public string? StateSaveError => _stateSaveError;

    public GamesCsharpRunResult Invoke(string methodName, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(methodName) || methodName.Length > 64)
            throw new GamesCsharpHostException("invalid_method", "The C# component method name is invalid.");
        if (!_methods.Contains(methodName))
            throw new GamesCsharpHostException("method_missing", "C# component '" + _type.Name + "' does not declare method '" + methodName + "'.");
        token.ThrowIfCancellationRequested();
        Call(methodName, token);
        _invocations++;
        SaveState();
        return new GamesCsharpRunResult(TypeName, methodName, GamesCsharpComponentHost.ReadValues(_type, _instance))
        {
            ReusedInstance = _invocations > 1,
            SessionInvocations = _invocations,
            ReadyInvoked = _readyInvoked,
            StateRestored = _stateRestored,
            StateStale = _stateStale
        };
    }

    /// <summary>Restores saved runtime state (when present and current), runs the
    /// declared OnReady lifecycle method once after instantiation/canonical
    /// properties and persists the resulting state.</summary>
    internal void Initialize(CancellationToken token)
    {
        RestoreState();
        InvokeReady(token);
        SaveState();
    }

    /// <summary>Runs the declared OnReady lifecycle method once after the
    /// component is instantiated and its canonical properties are applied.</summary>
    internal void InvokeReady(CancellationToken token)
    {
        if (!_methods.Contains(GamesCsharpComponentHost.ReadyMethodName)) return;
        token.ThrowIfCancellationRequested();
        Call(GamesCsharpComponentHost.ReadyMethodName, token);
        _readyInvoked = true;
    }

    /// <summary>Unloads a session whose initialize/OnReady failed without calling OnExit or saving state.</summary>
    internal void Abandon()
    {
        if (_disposed) return;
        _disposed = true;
        try { _context.Unload(); } catch { }
    }

    private void RestoreState()
    {
        if (_stateStore is null || _projectId is null || _componentId is null || _script is null
            || _scriptSha256 is null || _canonicalHash is null) return;
        var values = _stateStore.Load(_projectId, _componentId, _script, _scriptSha256, _canonicalHash, out var stale);
        _stateStale = stale;
        if (values is null) return;
        foreach (var (key, value) in values)
        {
            var property = _type.GetProperty(key, BindingFlags.Public | BindingFlags.Instance);
            if (property is null || !property.CanRead || property.GetIndexParameters().Length != 0)
                throw new GamesCsharpHostException("state_invalid", "Saved C# component state refers to unknown property '" + key + "'.");
            if (property.SetMethod is null) continue;
            var target = property.PropertyType;
            if (target != typeof(string) && target != typeof(bool) && target != typeof(int)
                && target != typeof(long) && target != typeof(double) && target != typeof(float)) continue;
            try { property.SetValue(_instance, GamesCsharpComponentHost.ConvertScalar(value, target, key)); }
            catch (GamesCsharpHostException error)
            {
                throw new GamesCsharpHostException("state_invalid", "Saved C# component state could not be restored: " + error.Message, error);
            }
            catch (Exception error) when (error is TargetInvocationException or ArgumentException or MemberAccessException or NotSupportedException)
            {
                throw new GamesCsharpHostException("state_invalid", "Saved C# component state could not be restored: " + error.Message, error);
            }
        }
        _stateRestored = true;
    }

    private void SaveState()
    {
        if (_stateStore is null || _projectId is null || _componentId is null || _script is null
            || _scriptSha256 is null || _canonicalHash is null) return;
        _stateStore.Save(_projectId, _componentId, _script, _scriptSha256, _canonicalHash,
            GamesCsharpComponentHost.ReadValues(_type, _instance));
    }

    private void Call(string methodName, CancellationToken token)
    {
        var method = _type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)
            ?? throw new GamesCsharpHostException("method_missing", "The C# method '" + methodName + "' disappeared from " + _type.Name + ".");
        try { method.Invoke(_instance, null); }
        catch (TargetInvocationException error)
        {
            var inner = error.InnerException ?? error;
            throw new GamesCsharpHostException("method_failed", "C# component " + _type.Name + "." + methodName +
                " threw " + inner.GetType().Name + ": " + inner.Message, error);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_methods.Contains(GamesCsharpComponentHost.ExitMethodName))
        {
            try
            {
                Call(GamesCsharpComponentHost.ExitMethodName, CancellationToken.None);
                _exitInvoked = true;
                _exitValues = GamesCsharpComponentHost.ReadValues(_type, _instance);
            }
            catch (Exception error) when (error is GamesCsharpHostException or OperationCanceledException)
            {
                _exitError = error.Message;
            }
            catch (Exception error)
            {
                _exitError = error.GetType().Name + ": " + error.Message;
            }
        }
        try { SaveState(); }
        catch (GamesCsharpHostException error) { _stateSaveError = error.Message; }
        catch (Exception error) { _stateSaveError = error.GetType().Name + ": " + error.Message; }
        try { _context.Unload(); } catch { }
    }
}

/// <summary>Engine-independent host for ordinary C# gameplay component methods.
/// It compiles the authored .cs file in memory with Roslyn, instantiates one
/// component, applies its canonical exposed properties, invokes the requested
/// no-argument public method and reads public scalar properties. It is NOT the
/// Unreal Engine 6 runtime, does not render or touch engine state and is not
/// transaction-aware (TIB-01..06 remain fail-closed).</summary>
public sealed class GamesCsharpComponentHost
{
    /// <summary>Optional lifecycle method invoked once by the session after the
    /// component is instantiated and canonical properties are applied.</summary>
    public const string ReadyMethodName = "OnReady";
    /// <summary>Optional lifecycle method invoked once when the session is
    /// disposed, before the collectible assembly is unloaded.</summary>
    public const string ExitMethodName = "OnExit";
    private const int MaximumScriptBytes = 2 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _projectRoot;
    private readonly GamesCsharpStateStore? _stateStore;
    private readonly string? _projectId;

    public GamesCsharpComponentHost(string projectRoot) : this(projectRoot, null, null) { }

    /// <summary>When stateStore and projectId are given, each session loads its
    /// bounded runtime state from the caller-owned state directory before OnReady
    /// and saves its public scalar values after every invocation and OnExit. The
    /// state is separate from the canonical project and staging files.</summary>
    public GamesCsharpComponentHost(string projectRoot, GamesCsharpStateStore? stateStore, string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
            throw new ArgumentException("The project root is required.", nameof(projectRoot));
        if (stateStore is not null && string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("The canonical project id is required when runtime state persistence is enabled.", nameof(projectId));
        _projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        _stateStore = stateStore;
        _projectId = projectId;
    }

    public GamesCsharpRunResult Invoke(GamesCanonicalComponent component, string methodName, CancellationToken token)
    {
        using var session = StartSession(component, methodName, token);
        return session.Invoke(methodName, token);
    }

    /// <summary>Compiles, loads and instantiates the C# component once and applies
    /// its canonical exposed properties. The returned session keeps that same
    /// instance alive across invocations until it is disposed.</summary>
    public GamesCsharpComponentSession StartSession(GamesCanonicalComponent component, string methodName, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (string.IsNullOrWhiteSpace(methodName) || methodName.Length > 64)
            throw new GamesCsharpHostException("invalid_method", "The C# component method name is invalid.");
        if (!string.Equals(component.Type, "csharp", StringComparison.Ordinal) || component.Script is null)
            throw new GamesCsharpHostException("not_csharp", "Only a C# component with a script can run in the 9to1 C# host.");
        if (component.Methods is null || !component.Methods.Contains(methodName, StringComparer.Ordinal))
            throw new GamesCsharpHostException("method_missing", "C# component '" + component.Name + "' does not declare method '" + methodName + "'.");

        var scriptPath = ResolveScript(component.Script);
        string source;
        byte[] sourceBytes;
        try
        {
            if ((File.GetAttributes(scriptPath) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCsharpHostException("invalid_script", "The C# component script is a link; the host does not compile linked scripts.");
            using var stream = new FileStream(scriptPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumScriptBytes)
                throw new GamesCsharpHostException("script_too_large", "The C# component script exceeds the 2 MiB host limit.");
            sourceBytes = new byte[(int)stream.Length];
            stream.ReadExactly(sourceBytes);
            if (stream.ReadByte() >= 0)
                throw new GamesCsharpHostException("script_changed", "The C# component script changed during the read.");
            source = Utf8.GetString(sourceBytes);
        }
        catch (GamesCsharpHostException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new GamesCsharpHostException("script_unreadable", "The C# component script could not be read: " + error.Message, error);
        }
        if (source.Contains('\0'))
            throw new GamesCsharpHostException("invalid_script", "The C# component script contains binary content.");
        var scriptSha256 = Convert.ToHexStringLower(SHA256.HashData(sourceBytes));
        var canonicalHash = CanonicalPropertiesHash(component);

        token.ThrowIfCancellationRequested();
        var syntax = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), scriptPath, cancellationToken: token);
        var references = PlatformReferences();
        var compilation = CSharpCompilation.Create("NineToOneGamesHost_" + Guid.NewGuid().ToString("N"),
            [syntax], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Debug, deterministic: true, concurrentBuild: false,
                nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: token);
        if (!emitted.Success)
        {
            var first = emitted.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            throw new GamesCsharpHostException("compile_failed", "The C# component did not compile: " +
                (first is null ? "unknown compiler error" : first.GetMessage()));
        }
        image.Position = 0;
        var context = new ComponentLoadContext();
        try
        {
            var assembly = context.LoadFromStream(image);
            Type? componentType = null;
            foreach (var candidate in assembly.GetTypes().Where(type => type.IsClass && !type.IsAbstract
                && type.Namespace == "NineToOne.Games.Gameplay"))
            {
                var candidateMethod = candidate.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (candidateMethod is not null) { componentType = candidate; break; }
            }
            if (componentType is null)
                throw new GamesCsharpHostException("method_missing", "No compiled C# component in " + component.Script +
                    " declares the public no-argument method '" + methodName + "'.");
            var constructor = componentType.GetConstructor(Type.EmptyTypes)
                ?? throw new GamesCsharpHostException("type_missing", "The C# component " + componentType.Name + " needs a public parameterless constructor.");
            object instance;
            try { instance = constructor.Invoke(null); }
            catch (Exception error) when (error is TargetInvocationException or MemberAccessException)
            {
                throw new GamesCsharpHostException("instantiate_failed", "The C# component could not be instantiated: " + (error.InnerException?.Message ?? error.Message), error);
            }
            ApplyExposedProperties(component, componentType, instance);
            token.ThrowIfCancellationRequested();
            var session = new GamesCsharpComponentSession(context, componentType, instance, component.Methods,
                _stateStore, _projectId, component.Id, component.Script, scriptSha256, canonicalHash);
            try { session.Initialize(token); }
            catch { session.Abandon(); throw; }
            return session;
        }
        catch (GamesCsharpHostException) { try { context.Unload(); } catch { } throw; }
        catch (Exception error) when (error is BadImageFormatException or FileLoadException or TypeLoadException
            or ReflectionTypeLoadException or MemberAccessException or NotSupportedException)
        {
            try { context.Unload(); } catch { }
            throw new GamesCsharpHostException("load_failed", "The compiled C# component could not be loaded: " + error.Message, error);
        }
        catch { try { context.Unload(); } catch { } throw; }
    }

    private static string CanonicalPropertiesHash(GamesCanonicalComponent component)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (component.Properties is not null)
            foreach (var (key, value) in component.Properties.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                hash.AppendData(Encoding.UTF8.GetBytes(key));
                hash.AppendData([0]);
                hash.AppendData(Encoding.UTF8.GetBytes(value.GetRawText()));
                hash.AppendData([0]);
            }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private string ResolveScript(string script)
    {
        if (!GamesCanonicalFormat.IsProjectRelativePath(script) ||
            !script.StartsWith("scripts/", StringComparison.Ordinal) ||
            !script.EndsWith(GamesCanonicalFormat.ScriptExtension, StringComparison.OrdinalIgnoreCase))
            throw new GamesCsharpHostException("invalid_script", "Choose a project-relative .cs file under scripts/.");
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(_projectRoot, script.Replace('/', Path.DirectorySeparatorChar)));
            GamesProjectPaths.DemandUnlinkedPath(full);
        }
        catch (Exception error) when (error is GamesCanonicalException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new GamesCsharpHostException("invalid_script", "Choose an unlinked component file in the project.", error);
        }
        if (!File.Exists(full))
            throw new GamesCsharpHostException("script_missing", "The C# component script does not exist: " + script + ".");
        return full;
    }

    private static void ApplyExposedProperties(GamesCanonicalComponent component, Type type, object instance)
    {
        if (component.Properties is null) return;
        foreach (var (key, value) in component.Properties)
        {
            var property = type.GetProperty(key, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new GamesCsharpHostException("property_missing", "C# component " + type.Name + " does not expose property '" + key + "'.");
            if (!property.CanWrite || property.SetMethod is null || !property.SetMethod.IsPublic)
                throw new GamesCsharpHostException("property_readonly", "C# property " + type.Name + "." + key + " is not publicly writable.");
            property.SetValue(instance, ConvertScalar(value, property.PropertyType, key));
        }
    }

    internal static object ConvertScalar(JsonElement value, Type target, string key)
    {
        if (target == typeof(string))
        {
            if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
            throw Mismatch(key, "string");
        }
        if (target == typeof(bool))
        {
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
            throw Mismatch(key, "boolean");
        }
        if (target == typeof(int))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
            throw Mismatch(key, "integer");
        }
        if (target == typeof(long))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)) return number;
            throw Mismatch(key, "integer");
        }
        if (target == typeof(double))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)) return number;
            throw Mismatch(key, "number");
        }
        if (target == typeof(float))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
                && number is >= -3.4028234e38d and <= 3.4028234e38d) return (float)number;
            throw Mismatch(key, "number");
        }
        throw Mismatch(key, target.Name);
    }

    private static GamesCsharpHostException Mismatch(string key, string expected) =>
        new("property_mismatch", "The exposed property '" + key + "' cannot be set: the C# property requires " + expected + ".");

    internal static IReadOnlyDictionary<string, JsonElement> ReadValues(Type type, object instance)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
            .OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            var raw = property.GetValue(instance);
            if (raw is null) { values[property.Name] = JsonSerializer.SerializeToElement<string?>(null); continue; }
            if (raw is string or bool or int or long or double or float)
                values[property.Name] = JsonSerializer.SerializeToElement(raw, raw.GetType());
        }
        return values;
    }

    private static IReadOnlyList<MetadataReference> PlatformReferences()
    {
        var paths = new List<string>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trusted)
            paths.AddRange(trusted.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        if (paths.Count == 0 && typeof(object).Assembly.Location is { Length: > 0 } location)
            paths.Add(location);
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var path in paths)
            if (File.Exists(path) && seen.Add(path)) references.Add(MetadataReference.CreateFromFile(path));
        return references;
    }

    private sealed class ComponentLoadContext : AssemblyLoadContext
    {
        public ComponentLoadContext() : base("9to1-games-component-" + Guid.NewGuid().ToString("N"), isCollectible: true) { }
    }
}
