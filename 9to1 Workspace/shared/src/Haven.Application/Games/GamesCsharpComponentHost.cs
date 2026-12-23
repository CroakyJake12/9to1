using System.Reflection;
using System.Runtime.Loader;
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
    private int _invocations;
    private bool _disposed;
    private bool _readyInvoked;
    private bool _exitInvoked;
    private string? _exitError;
    private IReadOnlyDictionary<string, JsonElement>? _exitValues;

    internal GamesCsharpComponentSession(AssemblyLoadContext context, Type type, object instance, IEnumerable<string> methods)
    {
        _context = context;
        _type = type;
        _instance = instance;
        _methods = new HashSet<string>(methods, StringComparer.Ordinal);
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
        var values = GamesCsharpComponentHost.ReadValues(_type, _instance);
        return new GamesCsharpRunResult(TypeName, methodName, values)
        {
            ReusedInstance = _invocations > 1,
            SessionInvocations = _invocations,
            ReadyInvoked = _readyInvoked
        };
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

    /// <summary>Unloads a session whose OnReady failed without calling OnExit.</summary>
    internal void Abandon()
    {
        if (_disposed) return;
        _disposed = true;
        try { _context.Unload(); } catch { }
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

    public GamesCsharpComponentHost(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
            throw new ArgumentException("The project root is required.", nameof(projectRoot));
        _projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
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
        try
        {
            if ((File.GetAttributes(scriptPath) & FileAttributes.ReparsePoint) != 0)
                throw new GamesCsharpHostException("invalid_script", "The C# component script is a link; the host does not compile linked scripts.");
            if (new FileInfo(scriptPath).Length > MaximumScriptBytes)
                throw new GamesCsharpHostException("script_too_large", "The C# component script exceeds the 2 MiB host limit.");
            source = Utf8.GetString(File.ReadAllBytes(scriptPath));
        }
        catch (GamesCsharpHostException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new GamesCsharpHostException("script_unreadable", "The C# component script could not be read: " + error.Message, error);
        }
        if (source.Contains('\0'))
            throw new GamesCsharpHostException("invalid_script", "The C# component script contains binary content.");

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
            var session = new GamesCsharpComponentSession(context, componentType, instance, component.Methods);
            try { session.InvokeReady(token); }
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

    private string ResolveScript(string script)
    {
        if (Path.IsPathRooted(script) || script.Contains('\\'))
            throw new GamesCsharpHostException("invalid_script", "The C# component script must be project-relative.");
        var full = Path.GetFullPath(Path.Combine(_projectRoot, script.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = _projectRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new GamesCsharpHostException("invalid_script", "The C# component script escapes the project folder.");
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

    private static object ConvertScalar(JsonElement value, Type target, string key)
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
