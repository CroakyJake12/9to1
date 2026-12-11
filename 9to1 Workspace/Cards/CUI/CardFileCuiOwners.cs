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
        TimeProvider? clock = null)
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
        return new CardCuiWorkspace(source, gateway, richEditor, reviews, preferences, creator, deletion);
    }
}
