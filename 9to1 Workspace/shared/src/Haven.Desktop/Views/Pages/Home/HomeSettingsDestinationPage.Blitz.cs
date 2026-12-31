using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<BlitzPreferences>? BlitzPreferencesStore { get; init; }
    private HavenLayoutPreferences<BlitzPreferences>.Snapshot? _blitzDisplayed;
    private bool _savingBlitz;
    private string _blitzNotice = "";

    private bool CanEditBlitz => _category == "ai-plugins" && IsAlive && _active && !_unavailable &&
        !_savingBlitz && _blitzDisplayed != null && ReferenceEquals(_blitzDisplayed, BlitzPreferencesStore?.Current);

    private void OnBlitzChange(HavenLayoutPreferences<BlitzPreferences>.Snapshot snapshot)
    {
        if (!IsAlive || !_active || !ReferenceEquals(snapshot, BlitzPreferencesStore?.Current)) return;
        _blitzNotice = "";
        RefreshBlitz();
    }

    private void RefreshBlitz()
    {
        _blitzDisplayed = BlitzPreferencesStore?.Current;
        var visible = _category == "ai-plugins" && _blitzDisplayed != null;
        _bindings.Set("BlitzControlsVisible", visible);
        if (!visible || _blitzDisplayed?.Value is not { } value) return;
        _bindings.Set("BlitzControlsEnabled", CanEditBlitz);
        _bindings.Set("BlitzInputsVisible", value.Mode == "On");
        _bindings.Set("BlitzKeyboardEnabled", value.VirtualKeyboard);
        _bindings.Set("BlitzNoticeVisible", _savingBlitz || _blitzNotice.Length > 0);
        _bindings.Set("BlitzNotice", _savingBlitz ? "Saving…" : _blitzNotice);
        Choices("BlitzModes", value.Mode, "Off", "View Only", "On");
        Choices("BlitzAnnotations", value.Annotations, "Ask", "Allow", "Block");

        void Choices(string name, string current, params string[] values) =>
            HomeSettingsInputs.SetChoices(_bindings, name, values.Select(choice => new Dictionary<string, object?>
            {
                ["Name"] = choice, ["Target"] = choice, ["IsSelected"] = current == choice
            }).ToArray());
    }

    private ValueTask SaveBlitzAsync(string command, object? parameter, CancellationToken caller)
    {
        if (IsActionAvailable(command) != true || BlitzPreferencesStore is not { } store ||
            _blitzDisplayed is not { } before) return ValueTask.CompletedTask;
        var next = command switch
        {
            "Settings.BlitzMode" when parameter is string mode => before.Value with { Mode = mode },
            "Settings.BlitzAnnotations" when parameter is string choice => before.Value with { Annotations = choice },
            "Settings.BlitzKeyboard" => before.Value with { VirtualKeyboard = !before.Value.VirtualKeyboard },
            _ => before.Value
        };
        if (next == before.Value || !next.IsValid()) return ValueTask.CompletedTask;
        var generation = _generation;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsAlive && _active && generation == _generation && _category == "ai-plugins");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            _savingBlitz = true;
            try
            {
                RefreshBlitz();
                if (!await original.AwaitAsync(IsAdmittedAsync(lifetime.Token)) ||
                    !original.IsAcceptedPublicationCurrent || !ReferenceEquals(store.Current, before)) return;
                var result = await original.AwaitAsync(store.SaveAsync(before, next, lifetime.Token));
                if (!result.Saved && original.IsAcceptedPublicationCurrent)
                {
                    await original.AwaitAsync(store.RestoreAsync(lifetime.Token));
                    if (original.IsAcceptedPublicationCurrent)
                        _blitzNotice = "Blitz settings changed elsewhere. Check the current settings and try again.";
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                if (original.IsAcceptedPublicationCurrent) _blitzNotice = "Could not save Blitz settings. Check access to this profile.";
            }
            finally
            {
                _savingBlitz = false;
                if (IsAlive && _active && _category == "ai-plugins") RefreshBlitz();
            }
        }));
    }
}
