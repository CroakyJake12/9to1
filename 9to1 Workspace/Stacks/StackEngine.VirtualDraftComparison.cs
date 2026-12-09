using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace HavenOS.Apps.Stacks;

/// <summary>A detached reviewed-text candidate, not permission or an executable mutation.</summary>
public sealed class StackVirtualTextDraft
{
    internal StackVirtualTextDraft(StackPersistedSourceObservation source, string path, string baselineSha256,
        string draftSha256, ImmutableArray<byte> draft, StackVisibility visibility)
    {
        Source = source; Path = path; BaselineSha256 = baselineSha256; DraftSha256 = draftSha256;
        DraftBytes = draft; Visibility = visibility;
    }

    internal StackPersistedSourceObservation Source { get; }
    public Guid ProjectId => Source.ProjectId;
    public Guid DomainId => Source.DomainId;
    public Guid RevisionId => Source.RevisionId;
    public long RevisionSequence => Source.RevisionSequence;
    public string Path { get; }
    public string BaselineSha256 { get; }
    public string DraftSha256 { get; }
    public ImmutableArray<byte> DraftBytes { get; }
    public StackVisibility Visibility { get; }
}

public sealed partial class StackEngine
{
    private const int VirtualDraftByteLimit = 2 * 1024 * 1024;
    private static readonly UTF8Encoding StrictVirtualDraftUtf8 = new(false, true);

    /// <summary>Compare a proposed change to the exact, existing borrowed virtual source.
    /// Requires present source and contribution authority in Stacks, but does not grant
    /// Home permission, reserve writes, run cascade/recovery, or author anything.</summary>
    public Task<StackVirtualTextDraft> CompareBorrowedVirtualTextDraftAsync(
        StackPersistedSourceObservation selected, string exactPath, string baselineSha256,
        ReadOnlyMemory<byte> draftBytes, StackActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(exactPath);
        ArgumentNullException.ThrowIfNull(baselineSha256);
        if (!string.Equals(StackPath.Normalize(exactPath), exactPath, StringComparison.Ordinal))
            throw Failure(StackFailureCode.InvalidPath, "Select the exact named source file.", exactPath);
        if (baselineSha256.Length != 64 || baselineSha256.Any(character => !Uri.IsHexDigit(character)))
            throw Failure(StackFailureCode.RevisionConflict, "The reviewed source hash is unavailable.", exactPath);
        if (draftBytes.Length > VirtualDraftByteLimit)
            throw Failure(StackFailureCode.CapabilityUnavailable, "This draft is too large to review as text.", exactPath);
        // Capture and validate the whole proposed byte stream before any asynchronous gate.
        var draft = ImmutableArray.CreateRange(draftBytes.ToArray());
        DemandVirtualDraftText(draft.AsSpan(), exactPath);
        return CompareAsync(selected, exactPath, baselineSha256.ToUpperInvariant(), draft, actor, cancellationToken);
    }

    /// <summary>Check the same detached draft again without moving or changing its source.</summary>
    public async Task RevalidateBorrowedVirtualTextDraftAsync(StackVirtualTextDraft draft, StackActor actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var exact = await CompareAsync(draft.Source, draft.Path, draft.BaselineSha256, draft.DraftBytes,
            actor, cancellationToken).ConfigureAwait(false);
        if (exact.DraftSha256 != draft.DraftSha256 || exact.Visibility != draft.Visibility)
            throw Failure(StackFailureCode.RevisionConflict, "The reviewed draft or its source changed.", draft.Path);
    }

    private async Task<StackVirtualTextDraft> CompareAsync(StackPersistedSourceObservation selected,
        string path, string baselineSha256, ImmutableArray<byte> draft, StackActor actor, CancellationToken token)
    {
        var target = selected.DomainId.ToString("D");
        Demand(actor, StackCapability.ViewSource, target);
        Demand(actor, StackCapability.Contribute, target);
        if (!ReferenceEquals(selected.Owner, this) || !string.Equals(selected.ActorId, actor.ActorId, StringComparison.Ordinal))
            throw Failure(StackFailureCode.RevisionConflict, "The selected source belongs to another project owner or actor.", target);
        if (_store is not IStackBorrowedOriginalSourceProjectStore store)
            throw Failure(StackFailureCode.CapabilityUnavailable, "The original source cannot be compared without a write.", target);

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var loaded = await store.LoadBorrowedOriginalAsync(token).ConfigureAwait(false);
            // This is not a compare-by-head: working bytes and the paired Roots
            // may change without a head/sequence change. Match the two exact receipts.
            await store.ValidateBorrowedOriginalRevisionPairAsync(loaded.Revision, selected.Receipt, token).ConfigureAwait(false);
            var state = loaded.Manifest;
            ValidateProjectState(state);
            if (state.ProjectId != selected.ProjectId || state.RevisionSequence != selected.RevisionSequence)
                throw Failure(StackFailureCode.RevisionConflict, "The reviewed project revision changed.", target);
            var domain = FindDomain(state, selected.DomainId);
            EnsureWritableDomain(domain);
            if ((domain.HeadRevisionId ?? domain.BaseRevisionId) != selected.RevisionId)
                throw Failure(StackFailureCode.RevisionConflict, "The reviewed branch revision changed.", target);
            EnsureNotFrozen(state, domain, path);
            EnsureRootEditable(state, domain, path);

            // Do not obtain authority to write an inherited path by selecting it.
            // A separate explicit branch-override feature would need its own contract.
            var tree = BuildEffectiveTree(state, domain.Id);
            if (!tree.Keys.Contains(path, StringComparer.Ordinal) || !tree.TryGetValue(path, out var actual) ||
                actual is null || !selected.ContainsEffectiveFile(path))
                throw Failure(StackFailureCode.InvalidPath, "The exact selected file is unavailable.", path);
            if (domain.ParentId is not null && !OwnsPath(domain, path))
                throw Failure(StackFailureCode.RevisionConflict, "This file belongs to an ancestor, not this branch.", path);

            for (var node = domain; ; )
            {
                if (state.Conflicts.Any(conflict => conflict.DomainId == node.Id && !conflict.IsResolved &&
                    StringComparer.OrdinalIgnoreCase.Equals(conflict.Path, path)))
                    throw Failure(StackFailureCode.ConflictUnresolved, "Resolve the selected source conflict before reviewing an edit.", path);
                if (node.ParentId is not Guid parentId) break;
                var parent = FindDomain(state, parentId);
                var parentFile = BuildEffectiveTree(state, parentId).GetValueOrDefault(path);
                if (!Equivalent(node.BaseTree.GetValueOrDefault(path), parentFile))
                    throw Failure(StackFailureCode.RevisionConflict, "An ancestor has unreconciled changes to this file.", path);
                node = parent;
            }

            if (actual.IsBinary || actual.Content.Length > VirtualDraftByteLimit)
                throw Failure(StackFailureCode.CapabilityUnavailable, "This source is unavailable for text review.", path);
            DemandVirtualDraftText(actual.Content, path);
            if (Convert.ToHexString(SHA256.HashData(actual.Content)) != baselineSha256)
                throw Failure(StackFailureCode.RevisionConflict, "The reviewed file bytes no longer match.", path);
            await store.ValidateBorrowedOriginalRevisionPairAsync(loaded.Revision, selected.Receipt, token).ConfigureAwait(false);
            Demand(actor, StackCapability.ViewSource, target);
            Demand(actor, StackCapability.Contribute, target);
            token.ThrowIfCancellationRequested();
            return new(selected, path, baselineSha256, Convert.ToHexString(SHA256.HashData(draft.AsSpan())), draft, actual.Visibility);
        }
        finally { _gate.Release(); }
    }

    private static void DemandVirtualDraftText(ReadOnlySpan<byte> bytes, string path)
    {
        if (bytes.Contains((byte)0))
            throw Failure(StackFailureCode.CapabilityUnavailable, "Binary content cannot be reviewed as a text draft.", path);
        try { _ = StrictVirtualDraftUtf8.GetCharCount(bytes); }
        catch (DecoderFallbackException)
        {
            throw Failure(StackFailureCode.CapabilityUnavailable, "The reviewed text must be valid UTF-8.", path);
        }
    }
}
