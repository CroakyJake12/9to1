using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Hosts the exact UnrealEditor process launched for the open project as
/// a native X11 child inside the 9to1 Games surface. Only a window whose
/// _NET_WM_PID equals the process started by 9to1 is adopted; no window is
/// chosen by title. The editor keeps its own renderer, input and process; this
/// host only reparents/resizes the native window.</summary>
internal sealed class UnrealEmbeddedEditorHost : NativeControlHost, IDisposable
{
    private IPlatformHandle? _handle;
    private X11Attachment? _attachment;
    private bool _attached, _disposed;

    public event EventHandler? StateChanged;
    public bool IsReady => _handle is { HandleDescriptor: "XID" } && _attached && IsEffectivelyVisible;
    public bool HasAttachedEditor => _attachment is { IsAttached: true };
    public int AttachedPid { get; private set; }

    public UnrealEmbeddedEditorHost()
    {
        Focusable = true;
        SizeChanged += (_, _) =>
        {
            if (_attachment is { IsAttached: true } attachment)
            {
                var bounds = Bounds;
                var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                var width = (int)Math.Max(1, Math.Round(bounds.Width * scaling));
                var height = (int)Math.Max(1, Math.Round(bounds.Height * scaling));
                if (width <= 8192 && height <= 8192)
                {
                    try { attachment.Resize(width, height); }
                    catch (Exception) { }
                }
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _handle = handle;
        _attached = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (ReferenceEquals(_handle, control))
        {
            try { _attachment?.Detach(); } catch (Exception) { }
            _handle = null;
            _attached = false;
        }
        base.DestroyNativeControlCore(control);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> AttachAsync(Process process, TimeSpan timeout, CancellationToken token)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UnrealEmbeddedEditorHost));
        if (!OperatingSystem.IsLinux()) return false;
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            try { if (process.HasExited) return false; } catch (InvalidOperationException) { return false; }
            if (!_attached || _handle is null || _handle.HandleDescriptor != "XID")
            {
                await Task.Delay(150, token);
                continue;
            }
            var size = NativeSize();
            if (size.Width < 32 || size.Height < 32)
            {
                await Task.Delay(150, token);
                continue;
            }
            _attachment ??= new X11Attachment();
            try
            {
                if (_attachment.TryAttach(process.Id, _handle.Handle, size.Width, size.Height))
                {
                    AttachedPid = process.Id;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                    return true;
                }
            }
            catch (Exception) { }
            await Task.Delay(250, token);
        }
        return false;
    }

    public void Detach()
    {
        try { _attachment?.Detach(); } catch (Exception) { }
        AttachedPid = 0;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private (int Width, int Height) NativeSize()
    {
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var width = (int)Math.Round(Bounds.Width * scaling);
        var height = (int)Math.Round(Bounds.Height * scaling);
        return width is >= 32 and <= 8192 && height is >= 32 and <= 8192 ? (width, height) : (0, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _attachment?.Dispose(); } catch (Exception) { }
        _attachment = null;
        _attached = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class X11Attachment : IDisposable
    {
        private nint _display, _pidAtom, _child, _previousErrorHandler;
        private int _pid;
        private bool _disposed;
        private readonly XErrorHandler _errorHandler;

        private delegate int XErrorHandler(nint display, nint errorEvent);

        public bool IsAttached => _child != 0 && _display != 0;

        public X11Attachment()
        {
            _errorHandler = (display, errorEvent) =>
            {
                if (display == _display || _previousErrorHandler == 0) return 0;
                try { return Marshal.GetDelegateForFunctionPointer<XErrorHandler>(_previousErrorHandler)(display, errorEvent); }
                catch (Exception) { return 0; }
            };
            _display = XOpenDisplay(0);
            if (_display == 0) throw new InvalidOperationException("The native X11 connection could not be opened.");
            _previousErrorHandler = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(_errorHandler));
            _pidAtom = XInternAtom(_display, "_NET_WM_PID", false);
            if (_pidAtom == 0) throw new InvalidOperationException("The native process identity property is unavailable.");
        }

        public bool TryAttach(int pid, nint host, int width, int height)
        {
            if (_disposed || _display == 0) throw new ObjectDisposedException(nameof(X11Attachment));
            _pid = pid;
            var root = XDefaultRootWindow(_display);
            var queue = new Queue<(nint Window, int Depth)>();
            queue.Enqueue((root, 0));
            var seen = new HashSet<nint>();
            var visited = 0;
            while (queue.Count > 0 && visited++ < 4096)
            {
                var (window, depth) = queue.Dequeue();
                if (!seen.Add(window)) continue;
                if (window != root && window != host && Pid(window) == pid)
                {
                    if (Parent(window) != host)
                        XReparentWindow(_display, window, host, 0, 0);
                    XMoveResizeWindow(_display, window, 0, 0, (uint)width, (uint)height);
                    XMapWindow(_display, window);
                    XSync(_display, false);
                    if (Parent(window) != host || Pid(window) != pid) return false;
                    _child = window;
                    return true;
                }
                if (depth >= 4) continue;
                foreach (var child in Children(window))
                {
                    if (queue.Count + visited >= 4096) break;
                    queue.Enqueue((child, depth + 1));
                }
            }
            return false;
        }

        public void Resize(int width, int height)
        {
            if (!IsAttached) return;
            XMoveResizeWindow(_display, _child, 0, 0, (uint)width, (uint)height);
            XFlush(_display);
        }

        public void Detach()
        {
            if (_disposed || _display == 0 || _child == 0) return;
            try
            {
                var root = XDefaultRootWindow(_display);
                if (Parent(_child) != root)
                {
                    XReparentWindow(_display, _child, root, 40, 40);
                    XMoveResizeWindow(_display, _child, 40, 40, 1280, 800);
                    XMapWindow(_display, _child);
                    XSync(_display, false);
                }
            }
            catch (Exception) { }
            _child = 0;
        }

        private int Pid(nint window)
        {
            var result = XGetWindowProperty(_display, window, _pidAtom, 0, 1, false, 6 /* XA_CARDINAL */,
                out var type, out var format, out var count, out _, out var data);
            try
            {
                if (result != 0 || type != 6 || format != 32 || count == 0 || data == 0) return 0;
                return unchecked((int)Marshal.ReadIntPtr(data).ToInt64());
            }
            finally { if (data != 0) XFree(data); }
        }

        private nint Parent(nint window)
        {
            var result = XQueryTree(_display, window, out _, out var parent, out var children, out _);
            if (children != 0) XFree(children);
            return result == 0 ? 0 : parent;
        }

        private nint[] Children(nint window)
        {
            var result = XQueryTree(_display, window, out _, out _, out var children, out var count);
            try
            {
                if (result == 0 || children == 0) return [];
                var length = (int)Math.Min(count, 4096U);
                var found = new nint[length];
                for (var i = 0; i < length; i++) found[i] = Marshal.ReadIntPtr(children, i * IntPtr.Size);
                return found;
            }
            finally { if (children != 0) XFree(children); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Detach(); } catch (Exception) { }
            if (_display != 0)
            {
                try { XSetErrorHandler(_previousErrorHandler); } catch (Exception) { }
                XCloseDisplay(_display);
                _display = 0;
            }
            _child = 0;
        }

        [DllImport("libX11.so.6")] private static extern nint XOpenDisplay(nint displayName);
        [DllImport("libX11.so.6")] private static extern int XCloseDisplay(nint display);
        [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
        [DllImport("libX11.so.6", CharSet = CharSet.Ansi)] private static extern nint XInternAtom(nint display, string name, bool onlyIfExists);
        [DllImport("libX11.so.6")] private static extern int XGetWindowProperty(nint display, nint window, nint property,
            nint offset, nint length, bool delete, nint requestedType, out nint actualType, out int actualFormat,
            out nuint count, out nuint bytesAfter, out nint propertyData);
        [DllImport("libX11.so.6")] private static extern int XQueryTree(nint display, nint window, out nint root,
            out nint parent, out nint children, out uint count);
        [DllImport("libX11.so.6")] private static extern int XReparentWindow(nint display, nint window, nint parent, int x, int y);
        [DllImport("libX11.so.6")] private static extern int XMoveResizeWindow(nint display, nint window, int x, int y, uint width, uint height);
        [DllImport("libX11.so.6")] private static extern int XMapWindow(nint display, nint window);
        [DllImport("libX11.so.6")] private static extern int XSync(nint display, bool discard);
        [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
        [DllImport("libX11.so.6")] private static extern nint XSetErrorHandler(nint handler);
        [DllImport("libX11.so.6")] private static extern int XFree(nint data);
    }
}
