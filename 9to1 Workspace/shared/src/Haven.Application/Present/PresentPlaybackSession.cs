using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

public sealed record PresentPlaybackFrame(
    PresentSlide Slide,
    int SlideNumber,
    int SlideCount,
    string SpeakerNotes,
    TimeSpan Elapsed,
    int AnimationStep,
    IReadOnlyList<PresentAnimationCue> ActiveAnimations,
    bool IsPaused = false);

public sealed class PresentPlaybackSession
{
    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);
    private readonly PresentDocument _document;
    private readonly IReadOnlyList<PresentSlide> _slides;
    private readonly TimeProvider _timeProvider;
    private DateTimeOffset _startedAt;
    private DateTimeOffset? _pausedAt;
    private TimeSpan _pausedTotal;
    private int _slideIndex;
    private int _animationStep;

    public PresentPlaybackSession(PresentDocument document, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        // s8.B.c.vi.1/vi.6: audience playback uses an explicit snapshot revision.
        // Clone so later authoring edits cannot leak mid-frame into the session;
        // the authoring document stays the live, editable owner.
        _document = JsonSerializer.Deserialize<PresentDocument>(
            JsonSerializer.Serialize(document, SnapshotOptions), SnapshotOptions)
            ?? throw new InvalidOperationException("Presentation could not be prepared for playback.");
        _document.Normalize();
        _slides = _document.Slides.Where(slide => !slide.Hidden).ToArray();
        if (_slides.Count == 0) throw new InvalidOperationException("A presentation needs at least one visible slide for playback.");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _startedAt = _timeProvider.GetUtcNow();
    }

    public PresentDocument Document => _document;
    public int SlideIndex => _slideIndex;
    public int SlideCount => _slides.Count;
    public PresentSlide CurrentSlide => _slides[_slideIndex];
    public string SpeakerNotes => CurrentSlide.SpeakerNotes;
    // s8.B.c.vi.5: Pause freezes the elapsed session clock and timed progression;
    // Resume continues from the retained state rather than restarting timers.
    public bool IsPaused => _pausedAt is not null;
    public TimeSpan Elapsed => (_pausedAt ?? _timeProvider.GetUtcNow()) - _startedAt - _pausedTotal;
    public bool Pause()
    {
        if (_pausedAt is not null) return false;
        _pausedAt = _timeProvider.GetUtcNow();
        return true;
    }
    public bool Resume()
    {
        if (_pausedAt is not { } pausedAt) return false;
        _pausedTotal += _timeProvider.GetUtcNow() - pausedAt;
        _pausedAt = null;
        return true;
    }
    public bool TogglePaused() => IsPaused ? Resume() : Pause();
    public int AnimationStep => _animationStep;
    public bool CanGoPrevious => _slideIndex > 0;
    public bool CanGoNext => _slideIndex < _slides.Count - 1;
    public IReadOnlyList<PresentSlide> Overview => _slides;

    public PresentPlaybackFrame Frame => new(
        CurrentSlide,
        _slideIndex + 1,
        _slides.Count,
        CurrentSlide.SpeakerNotes,
        Elapsed,
        _animationStep,
        CurrentSlide.Animations.Take(_animationStep).ToArray(),
        IsPaused);

    public bool Next()
    {
        if (!CanGoNext) return false;
        _slideIndex++;
        _animationStep = 0;
        return true;
    }

    public bool Previous()
    {
        if (!CanGoPrevious) return false;
        _slideIndex--;
        _animationStep = 0;
        return true;
    }

    public bool GoTo(int slideIndex)
    {
        if (slideIndex < 0 || slideIndex >= _slides.Count || slideIndex == _slideIndex) return false;
        _slideIndex = slideIndex;
        _animationStep = 0;
        return true;
    }

    public bool GoToSlide(Guid slideId)
    {
        for (var index = 0; index < _slides.Count; index++)
            if (_slides[index].Id == slideId) return GoTo(index);
        return false;
    }

    public bool Advance()
    {
        if (_animationStep < CurrentSlide.Animations.Count)
        {
            _animationStep++;
            return true;
        }
        return Next();
    }

    public void Restart()
    {
        _slideIndex = 0;
        _animationStep = 0;
        _startedAt = _timeProvider.GetUtcNow();
        _pausedAt = null;
        _pausedTotal = TimeSpan.Zero;
    }
}
