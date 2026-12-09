namespace Haven.Application.Games;

public enum GodotFileKind { Script, Scene, Resource, Asset, Project }
public enum GodotLaunchMode { Editor, Run, Check }

/// <summary>A view of an existing Godot project, never a conversion into the native scene format.</summary>
public sealed record GodotProjectFile(string RelativePath, GodotFileKind Kind, long Bytes, bool CanEdit);
public sealed record GodotProjectSnapshot(string Root, string Name, string? MainScene,
    IReadOnlyList<GodotProjectFile> Files, bool Truncated, IReadOnlyList<string>? Directories = null);
public sealed record GodotSourceSnapshot(string RelativePath, string Text, string Sha256, bool Utf8Bom);
public sealed record GodotRunResult(GodotLaunchMode Mode, int ProcessId, int ExitCode, string Output, bool Stopped, bool OutputTruncated = false)
{
    /// <summary>The owned process returned the expected termination status after Games issued its kill.
    /// A Stop request made after the engine exited does not qualify.</summary>
    public bool ExpectedStopExit { get; init; }
}
/// <summary>Original encoded image bytes with bounded header dimensions; the UI owns decoding and disposal.</summary>
public sealed record GodotAssetPreview(string RelativePath, string MimeType, byte[] Bytes, int Width, int Height);
/// <summary>A live, owned native child window and its current pixel dimensions, held for the entire play process.</summary>
public sealed record GodotEmbeddedWindow(nint Handle, string HandleDescriptor, int Width, int Height);
/// <summary>Identity captured from the exact process started by the owned Godot runner.</summary>
public sealed record GodotOwnedProcess(int ProcessId, long StartTimeUtcTicks);

/// <summary>Only a user-selected project root is admitted. Opening and indexing execute no project code.</summary>
public interface IGodotProjectWorkspace
{
    Task<GodotProjectSnapshot> OpenAsync(string selectedPath, CancellationToken token = default);
    Task<GodotSourceSnapshot> ReadAsync(string root, string relativePath, CancellationToken token = default);
    Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default);
}

/// <summary>Explicit, non-overwriting additions to an existing Godot project. Parent folders must already exist.</summary>
public interface IGodotProjectFileOperations
{
    Task<GodotSourceSnapshot> CreateSourceAsync(string root, string relativePath, string text, CancellationToken token = default);
    Task CreateDirectoryAsync(string root, string relativePath, CancellationToken token = default);
    Task<GodotProjectFile> ImportAssetAsync(string root, string sourcePath, string relativePath, CancellationToken token = default);
    Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string relativePath, CancellationToken token = default);
}

/// <summary>A retained original saved C# file; never a compiler, an execution
/// permission or authority to edit the script.</summary>
public interface IGodotAttachedScriptReadWitness : IDisposable
{
    Task<GodotSourceSnapshot> ReadSavedAsync(CancellationToken token = default);
    void DemandCurrent();
}

public interface IGodotAttachedScriptReadOwner
{
    bool SupportsAttachedCsharpReadWitness { get; }
    IGodotAttachedScriptReadWitness RetainAttachedCsharpRead(string root, GodotProjectFile exactFile,
        CancellationToken token = default);
}

/// <summary>A bounded one-shot copy of an existing, selected regular project asset.</summary>
public interface IGodotProjectAssetCopySession : IAsyncDisposable
{
    Task<GodotProjectFile> CopyAsync(string newFileName, CancellationToken token = default);
}

public interface IGodotProjectAssetCopy
{
    bool CanCopyAsset(GodotProjectFile file);
    IGodotProjectAssetCopySession OpenAssetCopy(string root, GodotProjectFile file, CancellationToken token = default);
}

/// <summary>Copies one saved text scene alongside the original, without overwriting or moving it.</summary>
public interface IGodotProjectSceneCopy
{
    Task<GodotSourceSnapshot> CopySceneAsync(string root, GodotSourceSnapshot expected,
        string destinationRelativePath, CancellationToken token = default);
}

/// <summary>The result of an approved project-file relocation. The old path no longer
/// exists and the bytes were not rewritten; saved references must already be settled.</summary>
public sealed record GodotProjectFileRelocation(string OldRelativePath, string NewRelativePath);

/// <summary>Rename and move inside one admitted project. A relocation never
/// overwrites another file or folder and is refused while a saved project file
/// still names the old path, because Games does not rewrite owner references.
/// The project.godot and project.9to1game entry points themselves cannot move.</summary>
public interface IGodotProjectFileRelocation
{
    /// <summary>Saved text project files that name the path (or anything inside it
    /// for a folder, including text saved inside that folder). Throws when the
    /// project cannot be checked completely.</summary>
    Task<IReadOnlyList<string>> FindReferencesAsync(string root, string relativePath, CancellationToken token = default);
    Task<GodotProjectFileRelocation> MoveAsync(string root, string relativePath, string destinationRelativePath, CancellationToken token = default);
}

/// <summary>Bootstrap of a new game project inside a user-selected empty local
/// folder: the engine project and the 9to1 manifest are published together, then
/// the caller adds the initial scene through IGodotProjectFileOperations, because
/// those operations deliberately require an existing project. An existing file is
/// never replaced, and a failed manifest publication removes only the files this
/// operation just wrote.</summary>
public interface IGodotProjectBootstrap
{
    Task<GodotSourceSnapshot> CreateProjectAsync(string selectedFolder, string projectName,
        string mainSceneRelativePath, CancellationToken token = default);
}

/// <summary>Admitted 9to1 manifest identity for an existing game project.</summary>
public sealed record GodotProjectManifestSnapshot(string Root, string RelativePath, string Id,
    string Name, string EngineProject);

/// <summary>Explicit, user-requested conversion of an existing engine project to a
/// 9to1 game project. Only the manifest is added; the engine project is never
/// modified, replaced or forced to change format.</summary>
public interface IGodotProjectManifestWriter
{
    Task<GodotProjectManifestSnapshot> CreateManifestAsync(string root, string projectName,
        CancellationToken token = default);
}

/// <summary>The trusted level runtime installed into a project when an owner configures
/// level lighting. Installing is explicit and non-destructive: an existing different
/// script or a conflicting `Level` autoload is reported, never replaced.</summary>
public sealed record GodotLevelRuntimeSnapshot(string Root, string RelativePath,
    bool ScriptCreated, bool ProjectUpdated, bool ScriptUpdated = false);

public interface IGodotLevelRuntimeInstaller
{
    Task<GodotLevelRuntimeSnapshot> EnsureLevelRuntimeAsync(string root, CancellationToken token = default);
}

/// <summary>The C# project file and the project.godot assembly name that let the
/// engine load the C# gameplay an authoring route just wrote. Both are additions
/// to the project's own files: an existing project file and an existing
/// assembly name are reused, never replaced.</summary>
public sealed record GodotCsharpProjectSnapshot(string Root, string ProjectFile, string AssemblyName,
    bool ProjectFileCreated, bool ProjectUpdated);

public interface IGodotCsharpProjectScaffolder
{
    Task<GodotCsharpProjectSnapshot> EnsureCsharpProjectAsync(string root, string sdkVersion,
        string targetFramework, string? projectName = null, CancellationToken token = default);
}

/// <summary>
/// Optional admission information from the actual source-file writer. This is the maximum
/// UTF-8 byte count of the text supplied to CreateSourceAsync; the writer must already reserve
/// any BOM or other encoding overhead. It is not a write grant or a capacity reservation, and
/// CreateSourceAsync remains authoritative for content, path, cancellation and publication.
/// Absence of this capability means the writer has not advertised a source capacity.
/// </summary>
public interface IGodotSourceWriteCapacity
{
    long MaximumSourceUtf8Bytes { get; }
}
