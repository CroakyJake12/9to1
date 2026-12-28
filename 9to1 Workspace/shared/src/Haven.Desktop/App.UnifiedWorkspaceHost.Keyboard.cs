#if !ANDROID
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Automations;
using HavenOS.Apps.Browse;

namespace Haven.Desktop;

public sealed partial class App
{
    internal sealed partial class UnifiedWorkspaceHost
    {
        private void ApplyKeyboard(HavenKeyboardLayout layout) =>
            _workspace?.ApplyHostShortcuts(layout.Bindings.Where(s => s.Enabled)
                .ToDictionary(s => s.Command, s => s.Gesture, StringComparer.Ordinal));

        private async Task<IReadOnlyList<HavenShortcutChoice>> ReadKeyboardAutomationsAsync(CancellationToken token)
        {
            DemandCurrent();
            var (source, profiles, _) = ResolveAutomationComposition();
            if (source == null || profiles == null || _actor is not { } actor)
                throw new InvalidOperationException("Automations are unavailable in this profile.");
            var reader = new OriginalAutomationLibraryBindings(source, profiles, expectedActor: actor);
            try
            {
                var rows = await reader.ShortcutChoicesAsync(actor, token);
                DemandCurrent();
                if (_actor != actor) throw new UnauthorizedAccessException();
                return rows;
            }
            finally { await reader.CloseAndDrainAsync(); }
        }

        // A web engine consumes unfamiliar shortcuts before bubble handlers.
        // Native editors keep first refusal on their ordinary bubble route.
        private void OnWebShortcut(object? sender, KeyEventArgs args)
        {
            if (_workspace is { IsReady: true } current && current.State.SelectedTab.Address.IsWeb && args.Source is not TextBox &&
                args.KeyModifiers != KeyModifiers.None) OnWorkspaceKeyDown(sender, args);
        }

        private void OnWorkspaceKeyDown(object? sender, KeyEventArgs args)
        {
            if (!IsCurrent || OriginalClose != null || _workspace is not { IsReady: true } workspace ||
                args.Handled || _shellBindings?.HasOpenPanel == true || _inspector?.ContainsSource(args.Source) == true ||
                args.Source is not Control source || source.GetSelfAndVisualAncestors().TakeWhile(c => !ReferenceEquals(c, this))
                    .Any(c => c is IFocusScope or OverlayPopupHost)) return;
            using var callback = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            string command;
            Guid automation = default;
            if (args.Key == Key.Enter && source is TextBox { Name: "BrowseAddressBox", IsFocused: true })
                command = "9to1.Browse.Navigate";
            else
            {
                if (args.KeyModifiers == KeyModifiers.None || !workspace.CanUseHostShortcuts ||
                    workspace.HostShortcut(args) is not { } id ||
                    id is HavenKeyboardLayout.Address or "9to1.Browse.NextTab" or "9to1.Browse.PreviousTab") return;
                if (HavenKeyboardLayout.TryAutomation(id, out automation)) command = HavenKeyboardLayout.AutomationLibrary;
                else if (HavenKeyboardLayout.Actions.Any(action => action.Command == id)) command = id;
                else return;
            }
            if (workspace.IsActionAvailable(command) != true) return;
            args.Handled = true;
            var actual = CloudflareOriginalExecutionGuard.InvokeOriginal(this, () =>
                automation == Guid.Empty ? workspace.DispatchAsync(command, null).AsTask()
                    : OpenAutomationShortcutAsync(workspace, automation));
            lock (_gate) _sources.Add(actual);
            ObserveKeyboardSource(actual);
        }

        private async Task OpenAutomationShortcutAsync(BrowseNativeWorkspace workspace, Guid id)
        {
            if (_actor is not { } actor) return;
            await workspace.DispatchAsync(HavenKeyboardLayout.AutomationLibrary, null, _windowLifetime);
            if (!IsCurrent || _actor != actor || _mountedAutomationPage is not { } page) return;
            var generation = _sharedPanelGeneration;
            bool Current() => IsPanelCurrent(generation, actor.ProfileId) &&
                ReferenceEquals(page, _mountedAutomationPage) && _actor == actor;
            if (!await page.Bindings.SelectShortcutAsync(id, actor, Current, _windowLifetime) && Current())
                PublishSharedRefusal("AutomationShortcutUnavailable", "This automation is unavailable or has unsaved edits. Review the saved library.");
        }
    }
}
#endif
