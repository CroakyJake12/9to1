namespace Haven.Application.Games;

/// <summary>
/// Games gameplay scripts are C#. A C# script is a real project source file with
/// a Godot node base type; the class name matches its file name, as the engine's
/// C# script loader expects. Existing GDScript files remain readable and editable
/// for imported projects, but GDScript is not a Games gameplay language and is
/// reported as unsupported instead of being presented as an equivalent script.
/// </summary>
public static class GodotGameplayScript
{
    public const string Extension = ".cs";
    public const string DefinitionExtension = ".gd";

    public const string UnsupportedLanguage =
        "GDScript is not supported for Games gameplay. Games gameplay scripts are C#; this existing .gd file stays readable and editable.";

    /// <summary>The path the New script action creates when it receives a bare name.</summary>
    public static string DefaultPath(string typed) => typed.Trim() + Extension;

    public static bool IsDefinition(string relativePath) =>
        Path.GetExtension(relativePath).Equals(DefinitionExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A new C# script with the canonical Godot base type. The class name is the
    /// file stem made into a C# identifier so the saved file is loadable rather
    /// than a file the engine would refuse.
    /// </summary>
    public static string Template(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        var name = ClassName(Path.GetFileNameWithoutExtension(relativePath));
        return "using Godot;\n\npublic partial class " + name + " : Node\n{\n}\n";
    }

    public static string ClassName(string stem)
    {
        var characters = stem.Select(character =>
            char.IsLetterOrDigit(character) || character == '_' ? character : '_').ToArray();
        var name = new string(characters);
        if (name.Length == 0) return "GameScript";
        if (!char.IsLetter(name[0]) && name[0] != '_') name = "_" + name;
        return CSharpKeywords.Contains(name) ? "_" + name : name;
    }

    private static readonly HashSet<string> CSharpKeywords = new(StringComparer.Ordinal)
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
