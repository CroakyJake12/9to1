using Haven.Desktop.Services;
using HavenOS.Apps.Dev;
using LargeText = Haven.Desktop.Services.DeveloperManualSourceReadOwner.OriginalSelectedText;
using TextPage = Haven.Desktop.Services.DeveloperManualSourceReadOwner.SelectedTextPage;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private LargeText? _largeText;
    private TextPage? _largeTextPage;
    private string _largeTextStatus = "";
    private string? _largeSectionDraft;
    private bool _largeSectionStale;

    private bool TryGetSelectedTextValue(string path, out object? value)
    {
        value = path switch
        {
            "LargeSourceVisible" => _largeText is not null,
            "StandardSourceVisible" => _largeText is null,
            "LargeSourceName" => _largeText?.RelativePath ?? "",
            "LargeSourceText" => _largeTextPage?.Text ?? "",
            "LargeSourceRange" => _largeTextPage is { } page
                ? $"{(_largeSectionDraft is null ? "Read-only view" : "Editing section")} · bytes {page.FirstByte + 1:N0}–{page.NextByte:N0} of {page.TotalBytes:N0}"
                : "",
            "LargeSourceStatus" => _largeTextStatus,
            "LargeSourceReadOnly" => _largeSectionDraft is null && _largeTextPage is not null,
            "LargeSourceEditing" => _largeSectionDraft is not null,
            "LargeSectionDraft" => _largeSectionDraft ?? "",
            "LargeSectionEditAvailable" => _largeSectionDraft is null && CanEditSelectedLargeSource,
            "CanSaveLargeSection" => !_pending && HasLargeSectionDraft && CanEditSelectedLargeSource,
            "CanCloseLargeSection" => !_pending && !HasLargeSectionDraft,
            "CanReadPreviousSourceSection" => !_pending && _largeSectionDraft is null && _largeTextPage?.FirstByte > 0,
            "CanReadNextSourceSection" => !_pending && _largeSectionDraft is null && _largeTextPage is { } current && current.NextByte < current.TotalBytes,
            _ => null
        };
        return value is not null;
    }

    private bool CanEditSelectedLargeSource => _manual && _manualReader?.CanEditLargeSourceSections == true &&
            _presentOriginalProjectRead is not null && _largeTextPage is not null && !_largeSectionStale;

    private bool HasLargeSectionDraft => _largeSectionDraft is not null && _largeTextPage is { } page &&
            !string.Equals(_largeSectionDraft, page.Text, StringComparison.Ordinal);

    private bool TrySetLargeSectionDraft(object? value)
        {
            if (value is not string text) return false;
            long generation;
            lock (_gate)
            {
                if (_pending || _largeSectionDraft is null || !CanEditSelectedLargeSource) return false;
                generation = _generation;
            }
            _work.RunSynchronous(original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                original.DemandPublication();
                lock (_gate) _largeSectionDraft = text;
                NotifyOriginal(original);
            });
            return true;
        }

    private static bool IsLargeSourceCommand(string command) =>
        command is "dev.large-source-previous" or "dev.large-source-next" or "dev.large-source-close"
            or "dev.large-source-edit" or "dev.large-source-save" or "dev.large-source-discard";

    private bool IsLargeSourceActionAvailable(string command) => command switch
    {
        "dev.large-source-previous" => _largeText is not null && _largeSectionDraft is null && _largeTextPage?.FirstByte > 0,
        "dev.large-source-next" => _largeText is not null && _largeSectionDraft is null && _largeTextPage is { } page && page.NextByte < page.TotalBytes,
        "dev.large-source-close" => _largeText is not null && !HasLargeSectionDraft,
        "dev.large-source-edit" => _largeSectionDraft is null && CanEditSelectedLargeSource,
        "dev.large-source-save" => HasLargeSectionDraft && CanEditSelectedLargeSource,
        "dev.large-source-discard" => _largeSectionDraft is not null,
        _ => false
    };

    private ValueTask DispatchLargeSourceAsync(string command, CancellationToken token)
    {
        long generation;
        LargeText selected;
        TextPage? page;
        string? draft;
        lock (_gate)
        {
            if (IsActionAvailable(command) != true || _largeText is not { } active) return ValueTask.CompletedTask;
            generation = _generation;
            selected = active;
            page = _largeTextPage;
            draft = _largeSectionDraft;
            _pending = true;
        }
        try
        {
            return new(_work.RunAsync(async original =>
            {
                original.BindPublicationGuard(() => IsCurrent(generation));
                try
                {
                    if (command == "dev.large-source-edit" || command == "dev.large-source-discard")
                    {
                        await PublishAsync(original, () =>
                        {
                            if (!ReferenceEquals(_largeText, selected) || !ReferenceEquals(_largeTextPage, page)) return;
                            _largeSectionDraft = command == "dev.large-source-edit" ? page?.Text : null;
                            _largeTextStatus = command == "dev.large-source-discard"
                                ? _largeSectionStale ? "Section edits discarded. Reopen the file before editing." : "Section edits discarded."
                                : "";
                        }).ConfigureAwait(false);
                        return;
                    }
                    if (command == "dev.large-source-save")
                    {
                        var result = await original.AwaitAsync(InvokeOriginalSource(() => _manualReader!.SaveOriginalLargeSourceSectionAsync(
                            selected, page!, draft!, _presentOriginalProjectRead!, token))).ConfigureAwait(false);
                        if (result == DeveloperManualSourceReadOwner.LargeSectionSaveResult.Stale)
                        {
                            await PublishAsync(original, () =>
                            {
                                _largeSectionStale = true;
                                _largeTextStatus = "The file changed. Copy your draft if needed, then reopen the file before saving.";
                            }).ConfigureAwait(false);
                            return;
                        }
                        if (result == DeveloperManualSourceReadOwner.LargeSectionSaveResult.Declined)
                        {
                            await PublishAsync(original, () => _largeTextStatus = "Not saved. Your section edits are still here.").ConfigureAwait(false);
                            return;
                        }
                        // The original file identity retired at the verified atomic
                        // replacement. Do not keep navigable stale paths or require a
                        // second approval to acknowledge a save that already succeeded.
                        await PublishAsync(original, () =>
                        {
                            _largeSectionDraft = null;
                            _largeTextPage = null;
                            _largeTextStatus = "Section saved. Close this view and reopen the file to continue.";
                        }).ConfigureAwait(false);
                        return;
                    }
                    if (command == "dev.large-source-close")
                    {
                        await original.AwaitAsync(selected.DisposeAsync().AsTask()).ConfigureAwait(false);
                        await PublishAsync(original, () =>
                        {
                            if (!ReferenceEquals(_largeText, selected)) return;
                            _largeText = null; _largeTextPage = null; _largeSectionDraft = null; _largeSectionStale = false; _largeTextStatus = "";
                        }).ConfigureAwait(false);
                        return;
                    }
                    var part = await original.AwaitAsync(InvokeOriginalSource(() => command == "dev.large-source-next"
                        ? selected.OpenNextPageAsync(page!.NextByte, token)
                        : selected.OpenPreviousPageAsync(page!.FirstByte, token))).ConfigureAwait(false);
                    await PublishAsync(original, () =>
                    {
                        if (ReferenceEquals(_largeText, selected) && ReferenceEquals(_largeTextPage, page))
                            _largeTextPage = part;
                    }).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    original.Retain(error);
                    await PublishAsync(original, () =>
                    {
                        if (!ReferenceEquals(_largeText, selected)) return;
                        if (command == "dev.large-source-save")
                        {
                            _largeTextStatus = "Couldn’t confirm the save. Your draft is still here.";
                            return;
                        }
                        _largeTextPage = null;
                        _largeTextStatus = "The file changed or could no longer be read. Close it and open it again.";
                    }).ConfigureAwait(false);
                }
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

    private async Task PublishSelectedLargeSourceAsync(DesktopOriginalWorkLifetime.Original original,
        DeveloperResolvedProject project, LargeText selected, Action verifyCurrentSelection, CancellationToken token)
    {
        var first = await original.AwaitAsync(InvokeOriginalSource(() => selected.OpenNextPageAsync(0, token))).ConfigureAwait(false);
        if (_largeText is { } prior)
            await original.AwaitAsync(prior.DisposeAsync().AsTask()).ConfigureAwait(false);
        await PublishAsync(original, () =>
        {
            if (_project.Reference != project.Reference || _project.Root != project.Root || _project.Repository != project.Repository)
                return;
            verifyCurrentSelection();
            _largeText = selected;
            _largeTextPage = first;
            _largeSectionDraft = null;
            _largeSectionStale = false;
            _largeTextStatus = "";
            _workbenchPanel = "code";
            _status = CanEditSelectedLargeSource ? "Opened the source in sections." : "Opened the source read-only.";
        }).ConfigureAwait(false);
    }
}
