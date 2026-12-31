using System.ComponentModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using HavenOS.Home.Core;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Views.Pages.Home;

internal sealed partial class HomeSettingsDestinationPage
{
    internal IAppAiCoordinatorFactory? LocalAssistant { get; init; }
    private readonly CuiContainerControl _assistantDock;
    private readonly CuiContainerControl _assistantSlot = new("Overlay") { IsVisible = false };
    private readonly CancellationTokenSource _assistantLifetime = new();
    private Task? _assistantStart;
    private FloatingAiBarState? _assistantState;
    private DeveloperSharedAiBarBinding? _assistantBridge;
    private ChatComposerCuiView? _assistantComposer;
    private CuiSceneHost? _assistantHost;

    private bool CanAskSettings => _active && IsAlive && !_unavailable && !_assistantLifetime.IsCancellationRequested
        && _pageCommands is not { IsHosted: true, IsSelected: false };

    private async Task MountSettingsAssistantAsync(IAppAiCoordinatorFactory local)
    {
        Dispatcher.UIThread.VerifyAccess();
        var token = _assistantLifetime.Token;
        var context = new SettingsContext(this);
        var state = _assistantState = local.Create(context, context);
        string Label()
        {
            var model = state.Models.FirstOrDefault(row => row.Id == state.ModelSelection?.ModelId && row.IsLocal && row.IsAvailable);
            return model is null ? "Ask Settings" : "Settings · " + model.DisplayName;
        }
        var bridge = _assistantBridge = new DeveloperSharedAiBarBinding(state, null, Label);
        bridge.Attach();
        bridge.PropertyChanged += AssistantChanged;
        var registry = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(registry);
        var composer = _assistantComposer = ChatComposerCuiView.CreateDeferred(
            new EditorAssistantComposer(state, null, () => (_generation, _category, _themePage),
                () => !CanAskSettings, () => CanAskSettings && IsEffectivelyVisible,
                () => { }, token, "settings"), "home", _source.Context);
        registry.BindAuthoredControl("ai-shared-composer", _ => composer);
        var parser = new CuiRichParser();
        var document = parser.Parse(FloatingAiBarScene.ReadSource(), "FloatingAiBar.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The shared Settings assistant could not be loaded.");
        var host = _assistantHost = new CuiSceneHost(registry);
        var shown = await host.ShowAsync(new("home.settings.ai", "Settings assistant", "Home",
            document, bridge, bridge, context)
            { ThemePreference = _source.Context, IsPublicationCurrent = () => IsAlive && !token.IsCancellationRequested }, token);
        if (shown.State != CuiSceneAvailabilityState.Ready)
        {
            _assistantSlot.IsVisible = true;
            _assistantSlot.AddChild(host);
            return;
        }
        await composer.InitializeAsync(token);
        if (token.IsCancellationRequested || !IsAlive) return;
        _assistantSlot.AddChild(host);
        SizeChanged += AssistantResized;
        UpdateSettingsAssistant();
    }

    private void AssistantChanged(object? sender, PropertyChangedEventArgs args) => UpdateSettingsAssistant();
    private void AssistantResized(object? sender, SizeChangedEventArgs args) => UpdateSettingsAssistant();

    private void UpdateSettingsAssistant()
    {
        if (_assistantHost is not { } host ||
            !_assistantSlot.AuthoredChildren.Contains(host) && !_assistantDock.AuthoredChildren.Contains(host)) return;
        var show = CanAskSettings && !_narrowNavOpen;
        var expanded = _assistantState?.Mode != FloatingAiBarMode.Collapsed;
        // The closed launcher gets its own measured row. Only the explicitly
        // opened assistant uses the page overlay. Keep the same host and draft.
        var target = expanded ? _assistantSlot : _assistantDock;
        if (!target.AuthoredChildren.Contains(host))
        {
            if (expanded) _assistantDock.RemoveChild(host);
            else _assistantSlot.RemoveChild(host);
            target.AddChild(host);
        }
        _bindings.Set("SettingsAssistantDocked", show && !expanded);
        _assistantSlot.IsVisible = show && expanded;
        _assistantSlot.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        _assistantSlot.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        host.HorizontalAlignment = expanded
            ? Avalonia.Layout.HorizontalAlignment.Right
            : Avalonia.Layout.HorizontalAlignment.Center;
        if (!show) return;
        host.Width = expanded ? Math.Clamp(Bounds.Width - 48, 208, 464) : double.NaN;
        host.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
        host.MaxHeight = expanded ? Math.Max(140, Bounds.Height - 88) : 48;
        _assistantComposer?.RefreshSurface();
    }

    private async Task CloseSettingsAssistantAsync()
    {
        SizeChanged -= AssistantResized;
        if (_assistantBridge is not null) _assistantBridge.PropertyChanged -= AssistantChanged;
        var failures = new List<Exception>();
        try { _assistantState?.Cancel(); _assistantLifetime.Cancel(); }
        catch (Exception error) { failures.Add(error); }
        if (_assistantStart is { } started)
        {
            try { await started; }
            catch (OperationCanceledException) when (started.IsCanceled && _assistantLifetime.IsCancellationRequested) { }
            catch (Exception error) { failures.Add(error); }
        }
        try { if (_assistantComposer is not null) await _assistantComposer.CloseAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { if (_assistantHost is not null) await _assistantHost.CloseOriginalAsync(); }
        catch (Exception error) { failures.Add(error); }
        if (_assistantHost is { } host)
        {
            _assistantSlot.RemoveChild(host);
            _assistantDock.RemoveChild(host);
        }
        _assistantSlot.Dispose();
        _assistantBridge?.Dispose();
        _assistantState?.Dispose();
        _assistantLifetime.Dispose();
        if (failures.Count > 0) throw new AggregateException("Unable to close the Settings assistant.", failures);
    }

    // Only static catalogue entries are contextual data. Never read live form
    // values, account names, paths, keys, memories or the user's search query.
    private sealed class SettingsContext(HomeSettingsDestinationPage owner) : IAppAiContext, IAppAiActions, ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "ready", "Settings help is ready."));
        }

        public async ValueTask<AppAiContextSnapshot> CaptureAsync(CancellationToken cancellationToken)
        {
            var acquired = await Dispatcher.UIThread.InvokeAsync<Task<AppAiContextSnapshot>>(async () =>
            {
                var category = owner._category;
                if (!owner.CanAskSettings || !owner.IsEffectivelyVisible ||
                    !await owner.IsAdmittedAsync(cancellationToken) || !owner.CanAskSettings ||
                    owner._category != category || !owner.IsEffectivelyVisible)
                    throw new UnauthorizedAccessException("Return to the current Settings page.");
                cancellationToken.ThrowIfCancellationRequested();
                var page = HomeSettingsCatalog.Get(category);
                return new("home", "settings", null, "Settings · " + page.Label, null,
                    new Dictionary<string, JsonElement>
                    {
                        ["currentPage"] = JsonSerializer.SerializeToElement(page.Description),
                        ["navigation"] = JsonSerializer.SerializeToElement(HomeSettingsCatalog.Destinations
                            .Where(entry => entry.App == null && entry.Key is not ("global-general" or "account-subscriptions"))
                            .Select(entry => HomeSettingsCatalog.GroupFor(entry).Label + " / " +
                                (HomeSettingsCatalog.TryGet(entry.Parent, out var parent) ? parent.Label + " / " : "") + entry.Label)),
                        ["access"] = JsonSerializer.SerializeToElement("Read-only help. No live values or changes.")
                    }, AppAiDataSensitivity.Public, DateTimeOffset.UtcNow);
            }, DispatcherPriority.Normal, cancellationToken).GetTask();
            return await acquired.ConfigureAwait(false);
        }

        public IReadOnlyList<AppAiActionDescriptor> Actions => [];
        public ValueTask<AppAiActionResult> ExecuteAsync(AppAiActionRequest request, CancellationToken cancellationToken) =>
            new(new AppAiActionResult(false, "Settings help is read-only.", null, "ReadOnly"));
    }
}
