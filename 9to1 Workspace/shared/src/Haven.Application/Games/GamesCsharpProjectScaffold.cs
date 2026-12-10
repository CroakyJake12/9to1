namespace Haven.Application.Games;

/// <summary>Whether a C# gameplay script needs the project settings that let the
/// engine load it. A project whose file list is capped cannot be known to lack
/// them, so that is reported rather than guessed either way.</summary>
public enum GamesCsharpScaffoldDecision { NotNeeded, Needed, ProjectListTruncated }

/// <summary>
/// A C# gameplay script does not run from its .cs file. The engine loads the
/// class from an assembly built from a C# project file, and names that assembly
/// through project.godot's [dotnet] assembly name. A Games-created script in a
/// project that has neither is source the engine can never load, so Games adds
/// both. This is an addition, not a conversion: an existing C# project file and
/// an existing assembly name are reused, and a different declared assembly name
/// is reported instead of replaced. GDScript projects are not affected.
/// </summary>
public static class GamesCsharpProjectScaffold
{
    public const string SdkPrefix = "Godot.NET.Sdk/";
    public const string TargetFrameworkPrefix = "net";
    public const string AssemblySetting = "project/assembly_name";
    public const int MaximumAssemblyNameCharacters = 64;
    private const string Section = "[dotnet]";
    private const string FallbackName = "Game";

    /// <summary>The authoring route just wrote C# gameplay, or the project it is
    /// admitted into already has some. A project file anywhere is reused; several
    /// stay the owner's choice, exactly as LocateProject reports them.</summary>
    public static GamesCsharpScaffoldDecision Decide(GodotProjectSnapshot project, string? writtenScript = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (writtenScript is not null && !GamesCsharpGameplay.IsScript(writtenScript)) return GamesCsharpScaffoldDecision.NotNeeded;
        if (writtenScript is null && !GamesCsharpGameplay.IsGameplayProject(project)) return GamesCsharpScaffoldDecision.NotNeeded;
        var selection = GamesCsharpGameplay.LocateProject(project);
        if (selection.RelativePath is not null || selection.Candidates.Count > 0) return GamesCsharpScaffoldDecision.NotNeeded;
        return project.Truncated
            ? GamesCsharpScaffoldDecision.ProjectListTruncated
            : GamesCsharpScaffoldDecision.Needed;
    }

    /// <summary>An assembly name is a CLR identifier, so it cannot be a path, a
    /// quoted value or anything the project writer would have to escape.</summary>
    public static bool IsAssemblyName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaximumAssemblyNameCharacters) return false;
        if (!char.IsAsciiLetter(name[0]) && name[0] != '_') return false;
        foreach (var character in name)
            if (!char.IsAsciiLetterOrDigit(character) && character != '_') return false;
        return true;
    }

    /// <summary>Derives a usable assembly name from the project's own name so the
    /// owner does not have to invent one. Anything else becomes an underscore,
    /// and an empty or digit-leading result falls back to a stable name.</summary>
    public static string AssemblyName(string? projectName)
    {
        var builder = new System.Text.StringBuilder(MaximumAssemblyNameCharacters);
        foreach (var character in projectName ?? "")
        {
            var safe = char.IsAsciiLetterOrDigit(character) ? character : '_';
            if (safe == '_' && (builder.Length == 0 || builder[^1] == '_')) continue;
            builder.Append(safe);
            if (builder.Length == MaximumAssemblyNameCharacters) break;
        }
        var name = builder.ToString().TrimEnd('_');
        if (name.Length == 0) return FallbackName;
        if (!char.IsAsciiLetter(name[0]) && name[0] != '_')
            name = FallbackName + name;
        return name[..Math.Min(name.Length, MaximumAssemblyNameCharacters)];
    }

    /// <summary>The assembly name project.godot already declares, when it does.
    /// Only the [dotnet] section is read, so a similarly named setting in another
    /// section or a comment does not masquerade as the declared name.</summary>
    public static string? FindAssemblyName(string projectText)
    {
        ArgumentNullException.ThrowIfNull(projectText);
        var dotnet = false;
        foreach (var raw in projectText.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.AsSpan();
            var comment = line.IndexOf(';');
            if (comment >= 0) line = line[..comment];
            line = line.Trim();
            if (line.IsEmpty) continue;
            if (line[0] == '[')
            {
                dotnet = line.SequenceEqual(Section);
                continue;
            }
            if (!dotnet) continue;
            var equals = line.IndexOf('=');
            if (equals < 0) continue;
            if (!line[..equals].Trim().SequenceEqual(AssemblySetting)) continue;
            var value = line[(equals + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            else if (value.Length > 0 && value[0] == '"') return null;
            return value.ToString();
        }
        return null;
    }

    /// <summary>Adds the [dotnet] assembly name while preserving every other
    /// section where possible. A declared name that differs is a conflict: the
    /// caller reuses that name instead of overwriting the project's choice.</summary>
    public static string EnsureDotnetSection(string projectText, string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(projectText);
        if (!IsAssemblyName(assemblyName))
            throw new ArgumentException("A C# assembly name must start with a letter or underscore " +
                "and use only letters, digits or underscores.", nameof(assemblyName));
        var declared = FindAssemblyName(projectText);
        if (declared is not null)
        {
            if (string.Equals(declared, assemblyName, StringComparison.Ordinal)) return projectText;
            throw new InvalidDataException("This project already declares a different C# assembly name. " +
                "Review project.godot; Games did not replace it.");
        }
        var lines = projectText.Replace("\r\n", "\n").Split('\n').ToList();
        var setting = AssemblySetting + "=\"" + assemblyName + "\"";
        var section = lines.FindIndex(line => line.Trim() == Section);
        if (section < 0)
        {
            var text = projectText;
            if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
            if (text.Length > 0 && !text.EndsWith("\n\n", StringComparison.Ordinal)) text += "\n";
            return text + Section + "\n\n" + setting + "\n";
        }
        var end = lines.FindIndex(section + 1, line => line.TrimStart().StartsWith("[", StringComparison.Ordinal));
        if (end < 0) end = lines.Count;
        // The engine writes a blank line under a section header; the setting
        // belongs after it, before the section's own settings. An empty section
        // keeps that separator and gains one after the new setting.
        var index = section + 1;
        while (index < end && lines[index].Length == 0) index++;
        if (index < end) lines.Insert(index, setting);
        else { lines.Insert(index, setting); lines.Insert(index + 1, ""); }
        var result = string.Join('\n', lines);
        if (!result.EndsWith('\n')) result += "\n";
        return result;
    }

    /// <summary>The engine's package version, which is the SDK version a project
    /// restores against. A bounded numeric version only; nothing from the project
    /// is ever written into the project file.</summary>
    public static bool IsSdkVersion(string? version)
    {
        if (string.IsNullOrEmpty(version) || version.Length > 32) return false;
        var parts = 0;
        var digits = 0;
        foreach (var character in version)
        {
            if (character == '.') { if (digits == 0) return false; parts++; digits = 0; continue; }
            if (!char.IsAsciiDigit(character)) return false;
            digits++;
        }
        return parts is 1 or 2 && digits > 0;
    }

    /// <summary>The target framework of the installed .NET SDK, so the project
    /// builds against the runtime this machine actually has.</summary>
    public static bool IsTargetFramework(string? framework)
    {
        if (string.IsNullOrEmpty(framework) || !framework.StartsWith(TargetFrameworkPrefix, StringComparison.Ordinal))
            return false;
        return IsSdkVersion(framework[TargetFrameworkPrefix.Length..]);
    }

    /// <summary>The C# project file the .NET SDK builds into the assembly the
    /// engine loads. It names the engine's own SDK version and the project's
    /// assembly name, exactly the two values project.godot declares.</summary>
    public static string ProjectFileText(string sdkVersion, string targetFramework, string assemblyName)
    {
        if (!IsSdkVersion(sdkVersion))
            throw new InvalidDataException("The C# project file needs the exact game engine SDK version.");
        if (!IsTargetFramework(targetFramework))
            throw new InvalidDataException("The C# project file needs the installed .NET target framework.");
        if (!IsAssemblyName(assemblyName))
            throw new InvalidDataException("The C# project file needs the project's assembly name.");
        return "<Project Sdk=\"" + SdkPrefix + sdkVersion + "\">\n" +
            "  <PropertyGroup>\n" +
            "    <TargetFramework>" + targetFramework + "</TargetFramework>\n" +
            "    <AssemblyName>" + assemblyName + "</AssemblyName>\n" +
            "  </PropertyGroup>\n" +
            "</Project>\n";
    }
}
