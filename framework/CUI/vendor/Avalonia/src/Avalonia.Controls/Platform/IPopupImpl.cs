using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Metadata;

namespace Avalonia.Platform
{
    /// <summary>
    /// Defines a platform-specific popup window implementation.
    /// </summary>
    [Unstable]
    public interface IPopupImpl : IWindowBaseImpl
    {
        IPopupPositioner? PopupPositioner { get; }

        void SetWindowManagerAddShadowHint(bool enabled);
        void TakeFocus();

        /// <summary>Optionally exclude transparent native-window margins from a standalone popup.</summary>
        bool TrySetRoundedClip(PixelRect bounds, int radius) => false;
    }
}
