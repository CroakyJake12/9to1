using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Haven.Desktop.Tests;

/// <summary>Measured input into only this probe's actual X11 windows. No headless
/// Click event or assigned SelectedIndex is used as native evidence.</summary>
internal sealed class GamesNativeProjectTaskInput(string evidenceDirectory, List<object> actions, List<object> captures)
{
    private const string Xdotool = "/home/jacob/.local/bin/xdotool";
    private readonly string _display = Environment.GetEnvironmentVariable("DISPLAY") ?? "";
    private readonly string? _authority = Environment.GetEnvironmentVariable("XAUTHORITY");
    internal static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    internal static string Xid(Window window)
    {
        var handle = window.TryGetPlatformHandle();
        Require(handle is { HandleDescriptor: "XID" } && handle.Handle != IntPtr.Zero,
            "The qualification window has no actual native X11 identity.");
        return "0x" + handle!.Handle.ToInt64().ToString("x", CultureInfo.InvariantCulture);
    }

    internal async Task ClickAsync(Window window, Control control, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        Require(TopLevel.GetTopLevel(control) == window && window.IsVisible
            && control.IsEffectivelyVisible && control.IsEffectivelyEnabled,
            "The measured control is unavailable in its exact owned native window: " + control.Name);
        control.BringIntoView(); await SettleAsync(window, token);
        Require(control.Bounds.Width > 0 && control.Bounds.Height > 0, "The native target has no layout.");
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        Require(point is { } actual && new Rect(default(Point), window.ClientSize).Contains(actual),
            "The native target is outside the current window.");
        var x = checked((int)Math.Round(point!.Value.X * window.RenderScaling));
        var y = checked((int)Math.Round(point.Value.Y * window.RenderScaling));
        var xid = Xid(window);
        await InputAsync(["windowfocus", "--sync", xid], token);
        await InputAsync(["mousemove", "--window", xid, Number(x), Number(y)], token);
        try { await InputAsync(["mousedown", "1"], token); await Task.Delay(40, token); }
        finally { await InputAsync(["mouseup", "1"], CancellationToken.None); }
        await SettleAsync(window, token);
        actions.Add(new { Operation = "native-pointer", Control = control.Name, Text = (control as Button)?.Content?.ToString(),
            Xid = xid, Pixel = new[] { x, y }, window.RenderScaling, Utc = DateTimeOffset.UtcNow });
    }

    internal async Task TypeAsync(Window window, TextBox control, string text, CancellationToken token)
    {
        Require(!control.IsReadOnly, "The native input is read-only.");
        await ClickAsync(window, control, token);
        await InputAsync(["key", "--clearmodifiers", "ctrl+a"], token);
        await InputAsync(["type", "--clearmodifiers", "--delay", "1", "--", text], token);
        await WaitAsync(() => control.Text == text, "Native typing did not reach the original input.", token);
        actions.Add(new { Operation = "native-text", Control = control.Name,
            Characters = text.Length, Sha256 = HashText(text), Utc = DateTimeOffset.UtcNow });
    }

    internal async Task ChooseAsync(Window window, SelectingItemsControl control, object selected, CancellationToken token)
    {
        var index = control.Items.IndexOf(selected);
        Require(index >= 0, "The exact observed choice is no longer present.");
        if (control is ListBox)
        {
            control.BringIntoView(); await SettleAsync(window, token);
            var row = control.ContainerFromIndex(index) ?? throw new InvalidOperationException("The source row is not realized.");
            row.BringIntoView(); await SettleAsync(window, token);
            row = control.ContainerFromIndex(index) ?? throw new InvalidOperationException("The source row retired before input.");
            Require(ReferenceEquals(control.Items[index], selected), "The source row identity changed before native input.");
            await ClickAsync(window, row, token);
        }
        else if (control is ComboBox combo)
        {
            int FocusedIndex()
            {
                var focused = window.FocusManager?.GetFocusedElement() as Control;
                if (focused is null) return -1;
                for (var candidate = 0; candidate < combo.Items.Count; candidate++)
                    if (combo.ContainerFromIndex(candidate) is { } row
                        && (ReferenceEquals(focused, row) || focused.GetVisualAncestors().Any(item => ReferenceEquals(item, row)))) return candidate;
                return -1;
            }
            await ClickAsync(window, combo, token);
            await WaitAsync(() => combo.IsDropDownOpen, "The native model chooser did not open.", token);
            if (combo.SelectedIndex < 0)
            {
                await InputAsync(["key", "--clearmodifiers", "Down"], token);
                await WaitAsync(() => combo.IsDropDownOpen && FocusedIndex() == 0, "The model popup did not receive native focus.", token);
            }
            await InputAsync(["key", "--clearmodifiers", "Home"], token);
            await WaitAsync(() => combo.IsDropDownOpen && FocusedIndex() == 0, "The model popup did not focus its first choice.", token);
            for (var step = 0; step < index; step++) await InputAsync(["key", "--clearmodifiers", "Down"], token);
            await WaitAsync(() => combo.IsDropDownOpen && FocusedIndex() == index, "The model popup did not focus the observed model.", token);
            Require(ReferenceEquals(combo.Items[index], selected), "The exact model choice changed during native selection.");
            await InputAsync(["key", "--clearmodifiers", "Return"], token);
        }
        else throw new NotSupportedException("Use the actual Games file list or configured model selector.");
        await WaitAsync(() => ReferenceEquals(control.SelectedItem, selected), "The native choice did not acknowledge the observed item.", token);
        actions.Add(new { Operation = "native-choice", Control = control.Name, Index = index,
            Value = selected.ToString(), Utc = DateTimeOffset.UtcNow });
    }

    internal async Task CaptureAsync(Window window, string name, CancellationToken token)
    {
        await SettleAsync(window, token);
        var scale = window.RenderScaling;
        var size = new PixelSize(checked((int)Math.Ceiling(window.ClientSize.Width * scale)),
            checked((int)Math.Ceiling(window.ClientSize.Height * scale)));
        Require(size.Width > 0 && size.Height > 0, "The shown native window has no capture size.");
        var path = Path.Combine(evidenceDirectory, name + ".png");
        using (var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale)))
        { bitmap.Render(window); bitmap.Save(path); }
        Require(new FileInfo(path).Length > 256, "The native CUI capture is empty.");
        captures.Add(new { File = path, Sha256 = HashFile(path), size.Width, size.Height, NativeWindow = Xid(window),
            Method = "Rendered capture of the shown native CUI window; actual X11 input is recorded separately" });
    }

    internal async Task VerifyWindowAsync(Window window, CancellationToken token)
    {
        var xid = Xid(window);
        var result = await ToolAsync("/usr/bin/xwininfo", ["-id", xid], token);
        Require(result.ExitCode == 0 && result.Output.Contains("Map State: IsViewable", StringComparison.Ordinal),
            "The actual qualification window is not viewable.");
        actions.Add(new { Operation = "native-window-observed", Xid = xid, ProcessId = Environment.ProcessId,
            Client = new[] { window.ClientSize.Width, window.ClientSize.Height }, Utc = DateTimeOffset.UtcNow });
    }

    private async Task InputAsync(string[] arguments, CancellationToken token)
    {
        GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        Require(_display == Environment.GetEnvironmentVariable("DISPLAY")
            && _authority == Environment.GetEnvironmentVariable("XAUTHORITY"), "The private input display changed.");
        var result = await ToolAsync(Xdotool, arguments, token);
        Require(result.ExitCode == 0, "Private native input failed: " + result.Error);
    }

    private async Task<(int ExitCode, string Output, string Error)> ToolAsync(string executable, string[] arguments, CancellationToken token)
    {
        Require(File.Exists(executable), "The native qualification tool is unavailable: " + executable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var start = new ProcessStartInfo(executable)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DISPLAY"] = _display;
        if (_authority is not null) start.Environment["XAUTHORITY"] = _authority;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("The owned native input child could not start.");
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try { await process.WaitForExitAsync(deadline.Token); return (process.ExitCode, await output, await error); }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
            try { await Task.WhenAll(output, error); } catch (OperationCanceledException) { }
            throw;
        }
    }

    internal static async Task SettleAsync(Window window, CancellationToken token)
    {
        window.UpdateLayout(); await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await Task.Delay(60, token); window.UpdateLayout();
    }

    internal static async Task WaitAsync(Func<bool> ready, string message, CancellationToken token)
    {
        var started = Stopwatch.StartNew();
        while (!ready())
        {
            token.ThrowIfCancellationRequested();
            if (started.Elapsed > TimeSpan.FromSeconds(20)) throw new InvalidOperationException(message);
            await Task.Delay(25, token);
        }
    }

    internal static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    internal static string HashText(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
