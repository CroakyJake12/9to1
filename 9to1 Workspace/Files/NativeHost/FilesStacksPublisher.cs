using System.Security.Cryptography;
using Haven.Application;
using HavenOS.Apps.Dev;
using HavenOS.Apps.Stacks;

namespace HavenOS.Files.NativeHost;

/// <summary>
/// Production Files-to-Stacks publisher: the owning-app creation router for Stacks.
/// A Build-created project becomes discoverable in the real Files provider as a
/// child folder of the configured Stacks app folder, bound to a durable Stack
/// project (manifest + roots) created through <see cref="StackEngine"/> over
/// <see cref="JsonFileStackProjectStore"/>. The Files folder hierarchy
/// (<see cref="DurableDriveProvider"/>) and directory bindings
/// (<see cref="FilesWorkspaceDirectoryResolver"/>) remain the canonical folder
/// authorities; the Stack manifest remains the canonical project authority and
/// carries the exact source-folder registration when a project was registered
/// from an existing Build folder. No parallel store is invented and no caller
/// path is accepted: every physical directory is resolved from an existing
/// Files-backed folder binding under the current verified Home actor.
///
/// Create/register (mutating) and observe/reopen (read-only) are separate
/// authorities. Observation loads the borrowed original source only: it never
/// creates the writer fence, a folder, a binding or any bytes.
/// </summary>
public sealed class FilesStacksPublisher : IFilesOwningAppCreationRouter
{
    private const int MaximumCapturedFiles = 2000;
    private const long MaximumCapturedTotalBytes = 32L * 1024 * 1024;
    private const long MaximumCapturedFileBytes = 32L * 1024 * 1024;
    private const long MaximumManifestBytes = 128L * 1024 * 1024;
    private static readonly HashSet<string> ExcludedTopLevelDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".branches", ".source", ".roots", ".9to1-files", "bin", "obj",
    };

    private readonly NativeFilesWorkspaceAuthority _workspaces;

    public FilesStacksPublisher(NativeFilesWorkspaceAuthority workspaces)
    {
        _workspaces = workspaces ?? throw new ArgumentNullException(nameof(workspaces));
    }

    /// <summary>Result of a successful create/register publication.</summary>
    public sealed record Registration(
        FilesStackProjectReference Reference,
        Guid FilesStoreId,
        Guid StacksRootFolderId,
        string ProjectName,
        string PhysicalDirectory,
        Guid MainDomainId,
        Guid ActiveDomainId,
        long RevisionSequence,
        string ManifestSha256,
        string RootsSha256,
        StackFilesSourceRegistration? SourceRegistration,
        DeveloperProjectReference? SourceProjectReference);

    /// <summary>Read-only observation of a published Stack project. The retained
    /// engine/source receipt is private custody for revalidation only; exposing
    /// this record grants no access by itself.</summary>
    public sealed class Observation
    {
        internal Observation(Registration registration, Guid projectId, HostedItemId backingFolderId, string folderRevision,
            StackPersistedSourceObservation source, StackEngine engine, AuthenticatedResourceActor actor)
        {
            Registration = registration;
            ProjectId = projectId;
            BackingFolderId = backingFolderId;
            FolderRevision = folderRevision;
            Source = source;
            Engine = engine;
            Actor = actor;
        }

        public Registration Registration { get; }
        public Guid ProjectId { get; }
        public HostedItemId BackingFolderId { get; }
        public string FolderRevision { get; }
        public StackPersistedSourceObservation Source { get; }
        internal StackEngine Engine { get; }
        internal AuthenticatedResourceActor Actor { get; }
    }

    // ---- IFilesOwningAppCreationRouter -------------------------------------------------

    /// <summary>Artifact creation stays with the existing owning-app native flows
    /// (boards, canvas, documents). This router honestly refuses rather than
    /// fabricating an artifact identity.</summary>
    public Task<FilesResult<FilesArtifactReference>> CreateArtifactAsync(
        FilesArtifactCreateRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Fail<FilesArtifactReference>(FilesErrorCode.ProviderCapabilityUnsupported,
            "Artifact creation is performed by the owning app's native creation flow, not this Stacks router.",
            "CreateArtifact"));

    public async Task<FilesResult<FilesStackProjectReference>> CreateStackAsync(
        FilesStackCreateRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var workspace = await _workspaces.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
            if (workspace is null)
                return Fail<FilesStackProjectReference>(FilesErrorCode.ProviderUnavailable,
                    "No verified Files workspace is configured for the current profile.", "CreateStack");
            var created = await CreateStackAsync(request, workspace.Actor, cancellationToken).ConfigureAwait(false);
            return created.IsSuccess
                ? FilesResult<FilesStackProjectReference>.Success(created.Value!.Reference)
                : Fail<FilesStackProjectReference>(created.Error!.Code, created.Error.Message, "CreateStack");
        }
        catch (PublisherFailure failure) { return Fail<FilesStackProjectReference>(failure.Error.Code, failure.Error.Message, "CreateStack"); }
        catch (StackFailureException failure) { return Map<FilesStackProjectReference>(failure, "CreateStack"); }
    }

    // ---- Core create/register ----------------------------------------------------------

    /// <summary>
    /// Contract semantics: with <see cref="FilesStackCreateRequest.RegisterExistingSource"/>
    /// false, <see cref="FilesStackCreateRequest.FolderId"/> must be the configured
    /// Stacks root folder and <see cref="FilesStackCreateRequest.ProjectName"/> names the
    /// new project folder under it. With true, FolderId is an existing backed folder
    /// (a Build project folder or an already-published Stacks child) and ProjectName,
    /// when given, must equal that folder's name. Retrying the same request recovers
    /// the same backing folder, binding, manifest and project identity.
    /// </summary>
    public async Task<FilesResult<Registration>> CreateStackAsync(
        FilesStackCreateRequest request, AuthenticatedResourceActor expectedActor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(expectedActor);
        try
        {
            var context = await RequireContextAsync(expectedActor, cancellationToken).ConfigureAwait(false);
            if (request.FolderId.Value == Guid.Empty)
                throw Failure(FilesErrorCode.InvalidName, "Select a canonical Files folder.", "CreateStack");
            if (!request.RegisterExistingSource)
            {
                if (request.FolderId != context.RootFolder.Id)
                    throw Failure(FilesErrorCode.InvalidState,
                        "A new Stack is created under the configured Stacks folder. Select that folder as the parent.", "CreateStack");
                if (!StackFilesSourceRegistration.IsSingleName(request.ProjectName))
                    throw Failure(FilesErrorCode.InvalidName, "A new Stack needs a single-component project name.", "CreateStack");
                return FilesResult<Registration>.Success(await PublishAsync(context, request.ProjectName!,
                    source: null, captureSource: false, cancellationToken).ConfigureAwait(false));
            }

            var source = await ResolveExistingSourceAsync(context, request.FolderId, cancellationToken).ConfigureAwait(false);
            if (request.ProjectName is not null && !StringComparer.Ordinal.Equals(request.ProjectName, source.Folder.Name))
                throw Failure(FilesErrorCode.InvalidName,
                    "The project name does not match the selected backing folder.", "CreateStack");
            return FilesResult<Registration>.Success(await PublishAsync(context, source.Folder.Name,
                source, captureSource: !source.Self, cancellationToken).ConfigureAwait(false));
        }
        catch (PublisherFailure failure) { return FailureResult<Registration>(failure.Error); }
        catch (StackFailureException failure) { return Map<Registration>(failure, "CreateStack"); }
    }

    /// <summary>Register (or recover) the Stacks publication for one already-registered
    /// Build project. The Build folder is resolved through its exact
    /// <c>dev.project.&lt;id&gt;</c> directory binding; its physical source files are
    /// captured into the Stack main-domain tree in the same idempotent operation.
    /// The original Build project folder and files are preserved unchanged.</summary>
    public async Task<FilesResult<Registration>> RegisterExistingBuildProjectAsync(
        DeveloperProjectReference reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var workspace = await _workspaces.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        if (workspace is null)
            return Fail<Registration>(FilesErrorCode.ProviderUnavailable,
                "No verified Files workspace is configured for the current profile.", "RegisterStack");
        return await RegisterExistingBuildProjectAsync(reference, workspace.Actor, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FilesResult<Registration>> RegisterExistingBuildProjectAsync(
        DeveloperProjectReference reference, AuthenticatedResourceActor expectedActor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(expectedActor);
        try
        {
            var context = await RequireContextAsync(expectedActor, cancellationToken).ConfigureAwait(false);
            var source = await ResolveBuildSourceAsync(context, reference, cancellationToken).ConfigureAwait(false);
            return FilesResult<Registration>.Success(await PublishAsync(context, source.Folder.Name,
                source, captureSource: true, cancellationToken).ConfigureAwait(false));
        }
        catch (PublisherFailure failure) { return FailureResult<Registration>(failure.Error); }
        catch (StackFailureException failure) { return Map<Registration>(failure, "RegisterStack"); }
    }

    // ---- Read-only observation / reopen -------------------------------------------------

    public async Task<FilesResult<Observation>> ObserveStackAsync(
        HostedItemId backingFolderId, CancellationToken cancellationToken)
    {
        var workspace = await _workspaces.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        if (workspace is null)
            return Fail<Observation>(FilesErrorCode.ProviderUnavailable,
                "No verified Files workspace is configured for the current profile.", "ObserveStack");
        return await ObserveStackAsync(backingFolderId, workspace.Actor, expectedProjectId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Observe a published Stack project without writing anything: the
    /// borrowed original source is loaded through the existing writer fence
    /// (which registration created), never by creating it.</summary>
    public async Task<FilesResult<Observation>> ObserveStackAsync(
        HostedItemId backingFolderId, AuthenticatedResourceActor expectedActor, Guid? expectedProjectId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedActor);
        try
        {
            var context = await RequireContextAsync(expectedActor, cancellationToken).ConfigureAwait(false);
            var observation = await ObserveCoreAsync(context, backingFolderId, expectedProjectId, cancellationToken).ConfigureAwait(false);
            await DemandCurrentAsync(context, cancellationToken).ConfigureAwait(false);
            return FilesResult<Observation>.Success(observation);
        }
        catch (PublisherFailure failure) { return FailureResult<Observation>(failure.Error); }
        catch (StackFailureException failure) { return Map<Observation>(failure, "ObserveStack"); }
        catch (UnauthorizedAccessException failure)
        {
            return Fail<Observation>(FilesErrorCode.PermissionDenied, failure.Message, "ObserveStack");
        }
    }

    /// <summary>Revalidate a previously issued observation: the exact engine receipt,
    /// the folder/binding/source-link currentness, and a fresh borrowed readback
    /// must all still agree. Any stale, moved, replaced or foreign state fails.</summary>
    public async Task<FilesResult<Observation>> RevalidateObservationAsync(
        Observation observation, AuthenticatedResourceActor expectedActor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(expectedActor);
        try
        {
            if (observation.Actor != expectedActor)
                return Fail<Observation>(FilesErrorCode.PermissionDenied,
                    "The observation was issued to a different actor.", "ObserveStack");
            await observation.Engine.RevalidatePersistedSourceAsync(
                observation.Source, ViewActor(expectedActor), cancellationToken).ConfigureAwait(false);
            var fresh = await ObserveStackAsync(observation.BackingFolderId, expectedActor,
                observation.ProjectId, cancellationToken).ConfigureAwait(false);
            if (!fresh.IsSuccess) return fresh;
            var current = fresh.Value!;
            if (current.Registration.ManifestSha256 != observation.Registration.ManifestSha256 ||
                current.Registration.RootsSha256 != observation.Registration.RootsSha256 ||
                current.FolderRevision != observation.FolderRevision ||
                current.Registration.PhysicalDirectory != observation.Registration.PhysicalDirectory)
                return Fail<Observation>(FilesErrorCode.RevisionConflict,
                    "The Stack project changed since this observation. Reopen it before continuing.", "ObserveStack");
            return fresh;
        }
        catch (PublisherFailure failure) { return FailureResult<Observation>(failure.Error); }
        catch (StackFailureException failure) { return Map<Observation>(failure, "ObserveStack"); }
        catch (UnauthorizedAccessException failure)
        {
            return Fail<Observation>(FilesErrorCode.PermissionDenied, failure.Message, "ObserveStack");
        }
    }

    // ---- Publication core ---------------------------------------------------------------

    private async Task<Registration> PublishAsync(PublishContext context, string projectName,
        SourceInfo? source, bool captureSource, CancellationToken cancellationToken)
    {
        ValidateProjectName(projectName);
        string destination = Path.Combine(context.RootBinding.DirectoryPath, projectName);
        if (Path.GetDirectoryName(destination) != context.RootBinding.DirectoryPath)
            throw Failure(FilesErrorCode.InvalidName, "The Stack project folder must sit directly under the Stacks folder.", "CreateStack");

        var children = await ListChildrenAsync(context, cancellationToken).ConfigureAwait(false);
        var folder = children.FirstOrDefault(child => StringComparer.OrdinalIgnoreCase.Equals(child.Name, projectName));
        bool folderExisted = folder is not null;
        if (folder is not null)
        {
            ValidateOwnedFolder(context, folder, "CreateStack");
            if (folder.ParentId != context.RootFolder.Id)
                throw Failure(FilesErrorCode.InvalidState, "The Stack project folder is not under the configured Stacks folder.", "CreateStack");
        }
        else
        {
            folder = await CreateChildFolderAsync(context, projectName, cancellationToken).ConfigureAwait(false);
        }

        var (engine, store, projectId, manifest) = await EnsureStackProjectAsync(
            context, destination, projectName, cancellationToken).ConfigureAwait(false);
        var author = AuthorActor(context.Actor);

        if (source is not null && !source.Self)
        {
            string? relative = StackFilesSourceRegistration.RelativeToRoot(
                context.Workspace.Configuration.RootDirectory, source.Binding.DirectoryPath);
            if (relative is null)
                throw Failure(FilesErrorCode.InvalidState,
                    "The source folder is outside the Files workspace root and cannot be registered.", "CreateStack");
            var link = new StackFilesSourceRegistration(
                context.Workspace.Configuration.StoreId, folder.Id.Value, source.Folder.Id.Value,
                source.DevProjectId ?? Guid.Empty, source.Folder.Name, relative);
            await EnsureSourceRegistrationAsync(context, engine, store, source, link, author, cancellationToken)
                .ConfigureAwait(false);
            manifest = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
            ValidateRegistrationLink(manifest, folder.Id, link);
        }
        else if (source is null && (manifest.FilesSourceRegistrations ?? []).Any(link => link.BackingFolderId == folder.Id.Value))
        {
            throw Failure(FilesErrorCode.InvalidState,
                "This Stack project already has a source registration. Observe it instead of creating a pure Stack project.", "CreateStack");
        }
        projectId = manifest.ProjectId;

        await DemandCurrentAsync(context, cancellationToken).ConfigureAwait(false);
        await EnsureChildBindingAsync(context, folder, destination, cancellationToken).ConfigureAwait(false);

        if (captureSource && source is not null)
        {
            await DemandOwnedWriteCurrentAsync(context, source, cancellationToken).ConfigureAwait(false);
            await engine.OpenProjectAsync(cancellationToken).ConfigureAwait(false);
            await CaptureSourceAsync(engine, manifest.MainDomainId, source.Binding.DirectoryPath, author, cancellationToken)
                .ConfigureAwait(false);
        }

        await DemandCurrentAsync(context, cancellationToken).ConfigureAwait(false);
        var currentFolder = await GetFolderAsync(context, folder.Id, cancellationToken).ConfigureAwait(false);
        if (currentFolder != folder)
            throw Failure(FilesErrorCode.RevisionConflict, "The Stack backing folder changed during publication.", "CreateStack");
        var binding = await ResolveChildBindingAsync(context, folder.Id, cancellationToken).ConfigureAwait(false);
        if (!SamePath(binding.DirectoryPath, destination))
            throw Failure(FilesErrorCode.RevisionConflict, "The Stack directory binding changed during publication.", "CreateStack");

        manifest = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
        if (manifest.ProjectId != projectId || !StringComparer.Ordinal.Equals(manifest.Name, projectName))
            throw Failure(FilesErrorCode.IntegrityFailed, "The published Stack manifest does not match the backing folder.", "CreateStack");

        return new Registration(
            new FilesStackProjectReference(projectId.ToString("D"), folder.Id, folderExisted),
            context.Workspace.Configuration.StoreId, context.RootFolder.Id.Value, projectName, destination,
            manifest.MainDomainId, manifest.ActiveDomainId ?? manifest.MainDomainId, manifest.RevisionSequence,
            await HashFileAsync(ManifestPath(destination), cancellationToken).ConfigureAwait(false),
            await HashFileAsync(RootsPath(destination), cancellationToken).ConfigureAwait(false),
            source is null ? null : manifest.FilesSourceRegistrations?.SingleOrDefault(link => link.BackingFolderId == folder.Id.Value),
            source?.DevReference);
    }

    private async Task<Observation> ObserveCoreAsync(PublishContext context, HostedItemId backingFolderId,
        Guid? expectedProjectId, CancellationToken cancellationToken)
    {
        if (backingFolderId.Value == Guid.Empty || backingFolderId == context.RootFolder.Id)
            throw Failure(FilesErrorCode.ItemNotFound, "Select a published Stack project folder.", "ObserveStack");
        var folder = await GetFolderAsync(context, backingFolderId, cancellationToken).ConfigureAwait(false);
        ValidateOwnedFolder(context, folder, "ObserveStack");
        if (folder.Kind != HostedItemKind.Folder || folder.ParentId != context.RootFolder.Id ||
            folder.CurrentRevisionId is null)
            throw Failure(FilesErrorCode.PermissionDenied,
                "The selected folder is not a directly registered Stack project under the Stacks folder.", "ObserveStack");

        string destination = Path.Combine(context.RootBinding.DirectoryPath, folder.Name);
        var binding = await ResolveChildBindingAsync(context, folder.Id, cancellationToken).ConfigureAwait(false);
        if (!SamePath(binding.DirectoryPath, destination))
            throw Failure(FilesErrorCode.RevisionConflict, "The Stack directory binding does not match its backing folder.", "ObserveStack");

        var store = new JsonFileStackProjectStore(destination);
        var manifest = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
        if (!StringComparer.Ordinal.Equals(manifest.Name, folder.Name))
            throw Failure(FilesErrorCode.IntegrityFailed, "The Stack manifest name does not match its backing folder.", "ObserveStack");
        if (expectedProjectId is { } expected && manifest.ProjectId != expected)
            throw Failure(FilesErrorCode.RevisionConflict, "The observed source belongs to another project.", "ObserveStack");

        var link = (manifest.FilesSourceRegistrations ?? []).SingleOrDefault(value => value.BackingFolderId == folder.Id.Value);
        if (link is not null)
            await ValidateSourceLinkCurrentAsync(context, link, cancellationToken).ConfigureAwait(false);
        if ((manifest.FilesSourceRegistrations ?? []).Any(value => value.BackingFolderId != folder.Id.Value &&
                value.SourceFolderId == folder.Id.Value))
            throw Failure(FilesErrorCode.IntegrityFailed, "This folder is registered as another project's source.", "ObserveStack");

        var engine = new StackEngine(store);
        Guid domainId = manifest.ActiveDomainId ?? manifest.MainDomainId;
        var source = await engine.ObserveBorrowedPersistedSourceAsync(
            manifest.ProjectId, domainId, ViewActor(context.Actor), cancellationToken).ConfigureAwait(false);

        var registration = new Registration(
            new FilesStackProjectReference(manifest.ProjectId.ToString("D"), folder.Id, true),
            context.Workspace.Configuration.StoreId, context.RootFolder.Id.Value, folder.Name, destination,
            manifest.MainDomainId, domainId, manifest.RevisionSequence,
            await HashFileAsync(ManifestPath(destination), cancellationToken).ConfigureAwait(false),
            await HashFileAsync(RootsPath(destination), cancellationToken).ConfigureAwait(false),
            link, null);
        return new Observation(registration, manifest.ProjectId, folder.Id, folder.CurrentRevisionId!.Value.ToString(), source, engine, context.Actor);
    }

    private async Task EnsureSourceRegistrationAsync(PublishContext context, StackEngine engine,
        JsonFileStackProjectStore store, SourceInfo source,
        StackFilesSourceRegistration link, StackActor author, CancellationToken cancellationToken)
    {
        var manifest = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
        var existing = manifest.FilesSourceRegistrations ?? [];
        if (existing.Any(value => value == link)) return;
        if (existing.Any(value => value.BackingFolderId == link.BackingFolderId || value.SourceFolderId == link.SourceFolderId))
            throw Failure(FilesErrorCode.IntegrityFailed,
                "This Stack project already has a different source registration for that folder.", "CreateStack");
        await DemandOwnedWriteCurrentAsync(context, source, cancellationToken).ConfigureAwait(false);
        await engine.OpenProjectAsync(cancellationToken).ConfigureAwait(false);
        await engine.RegisterFilesSourceAsync(link, author,
            async token =>
            {
                try { await DemandOwnedWriteCurrentAsync(context, source, token).ConfigureAwait(false); return true; }
                catch { return false; }
            }, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateRegistrationLink(StackManifest manifest, HostedItemId backingFolderId,
        StackFilesSourceRegistration expected)
    {
        var link = (manifest.FilesSourceRegistrations ?? []).SingleOrDefault(value => value.BackingFolderId == backingFolderId.Value)
            ?? throw Failure(FilesErrorCode.IntegrityFailed, "The published source registration is missing.", "CreateStack");
        if (link != expected)
            throw Failure(FilesErrorCode.IntegrityFailed, "The published source registration differs from the reviewed registration.", "CreateStack");
    }

    private async Task<(StackEngine Engine, JsonFileStackProjectStore Store, Guid ProjectId, StackManifest Manifest)>
        EnsureStackProjectAsync(PublishContext context, string destination, string projectName, CancellationToken cancellationToken)
    {
        var store = new JsonFileStackProjectStore(destination);
        string manifestPath = ManifestPath(destination);
        if (File.Exists(manifestPath))
        {
            var manifest = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
            if (!StringComparer.Ordinal.Equals(manifest.Name, projectName))
                throw Failure(FilesErrorCode.IntegrityFailed, "The existing Stack manifest belongs to a different folder name.", "CreateStack");
            return (new StackEngine(store), store, manifest.ProjectId, manifest);
        }
        if (File.Exists(destination) || Directory.Exists(destination))
            throw Failure(FilesErrorCode.InvalidState,
                "The Stack destination already exists without a Stack manifest. It was preserved and will not be adopted.", "CreateStack");
        await DemandCurrentAsync(context, cancellationToken).ConfigureAwait(false);
        var engine = new StackEngine(store);
        var created = await engine.CreateProjectAsync(
            new StackProjectConfiguration(projectName, StackStorageMode.Files, destination),
            AuthorActor(context.Actor), cancellationToken).ConfigureAwait(false);
        var published = await LoadBorrowedManifestAsync(store, cancellationToken).ConfigureAwait(false);
        if (published.ProjectId != created.ProjectId)
            throw Failure(FilesErrorCode.IntegrityFailed, "The created Stack manifest identity differs from its creation receipt.", "CreateStack");
        return (engine, store, published.ProjectId, published);
    }

    // ---- Source capture -------------------------------------------------------------------

    private async Task CaptureSourceAsync(StackEngine engine, Guid mainDomainId, string sourcePhysical,
        StackActor author, CancellationToken cancellationToken)
    {
        var files = EnumerateSourceFiles(sourcePhysical);
        var tree = await engine.GetEffectiveTreeAsync(mainDomainId, author, cancellationToken).ConfigureAwait(false);
        var mutations = new List<StackMutation>();
        foreach (var (relative, bytes) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!tree.Files.TryGetValue(relative, out var current) || !current.Content.AsSpan().SequenceEqual(bytes))
                mutations.Add(new StackMutation(StackMutationKind.Upsert, relative,
                    new StackResource(bytes, StackVisibility.Private, IsBinary(bytes))));
        }
        foreach (string path in tree.Files.Keys)
            if (!files.ContainsKey(path))
                mutations.Add(new StackMutation(StackMutationKind.Delete, path));
        if (mutations.Count == 0) return;
        foreach (var mutation in mutations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await engine.ApplyChangeAsync(mainDomainId, mutation, author, cancellationToken).ConfigureAwait(false);
        }
        await engine.CreateCommitAsync(mainDomainId, "Register existing Build source", author, null, cancellationToken)
            .ConfigureAwait(false);
    }

    private Dictionary<string, byte[]> EnumerateSourceFiles(string sourcePhysical)
    {
        if (!IsDirectDirectory(sourcePhysical))
            throw Failure(FilesErrorCode.DestinationUnavailable, "The source folder materialisation is unavailable.", "CreateStack");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        void Walk(string directory, string prefix, bool topLevel)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory).OrderBy(static value => value, StringComparer.Ordinal))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw Failure(FilesErrorCode.IntegrityFailed,
                        "The source contains a redirected entry; registration was refused and source was preserved.", "CreateStack");
                string name = Path.GetFileName(entry);
                string relative = prefix.Length == 0 ? name : prefix + "/" + name;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (topLevel && ExcludedTopLevelDirectories.Contains(name)) continue;
                    Walk(entry, relative, topLevel: false);
                    continue;
                }
                long length = new FileInfo(entry).Length;
                if (length > MaximumCapturedFileBytes || files.Count >= MaximumCapturedFiles ||
                    (total += length) > MaximumCapturedTotalBytes)
                    throw Failure(FilesErrorCode.InvalidState,
                        "The source is too large to register exactly; it was preserved and no capture was published.", "CreateStack");
                string normalized;
                try { normalized = StackPath.Normalize(relative); }
                catch (StackFailureException failure) { throw Failure(FilesErrorCode.InvalidName, failure.Message, "CreateStack"); }
                files[normalized] = File.ReadAllBytes(entry);
            }
        }
        Walk(sourcePhysical, "", topLevel: true);
        return files;
    }

    private static bool IsBinary(byte[] bytes)
    {
        int probe = Math.Min(bytes.Length, 8000);
        for (int index = 0; index < probe; index++)
            if (bytes[index] == 0) return true;
        return false;
    }

    // ---- Context, folder and binding helpers ----------------------------------------------

    private sealed record PublishContext(
        NativeFilesWorkspace Workspace,
        AuthenticatedResourceActor Actor,
        Guid Profile,
        HostedItemMetadata RootFolder,
        FilesWorkspaceDirectoryBinding RootBinding);

    private sealed record SourceInfo(
        HostedItemMetadata Folder,
        FilesWorkspaceDirectoryBinding Binding,
        Guid? DevProjectId,
        DeveloperProjectReference? DevReference,
        bool Self = false);

    private sealed class PublisherFailure(FilesError error) : Exception(error.Message)
    {
        public FilesError Error { get; } = error;
    }

    private static PublisherFailure Failure(FilesErrorCode code, string message, string action) =>
        new(new FilesError(code, message, "9to1.Files." + action, null,
            code is FilesErrorCode.RevisionConflict or FilesErrorCode.NameConflict or FilesErrorCode.PermissionRequired,
            code is FilesErrorCode.RevisionConflict));

    private static FilesResult<T> FailureResult<T>(FilesError error) => FilesResult<T>.Failure(error);

    private static FilesResult<T> Fail<T>(FilesErrorCode code, string message, string action) =>
        FailureResult<T>(Failure(code, message, action).Error);

    private static FilesResult<T> Map<T>(StackFailureException failure, string action)
    {
        var code = failure.Code switch
        {
            StackFailureCode.PermissionDenied => FilesErrorCode.PermissionDenied,
            StackFailureCode.RevisionConflict => FilesErrorCode.RevisionConflict,
            StackFailureCode.DuplicateIdentity => FilesErrorCode.NameConflict,
            StackFailureCode.SourceCorrupt or StackFailureCode.ManagedMetadataMissing or
                StackFailureCode.SchemaVersionUnsupported or StackFailureCode.RecoveryStateUncertain => FilesErrorCode.IntegrityFailed,
            StackFailureCode.CapabilityUnavailable => FilesErrorCode.ProviderCapabilityUnsupported,
            StackFailureCode.MaterialisationFailed => FilesErrorCode.StorageUnavailable,
            StackFailureCode.ProjectNotFound or StackFailureCode.DomainNotFound => FilesErrorCode.ItemNotFound,
            StackFailureCode.InvalidPath => FilesErrorCode.InvalidName,
            _ => FilesErrorCode.InvalidState,
        };
        return Fail<T>(code, failure.Message, action);
    }

    private async Task<PublishContext> RequireContextAsync(AuthenticatedResourceActor expectedActor, CancellationToken cancellationToken)
    {
        var workspace = await _workspaces.GetCurrentAsync(cancellationToken).ConfigureAwait(false)
            ?? throw Failure(FilesErrorCode.ProviderUnavailable,
                "No verified Files workspace is configured for the current profile.", "CreateStack");
        if (workspace.Actor != expectedActor || expectedActor.AccountId is not null || expectedActor.OrganisationId is not null ||
            !Guid.TryParse(expectedActor.ProfileId, out var profile) || profile == Guid.Empty ||
            string.IsNullOrWhiteSpace(expectedActor.ActorId))
            throw Failure(FilesErrorCode.PermissionDenied,
                "The current verified Home actor does not own this Files workspace.", "CreateStack");
        if (!workspace.Configuration.AppFolders.TryGetValue("stacks", out var rootId) || rootId.Value == Guid.Empty)
            throw Failure(FilesErrorCode.ProviderUnavailable,
                "This Files workspace has no configured Stacks folder. Existing projects were preserved; set up a workspace with a Stacks folder first.", "CreateStack");
        var rootFolder = await GetFolderAsync(workspace, rootId, cancellationToken).ConfigureAwait(false);
        if (rootFolder.LocationId != workspace.Provider.Location.Id ||
            !StringComparer.Ordinal.Equals(rootFolder.OwnerPrincipalId, expectedActor.ActorId))
            throw Failure(FilesErrorCode.PermissionDenied, "The folder is not owned by the current actor in this Files store.", "CreateStack");
        if (rootFolder.Kind != HostedItemKind.Folder || rootFolder.ParentId is not null || rootFolder.CurrentRevisionId is null)
            throw Failure(FilesErrorCode.PermissionDenied, "The configured Stacks root is not a canonical root folder.", "CreateStack");
        var binding = await workspace.Directories.ResolveProfileAsync(profile, "stacks", cancellationToken).ConfigureAwait(false);
        if (!binding.IsSuccess || binding.Value!.FolderId != rootId || binding.Value.LocationId != rootFolder.LocationId ||
            binding.Value.OwningAppId != "stacks" || !IsDirectDirectory(binding.Value.DirectoryPath))
            throw Failure(FilesErrorCode.DestinationUnavailable,
                "The configured Stacks root has no trusted registered materialisation.", "CreateStack");
        return new PublishContext(workspace, expectedActor, profile, rootFolder, binding.Value);
    }

    private async Task DemandCurrentAsync(PublishContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var current = await _workspaces.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        if (current is null || current.Actor != context.Actor || current.Configuration.StoreId != context.Workspace.Configuration.StoreId ||
            !ReferenceEquals(current.Provider, context.Workspace.Provider) ||
            !ReferenceEquals(current.Directories, context.Workspace.Directories))
            throw Failure(FilesErrorCode.PermissionDenied, "The verified Files workspace changed during publication.", "CreateStack");
        var root = await GetFolderAsync(context, context.RootFolder.Id, cancellationToken).ConfigureAwait(false);
        if (root != context.RootFolder)
            throw Failure(FilesErrorCode.RevisionConflict, "The Stacks root folder changed during publication.", "CreateStack");
        var binding = await context.Workspace.Directories.ResolveProfileAsync(context.Profile, "stacks", cancellationToken).ConfigureAwait(false);
        if (!binding.IsSuccess || binding.Value != context.RootBinding)
            throw Failure(FilesErrorCode.RevisionConflict, "The Stacks root binding changed during publication.", "CreateStack");
    }

    private async Task DemandOwnedWriteCurrentAsync(PublishContext context, SourceInfo source, CancellationToken cancellationToken)
    {
        await DemandCurrentAsync(context, cancellationToken).ConfigureAwait(false);
        var folder = await GetFolderAsync(context, source.Folder.Id, cancellationToken).ConfigureAwait(false);
        if (folder != source.Folder)
            throw Failure(FilesErrorCode.RevisionConflict, "The source folder changed during publication.", "CreateStack");
        FilesWorkspaceDirectoryBinding binding;
        if (source.Self)
        {
            binding = await ResolveChildBindingAsync(context, folder.Id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var resolved = await context.Workspace.Directories.ResolveFolderAsync(
                Guid.Empty, context.Profile, folder.Id, cancellationToken).ConfigureAwait(false);
            if (!resolved.IsSuccess)
                throw Failure(FilesErrorCode.RevisionConflict, "The source folder binding changed during publication.", "CreateStack");
            binding = resolved.Value!;
        }
        if (!SamePath(binding.DirectoryPath, source.Binding.DirectoryPath))
            throw Failure(FilesErrorCode.RevisionConflict, "The source folder binding changed during publication.", "CreateStack");
    }

    private async Task<SourceInfo> ResolveBuildSourceAsync(PublishContext context, DeveloperProjectReference reference, CancellationToken cancellationToken)
    {
        if (reference.ProjectId == Guid.Empty || reference.WorkspaceId == Guid.Empty || reference.RootId == Guid.Empty)
            throw Failure(FilesErrorCode.InvalidState, "Retain the exact registered Build project reference.", "CreateStack");
        string owningAppId = "dev.project." + reference.ProjectId.ToString("N");
        var bindingResult = await context.Workspace.Directories.ResolveProfileAsync(
            context.Profile, owningAppId, cancellationToken).ConfigureAwait(false);
        if (!bindingResult.IsSuccess)
            throw Failure(bindingResult.Error!.Code, bindingResult.Error.Message, "CreateStack");
        var binding = bindingResult.Value!;
        var folder = await GetFolderAsync(context, binding.FolderId, cancellationToken).ConfigureAwait(false);
        ValidateOwnedFolder(context, folder, "CreateStack");
        if (folder.Kind != HostedItemKind.Folder || folder.LocationId != binding.LocationId ||
            !StringComparer.Ordinal.Equals(folder.Name, Path.GetFileName(Path.TrimEndingDirectorySeparator(binding.DirectoryPath))) ||
            !IsDirectDirectory(binding.DirectoryPath))
            throw Failure(FilesErrorCode.IntegrityFailed, "The Build project folder registration is not exact.", "CreateStack");
        return new SourceInfo(folder, binding, reference.ProjectId, reference);
    }

    private async Task<SourceInfo> ResolveExistingSourceAsync(PublishContext context, HostedItemId folderId, CancellationToken cancellationToken)
    {
        var folder = await GetFolderAsync(context, folderId, cancellationToken).ConfigureAwait(false);
        ValidateOwnedFolder(context, folder, "CreateStack");
        if (folder.Kind != HostedItemKind.Folder)
            throw Failure(FilesErrorCode.InvalidState, "Select a folder to register as a Stack source.", "CreateStack");
        if (folder.ParentId == context.RootFolder.Id)
        {
            var childBinding = await ResolveChildBindingAsync(context, folder.Id, cancellationToken).ConfigureAwait(false);
            string expected = Path.Combine(context.RootBinding.DirectoryPath, folder.Name);
            if (!SamePath(childBinding.DirectoryPath, expected))
                throw Failure(FilesErrorCode.IntegrityFailed, "The Stack child binding does not match its folder.", "CreateStack");
            return new SourceInfo(folder, childBinding, null, null, Self: true);
        }
        var bindingResult = await context.Workspace.Directories.ResolveFolderAsync(
            Guid.Empty, context.Profile, folderId, cancellationToken).ConfigureAwait(false);
        if (!bindingResult.IsSuccess)
            throw Failure(bindingResult.Error!.Code, bindingResult.Error.Message, "CreateStack");
        var binding = bindingResult.Value!;
        if (!IsDirectDirectory(binding.DirectoryPath) ||
            !StringComparer.Ordinal.Equals(folder.Name, Path.GetFileName(Path.TrimEndingDirectorySeparator(binding.DirectoryPath))))
            throw Failure(FilesErrorCode.IntegrityFailed, "The selected folder has no exact physical registration.", "CreateStack");
        Guid? devProjectId = binding.OwningAppId.StartsWith("dev.project.", StringComparison.Ordinal) &&
            Guid.TryParseExact(binding.OwningAppId["dev.project.".Length..], "N", out var parsed) ? parsed : null;
        return new SourceInfo(folder, binding, devProjectId, null);
    }

    private async Task ValidateSourceLinkCurrentAsync(PublishContext context, StackFilesSourceRegistration link, CancellationToken cancellationToken)
    {
        if (link.FilesStoreId != context.Workspace.Configuration.StoreId)
            throw Failure(FilesErrorCode.IntegrityFailed, "The source registration belongs to another Files store.", "ObserveStack");
        var folder = await GetFolderAsync(context, new HostedItemId(link.SourceFolderId), cancellationToken).ConfigureAwait(false);
        ValidateOwnedFolder(context, folder, "ObserveStack");
        if (folder.Kind != HostedItemKind.Folder || !StringComparer.Ordinal.Equals(folder.Name, link.SourceFolderName))
            throw Failure(FilesErrorCode.IntegrityFailed, "The registered source folder changed.", "ObserveStack");
        var bindingResult = await context.Workspace.Directories.ResolveFolderAsync(
            Guid.Empty, context.Profile, folder.Id, cancellationToken).ConfigureAwait(false);
        if (!bindingResult.IsSuccess)
            throw Failure(bindingResult.Error!.Code, bindingResult.Error.Message, "ObserveStack");
        string expected = Path.Combine(context.Workspace.Configuration.RootDirectory,
            link.SourceRootRelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (!SamePath(bindingResult.Value!.DirectoryPath, expected) ||
            !IsDirectDirectory(bindingResult.Value.DirectoryPath))
            throw Failure(FilesErrorCode.RevisionConflict, "The registered source folder binding changed.", "ObserveStack");
        if (link.SourceProjectId != Guid.Empty &&
            bindingResult.Value.OwningAppId != "dev.project." + link.SourceProjectId.ToString("N"))
            throw Failure(FilesErrorCode.IntegrityFailed, "The registered source folder now belongs to another project.", "ObserveStack");
    }

    private async Task<HostedItemMetadata> GetFolderAsync(PublishContext context, HostedItemId folderId, CancellationToken cancellationToken) =>
        await GetFolderAsync(context.Workspace, folderId, cancellationToken).ConfigureAwait(false);

    private static async Task<HostedItemMetadata> GetFolderAsync(NativeFilesWorkspace workspace, HostedItemId folderId, CancellationToken cancellationToken)
    {
        var result = await workspace.Provider.GetAsync(folderId, cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? result.Value! :
            throw Failure(result.Error!.Code, result.Error.Message, "CreateStack");
    }

    private static void ValidateOwnedFolder(PublishContext context, HostedItemMetadata folder, string action)
    {
        if (folder.LocationId != context.Workspace.Provider.Location.Id ||
            !StringComparer.Ordinal.Equals(folder.OwnerPrincipalId, context.Actor.ActorId))
            throw Failure(FilesErrorCode.PermissionDenied, "The folder is not owned by the current actor in this Files store.", action);
    }

    private async Task<IReadOnlyList<HostedItemMetadata>> ListChildrenAsync(PublishContext context, CancellationToken cancellationToken)
    {
        var items = new List<HostedItemMetadata>();
        string? token = null;
        for (int page = 0; page < 20; page++)
        {
            var result = await context.Workspace.Provider.ListAsync(
                context.RootFolder.Id, new FilesSearchQuery("", Limit: 500), token, cancellationToken).ConfigureAwait(false);
            items.AddRange(result.Items);
            token = result.NextPageToken;
            if (token is null) return items;
        }
        throw Failure(FilesErrorCode.InvalidState, "The Stacks folder listing is too large to publish exactly.", "CreateStack");
    }

    private async Task<HostedItemMetadata> CreateChildFolderAsync(PublishContext context, string projectName, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new FilesOperation(new FilesOperationId(Guid.NewGuid()), context.Actor.ActorId,
            HostedItemId.New(), null, context.RootFolder.Id, "CreateFolder", null, null,
            FilesOperationState.Pending, now, now, null, null);
        var created = await context.Workspace.Provider.MutateAsync(operation, projectName, cancellationToken).ConfigureAwait(false);
        if (!created.IsSuccess)
        {
            if (created.Error!.Code == FilesErrorCode.NameConflict)
            {
                var children = await ListChildrenAsync(context, cancellationToken).ConfigureAwait(false);
                var existing = children.FirstOrDefault(child => StringComparer.OrdinalIgnoreCase.Equals(child.Name, projectName));
                if (existing is not null)
                {
                    ValidateOwnedFolder(context, existing, "CreateStack");
                    return existing;
                }
            }
            throw Failure(created.Error!.Code, created.Error.Message, "CreateStack");
        }
        return await GetFolderAsync(context, operation.ItemId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FilesWorkspaceDirectoryBinding> ResolveChildBindingAsync(
        PublishContext context, HostedItemId folderId, CancellationToken cancellationToken)
    {
        var result = await context.Workspace.Directories.ResolveFolderAsync(
            Guid.Empty, context.Profile, folderId, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
            throw Failure(result.Error!.Code, result.Error.Message, "CreateStack");
        var binding = result.Value!;
        string expectedApp = "stacks.project." + folderId.Value.ToString("N");
        if (binding.OwningAppId != expectedApp || binding.FolderId != folderId ||
            binding.LocationId != context.Workspace.Provider.Location.Id || binding.ProfileId != context.Profile)
            throw Failure(FilesErrorCode.IntegrityFailed, "The folder has no unique trusted Stack project binding.", "CreateStack");
        return binding;
    }

    private async Task EnsureChildBindingAsync(PublishContext context, HostedItemMetadata folder,
        string destination, CancellationToken cancellationToken)
    {
        string expectedApp = "stacks.project." + folder.Id.Value.ToString("N");
        var existing = await context.Workspace.Directories.ResolveFolderAsync(
            Guid.Empty, context.Profile, folder.Id, cancellationToken).ConfigureAwait(false);
        if (existing.IsSuccess && existing.Value!.OwningAppId == expectedApp &&
            SamePath(existing.Value.DirectoryPath, destination))
            return;
        if (existing.IsSuccess)
            throw Failure(FilesErrorCode.IntegrityFailed,
                "The backing folder is already bound to a different app or directory; it was preserved.", "CreateStack");
        var registered = await context.Workspace.Directories.RegisterProfileAsync(
            context.Profile, folder.Id, expectedApp, destination, cancellationToken).ConfigureAwait(false);
        if (!registered.IsSuccess)
            throw Failure(registered.Error!.Code, registered.Error.Message, "CreateStack");
    }

    private static async Task<StackManifest> LoadBorrowedManifestAsync(
        JsonFileStackProjectStore store, CancellationToken cancellationToken)
    {
        var loaded = await store.LoadBorrowedOriginalAsync(cancellationToken).ConfigureAwait(false);
        return loaded.Manifest;
    }

    private static string ManifestPath(string destination) =>
        Path.Combine(destination, JsonFileStackProjectStore.ManifestRelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static string RootsPath(string destination) =>
        Path.Combine(destination, JsonFileStackProjectStore.RootsRelativePath.Replace('/', Path.DirectorySeparatorChar));

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaximumManifestBytes)
            throw Failure(FilesErrorCode.IntegrityFailed, "A published Stack metadata file is missing or oversized.", "ObserveStack");
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static void ValidateProjectName(string projectName)
    {
        if (!StackFilesSourceRegistration.IsSingleName(projectName))
            throw Failure(FilesErrorCode.InvalidName, "The project name must be a single folder name.", "CreateStack");
        try { new StackProjectConfiguration(projectName, StackStorageMode.Files, Path.GetFullPath("project")).Validate(); }
        catch (ArgumentException failure) { throw Failure(FilesErrorCode.InvalidName, failure.Message, "CreateStack"); }
    }

    private static StackActor AuthorActor(AuthenticatedResourceActor actor) => new(actor.ActorId,
        new HashSet<StackCapability> { StackCapability.ViewSource, StackCapability.Contribute });

    private static StackActor ViewActor(AuthenticatedResourceActor actor) => new(actor.ActorId,
        new HashSet<StackCapability> { StackCapability.ViewSource });


    // Same direct-directory rule as the Files CUI owner's FilesPhysicalDirectory
    // (exists, no reparse point on the path or any ancestor). That helper is
    // internal to HavenOS.Files.CUI; this publisher only repeats the check.
    private static bool IsDirectDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        try
        {
            for (string? path = Path.GetFullPath(directory); !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool SamePath(string left, string right)
    {
        static string Normalize(string path)
        {
            string full = Path.GetFullPath(path);
            string trimmed = Path.TrimEndingDirectorySeparator(full);
            return trimmed.Length == 0 ? Path.DirectorySeparatorChar.ToString() : trimmed;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return comparison.Equals(Normalize(left), Normalize(right));
    }
}
