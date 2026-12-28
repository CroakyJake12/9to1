#if !ANDROID
using Haven.Application;
using Haven.Application.Automations;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Automations;

internal sealed partial class OriginalAutomationLibraryBindings
{
    // Reuse this library's actual pages, cursors, authorised rows and selection
    // operation. The only persistent reference is the saved definition ID.
    internal async Task<IReadOnlyList<HavenShortcutChoice>> ShortcutChoicesAsync(
        AuthenticatedResourceActor actor, CancellationToken token)
    {
        var choices = new List<HavenShortcutChoice>();
        await InitializeAsync();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (_currentPage is not { } page || page.Actor != actor || _retiring ||
                _source?.IsIssuedOriginalObservation(page) != true)
                throw new UnauthorizedAccessException("Reopen the automation library for this profile.");
            if (page.State != CanonicalAutomationLibraryReadState.Available)
                throw new InvalidOperationException("Open Automations to connect your library first.");
            foreach (var item in _rows)
            {
                var row = DemandRow(item.Target);
                DemandActualRow(row, actor);
                if (row.Row.Value.ArchivedAt == null)
                    choices.Add(new(HavenKeyboardLayout.AutomationKey(row.Row.Value.Id), item.Name));
            }
            if (_next == null) return choices;
            await Start("older", null);
        }
    }

    internal async Task<bool> SelectShortcutAsync(Guid id, AuthenticatedResourceActor actor,
        Func<bool> stillOpen, CancellationToken token)
    {
        if (!CanPrepareOriginalBrowseClose || !stillOpen() || !TrySetValue("Search", "")) return false;
        await Start(_includeArchived ? "archives" : "refresh", null);
        while (stillOpen() && !token.IsCancellationRequested && _currentPage is { } page &&
            _source?.IsIssuedOriginalObservation(page) == true && page.Actor == actor && !_retiring)
        {
            foreach (var item in _rows)
            {
                var row = DemandRow(item.Target);
                if (row.Row.Value.Id != id || row.Row.Value.ArchivedAt != null) continue;
                DemandActualRow(row, actor);
                if (IsActionAvailable("select") != true) return false;
                await Start("select", row);
                return stillOpen() && ReferenceEquals(row, _selectedTarget);
            }
            if (_next == null || IsActionAvailable("older") != true) return false;
            await Start("older", null);
        }
        return false;
    }
}
#endif
