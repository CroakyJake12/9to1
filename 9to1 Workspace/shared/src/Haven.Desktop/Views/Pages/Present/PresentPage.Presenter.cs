using Avalonia.Input;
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
        _route.PresenterClearInkRequested += OnPresenterClearInkRequested;
        _route.PresenterSaveInkRequested += OnPresenterSaveInkRequested;
    }

    private void DisposePresenterPlayback()
    {
        _route.PresentRequested -= OnPresenterStarted;
        _route.PlaybackPreviousRequested -= OnPresenterPreviousRequested;
        _route.PlaybackAdvanceRequested -= OnPresenterAdvanceRequested;
        _route.PlaybackExitRequested -= OnPresenterExitRequested;
        _route.PlaybackPauseRequested -= OnPresenterPauseRequested;
        _route.PlaybackGoToRequested -= OnPresenterGoToRequested;
        _route.PresenterClearInkRequested -= OnPresenterClearInkRequested;
        _route.PresenterSaveInkRequested -= OnPresenterSaveInkRequested;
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
            OnPresenterExitRequested(sender, e);
            return;
        }
        PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });

    private void OnPresenterPreviousRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || Document is null) return;
        if (PreviousPlayback()) PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, _playback.Frame));
    });


    private void OnPresenterClearInkRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null) return;
        PublishOriginalPresentSource(() =>
        {
            _route.PresenterCanvas.ClearSessionInk(_playback.CurrentSlide.Id);
            _route.PresenterStatus.Content = "Cleared live ink on the current slide.";
        });
    });

    // vi.4: session ink saved to the slide becomes editable vector strokes
    // (one undoable shape per stroke at its captured bounds).
    private void OnPresenterSaveInkRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || _playback is null) return;
        var slideId = _playback.CurrentSlide.Id;
        if (_editor.Document.Id != _playback.Document.Id || !_editor.Document.Slides.Any(slide => slide.Id == slideId))
        {
            PublishOriginalPresentSource(() => _route.PresenterStatus.Content = "This slide is missing from the open deck. Your live ink is still here.");
            return;
        }
        var strokes = _route.PresenterCanvas.SessionInkFor(slideId);
        if (strokes.Count == 0)
        {
            PublishOriginalPresentSource(() => _route.PresenterStatus.Content = "Choose Live ink and draw on this slide first.");
            return;
        }
        foreach (var stroke in strokes)
        {
            if (stroke.Count < 2) continue;
            var minX = stroke.Min(point => point.X);
            var minY = stroke.Min(point => point.Y);
            var width = Math.Max(.01, stroke.Max(point => point.X) - minX);
            var height = Math.Max(.01, stroke.Max(point => point.Y) - minY);
            var shape = new DocumentVectorShape
            {
                Name = "Presenter ink",
                ViewBox = new DocumentVectorViewBox { Width = 100, Height = 100 },
                Paths =
                [
                    new DocumentVectorPath
                    {
                        Fill = new DocumentVectorFill { Kind = DocumentVectorFillKind.None },
                        Stroke = new DocumentVectorStroke { Enabled = true, Color = "#FF4F7CAC", Width = 2.5 },
                        Subpaths =
                        [
                            new DocumentVectorSubpath
                            {
                                Nodes = stroke.Select(point => new DocumentVectorNode
                                {
                                    X = (point.X - minX) / width * 100,
                                    Y = (point.Y - minY) / height * 100
                                }).ToList()
                            }
                        ]
                    }
                ]
            };
            _editor.AddCustomShape(slideId, shape);
            _editor.SetSelectionGeometry(x: minX, y: minY, width: width, height: height);
        }
        PublishOriginalPresentSource(() =>
        {
            _route.PresenterCanvas.ClearSessionInk(slideId);
            _route.PresenterStatus.Content = "Ink added to the editable slide. End the presentation and save the deck to keep it.";
        });
    });

    private void OnPresenterExitRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_playback is null || _route.PresenterCanvas.CancelPresenterStroke()) return;
        var pending = _playback.Overview.FirstOrDefault(slide => _route.PresenterCanvas.HasLiveInk(slide.Id));
        if (pending is not null)
        {
            var target = _route.PresenterCanvas.HasLiveInk(_playback.CurrentSlide.Id) ? _playback.CurrentSlide : pending;
            PublishOriginalPresentSource(() => _route.ShowPendingPresenterInk(target.Id, target == _playback.CurrentSlide));
            return;
        }
        _playback = null;
        PublishOriginalPresentSource(() => _route.SetPresenterVisible(false));
        PublishOriginalPresentSource(() => _route.SetStatus(string.Empty));
        RenderCurrent();
        RefreshFreehandMount();
    });

    // s8.B.c.vi: Escape ends the presentation. The presenter canvas raises
    // PlaybackExitRequested when it holds keyboard focus; when focus is
    // elsewhere the unhandled Avalonia key bubbles here, so exit works
    // regardless of which presenter control was last used.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _playback is not null)
        {
            OnPresenterExitRequested(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }
        if (!e.Handled && _playback is null && !_busy && Document is not null && !_closePreparing &&
            _route.WorkspaceHost.GetValue<Haven.UI.HavenVisibility>(Haven.UI.HavenProperties.Visibility) == Haven.UI.HavenVisibility.Visible)
        {
            if (e.KeyModifiers == KeyModifiers.Control)
            {
                switch (e.Key)
                {
                    case Key.S: OnSaveRequested(this, EventArgs.Empty); e.Handled = true; return;
                    case Key.Z: OnUndoRequested(this, EventArgs.Empty); e.Handled = true; return;
                    case Key.Y: OnRedoRequested(this, EventArgs.Empty); e.Handled = true; return;
                    case Key.B: OnBoldRequested(this, EventArgs.Empty); e.Handled = true; return;
                    case Key.I: OnItalicRequested(this, EventArgs.Empty); e.Handled = true; return;
                    case Key.U: OnUnderlineRequested(this, EventArgs.Empty); e.Handled = true; return;
                }
            }
            if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z)
            {
                OnRedoRequested(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }
}
