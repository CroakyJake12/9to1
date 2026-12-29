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
        _route.SlideSizeCustomRequested += OnSlideSizeCustomRequested;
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
        _route.ActionNodeAddRequested += OnActionNodeAddRequested;
        _route.ActionConnectRequested += OnActionConnectRequested;
        _route.ActionNodeDeleteRequested += OnActionNodeDeleteRequested;
        _route.ActionNodeDurationRequested += OnActionNodeDurationRequested;
        _route.ActionNodeTargetSlideRequested += OnActionNodeTargetSlideRequested;
        _route.BuildTransitionActionsRequested += OnBuildTransitionActionsRequested;
        _route.ActionsPreviewRequested += OnActionsPreviewRequested;
        _route.VariantCreateRequested += OnVariantCreateRequested;
        _route.VariantSwitchRequested += OnVariantSwitchRequested;
        _route.VariantDuplicateRequested += OnVariantDuplicateRequested;
        _route.VariantArchiveRequested += OnVariantArchiveRequested;
        _route.VariantCompareRequested += OnVariantCompareRequested;
        _route.VariantMergeRequested += OnVariantMergeRequested;
        InitializePresenterPlayback();
    }

    private void DisposeDesignPlayback()
    {
        _route.ThemePresetRequested -= OnThemePresetRequested;
        _route.SlideSizePresetRequested -= OnSlideSizePresetRequested;
        _route.SlideSizeCustomRequested -= OnSlideSizeCustomRequested;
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
        _route.ActionNodeAddRequested -= OnActionNodeAddRequested;
        _route.ActionConnectRequested -= OnActionConnectRequested;
        _route.ActionNodeDeleteRequested -= OnActionNodeDeleteRequested;
        _route.ActionNodeDurationRequested -= OnActionNodeDurationRequested;
        _route.ActionNodeTargetSlideRequested -= OnActionNodeTargetSlideRequested;
        _route.BuildTransitionActionsRequested -= OnBuildTransitionActionsRequested;
        _route.ActionsPreviewRequested -= OnActionsPreviewRequested;
        _route.VariantCreateRequested -= OnVariantCreateRequested;
        _route.VariantSwitchRequested -= OnVariantSwitchRequested;
        _route.VariantDuplicateRequested -= OnVariantDuplicateRequested;
        _route.VariantArchiveRequested -= OnVariantArchiveRequested;
        _route.VariantCompareRequested -= OnVariantCompareRequested;
        _route.VariantMergeRequested -= OnVariantMergeRequested;
        // Retirement owns timer/session cleanup, not a new publication into
        // the authoring scene after original work has been sealed.
        StopTransitionPreview(restoreAuthoring: false);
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

    private void OnTransitionPreviewStopRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() => StopTransitionPreview());

    private void StopTransitionPreview(bool restoreAuthoring = true)
    {
        _transitionPreviewTimer?.Stop();
        _transitionPreviewTimer = null;
        if (_transitionPreviewSession is null) return;
        _transitionPreviewSession = null;
        if (restoreAuthoring) PublishOriginalPresentSource(() => _route.SetPresenterVisible(false));
    }




    private void OnVariantCreateRequested(string name) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var created = _editor.CreateVariant(name);
        PublishOriginalPresentSource(() => _route.SetStatus($"Created variant “{created.Name}”. Open it to edit separately."));
    });

    private void OnVariantSwitchRequested(Guid variantId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        if (_editor.SwitchVariant(variantId))
            PublishOriginalPresentSource(() => _route.SetStatus($"Now editing variant “{_editor.ActiveVariant.Name}”."));
    });

    private void OnVariantDuplicateRequested(Guid variantId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var copy = _editor.DuplicateVariant(variantId, null);
        PublishOriginalPresentSource(() => _route.SetStatus($"Duplicated as “{copy.Name}”."));
    });

    private void OnVariantArchiveRequested(Guid variantId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        PublishOriginalPresentSource(() => _route.SetStatus(_editor.ArchiveVariant(variantId)
            ? "Variant archived (history preserved)."
            : "The active or Main variant cannot be archived."));
    });

    private void OnVariantCompareRequested(Guid sourceId, Guid targetId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        if (sourceId == targetId)
        {
            PublishOriginalPresentSource(() => _route.SetStatus("Choose two different variants to compare."));
            return;
        }
        var comparison = _editor.CompareVariants(sourceId, targetId);
        PublishOriginalPresentSource(() => _route.SetVariantComparison(comparison));
        PublishOriginalPresentSource(() => _route.SetStatus(
            $"Compared {comparison.SourceName} into {comparison.TargetName}: {comparison.Diffs.Count} difference(s), {comparison.Diffs.Count(diff => diff.IsConflict)} conflict(s)."));
    });

    private void OnVariantMergeRequested(Guid sourceId, Guid targetId,
        IReadOnlyCollection<Guid> included,
        IReadOnlyDictionary<Guid, PresentMergeResolution> resolutions) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var applied = _editor.ApplyMerge(sourceId, targetId, included, resolutions);
        PublishOriginalPresentSource(() => _route.SetStatus(applied
            ? "Merge committed to the target variant."
            : "Merge refused: resolve every included conflict or include at least one change."));
    });

    private void OnActionNodeAddRequested(string kindName) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        if (Enum.TryParse<PresentActionNodeKind>(kindName, out var kind))
            _editor.AddActionNode(kind);
    });

    private void OnActionConnectRequested(Guid fromNodeId, Guid toNodeId) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        if (!_editor.ConnectActions(fromNodeId, toNodeId))
            PublishOriginalPresentSource(() => _route.SetStatus("Those action nodes cannot connect: their typed ports are incompatible or already connected."));
    });

    private void OnActionNodeDeleteRequested(Guid nodeId) => RunOriginalPresentEvent(() =>
    {
        _editor?.DeleteActionNodes([nodeId]);
    });

    private void OnActionNodeDurationRequested(Guid nodeId, double durationSeconds) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetActionNodeDuration(nodeId, durationSeconds);
    });

    private void OnActionNodeTargetSlideRequested(Guid nodeId, Guid? slideId) => RunOriginalPresentEvent(() =>
    {
        _editor?.SetActionNodeTargetSlide(nodeId, slideId);
    });

    private void OnBuildTransitionActionsRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        var changed = _editor.BuildTransitionActions();
        PublishOriginalPresentSource(() => _route.SetStatus(changed == 0
            ? "Transition actions are already built and in sync."
            : $"Built {changed} transition action node(s)/connection(s)."));
    });

    // v.7: preview is isolated — it reads the authored graph and reports its
    // log without mutating the document or any audience session.
    private void OnActionsPreviewRequested(object? sender, EventArgs e) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null || Document is null) return;
        var diagnostics = _editor.ValidateActions();
        var errors = diagnostics.Where(diagnostic => diagnostic.IsError).ToArray();
        if (errors.Length > 0)
        {
            PublishOriginalPresentSource(() => _route.SetActionsPreviewLog(
                errors.Select(diagnostic => $"Cannot preview: [{diagnostic.Code}] {diagnostic.Message}").ToArray()));
            return;
        }
        var result = PresentActionsPreview.Run(Document.Actions, Document);
        var lines = result.Entries.Select(entry =>
            $"{entry.ElapsedSeconds:0.##}s · {entry.Name} ({entry.Kind}) — {entry.Outcome}: {entry.Message}").ToList();
        lines.Add($"Navigation advances: {result.NavigationAdvances} · total {result.TotalSeconds:0.##}s{(result.BudgetExceeded ? " · BUDGET EXCEEDED" : string.Empty)}");
        PublishOriginalPresentSource(() => _route.SetActionsPreviewLog(lines));
    });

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

    private void OnSlideSizeCustomRequested(double widthInches, double heightInches, bool scaleContent) => RunOriginalPresentEvent(() =>
    {
        if (_editor is null) return;
        _editor.SetSlideSizeCustom(widthInches, heightInches, scaleContent);
        PublishOriginalPresentSource(() => _route.SetStatus(scaleContent
            ? $"Slide size {widthInches:0.###} \u00d7 {heightInches:0.###} in; content scaled with the slide."
            : $"Slide size {widthInches:0.###} \u00d7 {heightInches:0.###} in; object sizes kept in inches."));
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
