using Avalonia.Controls;

namespace HavenOS.AIStudio;

public sealed class MainWindow : Window
{
    private readonly StudioSurface _surface;
    private Task? _closingTask;
    private bool _closed;
    public Task Initialization { get; private set; } = Task.CompletedTask;

    public MainWindow() : this(StudioSurface.CreateLocalApi()) { }

    public MainWindow(AIStudioApi api, StudioEngineCheckController? engine = null, bool debugMode = false)
    {
        Title = "9to1 AI Studio";
        Width = 1280;
        Height = 860;
        MinWidth = 400;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (debugMode) engine ??= StudioWorkerRegistration.CreateController().Controller;
        _surface = engine is null ? new StudioSurface(api)
            : new StudioSurface((files, publish) => new StudioCuiBindings(api, engine, files, publish, debugMode));
        Content = _surface;
        Opened += OnOpened;
        Closing += OnClosing;
    }

    private async void OnOpened(object? sender, EventArgs args)
    {
        Initialization = _surface.OpenAsync();
        try { await Initialization; }
        catch (Exception error)
        {
            Console.Error.WriteLine("Studio initialization failed: " + error.GetType().Name);
            Title = "9to1 AI Studio — unavailable";
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_closed) return;
        args.Cancel = true;
        if (_closingTask is not null) return;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _closingTask = CloseSceneAsync(start.Task);
        start.SetResult();
    }

    private async Task CloseSceneAsync(Task start)
    {
        await start;
        try
        {
            await _surface.DisposeAsync();
            _closed = true;
            Close();
        }
        catch (Exception error)
        { Console.Error.WriteLine("Studio close/drain failed: " + error); Title = "9to1 AI Studio — close needs attention"; }
    }

}
