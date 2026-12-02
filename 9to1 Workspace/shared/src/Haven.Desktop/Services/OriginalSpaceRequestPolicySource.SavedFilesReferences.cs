using System.Runtime.CompilerServices;
using Haven.Application;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop.Services;

internal sealed partial class OriginalSpaceRequestPolicySource
{
    private sealed record SavedFilesReferenceCapture(Owners Owners, Authority Authority,
        FilesNativeBrowserService Browser, FilesOriginalContextMetadataSelection Selection,
        ProductivityArtifactReferenceSource Source, long DraftRevision, long ActiveRevision);

    private readonly ConditionalWeakTable<HomePreparedArtifactReference, SavedFilesReferenceCapture>
        _savedFilesReferenceCaptures = new();

    // This resolver exists only inside one admitted acquisition. Its metadata came from
    // the original Files issuer below; it is neither a DI service nor a content grant.
    private sealed class AcquiredFilesReferenceResolver(ResolvedProductivityArtifactReference acquired)
        : IProductivityArtifactReferenceResolver
    {
        public Task<ResolvedProductivityArtifactReference> ResolveAsync(ProductivityArtifactReferenceSource source,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source != acquired.Source)
                throw new UnauthorizedAccessException("The acquired Files metadata belongs to another reference.");
            return Task.FromResult(acquired);
        }
    }

    internal Task<HomePreparedArtifactReference> PrepareOriginalSavedFilesReferenceAsync(
        SpaceRegistry registry, ProductivityArtifactReferenceSource source, long draftRevision, long activeRevision,
        Func<bool> lifetime, Action<Action> acquireOriginal, CancellationToken token) => Run(acquireOriginal, async originals =>
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(lifetime);
        void DemandLifetime()
        {
            token.ThrowIfCancellationRequested();
            if (!originals.Invoke(lifetime))
                throw Block("SPACE_REFERENCE_PRESENTATION_CHANGED", "The saved reference selection changed or its Builder closed.");
        }
        DemandLifetime();
        var owners = originals.Invoke(CurrentOwners);
        if (!ReferenceEquals(owners.Spaces, registry))
            throw Block("SPACE_REFERENCE_REGISTRY_CHANGED", "The saved reference belongs to another Space registry.");
        var authority = await ReadAuthorityAsync(owners, originals, token).ConfigureAwait(false);
        await DemandSavedFilesReferenceAsync(owners, source, draftRevision, activeRevision, originals, token).ConfigureAwait(false);
        var context = source.Context;
        if (string.IsNullOrWhiteSpace(context.CanonicalEntityId))
            throw Block("SPACE_REFERENCE_UNSUPPORTED", "The saved Files reference has no canonical owner identity.");
        var parts = context.CanonicalEntityId.Split('/', StringSplitOptions.None);
        if (context.Kind != SpaceContextReferenceKind.File || context.OwnerAppId != "files" ||
            context.Permission != SpaceContextPermission.Read || context.IndexState != SpaceContextIndexState.NotRequired ||
            parts.Length != 2 || !Guid.TryParseExact(parts[0], "D", out var storeId) || storeId == Guid.Empty ||
            parts[0] != storeId.ToString("D") || !Guid.TryParseExact(parts[1], "D", out var fileId) || fileId == Guid.Empty ||
            parts[1] != fileId.ToString("D") || context.HostedFileId != fileId ||
            context.ParentFolderId is not { } parentId || parentId == Guid.Empty ||
            !Guid.TryParseExact(context.RevisionToken, "D", out var fileRevision) || fileRevision == Guid.Empty ||
            fileRevision != source.FilesRevisionId)
            throw Block("SPACE_REFERENCE_UNSUPPORTED", "This saved reference does not identify an original child file and exact revision.");

        DemandLifetime();
        var browser = originals.Invoke(() => GetOriginalFilesBrowser(owners));
        void Own(Action body) => originals.Invoke(() => { body(); return true; });
        void Retain(Task actual) => originals.Track(actual);
        var availability = await originals.AwaitAsync(originals.Invoke(() => browser.ObserveOriginalHomeLibraryAvailabilityWithinSourceAsync(
            authority.Actor, lifetime, Own, Retain, token))).ConfigureAwait(false);
        if (!browser.IsIssuedOriginalHomeLibraryAvailability(availability, authority.Actor) ||
            !availability.IsAvailable || availability.StoreId != storeId)
            throw Block("SPACE_REFERENCE_FILES_UNAVAILABLE", availability.Message);

        // This existing selector reads canonical metadata only. It does not read the
        // file body, materialize a path, create a missing identity or open an app.
        var selected = await originals.AwaitAsync(originals.Invoke(() => browser.ReadOriginalTextPreviewSelectionWithinSourceAsync(
            authority.Actor, storeId, new HostedItemId(parentId), new HostedItemId(fileId),
            new FilesRevisionId(fileRevision), lifetime, Own, Retain, token))).ConfigureAwait(false);
        DemandLifetime();
        var metadata = await originals.AwaitAsync(originals.Invoke(() => browser.SelectOriginalContextMetadataWithinSourceAsync(
            selected.Page, selected.Row, authority.Actor, Own, Retain, token))).ConfigureAwait(false);
        if (!browser.IsIssuedOriginalContextMetadataSelection(metadata) || metadata.OriginalActor != authority.Actor ||
            metadata.StoreId != storeId || metadata.ParentFolderId != parentId || metadata.FileId != fileId ||
            metadata.RevisionId != fileRevision || metadata.CanonicalEntityId != context.CanonicalEntityId ||
            context.ContentSha256 is { } expectedDigest && NormalizeFilesDigest(metadata.ContentSha256) != expectedDigest)
            throw Block("SPACE_REFERENCE_FILES_CHANGED", "The Files owner returned a different item, revision or content digest.");

        var capture = new SavedFilesReferenceCapture(owners, authority, browser, metadata, source, draftRevision, activeRevision);
        await DemandSavedFilesReferenceCaptureAsync(capture, lifetime, originals, token).ConfigureAwait(false);
        var resolver = new AcquiredFilesReferenceResolver(new(source, metadata.Name, "Files file"));
        var prepared = await originals.AwaitAsync(originals.Invoke(() =>
            HomePreparedArtifactReference.PrepareAsync(resolver, source, token))).ConfigureAwait(false);
        try
        {
            DemandLifetime();
            _savedFilesReferenceCaptures.Add(prepared, capture);
            return prepared;
        }
        catch { prepared.Dispose(); throw; }
    });

    internal Task RevalidateOriginalSavedFilesReferenceAsync(HomePreparedArtifactReference prepared,
        ProductivityArtifactReferenceSource expectedSource, Func<bool> lifetime,
        Action<Action> acquireOriginal, CancellationToken token) => Run(acquireOriginal, async originals =>
    {
        if (!_savedFilesReferenceCaptures.TryGetValue(prepared, out var capture) || capture.Source != expectedSource)
            throw Block("SPACE_REFERENCE_NOT_ORIGINAL", "The reference display was not issued by this original Space and Files source.");
        await DemandSavedFilesReferenceCaptureAsync(capture, lifetime, originals, token).ConfigureAwait(false);
        return true;
    });

    private async Task DemandSavedFilesReferenceCaptureAsync(SavedFilesReferenceCapture capture, Func<bool> lifetime,
        CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        void DemandLifetime()
        {
            token.ThrowIfCancellationRequested();
            if (!originals.Invoke(lifetime))
                throw Block("SPACE_REFERENCE_PRESENTATION_CHANGED", "The saved reference selection changed or its Builder closed.");
        }
        DemandLifetime();
        await DemandAuthorityAsync(capture.Owners, capture.Authority, originals, token).ConfigureAwait(false);
        if (!ReferenceEquals(originals.Invoke(() => GetOriginalFilesBrowser(capture.Owners)), capture.Browser))
            throw Block("SPACE_REFERENCE_FILES_OWNER_CHANGED", "The original Files owner changed before display.");
        await originals.AwaitAsync(originals.Invoke(() => capture.Browser.RevalidateOriginalContextMetadataWithinSourceAsync(
            capture.Selection, body => originals.Invoke(() => { body(); return true; }), task => originals.Track(task), token))).ConfigureAwait(false);
        await DemandSavedFilesReferenceAsync(capture.Owners, capture.Source, capture.DraftRevision,
            capture.ActiveRevision, originals, token).ConfigureAwait(false);
        await DemandAuthorityAsync(capture.Owners, capture.Authority, originals, token).ConfigureAwait(false);
        DemandLifetime();
    }

    private static async Task DemandSavedFilesReferenceAsync(Owners owners, ProductivityArtifactReferenceSource source,
        long draftRevision, long activeRevision, CloudflareOriginalTaskLedger originals, CancellationToken token)
    {
        if (source.SpaceId == Guid.Empty || source.SpaceRevision < 1 || source.FilesRevisionId == Guid.Empty ||
            source.Context is null || source.Context.ContextId == Guid.Empty || draftRevision < 1 || activeRevision < 1)
            throw Block("SPACE_REFERENCE_INVALID", "Retain the actual saved Space, draft, context and file revision.");
        var current = await originals.AwaitAsync(originals.Invoke(() => owners.Spaces.ReadExistingAsync(source.SpaceId, token))).ConfigureAwait(false);
        var saved = current?.DraftConfiguration ?? (current is null ? null : SpaceConfigurationDocument.From(current));
        if (current is null || current.IsArchived || current.IsBuiltIn || current.Origin != SpaceOrigin.UserCreated ||
            current.Revision != source.SpaceRevision || current.DraftConfigurationRevision != draftRevision ||
            current.ActiveConfigurationRevision != activeRevision || saved?.ContextReferences is not { } references ||
            references.Count(reference => reference.ContextId == source.Context.ContextId) != 1 ||
            references.Single(reference => reference.ContextId == source.Context.ContextId) != source.Context)
            throw Block("SPACE_REFERENCE_NOT_SAVED", "This exact file reference is no longer present in the saved Space configuration. Save or reload the Builder.");
    }
}
