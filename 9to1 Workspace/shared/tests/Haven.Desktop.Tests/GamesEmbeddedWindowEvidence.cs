using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Haven.Application.Games;

namespace Haven.Desktop.Tests;

/// <summary>Read-only evidence from the private X server, including native child pixels that Avalonia cannot capture.</summary>
internal static class GamesEmbeddedWindowEvidence
{
    internal sealed record Receipt(string HostWindow, string GameWindow, int ProcessId, string Executable,
        int Width, int Height, string GameCapture, string WindowCapture, string GameCaptureSha256,
        string HostTree, string GameTree, bool RenderedBlueAndWarmFixturePixels);

    internal sealed record ReplacementRetirementReceipt(int RetiredProcessId, string RetiredWindow,
        int ReplacementProcessId, string ReplacementWindow, string ReplacementHost, string Executable,
        bool RetiredWindowIdReused, string CurrentWindowOwner, string CurrentWindowTree);

    internal static async Task<Receipt> CaptureAsync(GodotEmbeddedWindow target, nint topLevel,
        string executable, string evidenceDirectory, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || target.HandleDescriptor != "XID")
            throw new PlatformNotSupportedException("This native pixel/parenting qualification currently requires the private X11 test display.");
        var hostId = Xid(target.Handle);
        var tree = await ToolAsync("/usr/bin/xwininfo", ["-id", hostId, "-tree"], token);
        string? gameId = null;
        string? gameTree = null;
        int processId = 0;
        foreach (Match child in Regex.Matches(tree, @"(?m)^\s+(0x[0-9a-fA-F]+)\s"))
        {
            var candidate = child.Groups[1].Value;
            var properties = await ToolAsync("/usr/bin/xprop", ["-id", candidate, "_NET_WM_PID"], token);
            var pid = Regex.Match(properties, @"_NET_WM_PID\([^)]*\)\s*=\s*(\d+)");
            if (!pid.Success || !int.TryParse(pid.Groups[1].Value, out var candidatePid)) continue;
            var processDirectory = "/proc/" + candidatePid.ToString(CultureInfo.InvariantCulture);
            var image = new FileInfo(Path.Combine(processDirectory, "exe")).ResolveLinkTarget(true)?.FullName;
            if (image != Path.GetFullPath(executable)) continue;
            var processStatus = await File.ReadAllTextAsync(Path.Combine(processDirectory, "status"), token);
            var parentPid = Regex.Match(processStatus, @"(?m)^PPid:\s*(\d+)\s*$");
            Require(parentPid.Success && parentPid.Groups[1].Value == Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                "The rendered Godot window does not belong to this probe's directly owned process.");
            var details = await ToolAsync("/usr/bin/xwininfo", ["-id", candidate, "-tree"], token);
            var parent = Regex.Match(details, @"Parent window id:\s*(0x[0-9a-fA-F]+)");
            Require(parent.Success && SameXid(parent.Groups[1].Value, hostId),
                "The Godot game is not parented directly to the owned native viewport.");
            gameId = candidate; gameTree = details; processId = candidatePid; break;
        }
        Require(gameId is not null, "No owned Godot game window was found beneath the native viewport.");
        var attributes = await ToolAsync("/usr/bin/xwininfo", ["-id", gameId!], token);
        Require(attributes.Contains("Map State: IsViewable", StringComparison.Ordinal), "The embedded Godot window is not viewable.");
        var width = ReadDimension(attributes, "Width");
        var height = ReadDimension(attributes, "Height");
        Require(width == target.Width && height == target.Height,
            $"The embedded game is {width}x{height}, but the owned viewport is {target.Width}x{target.Height} pixels.");

        var gameXwd = Path.Combine(evidenceDirectory, "embedded-game.xwd");
        await ToolAsync("/usr/bin/xwd", ["-silent", "-nobdrs", "-id", gameId!, "-out", gameXwd], token);
        var gamePng = Path.Combine(evidenceDirectory, "embedded-game.png");
        var colors = ConvertXwd(gameXwd, gamePng);
        Require(colors.Blue && colors.Warm, "The embedded framebuffer did not contain the running fixture's blue background and warm rectangle.");
        var windowXwd = Path.Combine(evidenceDirectory, "embedded-workspace.xwd");
        await ToolAsync("/usr/bin/xwd", ["-silent", "-nobdrs", "-id", Xid(topLevel), "-out", windowXwd], token);
        var windowPng = Path.Combine(evidenceDirectory, "embedded-workspace.png");
        ConvertXwd(windowXwd, windowPng);
        return new(hostId, gameId!, processId, executable, width, height, gamePng, windowPng,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(gamePng))).ToLowerInvariant(), tree, gameTree!, true);
    }

    internal static async Task VerifyStoppedAsync(Receipt receipt, CancellationToken token)
    {
        Require(!Directory.Exists("/proc/" + receipt.ProcessId.ToString(CultureInfo.InvariantCulture)),
            "The observed owned game process still exists after Stop completed.");
        // Its host may legitimately have been destroyed when the stopped preview
        // was hidden. A process exit plus an absent game XID proves game retirement.
        var result = await ToolResultAsync("/usr/bin/xwininfo", ["-id", receipt.GameWindow], token);
        Require(result.ExitCode != 0, "The game native window still exists after its owned process exited.");
    }

    internal static async Task<ReplacementRetirementReceipt> VerifyReplacedAsync(Receipt retired,
        Receipt replacement, CancellationToken token)
    {
        Require(retired.ProcessId != replacement.ProcessId,
            "The replacement renderer must have a different owned process.");
        Require(!Directory.Exists("/proc/" + retired.ProcessId.ToString(CultureInfo.InvariantCulture)),
            "The previous owned renderer process still exists after replacement.");

        // X11 may reuse a departed client's resource IDs. A new capture alone is
        // insufficient: recheck the successor's process and native parent now.
        var processDirectory = "/proc/" + replacement.ProcessId.ToString(CultureInfo.InvariantCulture);
        var image = new FileInfo(Path.Combine(processDirectory, "exe")).ResolveLinkTarget(true)?.FullName;
        Require(image == Path.GetFullPath(replacement.Executable)
            && image == Path.GetFullPath(retired.Executable),
            "The replacement window no longer belongs to the observed engine executable.");
        var status = await File.ReadAllTextAsync(Path.Combine(processDirectory, "status"), token);
        var parentPid = Regex.Match(status, @"(?m)^PPid:\s*(\d+)\s*$");
        Require(parentPid.Success && parentPid.Groups[1].Value == Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            "The replacement renderer is not this probe's directly owned process.");
        var properties = await ToolAsync("/usr/bin/xprop", ["-id", replacement.GameWindow, "_NET_WM_PID"], token);
        var owner = Regex.Match(properties, @"_NET_WM_PID\([^)]*\)\s*=\s*(\d+)");
        Require(owner.Success && owner.Groups[1].Value == replacement.ProcessId.ToString(CultureInfo.InvariantCulture),
            "The replacement window no longer has the captured successor process as its owner.");
        var tree = await ToolAsync("/usr/bin/xwininfo", ["-id", replacement.GameWindow, "-tree"], token);
        var parent = Regex.Match(tree, @"Parent window id:\s*(0x[0-9a-fA-F]+)");
        Require(parent.Success && SameXid(parent.Groups[1].Value, replacement.HostWindow),
            "The replacement window is no longer directly parented to its captured owned viewport.");
        var attributes = await ToolAsync("/usr/bin/xwininfo", ["-id", replacement.GameWindow], token);
        Require(attributes.Contains("Map State: IsViewable", StringComparison.Ordinal)
            && ReadDimension(attributes, "Width") == replacement.Width
            && ReadDimension(attributes, "Height") == replacement.Height,
            "The replacement window is no longer viewable at its captured viewport dimensions.");

        var previousWindow = await ToolResultAsync("/usr/bin/xwininfo", ["-id", retired.GameWindow], token);
        var reused = previousWindow.ExitCode == 0;
        Require(!reused || SameXid(retired.GameWindow, replacement.GameWindow),
            "A window with the retired renderer's ID remains outside the verified replacement.");
        Require(!Directory.Exists("/proc/" + retired.ProcessId.ToString(CultureInfo.InvariantCulture)),
            "The retired renderer process identity appeared again during the replacement check.");
        return new(retired.ProcessId, retired.GameWindow, replacement.ProcessId, replacement.GameWindow,
            replacement.HostWindow, image!, reused, properties, tree);
    }

    private static int ReadDimension(string text, string key)
    {
        var match = Regex.Match(text, @"(?m)^\s*" + key + @":\s*(\d+)\s*$");
        Require(match.Success && int.TryParse(match.Groups[1].Value, out _), "The native window geometry could not be read.");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // /usr/include/X11/XWDFile.h: 25 network-order CARD32 fields, followed by
    // the name, 12-byte XWDColor entries and the described packed pixel data.
    private static (bool Blue, bool Warm) ConvertXwd(string source, string destination)
    {
        var info = new FileInfo(source);
        Require(info.Length is >= 100 and <= 72 * 1024 * 1024, "The native framebuffer capture is missing or oversized.");
        var bytes = File.ReadAllBytes(source);
        uint Field(int index) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(index * 4, 4));
        var header = Field(0); var width = Field(4); var height = Field(5);
        var order = Field(7); var bits = Field(11); var stride = Field(12);
        var redMask = Field(14); var greenMask = Field(15); var blueMask = Field(16);
        var colors = Field(19);
        Require(Field(1) == 7 && Field(2) == 2 && Field(6) == 0 && order <= 1
            && bits is 24 or 32 && Field(13) is 4 or 5,
            "The test framebuffer is not a supported true-color XWD image.");
        Require(width is > 0 and <= 8192 && height is > 0 and <= 8192 && (ulong)width * height <= 16777216
            && header >= 100 && colors <= 4096 && redMask != 0 && greenMask != 0 && blueMask != 0,
            "The native framebuffer dimensions or channel masks are invalid.");
        var pixelBytes = bits / 8;
        var offset = (ulong)header + colors * 12UL;
        Require(stride >= width * pixelBytes && stride <= width * pixelBytes + 4096
            && offset + (ulong)stride * height <= (ulong)bytes.Length, "The native framebuffer data is truncated.");
        var rgba = new byte[checked((int)(width * height * 4))];
        var sawBlue = false; var sawWarm = false;
        for (var y = 0; y < (int)height; y++)
        for (var x = 0; x < (int)width; x++)
        {
            var position = checked((int)(offset + (ulong)y * stride + (ulong)x * pixelBytes));
            uint pixel = 0;
            for (var component = 0; component < (int)pixelBytes; component++)
                pixel |= (uint)bytes[position + component] << (order == 0 ? component * 8 : ((int)pixelBytes - component - 1) * 8);
            var red = Channel(pixel, redMask); var green = Channel(pixel, greenMask); var blue = Channel(pixel, blueMask);
            var target = (y * (int)width + x) * 4;
            rgba[target] = blue; rgba[target + 1] = green; rgba[target + 2] = red; rgba[target + 3] = 255;
            sawBlue |= blue > red + 15 && blue > green + 10;
            sawWarm |= red > 160 && red > green + 10 && green > blue + 10;
        }
        using var bitmap = new WriteableBitmap(new PixelSize((int)width, (int)height), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var buffer = bitmap.Lock())
            for (var y = 0; y < (int)height; y++)
                Marshal.Copy(rgba, y * (int)width * 4, IntPtr.Add(buffer.Address, y * buffer.RowBytes), (int)width * 4);
        bitmap.Save(destination);
        return (sawBlue, sawWarm);
    }

    private static byte Channel(uint pixel, uint mask)
    {
        var shift = BitOperations.TrailingZeroCount(mask);
        var maximum = mask >> shift;
        return (byte)((((ulong)(pixel & mask) >> shift) * 255 + maximum / 2) / maximum);
    }
    private static string Xid(nint id) => "0x" + id.ToInt64().ToString("x", CultureInfo.InvariantCulture);
    private static bool SameXid(string a, string b) => ulong.Parse(a[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        == ulong.Parse(b[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private sealed record ToolResult(int ExitCode, string Output, string Error);
    private static async Task<string> ToolAsync(string executable, string[] arguments, CancellationToken token)
    {
        var result = await ToolResultAsync(executable, arguments, token);
        Require(result.ExitCode == 0, executable + " failed: " + result.Error);
        return result.Output;
    }
    private static async Task<ToolResult> ToolResultAsync(string executable, string[] arguments, CancellationToken token)
    {
        Require(File.Exists(executable), "Native capture tool is unavailable: " + executable);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Native capture tool did not start.");
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new(process.ExitCode, await output, await error);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { }
            throw;
        }
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
