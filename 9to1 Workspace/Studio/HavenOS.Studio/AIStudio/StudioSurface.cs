using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace HavenOS.AIStudio;

/// <summary>Single 9UI scene owner for both the Haven route and the standalone window.</summary>
public sealed partial class StudioSurface : UserControl, IStudioFileDialogs, IAsyncDisposable
{
    private readonly CuiSceneHost _host = new();
    public CakeOS.Cui.Themes.CuiThemePreferenceContext? InterfaceTheme { get; init; }
    internal Func<Func<Task>, Task>? InTab { init => _bindings.InTab = value; }
    private readonly StudioCuiBindings _bindings;
    private readonly CancellationTokenSource _view = new();
    private Task? _initialization, _closingTask;
    private IStorageProvider Storage => TopLevel.GetTopLevel(this)?.StorageProvider
        ?? throw new InvalidOperationException("Reopen Studio to choose a file.");

    public StudioSurface(AIStudioApi api, StudioAgentDestinations? agents = null, StudioSpeech? speech = null) : this((files, publish) => new StudioCuiBindings(api, files, publish, agents, speech)) { }

    internal StudioSurface(Func<IStudioFileDialogs, Action<Action>, StudioCuiBindings> create)
    {
        _bindings = create(this, publish =>
        {
            if (_closingTask is null) Dispatcher.UIThread.Post(() => { if (_closingTask is null) publish(); });
        });
        Content = _host;
        SizeChanged += (_, size) => _bindings.SetViewportWidth(size.NewSize.Width);
    }

    public Task OpenAsync() => _initialization ??= InitializeSceneAsync();

    public static AIStudioApi CreateLocalApi()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "9to1", "AIStudio");
        return new(new JsonStudioProjectStore(path), new UnavailableStudioRuntimeAdapter(),
            new UnavailableCanonicalAgentBuilderAdapter(), new JsonStudioResourceStore(path),
            new UnavailableStudioPermissionSimulationAdapter(), new UnavailableStudioContextInspectorAdapter(),
            new UnavailableStudioReplayAdapter());
    }

    private async Task InitializeSceneAsync()
    {
        using var input = typeof(StudioSurface).Assembly.GetManifestResourceStream("HavenOS.AIStudio.Studio.cui")
            ?? throw new InvalidDataException("Studio CUI resource is missing.");
        using var reader = new StreamReader(input);
        var parser = new CuiRichParser();
        var document = parser.Parse(await reader.ReadToEndAsync(_view.Token), "Studio.cui");
        if (parser.Diagnostics.Diagnostics.Any(item => item.Severity == CuiDiagnosticSeverity.Error))
            throw new InvalidDataException("Studio CUI document is invalid.");
        var scene = new CuiNativeScene("app.studio", "9to1 AI Studio", "Studio", document, _bindings, _bindings,
            new PresentationReadiness())
        {
            IsPublicationCurrent = () => _closingTask is null && !_view.IsCancellationRequested,
            ThemePreference = InterfaceTheme
        };
        var readiness = await _host.ShowAsync(scene, _view.Token);
        if (readiness.State != CuiSceneAvailabilityState.Ready) throw new InvalidOperationException(readiness.Message);
        await _bindings.InitializeAsync(_view.Token);
    }

    public ValueTask DisposeAsync() => new(_closingTask ??= DrainAsync());

    private async Task DrainAsync()
    {
        await Task.Yield();
        _view.Cancel();
        try { await _bindings.DisposeAsync(); }
        finally { await _host.CloseOriginalAsync(); }
        try { if (_initialization is not null) await _initialization; }
        catch (Exception error) { Console.Error.WriteLine("Studio initialization stopped: " + error.GetType().Name); }
        _host.Dispose();
        _view.Dispose();
    }

    public async Task<byte[]?> ImportAsync(CancellationToken cancellationToken)
    {
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        { Title = "Open an AI Studio project", AllowMultiple = false, FileTypeFilter = [new("AI Studio project") { Patterns = ["*.json"] }] });
        if (files.Count == 0) return null;
        using var file = files[0];
        await using var stream = await file.OpenReadAsync();
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > 16 * 1024 * 1024) throw new InvalidDataException("The project bundle exceeds the 16 MiB import limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public async Task<bool> ExportAsync(string suggestedName, byte[] bytes, CancellationToken cancellationToken)
    {
        var picker = Storage;
        using var documents = await picker.TryGetWellKnownFolderAsync(WellKnownFolder.Documents);
        using var home = Directory.Exists(documents?.TryGetLocalPath()) ? null :
            await picker.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var stem = HavenOS.Files.NativeHost.SelectedLocalOutput.SuggestedStem(
            suggestedName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? suggestedName[..^5] : suggestedName);
        using var file = await picker.SaveFilePickerAsync(new FilePickerSaveOptions
        {
          Title = "Export AI Studio project", SuggestedFileName = stem + ".json", DefaultExtension = "json",
          SuggestedStartLocation = home ?? documents,
          ShowOverwritePrompt = true,
          FileTypeChoices = [new("AI Studio project") { Patterns = ["*.json"] }] });
        if (file is null) return false;
        if (_closingTask is not null) return false;
        using var destination = file.TryGetLocalPath() is { } path
            ? new HavenOS.Files.NativeHost.SelectedLocalOutput(path, replaceConfirmed: true) : null;
        await using (var output = destination?.Open() ?? await file.OpenWriteAsync())
        {
            await StudioProjectExport.WriteAsync(output, bytes, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        if (destination is not null)
        {
            if (_closingTask is not null) return false;
            destination.Publish(cancellationToken, bytes.LongLength);
        }
        return true;
    }

    private sealed class PresentationReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "StudioPresentation",
                "Studio presentation can load. Runtime and self-check readiness are verified independently."));
        }
    }
}
