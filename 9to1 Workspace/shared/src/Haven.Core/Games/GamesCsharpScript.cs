namespace Haven.Core.Games;

/// <summary>
/// Games gameplay source is C#. The engine's C# script loader binds a script to the
/// class whose name matches its file name, so gameplay templates and generated graph
/// output derive one canonical identifier from the destination file stem. Existing
/// GDScript files stay readable project sources, but they are not gameplay scripts.
/// </summary>
public static class GamesCsharpScript
{
    public const string Extension = ".cs";

    /// <summary>The class name a file at this project-relative path must declare.</summary>
    public static string ClassNameForPath(string relativePath) =>
        ClassName(Path.GetFileNameWithoutExtension(relativePath));

    /// <summary>
    /// The file stem made into a C# identifier: only ASCII letters, digits and
    /// underscores survive, the first character cannot be a digit and a keyword is
    /// prefixed. The result is therefore loadable rather than rejected by the engine.
    /// </summary>
    public static string ClassName(string stem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stem);
        var characters = stem.Select(character =>
            character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_'
                ? character : '_').ToArray();
        var name = new string(characters);
        if (!name.Any(character => character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')))
            return "GameScript";
        if (name[0] is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_')) name = "_" + name;
        if (name.Length > 128) name = name[..128];
        return Keywords.Contains(name) ? "_" + name : name;
    }

    /// <summary>
    /// A generated class name must be a plain ASCII identifier and cannot be a C#
    /// keyword, so injected text cannot become part of the emitted declaration.
    /// </summary>
    public static bool IsIdentifier(string? name) =>
        name is { Length: > 0 and <= 128 } && name.All(character =>
            character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') &&
        name[0] is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_' && !Keywords.Contains(name);

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
        "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
        "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
        "void", "volatile", "while"
    };
}
