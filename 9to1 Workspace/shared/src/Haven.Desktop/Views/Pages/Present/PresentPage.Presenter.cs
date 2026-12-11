using Haven.Core;

namespace Haven.Desktop.Views.Pages.Present;

public sealed partial class PresentPage
{
    private void InitializePresenterPlayback()
    {
        _route.PresentRequested += OnPresenterStarted;
        _route.PlaybackPreviousRequested += OnPresenterPreviousRequested;
        _route.PlaybackAdvanceRequested += OnPresenterAdvanceRequested;
        _route.PlaybackExitRequested += OnPresenterExitRequested;
        _route.PlaybackPauseRequested += OnPresenterPauseRequested;
        _route.PlaybackGoToRequested += OnPresenterGoToRequested;
    }

    private void DisposePresenterPlayback()
    {
        _route.PresentRequested -= OnPresenterStarted;
        _route.PlaybackPreviousRequested -= OnPresenterPreviousRequested;
        _route.PlaybackAdvanceRequested -= OnPresenterAdvanceRequested;
        _route.PlaybackExitRequested -= OnPresenterExitRequested;
        _route.PlaybackPauseRequested -= OnPresenterPauseRequested;
        _route.PlaybackGoToRequested -= OnPresenterGoToRequested;
    }

    // s8.B.c.vi.5: Pause freezes timed progression and the elapsed clock;
    // manual navigation stays available and Resume continues retained state.
    private void OnPresenterPauseRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        _playback.TogglePaused();
        PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });

    private void OnPresenterGoToRequested(Guid slideId) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        if (_playback.GoToSlide(slideId)) PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });

    private void OnPresenterStarted(object? sender, EventArgs e) => ShowPresenterFrame();

    internal void ShowPresenterFrame(PresentDocument? source = null) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        PublishOriginalPresentSource(() => _route.SetPresenterFrame(source ?? Document, _playback.Frame));
    });

    private void OnPresenterAdvanceRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        if (!AdvancePlayback())
        {
            PublishOriginalPresentSource(() => _route.SetStatus("End of presentation · Exit presenter to return to editing."));
            PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
            return;
        }
        PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });

    private void OnPresenterPreviousRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        if (PreviousPlayback()) PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });

    private void OnPresenterExitRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _playback = null;
        PublishOriginalPresentSource(() => _route.SetPresenterVisible(false));
        PublishOriginalPresentSource(() => _route.SetStatus(_dirty ? "Unsaved changes · autosave is on" : "Presentation editor ready."));
        RenderCurrent();
    });
}
