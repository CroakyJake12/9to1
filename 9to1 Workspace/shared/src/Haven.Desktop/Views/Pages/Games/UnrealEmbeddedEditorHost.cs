using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Haven.Desktop.Views.Pages.Games;

/// <summary>Hosts the exact UnrealEditor process launched for the open project as
/// a native X11 child inside the 9to1 Games surface. Only a window whose
/// NET_WM_PID equals the process started by 9to1 is adopted; the main editor
/// window is chosen by size among that process's top-level windows (never by an
/// unrelated window or title-only heuristic). The editor keeps its own renderer,
/// input and process; this host only reparents/resizes the native window.
/// Auxiliary top-level editor windows (for example the separate Content Browser
/// window) stay inside the host or are kept unmapped so they cannot cover the 9to1
/// interface. Suspend() hides the adopted editor window while keeping its XID so it
/// can be reparented back when the editor view is shown again.</summary>
internal sealed class UnrealEmbeddedEditorHost : NativeControlHost, IDisposable
{
    private IPlatformHandle? _handle;
    private X11Attachment? _attachment;
    private bool _attached, _disposed, _suspended;

    public event EventHandler? StateChanged;
    public bool IsReady => _handle is { HandleDescriptor: "XID" } && _attached && IsEffectivelyVisible;
    public bool HasAttachedEditor => _attachment is { IsAttached: true };
    public int AttachedPid { get; private set; }
    /// <summary>Layout size of the surrounding viewport cell. Used before the
    /// native host is made visible (a hidden control has zero bounds, so it cannot
    /// supply its own target size while the editor window is being adopted).</summary>
    public (int Width, int Height) FallbackSize { get; set; }

    public UnrealEmbeddedEditorHost()
    {
        Focusable = true;
        SizeChanged += (_, _) =>
        {
            if (!_suspended && _attachment is { IsAttached: true } attachment)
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
            if (!_suspended)
            {
                try { _attachment?.Detach(); } catch (Exception) { }
            }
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
                    _suspended = false;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                    return true;
                }
            }
            catch (Exception) { }
            await Task.Delay(250, token);
        }
        return false;
    }

    /// <summary>Hides the adopted editor window without killing the editor or losing
    /// its window identity. Call <see cref="AttachAsync"/> to bring it back when the
    /// editor view is shown again.</summary>
    public void Suspend()
    {
        _suspended = true;
        try { _attachment?.Suspend(); } catch (Exception) { }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Keeps auxiliary top-level windows of the adopted editor process (Content
    /// Browser, notification dialogs) out of the way of the 9to1 CUI. The editor's own
    /// in-window panels (Content Drawer, Output Log, Details) remain fully usable.</summary>
    public void HideSecondaryWindows()
    {
        if (AttachedPid <= 0) return;
        try { _attachment?.HideSecondaryWindows(AttachedPid); } catch (Exception) { }
    }

    public void Detach()
    {
        _suspended = false;
        try { _attachment?.Detach(); } catch (Exception) { }
        AttachedPid = 0;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private (int Width, int Height) NativeSize()
    {
        if (IsEffectivelyVisible)
        {
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = (int)Math.Round(Bounds.Width * scaling);
            var height = (int)Math.Round(Bounds.Height * scaling);
            if (width is >= 32 and <= 8192 && height is >= 32 and <= 8192) return (width, height);
        }
        var fallback = FallbackSize;
        return fallback.Width is >= 32 and <= 8192 && fallback.Height is >= 32 and <= 8192 ? fallback : (0, 0);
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
        private nint _display, _pidAtom, _netWmNameAtom, _utf8StringAtom, _child, _previousErrorHandler;
        private int _pid;
        private nint _clientList, _withdrawing;
        private bool _disposed, _suspended;
        private readonly XErrorHandler _errorHandler;

        private delegate int XErrorHandler(nint display, nint errorEvent);

        public bool IsAttached => _child != 0 && _display != 0 && !_suspended;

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
            _clientList = XInternAtom(_display, "_NET_CLIENT_LIST", false);
            _netWmNameAtom = XInternAtom(_display, "_NET_WM_NAME", false);
            _utf8StringAtom = XInternAtom(_display, "UTF8_STRING", false);
            if (_pidAtom == 0) throw new InvalidOperationException("The native process identity property is unavailable.");
        }

        public bool TryAttach(int pid, nint host, int width, int height)
        {
            if (_disposed || _display == 0) throw new ObjectDisposedException(nameof(X11Attachment));
            if (_child != 0)
            {
                // Returning to the editor view after Suspend(): the same editor window is
                // reparented into the (possibly rebuilt) host handle and shown again.
                if (Pid(_child) != pid) { _child = 0; return false; }
                return AttachTo(pid, host, width, height);
            }
            _pid = pid;
            var root = XDefaultRootWindow(_display);
            nint chosen = 0;
            if (_withdrawing != 0)
            {
                if (Pid(_withdrawing) != pid) { _withdrawing = 0; return false; }
                if (Parent(_withdrawing) != root) return false;
                chosen = _withdrawing;
                _withdrawing = 0;
            }
            else
            {
                // Under a reparenting WM the immediate child of root is a decoration,
                // not the editor. Select only the original live process's named editor.
                foreach (var window in Clients(root))
                {
                    if (Pid(window) != pid || !WindowName(window).EndsWith(" - Unreal Editor", StringComparison.OrdinalIgnoreCase)) continue;
                    var (w, h) = Geometry(window);
                    if (w < 480 || h < 320) continue;
                    chosen = window;
                    break;
                }
                if (chosen == 0 || Pid(chosen) != pid) return false;
                if (Parent(chosen) != root)
                {
                    if (XWithdrawWindow(_display, chosen, XDefaultScreen(_display)) == 0) return false;
                    _withdrawing = chosen;
                    XSync(_display, false);
                    return false;
                }
            }
            _child = chosen;
            if (!AttachTo(pid, host, width, height)) { Detach(); return false; }
            return true;
        }

        private bool AttachTo(int pid, nint host, int width, int height)
        {
            if (Parent(_child) != host)
                XReparentWindow(_display, _child, host, 0, 0);
            XMoveResizeWindow(_display, _child, 0, 0, (uint)width, (uint)height);
            XMapWindow(_display, _child);
            XRaiseWindow(_display, _child);
            XSync(_display, false);
            if (Parent(_child) != host || Pid(_child) != pid) return false;
            _suspended = false;
            return true;
        }

        public void Suspend()
        {
            if (_disposed || _display == 0 || _child == 0) return;
            _suspended = true;
            // Avalonia destroys the native control host child window when the editor
            // overlay is hidden; X11 destroys children with their parent. Move the adopted
            // editor window out to the root (still unmapped) so it survives until the
            // editor view is shown again and it is reparented into the new host handle.
            XUnmapWindow(_display, _child);
            var root = XDefaultRootWindow(_display);
            if (Parent(_child) != root)
                XReparentWindow(_display, _child, root, 40, 40);
            XFlush(_display);
        }

        public void HideSecondaryWindows(int pid)
        {
            if (_disposed || _display == 0) return;
            var root = XDefaultRootWindow(_display);
            foreach (var window in Clients(root))
            {
                if (window == _child || _child == 0 || Pid(window) != pid) continue;
                // Leave confirmation prompts and unsaved-work dialogs visible.
                if (WindowName(window) is not ("Content Browser" or "Message Log")) continue;
                var (w, h) = Geometry(window);
                if (w < 16 || h < 16) continue;
                XUnmapWindow(_display, window);
            }
            XFlush(_display);
        }

        public void Resize(int width, int height)
        {
            if (!IsAttached) return;
            XMoveResizeWindow(_display, _child, 0, 0, (uint)width, (uint)height);
            XFlush(_display);
        }

        public void Detach()
        {
            if (_withdrawing != 0 && _display != 0 && Pid(_withdrawing) == _pid)
            {
                XMapWindow(_display, _withdrawing);
                XFlush(_display);
            }
            _withdrawing = 0;
            _suspended = false;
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

        private (int Width, int Height) Geometry(nint window)
        {
            try
            {
                if (XGetGeometry(_display, window, out _, out _, out _, out var width, out var height,
                        out _, out _) == 0) return (0, 0);
                return ((int)width, (int)height);
            }
            catch (Exception) { return (0, 0); }
        }

        private string WindowName(nint window)
        {
            if (_netWmNameAtom == 0 || _utf8StringAtom == 0) return "";
            var result = XGetWindowProperty(_display, window, _netWmNameAtom, 0, 256, false, _utf8StringAtom,
                out _, out var format, out var count, out _, out var data);
            try
            {
                if (result != 0 || format != 8 || count == 0 || data == 0) return "";
                return Marshal.PtrToStringUTF8(data, (int)Math.Min(count, 512U)) ?? "";
            }
            finally { if (data != 0) XFree(data); }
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

        private nint[] Clients(nint root)
        {
            if (_clientList == 0) return Children(root);
            var result = XGetWindowProperty(_display, root, _clientList, 0, 4096, false, 33 /* XA_WINDOW */,
                out var type, out var format, out var count, out _, out var data);
            try
            {
                if (result != 0 || type != 33 || format != 32 || count == 0 || count > 4096 || data == 0)
                    return Children(root);
                var clients = new HashSet<nint>(Children(root));
                for (var i = 0; i < (int)count; i++) clients.Add(Marshal.ReadIntPtr(data, i * IntPtr.Size));
                return clients.ToArray();
            }
            finally { if (data != 0) XFree(data); }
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
        [DllImport("libX11.so.6")] private static extern int XDefaultScreen(nint display);
        [DllImport("libX11.so.6")] private static extern int XWithdrawWindow(nint display, nint window, int screen);
        [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
        [DllImport("libX11.so.6", CharSet = CharSet.Ansi)] private static extern nint XInternAtom(nint display, string name, bool onlyIfExists);
        [DllImport("libX11.so.6")] private static extern int XGetWindowProperty(nint display, nint window, nint property,
            nint offset, nint length, bool delete, nint requestedType, out nint actualType, out int actualFormat,
            out nuint count, out nuint bytesAfter, out nint propertyData);
        [DllImport("libX11.so.6")] private static extern int XQueryTree(nint display, nint window, out nint root,
            out nint parent, out nint children, out uint count);
        [DllImport("libX11.so.6")] private static extern int XGetGeometry(nint display, nint drawable, out nint root,
            out int x, out int y, out uint width, out uint height, out uint borderWidth, out uint depth);
        [DllImport("libX11.so.6")] private static extern int XReparentWindow(nint display, nint window, nint parent, int x, int y);
        [DllImport("libX11.so.6")] private static extern int XMoveResizeWindow(nint display, nint window, int x, int y, uint width, uint height);
        [DllImport("libX11.so.6")] private static extern int XMapWindow(nint display, nint window);
        [DllImport("libX11.so.6")] private static extern int XUnmapWindow(nint display, nint window);
        [DllImport("libX11.so.6")] private static extern int XRaiseWindow(nint display, nint window);
        [DllImport("libX11.so.6")] private static extern int XSync(nint display, bool discard);
        [DllImport("libX11.so.6")] private static extern int XFlush(nint display);
        [DllImport("libX11.so.6")] private static extern nint XSetErrorHandler(nint handler);
        [DllImport("libX11.so.6")] private static extern int XFree(nint data);
    }
}
