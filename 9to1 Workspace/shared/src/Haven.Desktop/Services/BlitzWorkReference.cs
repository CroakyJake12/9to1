#if !ANDROID
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Application;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

/// <summary>Only a live Chat attachment carries a surface. Reopening a sent chip,
/// copying its text or guessing a tab ID never recreates this association.</summary>
internal sealed class BlitzWorkReference
{
    private static readonly ConditionalWeakTable<ChatAppReference, BlitzWorkReference> Live = new();
    private readonly WeakReference<IBrowseAppContentSession> _owner;
    private readonly ChatAppReference _reference;
    internal string App { get; }

    private BlitzWorkReference(ChatAppReference reference, string app, WeakReference<IBrowseAppContentSession> owner) =>
        (_reference, App, _owner) = (reference, app, owner);

    internal static ChatAppReference Bind(ChatAppReference reference, string? app, WeakReference<IBrowseAppContentSession> owner)
    {
        if (app is "write" or "present" or "boards" or "canvas" or "data" or "forms" or "decks" or "flow")
            Live.Add(reference, new(reference, app, owner));
        return reference;
    }

    internal static BlitzWorkReference[] Capture(IEnumerable<ChatAppReference> references)
    {
        Dispatcher.UIThread.VerifyAccess();
        return references.Select(reference => Live.TryGetValue(reference, out var entry) ? entry : null)
            .OfType<BlitzWorkReference>().Distinct().ToArray();
    }

    internal Task RevalidateAsync(CancellationToken token) => _reference.Revalidate(token);

    internal Control? View()
    {
        Dispatcher.UIThread.VerifyAccess();
        return _owner.TryGetTarget(out var session) && session is IBrowseNativeAppContentSession
            { IsPublicationCurrent: true, OriginalNativeView: { IsEffectivelyVisible: true } view } ? view : null;
    }
}
#endif
