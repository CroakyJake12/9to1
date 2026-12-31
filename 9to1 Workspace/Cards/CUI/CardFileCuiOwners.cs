using System.Text.Json;

namespace HavenOS.Apps.Cards.CUI;

/// <summary>Opens the host-selected canonical set through the file store,
/// bound to the current trusted caller. No caller, no set: returns null
/// instead of fabricating content.</summary>
public sealed class CardFileCuiSetSource(
    CardFileCanonicalStore store, ICardTrustedCallerSource callers,
    Func<Guid?> currentSetId) : ICardCuiSetSource
{
    public async Task<CardSet?> OpenCurrentAsync(CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var caller = await callers.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (caller is null || currentSetId() is not { } setId || setId == Guid.Empty) return null;
        return await store.ReadForPrincipalAsync(caller, setId, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Per-principal view preferences (grouping/orientation/search) in
/// host storage, bound to the authenticated caller resolved at dispatch —
/// never to a caller-supplied identity (s8.B.f.iii.2 personal preferences).</summary>
public sealed class CardFilePreferencesOwner(string directory, ICardTrustedCallerSource callers)
    : ICardCuiPreferencesOwner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string PathFor(CardTrustedCaller caller, Guid setId) =>
        Path.Combine(directory, "preferences", CardFileCanonicalStore.PrincipalKey(caller.PrincipalId), $"{setId:N}.json");

    public async Task<CardViewPreferences?> ReadCurrentAsync(Guid setId, CancellationToken cancellationToken)
    {
        var caller = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var path = PathFor(caller, setId);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<CardViewPreferences>(
            await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Json);
    }

    public async Task<CardPreferencesWriteReceipt> SaveCurrentAsync(Guid setId,
        CardViewPreferences preferences, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var caller = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = PathFor(caller, setId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(preferences, Json), cancellationToken)
                    .ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return new CardPreferencesWriteReceipt(true, "Committed");
        }
        finally { _gate.Release(); }
    }

    private async ValueTask<CardTrustedCaller> ResolveAsync(CancellationToken cancellationToken)
    {
        var caller = await callers.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (caller is null || string.IsNullOrWhiteSpace(caller.PrincipalId)
            || string.IsNullOrWhiteSpace(caller.SessionEvidenceId))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "A live authenticated caller is required for Cards preferences.");
        return caller;
    }
}

/// <summary>Production review history over the private review store:
/// reads only the current caller's records; corrections go through the
/// coordinator as new superseding records bound to the card's current
/// revision (latest-per-card wins in CardReviewQueries).</summary>
public sealed class CardFileReviewHistory(
    string directory, ICardTrustedCallerSource callers,
    CardFileCanonicalStore store, CardStudyReviewCoordinator coordinator) : ICardCuiReviewHistory
{
    private readonly CardFilePrivateReviewStore _reviews = new(directory);

    public async Task<IReadOnlyList<CardReviewRecord>> ReadAsync(Guid setId, CancellationToken cancellationToken)
    {
        var caller = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var records = await _reviews.ReadReviewsAsync(caller, setId, cancellationToken).ConfigureAwait(false);
        if (caller != await ResolveAsync(cancellationToken).ConfigureAwait(false)) throw new UnauthorizedAccessException();
        return records.Where(record => record.SetId == setId && record.PrincipalId == caller.PrincipalId).ToArray();
    }

    public async Task<CardReviewWriteReceipt> CorrectObservedAsync(CardReviewRecord observed,
        CardReviewRating rating, CancellationToken token)
    {
        var caller = await ResolveAsync(token).ConfigureAwait(false);
        if (caller.PrincipalId != observed.PrincipalId || observed.ReviewedCardRevision is not int revision)
            return new(false, "RevisionConflict");
        var latest = (await ReadAsync(observed.SetId, token).ConfigureAwait(false))
            .Where(item => item.CardId == observed.CardId).OrderBy(item => item.ReviewedAt).LastOrDefault();
        if (latest != observed || caller != await ResolveAsync(token).ConfigureAwait(false))
            return new(false, "RevisionConflict");
        var outcome = await coordinator.RateAsync(new CardReviewRequest(
            Guid.NewGuid().ToString("D"), observed.SetId, observed.CardId, rating, revision)
        {
            ExpectedPrincipalId = caller.PrincipalId
        }, token).ConfigureAwait(false);
        return new(outcome.ReviewSaved, outcome.ReviewCode, outcome.StudyState) { Rating = rating };
    }

    public async Task<CardReviewWriteReceipt> CorrectAsync(Guid setId, Guid cardId,
        CardReviewRating rating, CancellationToken cancellationToken)
    {
        var caller = await ResolveAsync(cancellationToken).ConfigureAwait(false);
        var deck = await store.ReadForPrincipalAsync(caller, setId, cancellationToken).ConfigureAwait(false)
            ?? throw new CardOperationException(CardFailureCode.CardNotFound, "The authorised set is unavailable.");
        var card = deck.Cards.FirstOrDefault(item => item.CardId == cardId && !item.IsDeleted)
            ?? throw new CardOperationException(CardFailureCode.CardNotFound, "The card to correct was not found in the set.");
        var outcome = await coordinator.RateAsync(new CardReviewRequest(
            Guid.NewGuid().ToString("D"), setId, cardId, rating, card.Revision)
        {
            ExpectedPrincipalId = caller.PrincipalId
        }, cancellationToken).ConfigureAwait(false);
        return new CardReviewWriteReceipt(outcome.ReviewSaved, outcome.ReviewCode, outcome.StudyState)
        {
            Rating = rating
        };
    }

    private async ValueTask<CardTrustedCaller> ResolveAsync(CancellationToken cancellationToken)
    {
        var caller = await callers.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (caller is null || string.IsNullOrWhiteSpace(caller.PrincipalId)
            || string.IsNullOrWhiteSpace(caller.SessionEvidenceId))
            throw new CardOperationException(CardFailureCode.InvalidState,
                "A live authenticated caller is required for review history.");
        return caller;
    }
}

/// <summary>
/// Production CUI composition over the file-backed canonical + private
/// review stores. Caller identity, mutation admission and Study
/// topic/evidence remain host-supplied seams (Home/Study owners); the rich
/// editor and card creator likewise stay host seams because structured
/// content must come from the shared productivity engine, never from a
/// plain-text fallback fabricated here.
/// </summary>
public static class CardProductionCui
{
    public static CardCuiWorkspace Create(
        string directory,
        ICardTrustedCallerSource callers,
        ICardMutationAdmission admission,
        ICardStudyTopicAuthority topics,
        ICardStudyEvidenceOwner study,
        Func<Guid?> currentSetId,
        ICardCuiRichEditor? richEditor = null,
        ICardCuiCardCreator? creator = null,
        ICardCuiDeleteReviewer? deletion = null,
        TimeProvider? clock = null,
        ICardCuiTopicCatalogue? topicCatalogue = null)
    {
        ArgumentNullException.ThrowIfNull(callers);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(study);
        ArgumentNullException.ThrowIfNull(currentSetId);
        var store = new CardFileCanonicalStore(directory);
        var gateway = new CardMutationGateway(store, callers, admission);
        var privateReviews = new CardFilePrivateReviewStore(directory);
        var coordinator = new CardStudyReviewCoordinator(callers, store, privateReviews, topics, study, clock);
        var reviews = new CardCuiStudyReviewOwner(coordinator, callers);
        var preferences = new CardFilePreferencesOwner(directory, callers);
        var source = new CardFileCuiSetSource(store, callers, currentSetId);
        var history = new CardFileReviewHistory(directory, callers, store, coordinator);
        return new CardCuiWorkspace(source, gateway, richEditor, reviews, preferences, creator, deletion, history, topicCatalogue,
            new DecksScheduleSource(directory, callers, clock ?? TimeProvider.System));
    }
}

public sealed record CardSetSummary(Guid SetId, string Title, int CardCount, long Revision);

/// <summary>Decks collection seam (s8.B.f.ii): host storage lists, creates,
/// duplicates and trashes whole sets. Card-level editing stays with the
/// per-set CardCuiWorkspace composition.</summary>
public interface ICardCuiSetCatalogue
{
    Task<IReadOnlyList<CardSetSummary>> ListAsync(CancellationToken cancellationToken);
    Task<CardSet> CreateSetAsync(string name, string ownerScope, CancellationToken cancellationToken);
    Task<CardSet> DuplicateSetAsync(Guid setId, string? name, CancellationToken cancellationToken);
    Task<bool> MoveSetToTrashAsync(Guid setId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CardSetSummary>> ListTrashAsync(CancellationToken cancellationToken);
    Task<bool> RestoreSetAsync(Guid setId, CancellationToken cancellationToken);
    /// <summary>s8.B.f.vii.2-3 native editable JSON export (lossless).</summary>
    Task<string> ExportSetJsonAsync(Guid setId, CancellationToken cancellationToken);
    /// <summary>Lossy CSV of front/back search text with an explicit loss note.</summary>
    Task<string> ExportSetCsvAsync(Guid setId, CancellationToken cancellationToken);
    /// <summary>Lossy TSV of front/back search text with an explicit loss note.</summary>
    Task<string> ExportSetTsvAsync(Guid setId, CancellationToken cancellationToken);
    /// <summary>Native JSON import into a new SetID (card identities retained).</summary>
    Task<CardSet> ImportSetJsonAsync(string json, CancellationToken cancellationToken);
    /// <summary>Delimited CSV/TSV import (f.vii.2) into a new SetID; returns
    /// the created set plus the mapping-page preview outcomes.</summary>
    Task<(CardSet Set, CardDelimitedImportPreview Preview)> ImportSetDelimitedAsync(
        string text, char delimiter, CardDelimitedMapping mapping, bool includeValidRowsOnly,
        string title, string ownerScope, CancellationToken cancellationToken);
}

/// <summary>File-backed catalogue over the same directory as
/// CardFileCanonicalStore: sets/*.json are the canonical sets, trash/*.json
/// the recoverable set trash (original SetID retained on restore).</summary>
public sealed class CardFileSetCatalogue(string directory) : ICardCuiSetCatalogue
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly CardFileCanonicalStore _store = new(directory);

    private string SetsDirectory => Path.Combine(directory, "sets");
    private string TrashDirectory => Path.Combine(directory, "trash");
    private string SetPath(Guid setId) => Path.Combine(SetsDirectory, $"{setId:N}.json");
    private string TrashPath(Guid setId) => Path.Combine(TrashDirectory, $"{setId:N}.json");

    public async Task<IReadOnlyList<CardSetSummary>> ListAsync(CancellationToken cancellationToken) =>
        await ListInAsync(SetsDirectory, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<CardSetSummary>> ListTrashAsync(CancellationToken cancellationToken) =>
        await ListInAsync(TrashDirectory, cancellationToken).ConfigureAwait(false);

    private static async Task<IReadOnlyList<CardSetSummary>> ListInAsync(string folder, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(folder)) return [];
        var summaries = new List<CardSetSummary>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var set = JsonSerializer.Deserialize<CardSet>(
                await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Json);
            if (set is not null)
                summaries.Add(new CardSetSummary(set.SetId, set.Title, set.Cards.Count(card => !card.IsDeleted), set.Revision));
        }
        return summaries.OrderBy(summary => summary.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<CardSet> CreateSetAsync(string name, string ownerScope, CancellationToken cancellationToken)
    {
        var set = CardSetOperations.Create(ownerScope, name);
        return await _store.CreateSetAsync(set, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Independent copies only: new SetID/ArtifactID and reminted
    /// CardIDs, no personal review data (reviews live in the private store).</summary>
    public async Task<CardSet> DuplicateSetAsync(Guid setId, string? name, CancellationToken cancellationToken)
    {
        var source = JsonSerializer.Deserialize<CardSet>(
            await File.ReadAllTextAsync(SetPath(setId), cancellationToken).ConfigureAwait(false), Json)
            ?? throw new CardOperationException(CardFailureCode.CardNotFound, "The set to duplicate was not found.");
        var idMap = source.Cards.ToDictionary(card => card.CardId, _ => Guid.NewGuid());
        var copy = source with
        {
            SetId = Guid.NewGuid(),
            ArtifactId = Guid.NewGuid(),
            Title = string.IsNullOrWhiteSpace(name) ? source.Title + " copy" : name.Trim(),
            Revision = 1,
            Cards = source.Cards.Select(card => card with
            {
                CardId = idMap[card.CardId],
                Front = card.Front with { },
                Back = card.Back with { }
            }).ToArray()
        };
        return await _store.CreateSetAsync(copy, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> MoveSetToTrashAsync(Guid setId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = SetPath(setId);
        if (!File.Exists(source)) return Task.FromResult(false);
        Directory.CreateDirectory(TrashDirectory);
        File.Move(source, TrashPath(setId), overwrite: false);
        return Task.FromResult(true);
    }

    public async Task<string> ExportSetJsonAsync(Guid setId, CancellationToken cancellationToken)
    {
        var set = JsonSerializer.Deserialize<CardSet>(
            await File.ReadAllTextAsync(SetPath(setId), cancellationToken).ConfigureAwait(false), Json)
            ?? throw new CardOperationException(CardFailureCode.CardNotFound, "The set to export was not found.");
        return CardSetOperations.ExportJson(set);
    }

    public Task<string> ExportSetCsvAsync(Guid setId, CancellationToken cancellationToken) =>
        ExportSetDelimitedAsync(setId, ',', cancellationToken);

    public Task<string> ExportSetTsvAsync(Guid setId, CancellationToken cancellationToken) =>
        ExportSetDelimitedAsync(setId, '\t', cancellationToken);

    private async Task<string> ExportSetDelimitedAsync(Guid setId, char delimiter, CancellationToken cancellationToken)
    {
        var set = JsonSerializer.Deserialize<CardSet>(
            await File.ReadAllTextAsync(SetPath(setId), cancellationToken).ConfigureAwait(false), Json)
            ?? throw new CardOperationException(CardFailureCode.CardNotFound, "The set to export was not found.");
        return CardSetOperations.ExportDelimited(set, delimiter);
    }

    public async Task<(CardSet Set, CardDelimitedImportPreview Preview)> ImportSetDelimitedAsync(
        string text, char delimiter, CardDelimitedMapping mapping, bool includeValidRowsOnly,
        string title, string ownerScope, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preview = CardSetOperations.PreviewDelimitedImport(text, delimiter, mapping);
        var imported = CardSetOperations.ImportDelimited(text, delimiter, ownerScope, title, mapping, includeValidRowsOnly);
        var created = await _store.CreateSetAsync(imported, cancellationToken).ConfigureAwait(false);
        return (created, preview);
    }

    public async Task<CardSet> ImportSetJsonAsync(string json, CancellationToken cancellationToken)
    {
        var imported = CardSetOperations.ImportJson(json);
        var fresh = imported with { SetId = Guid.NewGuid(), ArtifactId = Guid.NewGuid() };
        return await _store.CreateSetAsync(fresh, cancellationToken).ConfigureAwait(false);
    }

    public Task<bool> RestoreSetAsync(Guid setId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var source = TrashPath(setId);
        if (!File.Exists(source) || File.Exists(SetPath(setId))) return Task.FromResult(false);
        Directory.CreateDirectory(SetsDirectory);
        File.Move(source, SetPath(setId), overwrite: false);
        return Task.FromResult(true);
    }
}

/// <summary>Reads only the current learner's reviews from the same host-scoped directory as Decks.</summary>
public sealed class DecksScheduleSource(string directory, ICardTrustedCallerSource callers, TimeProvider clock)
{
    private readonly CardFileCanonicalStore _sets = new(directory);
    private readonly CardFilePrivateReviewStore _reviews = new(directory);

    public async Task<CardSchedule> ReadAsync(Guid setId, CancellationToken token)
    {
        var caller = await callers.ResolveAsync(token) ?? throw new UnauthorizedAccessException();
        var set = await _sets.ReadForPrincipalAsync(caller, setId, token) ?? throw new InvalidOperationException();
        var records = await _reviews.ReadReviewsAsync(caller, setId, token);
        if (set.SetId != setId || caller != await callers.ResolveAsync(token)) throw new UnauthorizedAccessException();
        return CardReviewSchedule.Project(set, records, caller, clock);
    }
}
