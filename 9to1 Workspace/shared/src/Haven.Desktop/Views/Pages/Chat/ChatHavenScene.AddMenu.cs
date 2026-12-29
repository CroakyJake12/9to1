using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Haven.Desktop.Views.Pages.Chat;

internal sealed partial class ChatHavenScene
{
    private ChatAttachmentMenuPopup? _addMenuPopupController;

    internal Popup? AddMenuPopup => _addMenuPopupController?.Popup;
    internal ContentControl? AddMenuPopupHost => _addMenuPopupController?.PopupHost;

    private void InitializeAddMenuPopup()
    {
        _addMenuPopupController = new ChatAttachmentMenuPopup(
            _addMenu,
            ComposerView,
            HideAddMenu,
            ComposerView.RefreshSurface,
            ComposerView.StopComposerMotion,
            () => _disposed,
            findTopBoundaryAncestor: () => ComposerView.GetVisualAncestors().OfType<NewChatPage>().FirstOrDefault(),
            attachQuery: new ChatAttachmentMenuQueryHooks(
                BeginAttachQuery,
                () => _attachQuery is not null,
                HandleAttachQueryKey,
                FocusAttachQueryInput,
                EndAttachQuery,
                RetireAttachQuery));
        InitializeAttachQuery();
    }

    private void OpenAddMenuPopupIfAttached(bool focusPopup) =>
        _addMenuPopupController?.OpenIfAttached(focusPopup);

    private void CloseAddMenuPopup() =>
        _addMenuPopupController?.Close();

    private void RetireAddMenuPopup()
    {
        _addMenuPopupController?.Retire();
        _addMenuPopupController = null;
    }
}
