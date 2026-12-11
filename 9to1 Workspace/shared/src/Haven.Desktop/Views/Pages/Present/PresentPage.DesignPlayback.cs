using Avalonia.Threading;
using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Views.Pages.Present;

public sealed partial class PresentPage
{
    private void InitializeDesignPlayback()
    {
        _route.ThemePresetRequested += OnThemePresetRequested;
        _route.SlideSizePresetRequested += OnSlideSizePresetRequested;
        _route.SlideLayoutRequested += OnSlideLayoutRequested;
        _route.SlideBackgroundRequested += OnSlideBackgroundRequested;
        _route.TransitionKindRequested += OnTransitionKindRequested;
        _route.TransitionEasingRequested += OnTransitionEasingRequested;
        _route.TransitionDirectionRequested += OnTransitionDirectionRequested;
        _route.TransitionDurationRequested += OnTransitionDurationRequested;
        _route.AddAnimationRequested += OnAddAnimationRequested;
        _route.RemoveAnimationRequested += OnRemoveAnimationRequested;
        _route.SlideHiddenRequested += OnSlideHiddenRequested;
        _route.MediaPlaybackRequested += OnMediaPlaybackRequested;
        _route.AlternativeTextRequested += OnAlternativeTextRequested;
        _route.TransitionPreviewRequested += OnTransitionPreviewRequested;
        _route.TransitionPreviewStopRequested += OnTransitionPreviewStopRequested;
        _route.MasterBackgroundRequested += OnMasterBackgroundRequested;
        _route.MasterPlaceholderRequested += OnMasterPlaceholderRequested;
        InitializePresenterPlayback();
    }

    private void DisposeDesignPlayback()
    {
        _route.ThemePresetRequested -= OnThemePresetRequested;
        _route.SlideSizePresetRequested -= OnSlideSizePresetRequested;
        _route.SlideLayoutRequested -= OnSlideLayoutRequested;
        _route.SlideBackgroundRequested -= OnSlideBackgroundRequested;
        _route.TransitionKindRequested -= OnTransitionKindRequested;
        _route.TransitionEasingRequested -= OnTransitionEasingRequested;
        _route.TransitionDirectionRequested -= OnTransitionDirectionRequested;
        _route.TransitionDurationRequested -= OnTransitionDurationRequested;
        _route.AddAnimationRequested -= OnAddAnimationRequested;
        _route.RemoveAnimationRequested -= OnRemoveAnimationRequested;
        _route.SlideHiddenRequested -= OnSlideHiddenRequested;
        _route.MediaPlaybackRequested -= OnMediaPlaybackRequested;
        _route.AlternativeTextRequested -= OnAlternativeTextRequested;
        _route.TransitionPreviewRequested -= OnTransitionPreviewRequested;
        _route.TransitionPreviewStopRequested -= OnTransitionPreviewStopRequested;
        _route.MasterBackgroundRequested -= OnMasterBackgroundRequested;
        _route.MasterPlaceholderRequested -= OnMasterPlaceholderRequested;
        StopTransitionPreview();
        DisposePresenterPlayback();
    }


    private DispatcherTimer? _transitionPreviewTimer;
    private PresentPlaybackSession? _transitionPreviewSession;

    // s8.B.c.iv.4: bounded, resettable stage preview of the current slide's
    // transition. It runs on a snapshot session in the presenter surface;
    // authoring gestures stay disabled there and Stop returns the stage
    // untouched. A second Preview starts a fresh run from the same state.
    private void OnTransitionPreviewRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null || CurrentSlide is not { } slide) return;
        StopTransitionPreview();
        var session = new PresentPlaybackSession(Document);
        session.GoToSlide(slide.Id);
        _transitionPreviewSession = session;
        var duration = slide.Transition.DurationSeconds;
        PublishOriginalPresentSource(() => _route.SetStatus($"Transition preview · {slide.Transition.Kind} {duration:0.##}s"));
        PublishOriginalPresentSource(() => _route.SetPresenterFrame(Document, session.Frame));
        _transitionPreviewTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Max(100d, duration * 1000d))
        };
        _transitionPreviewTimer.Tick += (_, _) => StopTransitionPreview();
        _transitionPreviewTimer.Start();
    });

    private void OnTransitionPreviewStopRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(StopTransitionPreview);

    private void StopTransitionPreview()
    {
        _transitionPreviewTimer?.Stop();
        _transitionPreviewTimer = null;
        if (_transitionPreviewSession is null) return;
        _transitionPreviewSession = null;
        PublishOriginalPresentSource(() => _route.SetPresenterVisible(false));
    }


    private void OnMasterBackgroundRequested(Guid masterId, string color) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetMasterBackground(masterId, color);
    });

    private void OnMasterPlaceholderRequested(Guid masterId, string role, double xInches, double yInches, double widthInches, double heightInches) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null) return;
        var size = Document.SlideSize;
        _editor.SetMasterPlaceholderGeometry(masterId, role,
            xInches / size.WidthInches, yInches / size.HeightInches,
            widthInches / size.WidthInches, heightInches / size.HeightInches);
    });

    private void OnThemePresetRequested(string preset) => RunOriginalPresentEvent(() =>
    {
        _editor?.ApplyThemePreset(preset);
    });
    private void OnSlideSizePresetRequested(PresentSlideSizePreset preset) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetSlideSizePreset(preset);
    });

    private void OnSlideLayoutRequested(Guid layoutId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        _editor.SetSlideLayout(slide.Id, layoutId);
    });

    private void OnSlideBackgroundRequested(string color) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        _editor.SetSlideBackgroundColor(slide.Id, color);
    });

    private void OnTransitionKindRequested(PresentTransitionKind kind) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        var transition = slide.Transition;
        _editor.SetSlideTransition(slide.Id, kind, EffectiveTransitionDuration(transition), transition.Easing, transition.Direction);
    });

    private void OnTransitionEasingRequested(PresentEasingKind easing) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        var transition = slide.Transition;
        _editor.SetSlideTransition(slide.Id, transition.Kind, EffectiveTransitionDuration(transition), easing, transition.Direction);
    });

    private void OnTransitionDirectionRequested(PresentMotionDirection direction) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        var transition = slide.Transition;
        _editor.SetSlideTransition(slide.Id, transition.Kind, EffectiveTransitionDuration(transition), transition.Easing, direction);
    });

    private void OnTransitionDurationRequested(double duration) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        var transition = slide.Transition;
        _editor.SetSlideTransition(slide.Id, transition.Kind, duration, transition.Easing, transition.Direction);
    });

    private void OnAddAnimationRequested(PresentAnimationEffect effect, PresentAnimationTrigger trigger) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var direction = effect == PresentAnimationEffect.Fly ? PresentMotionDirection.Up : PresentMotionDirection.None;
        _editor.AddAnimationToSelection(effect, trigger, .35, direction);
    });

    private void OnRemoveAnimationRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        _editor?.RemoveAnimationsFromSelection();
    });

    private void OnSlideHiddenRequested(bool hidden) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || CurrentSlide is not { } slide) return;
        _editor.SetSlideHidden(slide.Id, hidden);
    });

    private void OnMediaPlaybackRequested(bool autoPlay, bool loop, double start, double? end) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetSelectedMediaPlayback(autoPlay, loop, start, end);
    });

    private void OnAlternativeTextRequested(string alternativeText) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetSelectedAlternativeText(alternativeText);
    });

    private static double EffectiveTransitionDuration(PresentTransition transition) =>
        transition.DurationSeconds > 0 ? transition.DurationSeconds : .35;
}
