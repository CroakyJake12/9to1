using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Infrastructure;

namespace Haven.Desktop.Views.Pages.Work;

internal sealed record OfficeReviewRequest(string App, string DisplayName, string Format, bool Import,
    string Scope, string Details, Func<CancellationToken, Task<byte[]>> Snapshot)
{
    internal bool Writer => App == "Write";
    internal string ExchangeFormat => Writer ? "docx" : "pptx";
    internal string InputFormat => Import ? Format : ExchangeFormat;
    internal string OutputFormat => Import ? ExchangeFormat : Format;
}

internal sealed record OfficeDecision(string Name, byte[] Content, byte[]? OpenDocumentPresentation = null);

/// <summary>Review, page navigation and conversion are one awaited operation of the
/// originating editor. Only the editor can create a copy or publish a destination.</summary>
internal sealed partial class OfficeReview
{
    private readonly CuiViewModel _view = new();
    private readonly Channel<string> _commands = Channel.CreateBounded<string>(1);
    private bool _ready;

    internal static Task<OfficeDecision?> ShowAsync(Control editor, OfficeReviewRequest request, CancellationToken ct) =>
        new OfficeReview().ShowCoreAsync(editor, request, ct);

    private async Task<OfficeDecision?> ShowCoreAsync(Control editor, OfficeReviewRequest request, CancellationToken ct)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (TopLevel.GetTopLevel(editor) is not Window owner) return null;
        using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var loader = new CuiControlLoader();
        loader.SetSurface(request.App);
        loader.SetBindingContext(_view);
        loader.SetActionDispatcher(_view);
        var title = request.Import ? $"Import into {request.App}" : $"Export from {request.App}";
        _view.Set("Title", title);
        _view.Set("File", request.DisplayName);
        _view.Set("Scope", request.Scope);
        _view.Set("Naming", request.Import);
        _view.Set("Name", Path.GetFileNameWithoutExtension(request.DisplayName));
        _view.Set("Accept", request.Import ? "Create native copy" : "Export " + request.Format.ToUpperInvariant());
        _view.Set("Details", request.Details);
        _view.Set("Review", "");
        _view.Set("Position", "");
        _view.Set("Image", null);
        _view.Set("Many", false);
        _view.Set("Error", false);
        _view.Set("HasPreview", false);
        _view.Set("CanProceed", false);
        _view.Set("CanGoBack", false);
        _view.Set("CanGoForward", false);
        _view.Set("Status", "Preparing document…");
        foreach (var key in new[] { "Previous", "Next", "Confirm", "Retry" })
        {
            _view.On(key, _ =>
            {
                if (!_ready) return;
                if (_commands.Writer.TryWrite(key)) _ready = false;
            });
        }
        _view.On("Cancel", _ => life.Cancel());
        var (root, issues) = loader.LoadMarkup(Markup, "OfficeReview.cui");
        if (root is null)
        {
            System.Diagnostics.Trace.TraceError("Office review could not load: " + string.Join(", ", issues.Select(i => i.Code)));
            throw new InvalidOperationException("The file review could not open.");
        }
        loader.WireBindings(root);
        var window = new Window
        {
            Title = title, Content = root, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Clamp(owner.Bounds.Width - 70, 680, 1040),
            Height = Math.Clamp(owner.Bounds.Height - 70, 490, 760),
            MinWidth = 640, MinHeight = 440
        };
        var closing = false;
        window.Closing += (_, args) =>
        {
            if (closing) return;
            args.Cancel = true;
            life.Cancel();
        };
        window.Closed += (_, _) => life.Cancel();
        window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            life.Cancel();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void Detached(object? sender, Avalonia.VisualTreeAttachmentEventArgs args) => life.Cancel();
        editor.DetachedFromVisualTree += Detached;
        Task? dialog = null;
        try
        {
            dialog = window.ShowDialog(owner);
            while (!life.IsCancellationRequested)
            {
                try
                {
                    var decision = await ReviewAsync(request, life.Token);
                    life.Token.ThrowIfCancellationRequested();
                    return decision;
                }
                catch (Exception error) when (error is InvalidDataException or IOException or TimeoutException or
                    NotSupportedException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or
                    ArgumentException or InvalidOperationException or System.Text.Json.JsonException or
                    System.Xml.XmlException or FormatException or KeyNotFoundException or OverflowException)
                {
                    life.Token.ThrowIfCancellationRequested();
                    if (Environment.GetEnvironmentVariable("NINE_OFFICE_DIAGNOSTICS") == "1")
                        Console.Error.WriteLine($"Office review error {error.GetType().Name}");
                    _view.Set("Error", true);
                    _view.Set("Review", "");
                    _view.Set("Many", false);
                    _view.Set("Position", "");
                    _view.Set("CanProceed", false);
                    _view.Set("Status", error switch
                    {
                        TimeoutException => "The document took too long. Try again or choose a smaller file.",
                        UnauthorizedAccessException => "Check that you have permission to open this file.",
                        InvalidDataException or System.Xml.XmlException =>
                            "Check the file format, size and password protection. No file was changed.",
                        _ => "Couldn’t prepare this preview. Retry or cancel to choose a different file."
                    });
                    _ready = true;
                    if (await _commands.Reader.ReadAsync(life.Token) != "Retry") return null;
                }
            }
            return null;
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested && !ct.IsCancellationRequested)
        { return null; }
        finally
        {
            closing = true;
            editor.DetachedFromVisualTree -= Detached;
            if (window.IsVisible) window.Close();
            if (dialog is not null) await dialog;
        }
    }

    private async Task<OfficeDecision> ReviewAsync(OfficeReviewRequest request, CancellationToken ct)
    {
        _ready = false;
        _view.Set("Error", false);
        _view.Set("Status", "Preparing document…");
        var input = await request.Snapshot(ct);
        ct.ThrowIfCancellationRequested();
        await using IOfficeLayoutSession session = await OfficeLayoutSession.OpenAsync(request.InputFormat, input, ct);
        var count = session.Pages.Count;
        var index = 0;
        _view.Set("Many", count > 1);
        _view.Set("Review", await Task.Run(() => OfficeExchange.Describe(request, input, count, ct), ct));
        Bitmap? bitmap = null;
        try
        {
            while (true)
            {
                _view.Set("Status", "Rendering preview…");
                _view.Set("CanProceed", false);
                _view.Set("CanGoBack", false);
                _view.Set("CanGoForward", false);
                var tile = await session.RenderPageAsync(index, 1680, ct);
                ct.ThrowIfCancellationRequested();
                var next = ToBitmap(tile);
                _view.Set("Image", next);
                bitmap?.Dispose();
                bitmap = next;
                _view.Set("HasPreview", true);
                _view.Set("Position", $"{(request.Writer ? "Page" : "Slide")} {index + 1} of {count}");
                _view.Set("Status", request.Import ? "The original file will stay unchanged." :
                    request.OutputFormat == "png" ? "The displayed slide will be exported." : "The native original will stay in your library.");
                _view.Set("CanGoBack", index > 0);
                _view.Set("CanGoForward", index + 1 < count);
                _view.Set("CanProceed", true);
                _ready = true;
                var action = await _commands.Reader.ReadAsync(ct);
                if (action == "Previous") { index = Math.Max(0, index - 1); continue; }
                if (action == "Next") { index = Math.Min(count - 1, index + 1); continue; }
                var name = (_view.Get("Name") as string ?? "").Trim();
                while (action == "Confirm" && request.Import && (name.Length is 0 or > 240 || name.Any(char.IsControl)))
                {
                    _view.Set("Status", "Enter a name between 1 and 240 characters.");
                    _ready = true;
                    action = await _commands.Reader.ReadAsync(ct);
                    name = (_view.Get("Name") as string ?? "").Trim();
                }
                if (action != "Confirm") continue;
                _view.Set("CanProceed", false);
                _view.Set("CanGoBack", false);
                _view.Set("CanGoForward", false);
                _view.Set("Status", "Preparing your copy…");
                ct.ThrowIfCancellationRequested();
                if (request.OutputFormat == request.InputFormat) return new(name, input);
                if (request.OutputFormat == "png")
                {
                    using var image = ToBitmap(await session.RenderPageAsync(index, 2560, ct));
                    using var output = new MemoryStream();
                    image.Save(output);
                    return new(name, output.ToArray());
                }
                var converted = await session.ConvertAsync(request.OutputFormat, ct);
                return new(name, converted, request.Import && request.Format == "odp" ? input : null);
            }
        }
        finally
        {
            _view.Set("HasPreview", false);
            _view.Set("Image", null);
            bitmap?.Dispose();
        }
    }

    private static Bitmap ToBitmap(WriteEngineTile tile)
    {
        var format = tile.PixelFormat == WriteEnginePixelFormat.Bgra8888 ? PixelFormat.Bgra8888 : PixelFormat.Rgba8888;
        var pinned = GCHandle.Alloc(tile.Pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(format, AlphaFormat.Premul, pinned.AddrOfPinnedObject(),
                new PixelSize(tile.PixelWidth, tile.PixelHeight), new Vector(96, 96), tile.PixelWidth * 4);
        }
        finally { pinned.Free(); }
    }
}
