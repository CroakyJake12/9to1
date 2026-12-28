using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Desktop.Views.Pages.Browser;

namespace Haven.Desktop.Views;

/// <summary>
/// Compatibility presentation endpoint only. BrowserPage is the actual alternate
/// browser owner. It already owns its native resolver, shortcuts, permissions and
/// profile/session state; this facade has none of its own.
/// </summary>
public sealed class BrowserView : UserControl
{
    public BrowserView() => DataContextChanged += (_, _) => MountOriginalPage();

    private void MountOriginalPage()
    {
        Dispatcher.UIThread.VerifyAccess();
        var page = DataContext as BrowserPage;
        if (page is not null && ReferenceEquals(Content, page))
        {
            if (page.IsDisposedForCompatibilityHost)
            {
                Content = null;
                throw new ObjectDisposedException(nameof(BrowserPage));
            }
            return;
        }

        // Release only the previous facade content; never detach or reparent a
        // requested page which is already under another owner.
        Content = null;
        if (DataContext is null) return;
        if (page is null)
            throw new InvalidOperationException("BrowserView requires an existing canonical BrowserPage.");
        if (page.IsDisposedForCompatibilityHost)
            throw new ObjectDisposedException(nameof(BrowserPage));
        if (page.GetLogicalParent() is not null || page.GetVisualParent() is not null ||
            page.IsAttachedToVisualTree())
            throw new InvalidOperationException("An existing live BrowserPage cannot be mounted in a second host.");

        Content = page;
    }
}
