using System.Text.Json;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;

namespace Haven.Desktop.Views.Pages.Development;

public sealed partial class DeveloperProjectWorkbenchPage
{
    private sealed record SizePair(double[] Columns, double[] Rows);
    private sealed record PanelState(List<string> Order, List<string> Popped, Dictionary<string,List<string>> Groups,
        Dictionary<string,string> Tabs, Dictionary<int,SizePair> Sizes);
    private sealed record ProjectLayout(CuiWorkspaceLayoutKind Kind, Dictionary<string,PanelState> States);
    private CuiWorkspaceLayoutKind _initialKind = CuiWorkspaceLayoutKind.FixedStates;
    private BuildProjectStartPreferences? _layoutStore;
    private string? _layoutOriginal;

    private static bool ValidPanels(PanelState state)
    {
        static bool Known(string name) => WorkspaceTools.Any(t => t.Tool == name);
        static bool ValidSizes(double[]? values, int count) => values != null && values.Length == count &&
            values.All(v => double.IsFinite(v) && v > 0 && v <= 1) && Math.Abs(values.Sum() - 1) < .001;
        if (state is not { Order.Count: >= 1 and <= 6, Popped.Count: <= 6, Groups.Count: <= 6,
            Tabs.Count: <= 6, Sizes.Count: <= 6 }) return false;
        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var anchor in state.Order)
        {
            if (!Known(anchor)) return false;
            if (!state.Groups.TryGetValue(anchor, out var group)) group = [anchor];
            if (group == null || !group.Contains(anchor) || group.Any(t => !Known(t) || !all.Add(t))) return false;
            if (state.Tabs.TryGetValue(anchor, out var tab) && !group.Contains(tab)) return false;
        }
        if (state.Groups.Keys.Concat(state.Tabs.Keys).Any(k => !state.Order.Contains(k)) ||
            state.Popped.Any(t => !Known(t) || !all.Add(t))) return false;
        return state.Sizes.All(pair => pair.Key is > 0 and <= 6 && pair.Value != null &&
            ValidSizes(pair.Value.Columns, pair.Key == 1 ? 1 : 2) &&
            ValidSizes(pair.Value.Rows, (pair.Key + 1) / 2));
    }

    internal async Task BindProjectLayoutAsync(BuildProjectStartPreferences? preferences, CancellationToken token)
    {
        Loaded += OnWorkspaceLoaded;
        if (preferences == null || !preferences.CanEdit) return;
        try
        {
            var raw = await preferences.ReadLayoutAsync(_project.Reference, token);
            if (raw != null)
            {
                if (raw.Length > 32768) return;
                var restored = JsonSerializer.Deserialize<ProjectLayout>(raw);
                if (restored is not { States.Count: <= 8 } || !Enum.IsDefined(restored.Kind) ||
                    restored.States.Any(s => s.Key is not ("fixed" or "adaptive" or "cui:editing" or "cs:editing" or
                        "other:editing" or "cui:running" or "cs:running" or "other:running") || !ValidPanels(s.Value))) return;
                _initialKind = restored.Kind;
                foreach (var (key, state) in restored.States)
                    _workspaceStates[key] = (state.Order, state.Popped, state.Groups, state.Tabs,
                        state.Sizes.ToDictionary(p => p.Key, p => (p.Value.Columns, p.Value.Rows)));
            }
            _layoutOriginal = raw;
            _layoutStore = preferences;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException)
        { _status = "Using the default layout. Your saved settings were preserved."; }
    }

    private void OnWorkspaceLoaded(object? sender, RoutedEventArgs args)
    {
        Loaded -= OnWorkspaceLoaded;
        if (!_active || _work.IsRetiring) return;
        var generation = _generation;
        _ = _work.RunAsync(async original =>
        {
            original.BindPublicationGuard(() => IsCurrent(generation));
            using var scope = original.CreateOwnedLinkedScope(_businessToken);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent(generation) || _workspaceActive || !IsLoaded) return;
                EnterWorkspace(notify: false, editing: false);
                NotifyOriginal(original);
            }, DispatcherPriority.Loaded);
            if (!IsCurrent(generation) || !HasCuiDesignerSource() || !ShowsCuiVisualEditor ||
                _cuiLiveReloadMode == HavenOS.Apps.Dev.DeveloperLiveReloadMode.Paused) return;
            if (!IsCurrentCuiPreviewMounted() && !ShowsSavedLandingInVisual() &&
                IsActionAvailable("dev.preview-cui-draft") == true) await DispatchCuiPreviewAsync(scope.Token);
            if (IsCurrent(generation)) await PopulateVisibleCuiOutlineAsync(scope.Token);
        });
    }

    private async Task SaveLayoutPreferenceAsync(CancellationToken token)
    {
        if (_layoutStore == null || _workspaceControl == null) return;
        SaveWorkspaceState();
        var states = _workspaceStates.ToDictionary(p => p.Key, p => new PanelState(p.Value.Order,
            p.Value.Popped, p.Value.Groups, p.Value.ActiveTabs,
            p.Value.Tracks.Where(t => t.Key > 0).ToDictionary(t => t.Key, t => new SizePair(t.Value.Item1, t.Value.Item2))));
        var message = "Layout saved for this project.";
        try
        {
            if (states.Values.Any(s => !ValidPanels(s))) message = "Keep at least one panel to save this layout.";
            else
            {
                var serialized = JsonSerializer.Serialize(new ProjectLayout(_workspaceControl.Model.Kind, states));
                var saved = await _layoutStore.SaveLayoutAsync(_project.Reference, _layoutOriginal, serialized, token);
                if (saved) _layoutOriginal = serialized;
                else message = "Another tab saved this layout. Your arrangement remains in this tab.";
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        { message = "Could not save the layout. Your arrangement remains in this tab."; }
        if (_active && !_work.IsRetiring)
        {
            _status = message;
            NotifyWorkspaceBindings();
        }
    }
}
