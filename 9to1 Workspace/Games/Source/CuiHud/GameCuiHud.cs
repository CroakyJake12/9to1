// Canonical opt-in Games companion source. Compile this file in the Godot game project.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CakeOS.Cui.Runtime;
using Godot;
using Microsoft.Win32.SafeHandles;

namespace NineToOne.Games.CuiHud;

/// <summary>The game registers capabilities explicitly; the HUD never inspects or invokes arbitrary methods.</summary>
public interface IGameCuiHudCapabilities
{
    bool TryGetHudCapability(string registration, out CuiGameHudAction? action);
}

public partial class GameCuiHud : CanvasLayer
{
    [Export] public string HudAsset { get; set; } = "";
    [Export] public string HudAssetSha256 { get; set; } = "";
    [Export] public string RuntimeManifestSha256 { get; set; } = "";
    [Export] public string CapabilityRegistration { get; set; } = "";
    [Export] public Vector2I LogicalSize { get; set; } = new(192, 96);
    [Export] public Rect2 Destination { get; set; } = new(0, 0, 192, 96);
    [Export] public float RasterScale { get; set; } = 1;

    private const long Generation = 1;
    private const long LeftPointer = 1;
    private ICuiGameHudSurface? _surface;
    private ImageTexture? _texture;
    private CanvasItemMaterial? _material;
    private Window? _window;
    private bool _mounted, _disabled;

    public override void _Ready()
    {
        // A stock scene/project stays untouched. Only an explicitly configured save can mount.
        if (string.IsNullOrEmpty(HudAsset) && string.IsNullOrEmpty(HudAssetSha256)
            && string.IsNullOrEmpty(RuntimeManifestSha256) && string.IsNullOrEmpty(CapabilityRegistration)) return;
        try
        {
            if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException("CUI HUD runtime is available only on qualified Linux x64 managed Play.");
            if (Owner is null || GetParent() is not IGameCuiHudCapabilities game
                || !HudFileAdmission.Identifier(CapabilityRegistration)
                || !game.TryGetHudCapability(CapabilityRegistration, out var action) || action is null)
                throw new InvalidDataException("Select a saved scene HUD and an explicitly registered game capability.");
            if (!HudFileAdmission.AssetPath(HudAsset))
                throw new InvalidDataException("Choose a saved project-relative Hud/*.cui file.");

            // Godot may load the project assembly from memory (Assembly.Location is empty).
            // This initial companion supports only the real saved Linux Play Debug closure.
            var projectRoot = ProjectSettings.GlobalizePath("res://");
            HudFileAdmission.VerifyRuntime(HudFileAdmission.PlayOutput(projectRoot), RuntimeManifestSha256);
            var markup = HudFileAdmission.ReadMarkup(projectRoot, HudAsset, HudAssetSha256);
            var startup = CuiGameHudHost.TryStart(out var host);
            if (startup != CuiGameHudStartStatus.Started || host is null)
                throw new InvalidOperationException("The managed CUI HUD runtime refused its isolated bootstrap: " + startup);

            _window = GetWindow();
            var viewport = new CuiGameHudViewport(Generation, _window.GetWindowId(), Destination.Position.X,
                Destination.Position.Y, Destination.Size.X, Destination.Size.Y,
                LogicalSize.X, LogicalSize.Y, RasterScale);
            _surface = host.Mount(viewport, markup, action);
            var frame = _surface.Render();
            using var image = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Rgba8Premultiplied.Span);
            _texture = ImageTexture.CreateFromImage(image);
            _material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.PremultAlpha };
            AddChild(new Sprite2D { Texture = _texture, Centered = false, Position = Destination.Position,
                Scale = new(Destination.Size.X / frame.Width, Destination.Size.Y / frame.Height),
                TextureFilter = CanvasItem.TextureFilterEnum.Nearest, Material = _material });
            _window.FocusExited += CancelPointer;
            _mounted = true;
            GD.Print("Games CUI HUD mounted: " + HudAsset);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException)
        { Refuse(error.Message); }
    }

    public override void _Input(InputEvent input)
    {
        if (!_mounted || _disabled || _surface is null || input is not InputEventMouseButton pointer
            || pointer.ButtonIndex != MouseButton.Left || pointer.Device == InputEvent.DeviceIdEmulation)
            return;
        try
        {
            var disposition = _surface.Route(new(Generation, pointer.WindowId, LeftPointer, pointer.Position.X,
                pointer.Position.Y, Time.GetTicksMsec(), pointer.IsCanceled() ? CuiGameHudPointerPhase.Cancel
                    : pointer.Pressed ? CuiGameHudPointerPhase.Down : CuiGameHudPointerPhase.Up));
            if (disposition == CuiGameHudPointerDisposition.Handled) GetViewport().SetInputAsHandled();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { Refuse(error.Message); }
    }

    private void CancelPointer()
    {
        if (_surface is null || _window is null) return;
        _surface.Route(new(Generation, _window.GetWindowId(), LeftPointer, 0, 0, Time.GetTicksMsec(),
            CuiGameHudPointerPhase.Cancel));
    }

    private void Refuse(string message)
    {
        _disabled = true;
        SetProcessInput(false);
        GD.PushError("Games CUI HUD unavailable: " + message);
    }

    public override void _ExitTree()
    {
        _mounted = false;
        if (_window is not null) _window.FocusExited -= CancelPointer;
        try { CancelPointer(); }
        finally { _surface?.Dispose(); _material?.Dispose(); _texture?.Dispose(); }
    }
}

internal static class HudFileAdmission
{
    private const int AtEmptyPath = 0x1000;
    private const ulong OPath = 0x200000, ODirectory = 0x10000, OCloexec = 0x80000, ONonblock = 0x800;
    private const ulong NoXdev = 0x01, NoSymlinks = 0x04, Beneath = 0x08;
    private const int ManifestLimit = 128 * 1024;
    private const long MemberLimit = 128L * 1024 * 1024, ClosureLimit = 512L * 1024 * 1024;

    // An explicit local, reviewed package must include these exact renderer families. Additional declared members
    // are also verified. Fonts/themes are embedded in the pinned canonical runtime and theme assemblies.
    private static readonly string[] Required =
    [
        "CakeOS.Cui.Runtime.dll", "CakeOS.Cui.Core.dll", "CakeOS.Cui.Language.dll", "CakeOS.Cui.Themes.dll",
        "Avalonia.Base.dll", "Avalonia.Controls.dll", "Avalonia.Skia.dll", "Avalonia.Headless.dll",
        "SkiaSharp.dll", "HarfBuzzSharp.dll", "runtimes/linux-x64/native/libSkiaSharp.so",
        "runtimes/linux-x64/native/libHarfBuzzSharp.so"
    ];

    internal static bool Identifier(string? text) => text is { Length: > 0 and <= 64 }
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static bool AssetPath(string path) => path.Split('/') is [ "Hud", var name ]
        && name.EndsWith(".cui",StringComparison.Ordinal) && name.Length is > 4 and <= 56
        && name[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static string ReadMarkup(string root, string relative, string sha)
    {
        if (!AssetPath(relative) || !Digest(sha)) throw new InvalidDataException("Invalid saved .cui authorization.");
        using var directory = OpenAbsoluteDirectory(root);
        var bytes = ReadBytes(directory, relative, 4096);
        if (!Matches(bytes,sha)) throw new InvalidDataException("The saved HUD bytes differ from the approved scene attachment.");
        return new UTF8Encoding(false,true).GetString(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })
            ? bytes.AsSpan(3) : bytes.AsSpan());
    }

    internal static string PlayOutput(string projectRoot)
    {
        if (!Path.IsPathFullyQualified(projectRoot)) throw new InvalidDataException("No authorized saved Play root.");
        return Path.Combine(projectRoot, ".godot", "mono", "temp", "bin", "Debug");
    }

    internal static void VerifyRuntime(string output, string manifestSha)
    {
        if (!Digest(manifestSha)) throw new InvalidDataException("A reviewed managed HUD package manifest digest is required.");
        using var directory = OpenAbsoluteDirectory(output);
        var manifest = ReadBytes(directory,"9to1-game-hud-runtime.sha256",ManifestLimit);
        if (!Matches(manifest,manifestSha)) throw new InvalidDataException("The managed HUD package manifest does not match the approved digest.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        using var reader = new StringReader(new UTF8Encoding(false,true).GetString(manifest));
        while (reader.ReadLine() is { } line)
        {
            if (line.Length < 66 || seen.Count >= 512 || line[64] != ' ') throw new InvalidDataException("Invalid managed HUD manifest row.");
            var sha = line[..64];
            var relative = line[65..];
            if (!Digest(sha) || !RuntimePath(relative) || !seen.Add(relative))
                throw new InvalidDataException("Invalid or duplicate managed HUD manifest member.");
            using var stream = OpenRegular(directory, relative, MemberLimit, out var length);
            total += length;
            if (total > ClosureLimit || !MatchesStream(stream, length, sha))
                throw new InvalidDataException("Managed HUD package member failed its approved digest.");
        }
        if (!Required.All(seen.Contains)) throw new InvalidDataException("Managed HUD package is incomplete for Linux x64.");
    }

    private static bool MatchesStream(Stream stream, long length, string sha)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[8192];
        while (length > 0)
        {
            var next = buffer[..(int)Math.Min(length, buffer.Length)];
            stream.ReadExactly(next);
            hash.AppendData(next);
            length -= next.Length;
        }
        return stream.ReadByte() == -1 && Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(sha, StringComparison.Ordinal);
    }

    private static bool RuntimePath(string relative)
    {
        if (relative.Length is < 1 or > 240 || relative.StartsWith("/",StringComparison.Ordinal)) return false;
        var segments = relative.Split('/');
        return segments.All(p => p is not ("." or "..") && Identifier(p))
            && (relative.EndsWith(".dll",StringComparison.Ordinal) || relative.EndsWith(".so",StringComparison.Ordinal));
    }

    private static bool Digest(string sha) => sha is { Length: 64 } && sha.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
    private static bool Matches(byte[] bytes,string sha) => Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(sha,StringComparison.Ordinal);

    private static byte[] ReadBytes(SafeFileHandle directory,string relative,int max)
    {
        using var stream = OpenRegular(directory,relative,max,out var length);
        var bytes=new byte[checked((int)length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("The admitted HUD resource changed during read.");
        return bytes;
    }

    // Linux x64 kernel ABI. The selected project root and every component below it are opened
    // with kernel no-symlink resolution; the fd, not a re-opened string, is what we actually read.
    // Older kernels/blocked syscalls are deliberately unsupported, not a string-path fallback.
    private static SafeFileHandle OpenAbsoluteDirectory(string absolute)
    {
        if (!Path.IsPathFullyQualified(absolute)) throw new InvalidDataException("No authorized absolute HUD root.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absolute));
        if (!path.StartsWith("/",StringComparison.Ordinal) || path.Length < 2)
            throw new InvalidDataException("No authorized absolute HUD root.");
        using var fsRoot = new SafeFileHandle(new IntPtr(Open("/",checked((int)(OPath|ODirectory|OCloexec)))),ownsHandle:true);
        if (fsRoot.IsInvalid) throw new IOException("Could not open the Games HUD root handle.");
        return OpenAt(fsRoot,path[1..],OPath|ODirectory|OCloexec,Beneath|NoSymlinks);
    }

    private static FileStream OpenRegular(SafeFileHandle directory,string path,long max,out long length)
    {
        var handle=OpenAt(directory,path,OCloexec|ONonblock,Beneath|NoSymlinks|NoXdev);
        try
        {
            if (Statx(handle,"",AtEmptyPath,0x201,out var stat)!=0 || (stat.Mask&0x201)!=0x201
                || (stat.Mode&0xf000)!=0x8000 || stat.Size==0 || stat.Size>(ulong)max)
                throw new InvalidDataException("Only bounded regular files inside the admitted HUD root are accepted.");
            length=(long)stat.Size;
            return new FileStream(handle,System.IO.FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static SafeFileHandle OpenAt(SafeFileHandle root,string path,ulong flags,ulong resolve)
    {
        var how=new OpenHow { Flags=flags,Resolve=resolve };
        var fd=OpenAt2(437,root,path,ref how,24);
        if (fd<0) throw new IOException("Managed HUD path or kernel no-follow admission refused.");
        return new SafeFileHandle(new IntPtr(fd),ownsHandle:true);
    }

    [StructLayout(LayoutKind.Sequential)] private struct OpenHow { public ulong Flags, Mode, Resolve; }
    [StructLayout(LayoutKind.Explicit,Size=256)] private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(40)] public ulong Size;
    }
    [DllImport("libc",EntryPoint="open",SetLastError=true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path,int flags);
    [DllImport("libc",EntryPoint="syscall",SetLastError=true)]
    private static extern long OpenAt2(long syscall,SafeFileHandle root,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,ref OpenHow how,nuint size);
    [DllImport("libc",EntryPoint="statx",SetLastError=true)]
    private static extern int Statx(SafeFileHandle fd,[MarshalAs(UnmanagedType.LPUTF8Str)] string path,int flags,uint mask,out LinuxStatx stat);
}
