using Avalonia.Controls;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core.Forms;
using HavenOS.Forms;

namespace Haven.Desktop.Views.Pages.Forms;

/// <summary>One Forms session per tab. Preview never receives the response store.</summary>
public sealed class FormsPage : CuiContainerControl
{
    private readonly FormHostSession _session;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly CuiControlLoader _builderLoader = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Control _builder;
    private bool _disposed;

    public FormsPage(FormHostSession session, CuiThemePreferenceContext? theme, Func<Guid?> selectedForm,
        Func<string, bool> available, Func<FormField, CancellationToken, Task<FormBindingSelection?>>? pickBinding = null,
        IFormDataReferenceLookupSource? lookup = null,
        Func<string, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? saveCsv = null) : base("Overlay")
    {
        _session = session;
        _theme = theme;
        Workspace = new FormsCuiWorkspace(session.Publications, session.Authoring, selectedForm, available,
            ShowPreviewAsync, session.Responses, ShowResponseAsync, lookup) { PickBinding = pickBinding, SaveCsv = saveCsv };
        if (theme is not null) _builderLoader.SetThemePreferenceContext(theme);
        _builder = Workspace.Mount(_builderLoader);
        AddChild(_builder);
    }

    public FormsCuiWorkspace Workspace { get; }
    internal bool CanLeave => Workspace.CanLeave && _builderLoader.WhenActionsIdleAsync().IsCompleted;
    internal void EndSession()
    {
        if (!_lifetime.IsCancellationRequested) _lifetime.Cancel();
        _session.Dispose();
    }
    internal Task FinishAsync() => _builderLoader.WhenActionsIdleAsync();

    private Task ShowPreviewAsync(FormNativePreview preview, CancellationToken token) =>
        ShowAsync(preview.CreateDocument(), preview.Register, preview, preview, null, token);

    private Task ShowResponseAsync(FormNativeResponseSurface response, CancellationToken token) =>
        ShowAsync(response.CreateDocument(), response.Register, response, response, response, token);

    private async Task ShowAsync(CuiDocument document, Action<CuiControlRegistry> register,
        ICuiBindingContext bindings, ICuiActionDispatcher actions, FormNativeResponseSurface? response,
        CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _session.RequireCurrentAsync(lifetime.Token);
        var registry = new CuiControlRegistry();
        register(registry);
        using var loader = new CuiControlLoader(registry);
        if (_theme is not null) loader.SetThemePreferenceContext(_theme);
        loader.SetBindingContext(bindings);
        loader.SetActionDispatcher(actions);
        var body = loader.Load(document) ?? throw new InvalidDataException("The form could not be displayed.");
        loader.WireBindings(body);
        using var panel = new CuiContainerControl("Vertical Stack");
        panel.SetScrolling(false, true);
        panel.SetCellGap(12);
        using var navigation = new CuiControlLoader();
        if (_theme is not null) navigation.SetThemePreferenceContext(_theme);
        if (navigation.LoadMarkup("""<Cui><Button Content="Back to builder" /></Cui>""").Root is not Button back)
            throw new InvalidDataException("The builder cannot be displayed.");
        var backLabel = response?.ReturnToAttempts == true ? "Back to responses" : "Back to builder";
        void BackLabel(string label) =>
            CuiPropertyPresentation.Set(back, "Content", label, CuiPropertyLevel.Overlay, "Forms navigation");
        BackLabel(backLabel);
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        back.Click += (_, _) =>
        {
            if (response is { IsBusy: true }) return;
            if (response is { UnsavedAnswerCount: > 0 })
            {
                BackLabel("Save or reload your answers, then return");
                return;
            }
            close.TrySetResult();
        };
        panel.AddChild(back);
        panel.AddChild(body);
        _builder.IsVisible = false;
        AddChild(panel);
        try
        {
            await close.Task.WaitAsync(lifetime.Token);
            await loader.WhenActionsIdleAsync();
            await _session.RequireCurrentAsync(lifetime.Token);
        }
        finally
        {
            if (!_disposed)
            {
                RemoveChild(panel);
                _builder.IsVisible = true;
            }
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EndSession();
        _builderLoader.Dispose();
        _lifetime.Dispose();
        base.Dispose();
    }
}
