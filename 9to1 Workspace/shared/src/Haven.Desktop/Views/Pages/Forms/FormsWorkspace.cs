#if !ANDROID
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CakeOS.Cui;
using CakeOS.Cui.Runtime;
using CakeOS.Cui.Themes;
using Haven.Application;
using Haven.Core.Forms;
using Haven.Desktop.Services;
using HavenOS.Files.NativeHost;
using HavenOS.Forms;

namespace Haven.Desktop.Views.Pages.Forms;

internal sealed class FormsWorkspace : CuiContainerControl, ILocalWorkspaceContent, ICuiActionDispatcher
{
    private readonly LocalFormLibrary _library;
    private readonly WorkspaceAction _run;
    private readonly CuiThemePreferenceContext? _theme;
    private readonly Func<FormField, CancellationToken, Task<FormBindingSelection?>>? _pick;
    private readonly CuiControlLoader _loader = new();
    private readonly CuiViewModel _view = new();
    private readonly Control _setup;
    private FormsPage? _page;
    private FormHostSession? _session;
    private bool _active, _busy, _disposed;

    internal FormsWorkspace(LocalFormLibrary library, WorkspaceAction run, CuiThemePreferenceContext? theme,
        Func<FormField, CancellationToken, Task<FormBindingSelection?>>? pick = null) : base("Overlay")
    {
        _library = library;
        _run = run;
        _theme = theme;
        _pick = pick;
        _view.Set("status", "Checking this device’s Forms library…");
        _view.Set("ready", false);
        _loader.SetSurface("Forms");
        if (theme is not null) _loader.SetThemePreferenceContext(theme);
        _loader.SetBindingContext(_view);
        _loader.SetActionDispatcher(this);
        _setup = _loader.LoadMarkup("""
            <Cui id="forms.access" version="1">
              <Theme Name="user_preference">
                <Page id="forms-library" Background="{Resource CuiWorkspaceBrush}">
                  <Container Type="Vertical Stack" HorizontalAlignment="Center" VerticalAlignment="Center"
                             MaxWidth="510" CellGap="14" Padding="24" CornerRadius="18" Background="{Resource CuiPanelBrush}">
                    <Text Text="Forms" FontSize="22" FontWeight="700"/>
                    <Text Text="Create forms, tests and quizzes. Collect and review responses on this device." TextWrapping="Wrap"/>
                    <Text Text="{Binding status}" TextWrapping="Wrap" Role="status"/>
                    <Button Action="forms.connect" Content="Review library access" HorizontalAlignment="Left"
                            Interactive="{Binding ready}" AccentRole="Primary" MinHeight="38"/>
                  </Container>
                </Page>
              </Theme>
            </Cui>
            """, "FormsAccess.cui").Root ?? throw new InvalidDataException("The Forms library could not open.");
        _loader.WireBindings(_setup);
        AddChild(_setup);
    }

    public Task ActivateAsync(CancellationToken token)
    {
        _active = true;
        return OpenAsync(false, token);
    }

    public ValueTask DispatchAsync(string command, object? parameter, CancellationToken token = default) =>
        command == "forms.connect" && parameter is null && _active && !_busy && _page is null
            ? new(_run(() => OpenAsync(true, token))) : ValueTask.CompletedTask;

    private async Task OpenAsync(bool connect, CancellationToken token)
    {
        if (!_active || _busy || _page is not null) return;
        _busy = true;
        _view.Set("ready", false);
        _view.Set("status", connect ? "Review library access in Home." : "Checking access…");
        try
        {
            var session = await _library.OpenAsync(connect, token);
            if (!_active || token.IsCancellationRequested) { session?.Dispose(); return; }
            if (session is null)
            {
                _view.Set("status", connect ? "The library is still disconnected. Review access to try again." :
                    "Connect your local Forms library to this profile. Your forms and answers stay private.");
                return;
            }
            _session = session;
            try
            {
                var page = new FormsPage(session, _theme, () => null, _ => _active && _session == session,
                    _pick, saveCsv: SaveResponseAsync);
                try { AddChild(page); }
                catch { page.Dispose(); throw; }
                _page = page;
                _setup.IsVisible = false;
            }
            catch { _session = null; session.Dispose(); throw; }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { _view.Set("status", "Review cancelled. Check your library before continuing."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine("[Forms library] " + error.GetType().Name);
            _view.Set("status", "Couldn’t open the library. Check your local profile and try again.");
        }
        finally
        {
            _busy = false;
            if (_active) _view.Set("ready", _page is null);
        }
    }

    private async Task<bool> SaveResponseAsync(string title, ReadOnlyMemory<byte> csv, CancellationToken token)
    {
        if (_session is not { } session || _page?.Workspace.FormID is not { } form ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } picker)
            throw new InvalidOperationException();
        async Task Demand()
        {
            await session.RequireCurrentAsync(token);
            var current = await session.Publications.ReadAsync(form, token);
            if (!current.Success || !_active || session != _session || _page?.Workspace.FormID != form)
                throw new UnauthorizedAccessException();
        }
        await Demand();
        using var folder = await picker.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        using var fallback = Directory.Exists(folder?.TryGetLocalPath()) ? null :
            await picker.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        using var file = await picker.SaveFilePickerAsync(new()
        {
            Title = "Export this response and released marks to a new CSV file",
            SuggestedFileName = SelectedLocalOutput.SuggestedStem(title) + " response.csv",
            SuggestedStartLocation = fallback ?? folder,
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }]
        });
        if (file is null) return false;
        await Demand();
        using var output = new SelectedLocalOutput(file.TryGetLocalPath() ?? throw new IOException(), "csv");
        await using (var stream = output.Open())
        {
            await stream.WriteAsync(csv, token);
            await stream.FlushAsync(token);
        }
        await Demand();
        output.Publish(token, csv.Length);
        return true;
    }

    public bool CanLeave => !_busy && _page?.CanLeave != false && _loader.WhenActionsIdleAsync().IsCompleted;
    public void Deactivate()
    {
        _active = false;
        _page?.EndSession();
    }
    public Task FinishAsync() => Task.WhenAll(_loader.WhenActionsIdleAsync(), _page?.FinishAsync() ?? Task.CompletedTask);
    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Deactivate();
        _page?.Dispose();
        _loader.Dispose();
        base.Dispose();
    }
}
#endif
