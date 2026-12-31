using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal HavenLayoutPreferences<ChatDiagnostics>? DebugPreferences { get; init; }
    private HavenLayoutPreferences<ChatDiagnostics>.Snapshot? _debugDisplayed;
    private bool _debugSaving;
    private string _debugNotice = "";

    private bool CanSetDebugMode => _category == "advanced" && IsAlive && _active &&
        !_unavailable && !_debugSaving && _debugDisplayed is not null &&
        ReferenceEquals(_debugDisplayed, DebugPreferences?.Current);

    private void RefreshDebugMode()
    {
        _debugDisplayed = DebugPreferences?.Current;
        _bindings.Set("SettingsAdvancedVisible", _category == "advanced");
        _bindings.Set("SettingsDebugEnabled", _debugDisplayed?.Value.Enabled == true);
        _bindings.Set("SettingsDebugCanChange", CanSetDebugMode);
        _bindings.Set("SettingsDebugHasStatus", _debugDisplayed is null || _debugSaving || _debugNotice.Length > 0);
        _bindings.Set("SettingsDebugStatus", _debugDisplayed is null ? "Reopen Settings to read this preference." :
            _debugSaving ? "Saving…" : _debugNotice);
    }

    private void OnDebugChange(HavenLayoutPreferences<ChatDiagnostics>.Snapshot snapshot)
    {
        if (!IsAlive || !_active || !ReferenceEquals(DebugPreferences?.Current, snapshot)) return;
        _debugNotice = "";
        RefreshDebugMode();
        PublishDirectory();
        if (_category == "security-permissions") RefreshV10GuardianPresentation();
        if (_category == "context-compaction") RefreshV10CompactionPresentation();
    }

    private ValueTask SetDebugModeAsync(CancellationToken caller)
    {
        if (!CanSetDebugMode || DebugPreferences is not { } store || _debugDisplayed is not { } before)
            return ValueTask.CompletedTask;
        var generation = _generation;
        return new(_work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsAlive && _active && generation == _generation && _category == "advanced");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(caller, original.Token);
            _debugSaving = true;
            try
            {
                RefreshDebugMode();
                if (!await original.AwaitAsync(IsAdmittedAsync(lifetime.Token)) ||
                    !original.IsAcceptedPublicationCurrent || !ReferenceEquals(store.Current, before)) return;
                var saved = await original.AwaitAsync(store.SaveAsync(before, new(!before.Value.Enabled), lifetime.Token));
                if (!original.IsAcceptedPublicationCurrent) return;
                if (!saved.Saved)
                {
                    await original.AwaitAsync(store.RestoreAsync(lifetime.Token));
                    if (original.IsAcceptedPublicationCurrent)
                        _debugNotice = saved.Message ?? "Debug Mode changed elsewhere. Review it before saving.";
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                if (original.IsAcceptedPublicationCurrent) _debugNotice = "Could not save Debug Mode. Check access to this profile.";
            }
            finally
            {
                _debugSaving = false;
                if (original.IsAcceptedPublicationCurrent) original.RunAcceptedPublicationCallback(RefreshDebugMode);
            }
        }));
    }
}
