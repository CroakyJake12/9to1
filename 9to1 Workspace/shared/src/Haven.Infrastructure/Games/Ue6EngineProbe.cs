using System.Text.Json;
using Haven.Application.Games;

namespace Haven.Infrastructure.Games;

/// <summary>Reads the configured Unreal Engine 6 development checkout. Qualification
/// is observation only: it reads bounded metadata files and checks for an editor
/// binary. It never launches the editor, a compiler, a shell or a build tool, and
/// it never opens a project.</summary>
public sealed class Ue6EngineProbe : IUe6EngineProbe
{
    private readonly string? _root;
    private readonly string? _rootError;

    /// <summary>Use the configured installation first. Discover only 9to1's own
    /// install locations and the approved developer checkout, never a project path.</summary>
    public static Ue6EngineProbe Discover()
    {
        var configured = Environment.GetEnvironmentVariable(UnconfiguredUe6EngineProbe.SourceEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured)) return new Ue6EngineProbe(configured);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var managed = ManagedEditorRoot;
        if (Directory.Exists(managed)) return new Ue6EngineProbe(managed);
        if (Path.IsPathFullyQualified(home))
        {
            var local = Path.Combine(home, "Documents", "GitHub", "9to1-games-unreal");
            if (Directory.Exists(local)) return new Ue6EngineProbe(local);
        }
        return new Ue6EngineProbe(null);
    }

    public static string ManagedEditorRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "9to1", "Editors", "UE6", GameEngineFoundation.PinnedUe6EngineVersion);

    public Ue6EngineProbe(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return;
        try
        {
            if (!Path.IsPathFullyQualified(root.Trim()))
            {
                _rootError = "Choose an absolute path to the Unreal Engine 6 source checkout.";
                return;
            }
            var full = Path.GetFullPath(root.Trim());
            if (full.Contains('\0'))
            {
                _rootError = "The configured Unreal Engine 6 source root contains a NUL character.";
                return;
            }
            _root = Path.TrimEndingDirectorySeparator(full);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _rootError = "The configured Unreal Engine 6 source root is not a valid path: " + error.Message;
        }
    }

    public Ue6EngineQualification Qualify()
    {
        var pin = GameEngineFoundation.PinnedUe6Revision;
        if (_root is null)
            return Missing(_rootError ?? "No Unreal Engine 6 source root is configured. Set " +
                UnconfiguredUe6EngineProbe.SourceEnvironmentVariable + " to the pinned 9to1 UE6 checkout to inspect it. " +
                "No qualified UE6 editor, Verse compiler or Play session is available in this build.");

        var versionPath = Path.Combine(_root, "Engine", "Build", "Build.version");
        if (!File.Exists(versionPath))
            return new Ue6EngineQualification(Ue6EngineState.Missing, _root, pin, null, null,
                false, false, false, false, null,
                "No Unreal Engine 6 source tree was found at " + _root +
                ": Engine/Build/Build.version is missing. No qualified UE6 editor, Verse compiler or Play session is available in this build.");

        var revision = ReadRevision(_root);
        var version = ReadVersion(versionPath);
        if (version is null)
            return new Ue6EngineQualification(Ue6EngineState.Incompatible, _root, pin, revision, null,
                true, false, false, false, null,
                "Unreal Engine source at " + _root +
                " has an unreadable Engine/Build/Build.version. Its revision and capability are unqualified.");

        var editorPath = EditorBinary(_root);
        var editorPresent = editorPath is not null && File.Exists(editorPath);
        var executable = editorPresent && IsExecutable(editorPath!);
        var toolchain = HasToolchain(_root);
        var dependencies = File.Exists(Path.Combine(_root, "Engine", "Build", "OneTimeSetupPerformed"));

        if (version.Major != 6)
            return new Ue6EngineQualification(Ue6EngineState.Incompatible, _root, pin, revision, version.Text,
                true, editorPresent, toolchain, dependencies, editorPresent ? editorPath : null,
                "Build.version reports Unreal Engine " + version.Text + ", not major version 6. " +
                "New Games work targets UE6, so this checkout is not a qualified engine.");

        var pinned = GameEngineFoundation.IsQualifiedRevision(revision);
        var revisionDetail = revision is null
            ? "The source revision could not be read from .git/HEAD, so the pinned revision " + Short(pin) + " is unverified"
            : pinned
                ? (string.Equals(revision, pin, StringComparison.OrdinalIgnoreCase)
                    ? "The source is at the pinned revision " + Short(pin)
                    : "The source is at qualified local baseline " + Short(revision) + " whose only delta from pinned revision " +
                      Short(pin) + " preserves the jemalloc build.sh line endings")
                : "The source is at revision " + Short(revision) + ", not the pinned revision " + Short(pin);

        if (!editorPresent || !executable)
        {
            var binaryDetail = editorPath is null
                ? "no UnrealEditor binary location was resolved for this host platform"
                : !editorPresent
                    ? "no editor binary exists at " + editorPath
                    : "the editor binary at " + editorPath + " is not executable";
            var setup = dependencies && toolchain
                ? "Dependency setup and the Linux toolchain marker are present, but the editor is still not built."
                : "The engine dependency setup" + (toolchain ? " is present" : " and Linux toolchain are absent") +
                    " (Engine/Build/OneTimeSetupPerformed " + (dependencies ? "exists" : "is missing") + "), so the editor, Verse compilation and Play are unavailable.";
            return new Ue6EngineQualification(Ue6EngineState.SourceOnly, _root, pin, revision, version.Text,
                true, editorPresent, toolchain, dependencies, editorPresent ? editorPath : null,
                "Unreal Engine " + version.Text + " source is present at " + _root + ". " +
                revisionDetail + "; " + binaryDetail + ". " + setup);
        }

        if (!pinned)
            return new Ue6EngineQualification(Ue6EngineState.Incompatible, _root, pin, revision, version.Text,
                true, editorPresent, toolchain, dependencies, editorPath,
                "An Unreal Engine " + version.Text + " editor binary exists at " + editorPath + ", but " +
                revisionDetail + ". The engine is not a qualified base for this build.");
        if (version.Minor != 0 || version.Patch != 0)
            return new Ue6EngineQualification(Ue6EngineState.Incompatible, _root, pin, revision, version.Text,
                true, editorPresent, toolchain, dependencies, editorPath,
                "The editor at " + editorPath + " reports version " + version.Text +
                ", not the qualified " + GameEngineFoundation.PinnedUe6EngineVersion + " development version.");

        return new Ue6EngineQualification(Ue6EngineState.EditorAvailable, _root, pin, revision, GameEngineFoundation.PinnedUe6EngineVersion,
            true, editorPresent, toolchain, dependencies, editorPath,
            "Unreal Engine " + version.Text + " · " + Short(revision!) + " · " + editorPath);
    }

    private static Ue6EngineQualification Missing(string detail) => new(
        Ue6EngineState.Missing, null, GameEngineFoundation.PinnedUe6Revision, null, null,
        false, false, false, false, null, detail);

    private static string Short(string revision) => revision.Length > 12 ? revision[..12] : revision;

    private static string? EditorBinary(string root)
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(root, "Engine", "Binaries", "Win64", "UnrealEditor.exe");
        if (OperatingSystem.IsLinux())
            return Path.Combine(root, "Engine", "Binaries", "Linux", "UnrealEditor");
        if (OperatingSystem.IsMacOS())
            return Path.Combine(root, "Engine", "Binaries", "Mac", "UnrealEditor.app", "Contents", "MacOS", "UnrealEditor");
        return null;
    }

    private static bool IsExecutable(string path)
    {
        if (!OperatingSystem.IsLinux()) return true;
        try
        {
            return (File.GetUnixFileMode(path) &
                (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static bool HasToolchain(string root)
    {
        var sdkRoot = Environment.GetEnvironmentVariable("LINUX_MULTIARCH_ROOT");
        if (string.IsNullOrWhiteSpace(sdkRoot)) sdkRoot = Environment.GetEnvironmentVariable("UE_SDKS_ROOT");
        if (!string.IsNullOrWhiteSpace(sdkRoot))
        {
            try { if (Directory.Exists(sdkRoot)) return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        var hostRoot = Path.Combine(root, "Engine", "Extras", "ThirdPartyNotUE", "SDKs", "HostLinux", "Linux_x64");
        try
        {
            if (!Directory.Exists(hostRoot)) return false;
            return Directory.EnumerateDirectories(hostRoot).Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private sealed record VersionFacts(int Major, int Minor, int Patch, string Text);

    private static VersionFacts? ReadVersion(string path)
    {
        try
        {
            if (new FileInfo(path).Length > GameEngineFoundation.MaximumMetadataBytes) return null;
            using var document = JsonDocument.Parse(ReadMetadata(path), new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("MajorVersion", out var majorElement) ||
                !root.TryGetProperty("MinorVersion", out var minorElement) ||
                !root.TryGetProperty("PatchVersion", out var patchElement)) return null;
            if (majorElement.ValueKind != JsonValueKind.Number || minorElement.ValueKind != JsonValueKind.Number ||
                patchElement.ValueKind != JsonValueKind.Number) return null;
            if (!majorElement.TryGetInt32(out var major) || !minorElement.TryGetInt32(out var minor) ||
                !patchElement.TryGetInt32(out var patch)) return null;
            if (major < 0 || minor < 0 || patch < 0) return null;
            var branch = root.TryGetProperty("BranchName", out var branchElement) &&
                branchElement.ValueKind == JsonValueKind.String ? branchElement.GetString() : null;
            return new VersionFacts(major, minor, patch,
                major + "." + minor + "." + patch + (string.IsNullOrWhiteSpace(branch) ? "" : " (" + branch + ")"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string ReadMetadata(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > GameEngineFoundation.MaximumMetadataBytes)
            throw new IOException("The UE6 qualification file exceeds its size limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() >= 0)
            throw new IOException("The UE6 qualification file changed during discovery.");
        return System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    private static string? ReadRevision(string root)
    {
        try
        {
            var git = Path.Combine(root, ".git");
            string gitDirectory;
            if (Directory.Exists(git)) gitDirectory = git;
            else if (File.Exists(git))
            {
                var pointer = ReadMetadata(git).Split('\n').FirstOrDefault(line => line.StartsWith("gitdir:", StringComparison.Ordinal));
                if (pointer is null) return null;
                var value = pointer["gitdir:".Length..].Trim();
                if (value.Length == 0 || value.Contains('\0')) return null;
                gitDirectory = Path.IsPathFullyQualified(value) ? value : Path.GetFullPath(Path.Combine(root, value));
            }
            else return null;

            var commonDirectory = gitDirectory;
            var common = Path.Combine(gitDirectory, "commondir");
            if (File.Exists(common))
            {
                var value = ReadMetadata(common).Split('\n')[0].Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    commonDirectory = Path.IsPathFullyQualified(value) ? value : Path.GetFullPath(Path.Combine(gitDirectory, value));
            }

            var head = Path.Combine(gitDirectory, "HEAD");
            if (!File.Exists(head)) return null;
            var text = ReadMetadata(head).Trim();
            if (!text.StartsWith("ref:", StringComparison.Ordinal)) return NormalizeRevision(text);
            var reference = text["ref:".Length..].Trim();
            if (!reference.StartsWith("refs/", StringComparison.Ordinal) ||
                !GamesCanonicalFormat.IsProjectRelativePath(reference) || reference.Contains("..", StringComparison.Ordinal)) return null;

            var direct = Path.Combine(commonDirectory, reference.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(direct)) return NormalizeRevision(ReadMetadata(direct));
            var packed = Path.Combine(commonDirectory, "packed-refs");
            if (!File.Exists(packed)) return null;
            foreach (var line in ReadMetadata(packed).Split('\n'))
            {
                if (line.Length < 42 || line[0] == '#' || line[0] == '^') continue;
                var parts = line.Split(' ', 2);
                if (parts.Length == 2 && string.Equals(parts[1].Trim(), reference, StringComparison.Ordinal))
                    return NormalizeRevision(parts[0]);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? NormalizeRevision(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 40 && trimmed.All(Uri.IsHexDigit) ? trimmed.ToLowerInvariant() : null;
    }
}
