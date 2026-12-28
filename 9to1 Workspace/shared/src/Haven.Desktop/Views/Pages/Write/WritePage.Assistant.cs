using System.ComponentModel;
using Avalonia;
using Haven.UI;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Chat;
using NineToOne.Cui.AI;

namespace Haven.Desktop.Views.Pages.Write;

/// <summary>One assistant per original personal Write tab. It uses the same
/// scene, model picker, composer and reviewed turns as Build and Games.</summary>
public sealed partial class WritePage
{
    private FloatingAiBarState? _documentAi;
    private DeveloperSharedAiBarBinding? _documentBridge;
    private ChatComposerCuiView? _documentComposer;
    private CuiSceneHost? _documentBar;
    private CancellationTokenSource? _assistantLife;
    private Guid? _assistantDocument;
    private bool _shareSelection = true;
    private bool PassageAttached => _documentBridge?.Team.SharedPassage ?? _shareSelection;
    private bool _needsAssistantReset;
    private bool _assistantRefreshQueued;
    private bool DocumentAssistantAvailable => CanPublishOriginal && _initialized && !_busy && !_closePreparing
        && _route.Document is { } active && ReferenceEquals(active, Document) && _assistantDocument == active.Id
        && !_needsAssistantReset && _assistantLife?.IsCancellationRequested == false;
    private bool AssistantRunning => _documentBridge?.Team.Busy == true || _documentAi?.RequestState is
        AppAiRequestState.CapturingContext or AppAiRequestState.Generating or AppAiRequestState.WaitingForApproval
        or AppAiRequestState.ExecutingAction;

    internal InvalidDataException? AssistantStartupError { get; private set; }

    internal async Task BindDocumentAssistantAsync(IAppAiCoordinatorFactory factory, DesktopCloudModels cloud,
        ICuiSceneReadiness readiness, CuiThemePreferenceContext? theme, CancellationToken token)
    {
        try { await MountDocumentAssistantAsync(factory, cloud, readiness, theme, token); }
        catch (InvalidDataException failure) when (ReferenceEquals(Content, Scene) && !token.IsCancellationRequested)
        {
            // An invalid optional scene never obtained the document or an
            // action. Drain its actual owners before continuing without it.
            AssistantStartupError = failure;
            StopDocumentAssistant();
            await CloseDocumentAssistantAsync(failure);
            token.ThrowIfCancellationRequested();
            System.Diagnostics.Trace.TraceWarning("Write opened without the optional assistant after a scene load failure.");
        }
    }

    private async Task MountDocumentAssistantAsync(IAppAiCoordinatorFactory factory, DesktopCloudModels cloud,
        ICuiSceneReadiness readiness, CuiThemePreferenceContext? theme, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_assistantLife is not null) throw new InvalidOperationException("This document assistant already has an owner.");
        _assistantLife = new CancellationTokenSource();
        var context = new PassageContext(this, readiness);
        var state = _documentAi = factory.Create(context, context);
        var team = new DeveloperWorkforceSession(state, factory, context, CapturePassage, StagePassageAsync,
            RunPassageTurnAsync, () => _documentBridge?.NotifyTeam(), cloud,
            new(PassageAssignment, text => text, ReadPassageProposal, IsDocument: true));
        _documentBridge = new DeveloperSharedAiBarBinding(state, team, PassageLabel);
        _documentBridge.Attach();
        _documentBridge.PropertyChanged += RefreshDocumentAssistant;
        var controls = new CuiControlRegistry { ScaleAuthoredInterfaceMetrics = true };
        NineToOne.Web.BrowserCanonicalIcons.Register(controls);
        var composer = _documentComposer = ChatComposerCuiView.CreateDeferred(new EditorAssistantComposer(state, team,
            () => (_assistantDocument, _editGeneration, _route.DocumentSurface.GetTarget(), _shareSelection),
            () => !DocumentAssistantAvailable, () => DocumentAssistantAvailable && IsEffectivelyVisible,
            () => { }, _assistantLife.Token, "passage", new SelectionChip(this)), "write", theme);
        controls.BindAuthoredControl("ai-shared-composer", _ => composer);
        var parser = new CuiRichParser();
        var document = parser.Parse(FloatingAiBarScene.ReadSource(), "FloatingAiBar.cui");
        if (parser.Diagnostics.Diagnostics.Any(d => d.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("The shared Write assistant could not be loaded.");
        var host = _documentBar = new CuiSceneHost(controls) { IsVisible = false };
        await host.ShowAsync(new("write.shared-ai-bar", "Writing assistant", "Write",
            document, _documentBridge, _documentBridge, readiness)
            { ThemePreference = theme, IsPublicationCurrent = () => CanPublishOriginal }, token);
        await composer.InitializeAsync(token);
        token.ThrowIfCancellationRequested();

        // This runs once before publication. The original scene stays mounted
        // while the same composer changes between a floating button and a dock.
        Content = null;
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("*,Auto") };
        grid.Children.Add(Scene);
        grid.Children.Add(host);
        Content = grid;
        Scene.SizeChanged += OnEditorWidthChanged;
        Scene.LayoutUpdated += OnDocumentAreaMoved;
        _route.PresentationChanged += DocumentPresentationChanged;
        SizeChanged += OnAssistantSizeChanged;
    }

    private void OnEditorWidthChanged(object? sender, SizeChangedEventArgs args)
    {
        if (CanPublishOriginal && args.WidthChanged && args.NewSize.Width > 0)
            Scene.UpdateScene(() => _route.ApplyOmnibarWidth(args.NewSize.Width));
    }
    private void OnAssistantSizeChanged(object? sender, SizeChangedEventArgs args) => PlaceDocumentAssistant();

    private void OnDocumentAreaMoved(object? sender, EventArgs args) => PlaceDocumentAssistant();

    internal bool HasWritingToolsOpen => _documentAi is { Mode: not FloatingAiBarMode.Collapsed };
    internal void OpenWritingTools() => _documentAi?.Expand();
    private bool _spacesChatMounted;
    internal void SetSpacesChatMounted(bool mounted)
    {
        if (_spacesChatMounted == mounted) return;
        _spacesChatMounted = mounted;
        PlaceDocumentAssistant();
    }

    private void PlaceDocumentAssistant()
    {
        if (_documentBar is not { } host || !CanPublishOriginal) return;
        host.IsVisible = _route.Document is not null && !_needsAssistantReset && (!_spacesChatMounted || HasWritingToolsOpen);
        if (!host.IsVisible) return;
        var expanded = _documentAi?.Mode != FloatingAiBarMode.Collapsed;
        var width = Bounds.Width > 0 ? Bounds.Width : 1200;
        var height = Bounds.Height > 0 ? Bounds.Height : 720;
        var area = _route.DocumentScroller.Bounds;
        var left = area.Width >= 242 ? Math.Clamp(area.X, 0, Math.Max(0, width - 242)) : 0;
        var right = area.Width >= 242 ? Math.Clamp(width - area.Right, 0, Math.Max(0, width - left - 242)) : 0;
        var available = Math.Max(200, width - left - right - 20);
        Grid.SetRow(host, expanded ? 1 : 0);
        Grid.SetColumn(host, 0);
        host.VerticalAlignment = VerticalAlignment.Bottom;
        host.HorizontalAlignment = HorizontalAlignment.Center;
        host.MaxHeight = expanded ? Math.Max(126, height * .44) : 48;
        host.Width = expanded ? Math.Min(660, available) : 110;
        host.Margin = new Thickness(left, expanded ? 4 : 0, right, expanded ? 10 : 48);
    }

    private void RefreshDocumentAssistant(object? sender, PropertyChangedEventArgs args)
    {
        if (!CanPublishOriginal || _assistantLife?.IsCancellationRequested != false) return;
        if (_needsAssistantReset && !AssistantRunning) ClearDocumentAssistant();
        PlaceDocumentAssistant();
        _documentComposer?.RefreshSurface();
    }

    private void DocumentPresentationChanged(object? sender, EventArgs args)
    {
        if (!CanPublishOriginal || _documentBar is null) return;
        if (_assistantDocument != _route.Document?.Id)
        {
            _assistantDocument = _route.Document?.Id;
            _needsAssistantReset = true;
            _documentBridge?.Team.Stop();
            _documentAi?.Cancel();
            if (!AssistantRunning) ClearDocumentAssistant();
        }
        PlaceDocumentAssistant();
        if (_documentAi?.Mode == FloatingAiBarMode.Collapsed || _assistantRefreshQueued) return;
        _assistantRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _assistantRefreshQueued = false;
            if (CanPublishOriginal) _documentBridge?.NotifyTeam();
        }, DispatcherPriority.Background);
    }

    private void ClearDocumentAssistant()
    {
        _needsAssistantReset = false;
        _shareSelection = true;
        _documentBridge?.ClearDocument();
    }

    private Task RunPassageTurnAsync(Func<CancellationToken, Task> action, CancellationToken token) =>
        RunOriginalAsync(async () =>
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, _assistantLife!.Token);
            await ObserveOriginalAsync(() => action(stop.Token));
        });

    private sealed class SelectionChip(WritePage owner) : IEditorAssistantSelection
    {
        private const string Key = "app:write-selection";
        public bool CanAttach => owner._documentBridge?.Team.SharedPassage is null && !owner._shareSelection && !string.IsNullOrWhiteSpace(owner._route.SelectedText);
        public IReadOnlyList<ChatComposerChip> Chips
        {
            get
            {
                if (owner._documentAi?.Mode == FloatingAiBarMode.Collapsed || !owner.PassageAttached ||
                    owner._documentBridge?.Team.Locked == true || owner.CapturePassage()?.Text is not { } text) return [];
                var shortText = text.ReplaceLineEndings(" ").Trim();
                var length = System.Globalization.StringInfo.ParseCombiningCharacters(shortText);
                if (length.Length > 28) shortText = shortText[..length[27]] + "…";
                return [new(Key, $"“{shortText}”", true, "write")];
            }
        }

        public void Inspect(string id)
        {
            if (id == Key && owner.CapturePassage()?.Text is { } text)
                owner.OwnOriginalSceneCallback(() => owner._route.InspectPassage(text));
        }
        public void Detach(string id)
        {
            if (id != Key) return;
            owner._shareSelection = false;
            owner._documentBridge?.Team.RemoveSharedPassage();
            owner._documentBridge?.NotifyTeam();
        }
        public void Attach()
        {
            if (!CanAttach) return;
            owner._shareSelection = true;
            owner._documentBridge?.NotifyTeam();
        }
    }

    private void StopDocumentAssistant()
    {
        if (_documentBridge is not null)
        {
            _documentBridge.PropertyChanged -= RefreshDocumentAssistant;
            _documentBridge.Team.Stop();
        }
        _documentAi?.Cancel();
        _assistantLife?.Cancel();
    }

    private Task CloseDocumentAssistantAsync() => CloseDocumentAssistantAsync(null);

    private async Task CloseDocumentAssistantAsync(InvalidDataException? startup)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_assistantLife is null) return;
        Scene.LayoutUpdated -= OnDocumentAreaMoved;
        Scene.SizeChanged -= OnEditorWidthChanged;
        SizeChanged -= OnAssistantSizeChanged;
        _route.PresentationChanged -= DocumentPresentationChanged;
        List<Exception> failures = [];
        try { if (_documentComposer is not null) await _documentComposer.CloseAsync(); }
        catch (Exception error) { failures.Add(error); }
        try { if (_documentBar is not null) await _documentBar.CloseOriginalAsync(); }
        catch (Exception error)
        {
            // The guarded host rethrows its originally recorded Show error.
            // Only acknowledge that exact object. Preserve every other failure.
            if (!ReferenceEquals(error, startup)) failures.Add(error);
        }
        _documentBridge?.Dispose();
        _documentAi?.Dispose();
        _assistantLife.Dispose();
        _documentComposer = null;
        _documentBridge = null;
        _documentAi = null;
        _documentBar = null;
        _assistantLife = null;
        if (failures.Count != 0)
        {
            if (startup is not null) failures.Insert(0, startup);
            throw new AggregateException("Write could not close the assistant.", failures);
        }
    }
}

internal sealed partial class WordWriteHavenScene
{
    internal void InspectPassage(string text)
    {
        BeginForm("Selected text", $"From {Document?.Title} · version {Document?.Version}. Only these words are attached.",
            "Write.Assistant.Context.");
        _formPanel!.Add(Caption(text));
        var done = Btn("Write.Assistant.CloseContext", "Done", Haven.UI.Components.ButtonVariant.Primary);
        done.Invoked += (_, _) => OwnOriginalCallback(CloseForm);
        _formPanel.Add(done);
    }
}
