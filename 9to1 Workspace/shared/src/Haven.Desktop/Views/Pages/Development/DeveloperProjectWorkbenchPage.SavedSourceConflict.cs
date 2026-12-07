using Haven.Desktop.Services;
using HavenOS.Apps.Dev;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    // The last authorised READ for this open tab, not a durable grant or a write token.
    private sealed record SavedSourceConflict(DeveloperProjectReference Project, string Root, string Text, string Sha256);

    private SavedSourceConflict? CurrentSavedSourceConflict() =>
        _manual && CurrentSourceTab()?.SavedConflict is { } saved &&
        saved.Project == _project.Reference && StringComparer.Ordinal.Equals(saved.Root, _project.Root.Location) ? saved : null;

    private bool TryGetSavedSourceConflictValue(string path, out object? value)
    {
        var saved = CurrentSavedSourceConflict();
        value = path switch
        {
            "HasSavedSourceConflict" => saved is not null,
            "ConflictingSavedSource" => saved?.Text ?? "",
            "CanUseSavedSourceBase" => IsActionAvailable("dev.use-saved-source-base"),
            _ => null
        };
        return value is not null;
    }

    private ValueTask UseSavedSourceBaseAsync(CancellationToken token)
    {
        long generation; Guid tabId; long draftRevision; SavedSourceConflict shown;
        lock (_gate)
        {
            if (IsActionAvailable("dev.use-saved-source-base") != true || CurrentSavedSourceConflict() is not { } saved ||
                CurrentSourceTab() is not { } selected)
                throw new InvalidOperationException("Open a file with a saved-source conflict before choosing a new review base.");
            generation = _generation; tabId = selected.Id; draftRevision = _manualDraftRevision; shown = saved; _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                var adopted = false;
                try
                {
                    original.DemandPublication(); token.ThrowIfCancellationRequested();
                    var project = await ResolveProjectAsync(original, token).ConfigureAwait(false);
                    if (project.Reference != shown.Project || !StringComparer.Ordinal.Equals(project.Root.Location, shown.Root))
                        throw new InvalidOperationException("The project changed. Open the current file again before reviewing.");
                    string path; lock (_gate)
                    {
                        if (CurrentSourceTab() is not { } selected || selected.Id != tabId)
                            throw new InvalidOperationException("The selected source tab changed.");
                        path = selected.Path;
                    }
                    var fresh = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.ReadFileAsync(project, path, token))).ConfigureAwait(false);
                    var hash = DeveloperManualSourceEditOwner.Sha256(fresh);
                    await PublishAsync(original, () =>
                    {
                        if (CurrentSourceTab() is not { } tab || tab.Id != tabId || !ReferenceEquals(CurrentSavedSourceConflict(), shown))
                            return;
                        if (!StringComparer.Ordinal.Equals(hash, shown.Sha256))
                        {
                            tab.SavedConflict = shown with { Text = fresh, Sha256 = hash };
                            _status = "The saved file changed again. Compare this newer version before choosing it.";
                            return;
                        }
                        if (_manualDraftRevision != draftRevision)
                        {
                            _status = "Your draft changed during the check. Compare it again before choosing the saved version.";
                            return;
                        }
                        // Only change the in-memory basis. The untouched draft must still
                        // pass explicit review, exact-revision validation and Home WRITE.
                        _manualDraftBaseline = fresh; _manualBeforeText = fresh; _manualBeforeSha256 = hash;
                        _manualDraftRevision = checked(_manualDraftRevision + 1);
                        _manualAfterText = ""; _manualAfterSha256 = ""; _manualReviewed = false; _manualReviewRevision = -1;
                        tab.SavedConflict = null; tab.Pass = null; _pass = null;
                        tab.DraftHistory = null; tab.DraftHistoryBasis = null;
                        StoreSelectedTab(); adopted = true;
                        _status = "Review base updated. Your draft is unchanged; review it before applying.";
                    }).ConfigureAwait(false);
                    if (adopted) await SaveCleanSessionAsync(original, project, token).ConfigureAwait(false);
                }
                catch (Exception error) { original.Retain(error); }
                finally
                {
                    lock (_gate) _pending = false;
                    if (IsCurrent(generation))
                        try { await PublishAsync(original, () => { }).ConfigureAwait(false); }
                        catch (Exception error) { original.Retain(error); }
                    original.ThrowRetained();
                }
            }));
        }
        catch { lock (_gate) _pending = false; throw; }
    }
}
