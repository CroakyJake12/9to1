using Haven.Core.Games;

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
    public const string Extension = GamesCsharpScript.Extension;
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

    public static string ClassName(string stem) => GamesCsharpScript.ClassName(stem);

    /// <summary>The class name the C# file at this path must declare.</summary>
    public static string ClassNameForPath(string relativePath) => GamesCsharpScript.ClassNameForPath(relativePath);
}
