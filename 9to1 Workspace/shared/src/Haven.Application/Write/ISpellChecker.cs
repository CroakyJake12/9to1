namespace Haven.Application;

/// <summary>
/// Shared spelling service contract (Specification V8 s8.B.b.iii.11). Implementations
/// resolve through the canonical infrastructure registration; when no dictionary is
/// available the checker reports <see cref="IsAvailable"/> = false and callers show
/// that honestly instead of fabricating results.
/// </summary>
public interface IWriteSpellChecker
{
    bool IsAvailable { get; }
    bool IsCorrect(string word);
    IReadOnlyList<string> Suggest(string word, int maxResults = 3);
    bool AddToUserDictionary(string word);
}
