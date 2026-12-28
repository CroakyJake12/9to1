using Avalonia.Controls;
using Avalonia.Threading;
using Haven.Desktop.HavenUI.Backend;
using Haven.UI;
using Haven.UI.Components;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private readonly Dictionary<Guid, GeneratedContentProjection> _generatedHosts = [];

    /// <summary>
    /// One visual projection owner for the exact generated message. Its domain
    /// roots/native controls belong to ChatGenUiSurfaceMount and are retained
    /// through a CUI repeat remount, not recreated or disposed by this host.
    /// </summary>
    private sealed class GeneratedContentProjection(HavenSceneControl control, Container root)
    {
        internal HavenSceneControl Control { get; } = control;
        private readonly Container _root = root;

        internal void Reconcile(IReadOnlyList<HavenElement> elements)
        {
            var next = elements.ToArray();
            if (next.Length != next.Distinct(ReferenceEqualityComparer.Instance).Count() ||
                next.Any(element => element is null || ReferenceEquals(element, _root) ||
                    element.Parent is { } parent && !ReferenceEquals(parent, _root)))
                throw new InvalidOperationException("A generated message cannot acquire roots owned by another projection.");
            if (_root.Children.SequenceEqual(next, ReferenceEqualityComparer.Instance)) return;

            // Keep both the actual HavenSceneControl and its original container.
            // Reconcile the final children once, so a retained native child
            // stays parented to this SAME renderer and keeps its action state.
            Control.UpdateScene(() =>
            {
                foreach (var previous in _root.Children.ToArray()) _root.Remove(previous);
                foreach (var element in next) _root.Add(element);
            });
        }

        internal void RetirePresentation()
        {
            // Only release this presentation subscription/native parent. The
            // original page/mount still owns its real child stop and drain,
            // instance store, resolver registration and any in-flight action.
            Control.Root = null;
            foreach (var child in _root.Children.ToArray()) _root.Remove(child);
        }
    }

    public void SetGeneratedContent(Guid messageId, IReadOnlyList<HavenElement> elements)
    {
        Dispatcher.UIThread.VerifyAccess();
        ArgumentNullException.ThrowIfNull(elements);
        if (elements.Count == 0)
        {
            ClearGeneratedContent(messageId);
            return;
        }

        if (_generatedHosts.TryGetValue(messageId, out var retained))
        {
            retained.Reconcile(elements);
            // Presence/identity are unchanged; the retained renderer observes
            // actual child invalidation without rebuilding the CUI message row.
            return;
        }

        var root = new Container { Layout = HavenLayout.Vertical };
        root.SetValue(HavenProperties.Gap, HavenLength.Px(10));
        var control = new HavenSceneControl(new HavenDesktopImageResolver(), _nativeResolver) { Root = root };
        var projection = new GeneratedContentProjection(control, root);
        try
        {
            projection.Reconcile(elements);
            _generatedHosts.Add(messageId, projection);
        }
        catch (Exception cause)
        {
            try { projection.RetirePresentation(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("Generated presentation acquisition and original cleanup failed.", cause, cleanup);
            }
            throw;
        }
        PublishTranscript();
    }

    public void ClearGeneratedContent(Guid messageId)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (RetireGeneratedProjection(messageId)) PublishTranscript();
    }

    private bool RetireGeneratedProjection(Guid messageId)
    {
        if (!_generatedHosts.TryGetValue(messageId, out var current)) return false;
        current.RetirePresentation();
        _generatedHosts.Remove(messageId);
        return true;
    }

    private void RetireAllGeneratedProjections()
    {
        foreach (var id in _generatedHosts.Keys.ToArray()) RetireGeneratedProjection(id);
    }

    private Control? ResolveGeneratedContentControl(Guid messageId) =>
        _generatedHosts.TryGetValue(messageId, out var projection) ? projection.Control : null;
}
