using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Platform.Storage.FileIO;
using Avalonia.Threading;
using Avalonia.VisualTree;
using static Avalonia.X11.XLib;

namespace Avalonia.X11;

// Incoming XDND 3–5. A drag offer is only a list of formats. Never fetch the
// source selection or give a page a path until the user releases on a target.
// https://www.freedesktop.org/wiki/Specifications/XDND/
internal unsafe partial class X11Window
{
    private sealed class DropOffer
    {
        public IntPtr Source, Owner, Format, Time;
        public bool Pending, RejectedFileList;
        public Point Location;
        public Interactive? Target, Preview;
        public IDisposable? Timeout;
    }

    // Opt-in protocol stages only. Do not emit window ids, locations,
    // selection data or file names, even for malformed transfers.
    private static readonly bool TraceDrops = Environment.GetEnvironmentVariable("AVALONIA_X11_TRACE_DND") == "1";
    private static void TraceDrop(string stage)
    {
        if (TraceDrops) Console.Error.WriteLine("X11 drop: " + stage);
    }

    // A position may advertise a file list. The actual paths and contents
    // remain unavailable until selection conversion on a confirmed release.
    private sealed class FileFormats : IDataTransfer
    {
        public IReadOnlyList<DataFormat> Formats { get; } = new[] { DataFormat.File };
        public IReadOnlyList<IDataTransferItem> Items => Array.Empty<IDataTransferItem>();
        public void Dispose() { }
    }

    private DropOffer? _dropOffer;
    private IntPtr DndAtom(string name) => _x11.Atoms.GetAtom(name);
    private void AdvertiseDrops()
    {
        if (_popup || _overrideRedirect || !RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return;
        XChangeProperty(_x11.Display, _handle, DndAtom("XdndAware"), _x11.Atoms.ATOM,
            32, PropertyMode.Replace, new IntPtr[] { (IntPtr)5 }, 1);
    }

    private bool HandleDropEvent(ref XEvent ev)
    {
        if (_popup || _overrideRedirect || _cleaningUp || !_mapped)
            return false;
        if (ev.type == XEventName.SelectionNotify && ev.SelectionEvent.selection == DndAtom("XdndSelection"))
        {
            TraceDrop("selection notified");
            CompleteDrop(ev.SelectionEvent);
            return true;
        }
        if (ev.type != XEventName.ClientMessage) return false;
        var m = ev.ClientMessageEvent;
        if (m.window != _handle || m.format != 32 || m.ptr1 == IntPtr.Zero || m.ptr1 == _handle) return false;
        if (m.message_type == DndAtom("XdndEnter"))
        {
            if (_dropOffer?.Pending == true) return true;
            ForgetDrop();
            var flags = unchecked((uint)m.ptr2.ToInt64());
            var version = flags >> 24;
            TraceDrop($"source offered v{version}");
            var offer = new DropOffer { Source = m.ptr1 };
            _dropOffer = offer;
            if (version is >= 3 and <= 5)
            {
                offer.Owner = XGetSelectionOwner(_x11.Display, DndAtom("XdndSelection"));
                var formats = (flags & 1) == 0 ? new[] { m.ptr3, m.ptr4, m.ptr5 } : ReadDropTypes(m.ptr1);
                foreach (var type in new[] { "text/uri-list", "text/plain;charset=utf-8", "UTF8_STRING", "text/plain" })
                {
                    var atom = DndAtom(type);
                    if (!formats.Contains(atom)) continue;
                    offer.Format = atom;
                    break;
                }
            }
            return true;
        }
        var current = _dropOffer;
        if (current == null || current.Pending || m.ptr1 != current.Source) return false;
        if (m.message_type == DndAtom("XdndLeave"))
        {
            ForgetDrop();
            return true;
        }
        if (m.message_type == DndAtom("XdndPosition"))
        {
            current.Target = null;
            if (current.Format != IntPtr.Zero && current.Owner != IntPtr.Zero &&
                TryDropPoint(true, out var point))
            {
                var xy = unchecked((int)m.ptr3.ToInt64());
                var reported = PointToClient(new PixelPoint((short)(xy >> 16), (short)xy));
                var target = DropTargetAt(point);
                if (target != null && target == DropTargetAt(reported))
                {
                    current.Location = point;
                    current.Target = target;
                }
                else TraceDrop(target == null ? "no enabled drop site" : "pointer outside offered site");
            }
            if (TraceDrops)
                TraceDrop($"position format={current.Format != IntPtr.Zero} owner={current.Owner != IntPtr.Zero} target={current.Target != null}");
            PreviewDrop(current, current.Target);
            SendDropReply(current, true, current.Target != null);
            return true;
        }
        if (m.message_type != DndAtom("XdndDrop")) return false;
        TraceDrop("release");
        if (current.Target == null || !TryDropPoint(false, out var release) ||
            DropTargetAt(release) != current.Target || current.Owner != XGetSelectionOwner(_x11.Display, DndAtom("XdndSelection")))
        {
            SendDropReply(current, false, false);
            ForgetDrop();
            return true;
        }
        TraceDrop("requesting selection");
        current.Location = release;
        current.Pending = true;
        current.Time = m.ptr3;
        current.Timeout = DispatcherTimer.RunOnce(() =>
        {
            if (_dropOffer != current) return;
            SendDropReply(current, false, false);
            ForgetDrop();
        }, TimeSpan.FromSeconds(4));
        var property = DndAtom("_AVALONIA_XDND_DATA");
        XDeleteProperty(_x11.Display, _handle, property);
        XConvertSelection(_x11.Display, DndAtom("XdndSelection"), current.Format, property, _handle, current.Time);
        XFlush(_x11.Display);
        return true;
    }

    private void PreviewDrop(DropOffer offer, Interactive? target)
    {
        if (target == offer.Preview || offer.Format != DndAtom("text/uri-list")) return;
        using var formats = new FileFormats();
        void Indicate(Interactive element, RoutedEvent<DragEventArgs> route)
        {
            if (_inputRoot?.RootElement.TranslatePoint(offer.Location, element) is not { } point) return;
            element.RaiseEvent(new DragEventArgs(route, formats, element, point, KeyModifiers.None)
            {
                DragEffects = offer.RejectedFileList ? DragDropEffects.None : DragDropEffects.Copy
            });
        }

        var previous = offer.Preview;
        offer.Preview = target;
        if (previous != null) Indicate(previous, DragDrop.DragLeaveEvent);
        if (target != null && ReferenceEquals(_dropOffer, offer)) Indicate(target, DragDrop.DragOverEvent);
    }

    private bool TryDropPoint(bool held, out Point point)
    {
        point = default;
        // GTK's drag icon is itself an override-redirect window directly over
        // the pointer. Query this destination in client pixels and match both
        // the real button transition and the advertised hit-tested control.
        if (!XQueryPointer(_x11.Display, _handle, out _, out _, out _, out _,
                out var x, out var y, out var buttons) || ((buttons & (1 << 8)) != 0) != held)
        {
            TraceDrop("pointer state mismatch");
            return false;
        }
        point = new Point(x / RenderScaling, y / RenderScaling);
        return _inputRoot is { } root && new Rect(root.RootElement.Bounds.Size).Contains(point);
    }

    private Interactive? DropTargetAt(Point point)
    {
        var hit = _inputRoot?.RootElement.InputHitTest(point) as Visual;
        var target = hit?.GetSelfAndVisualAncestors().OfType<Interactive>().FirstOrDefault();
        return target != null && DragDrop.GetAllowDrop(target) ? target : null;
    }

    private IntPtr[] ReadDropTypes(IntPtr source)
    {
        var status = XGetWindowProperty(_x11.Display, source, DndAtom("XdndTypeList"), IntPtr.Zero, (IntPtr)128,
            false, _x11.Atoms.ATOM, out var actual, out var format, out var count, out var remaining, out var ptr);
        try
        {
            if (status != 0 || ptr == IntPtr.Zero || actual != _x11.Atoms.ATOM || format != 32 ||
                count.ToInt64() is <= 0 or > 128 || remaining != IntPtr.Zero) return Array.Empty<IntPtr>();
            var atoms = new IntPtr[count.ToInt32()];
            Marshal.Copy(ptr, atoms, 0, atoms.Length);
            return atoms;
        }
        finally { if (ptr != IntPtr.Zero) XFree(ptr); }
    }

    private void CompleteDrop(XSelectionEvent ev)
    {
        var offer = _dropOffer;
        if (offer == null || !offer.Pending) { TraceDrop("no pending offer"); return; }
        if (ev.requestor != _handle) { TraceDrop("unexpected requestor"); return; }
        if (ev.target != offer.Format) { TraceDrop("unexpected selection format"); return; }
        // X timestamps have 32 wire bits. Xlib may sign-extend the
        // ClientMessage data slot and zero-extend the same SelectionNotify
        // time on LP64. Require all 32 bits and every other identity check.
        if (unchecked((uint)ev.time.ToInt64()) != unchecked((uint)offer.Time.ToInt64()))
        {
            TraceDrop("unexpected selection time");
            return;
        }
        var accepted = false;
        try
        {
            if (ev.property != DndAtom("_AVALONIA_XDND_DATA") ||
                offer.Owner != XGetSelectionOwner(_x11.Display, ev.selection) ||
                offer.Target == null || DropTargetAt(offer.Location) != offer.Target ||
                AvaloniaLocator.Current.GetService<IDragDropDevice>() is not { } device || _inputRoot is not { } root)
                return;
            TraceDrop("receiving selection");
            var data = ReadDropData(offer, ev.property);
            if (data == null)
            {
                offer.RejectedFileList = offer.Format == DndAtom("text/uri-list");
                return;
            }
            TraceDrop("offering data");
            using (data)
            {
                DragDropEffects Raise(RawDragEventType type)
                {
                    var args = new RawDragEvent(device, type, root, offer.Location, data,
                        DragDropEffects.Copy, RawInputModifiers.None);
                    Input?.Invoke(args);
                    return args.Effects;
                }
                if ((Raise(RawDragEventType.DragEnter) & DragDropEffects.Copy) == 0 ||
                    DropTargetAt(offer.Location) != offer.Target)
                {
                    Raise(RawDragEventType.DragLeave);
                    return;
                }
                accepted = (Raise(RawDragEventType.Drop) & DragDropEffects.Copy) != 0;
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // A removed file or malformed selection must fail the whole transfer.
        }
        finally
        {
            TraceDrop(accepted ? "accepted" : "declined");
            SendDropReply(offer, false, accepted);
            ForgetDrop();
        }
    }

    private DataTransfer? ReadDropData(DropOffer offer, IntPtr property)
    {
        const int limit = 256 * 1024;
        var status = XGetWindowProperty(_x11.Display, _handle, property, IntPtr.Zero, (IntPtr)(limit / 4),
            true, offer.Format, out var actual, out var format, out var count, out var remaining, out var ptr);
        try
        {
            if (status != 0 || ptr == IntPtr.Zero || format != 8 || actual != offer.Format ||
                count.ToInt64() is <= 0 or > limit || remaining != IntPtr.Zero) return null;
            var bytes = new byte[count.ToInt32()];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.IndexOf('\0') >= 0) return null;
            var data = new DataTransfer();
            if (offer.Format != DndAtom("text/uri-list"))
            {
                data.Add(DataTransferItem.CreateText(text));
                return data;
            }
            var paths = new HashSet<string>(StringComparer.Ordinal);
            using var reader = new StringReader(text);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                if (line.Length > 16384 || !line.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ||
                    !Uri.TryCreate(line, UriKind.Absolute, out var uri) || !uri.IsFile || uri.Host.Length > 0 ||
                    uri.Query.Length > 0 || uri.Fragment.Length > 0) return null;
                var path = uri.LocalPath;
                if (!path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
                    path.Any(char.IsControl) || paths.Count >= 32 || !paths.Add(path) || !IsRegularDropFile(path) ||
                    StorageProviderHelpers.TryCreateBclStorageItem(path) is not IStorageFile file) return null;
                data.Add(DataTransferItem.CreateFile(file));
            }
            return paths.Count > 0 ? data : null;
        }
        finally { if (ptr != IntPtr.Zero) XFree(ptr); }
    }

    // Linux statx uses a fixed cross-architecture ABI. Use type only, without
    // opening FIFOs, following links, entering directories or reading content.
    [DllImport("libc", EntryPoint = "statx")]
    private static extern int DropStat(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, byte* buffer);

    private static bool IsRegularDropFile(string path)
    {
        var info = stackalloc byte[256];
        try
        {
            const int atFdcwd = -100, noFollow = 0x100;
            return DropStat(atFdcwd, path, noFollow, 1, info) == 0 &&
                (*(uint*)info & 1) != 0 && (*(ushort*)(info + 28) & 0xF000) == 0x8000;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    private void SendDropReply(DropOffer offer, bool position, bool accept)
    {
        var copy = accept ? DndAtom("XdndActionCopy") : IntPtr.Zero;
        var reply = new XEvent
        {
            ClientMessageEvent =
            {
                type = XEventName.ClientMessage, send_event = 1, display = _x11.Display,
                window = offer.Source, format = 32,
                message_type = DndAtom(position ? "XdndStatus" : "XdndFinished"),
                ptr1 = _handle, ptr2 = (IntPtr)((position ? 2 : 0) | (accept ? 1 : 0)),
                ptr3 = position ? IntPtr.Zero : copy, ptr5 = position ? copy : IntPtr.Zero
            }
        };
        XSendEvent(_x11.Display, offer.Source, false, IntPtr.Zero, ref reply);
        XFlush(_x11.Display);
    }

    private void ForgetDrop()
    {
        var offer = _dropOffer;
        _dropOffer = null;
        if (offer == null) return;
        offer.Timeout?.Dispose();
        PreviewDrop(offer, null);
    }
}
