#if !ANDROID
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Threading;
using Haven.Core.Media;
using Haven.Infrastructure.Media;
using HavenOS.Apps.Wave;

namespace Haven.Desktop.Views.Pages.Wave;

internal sealed partial class WaveGenerator : IWaveTimelineSource
{
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private IMediaPlaybackSession? _player;
    private Task? _originalPosition;
    private long _lastAdvance;
    private readonly WaveProject _empty = WaveProjectStore.Create("Audio", Rate, 1);
    private WaveProject? _shown;
    private Dictionary<Guid, PcmWaveformRange> _peaks = [];
    private bool _playing;
    private long _playhead;
    private (long First, long Last)? _loop;
    private int _tempo;
    int IWaveTimelineSource.BeatsPerMinute => _tempo;
    (long First, long Last)? IWaveTimelineSource.Loop => _loop;

    private async Task ToggleLoopAsync(CancellationToken token)
    {
        if (_loop is not null)
        {
            await StopAsync(false);
            _loop = null;
            InvalidateTimeline();
            return;
        }
        var first = (long)Math.Round(Number("loopStart", "Start", 0, 1800) * Rate);
        var last = (long)Math.Round(Number("loopEnd", "End", 0, 1800) * Rate);
        if (last > Duration || last - first < Rate / 4)
            throw new ArgumentException("Choose at least a quarter of a second inside the mix.");
        await StopAsync(false);
        _loop = (first, last);
        await SeekAsync(first, token);
    }
    private int _seekRevision;
    private event PropertyChangedEventHandler? TimelineChanged;
    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => TimelineChanged += value;
        remove => TimelineChanged -= value;
    }

    WaveProject IWaveTimelineSource.Project => _shown ?? _empty;
    public long Duration => _shown?.Tracks.SelectMany(x => x.Clips)
        .Select(c => c.TimelineStartFrame + c.FrameCount).DefaultIfEmpty().Max() ?? 0;
    public long Playhead => _playhead;
    public Guid? SelectedClipId => _clipId;
    void IWaveTimelineSource.SynchronizeOriginalWaveforms() => InvalidateTimeline();
    PcmWaveformRange? IWaveTimelineSource.ObserveOriginalWaveform(WaveClip clip) => _peaks.GetValueOrDefault(clip.ClipId);
    string IWaveTimelineSource.ObserveOriginalWaveformStatus(WaveClip clip) => "Waiting for audio data";

    private static string Time(long frame) =>
        TimeSpan.FromSeconds(frame / (double)Rate).ToString(@"mm\:ss\.ff");
    private void InvalidateTimeline()
    {
        var clip = CurrentClip;
        var offset = _playhead - (clip?.TimelineStartFrame ?? 0);
        var inside = !_playing && clip is not null && offset > 0 && offset < clip.FrameCount;
        Set("canSplit", inside && clip is not null && offset >= clip.FadeInFrames &&
            clip.FrameCount - offset >= clip.FadeOutFrames && _shown?.Tracks.Sum(t => t.Clips.Count) < 96);
        Set("canTrimStart", inside && clip is not null && clip.FrameCount - offset >= clip.FadeInFrames + clip.FadeOutFrames);
        Set("canTrimEnd", inside && clip is not null && offset >= clip.FadeInFrames + clip.FadeOutFrames);
        Set("time", $"{Time(_playhead)}  /  {Time(Duration)}");
        TimelineChanged?.Invoke(this, new(null));
    }

    async void IWaveTimelineSource.Select(Guid trackId, Guid? clipId, long frame)
    {
        if (!_active || _busy || _shown is not { } before) return;
        await _run(() => ObserveAsync(async () =>
        {
            if (before != _shown || !before.Tracks.Any(x => x.TrackId == trackId)) return;
            if (_mixChanged) { Status("Apply or discard the mixer edits first."); return; }
            _selected = trackId;
            if (clipId.HasValue) _clipId = clipId;
            Mixer();
            await SeekAsync(Math.Clamp(frame, 0, Duration), _life.Token);
        }));
    }

    private async Task SeekAsync(long frame, CancellationToken token)
    {
        _seekRevision++;
        if (_loop is { } loop && (frame < loop.First || frame >= loop.Last))
        {
            await StopAsync(false);
            _loop = null;
        }
        if (_player is not null)
        {
            var changed = await _player.SeekAsync(MediaTimebase.SamplesPerSecond(Rate).At(frame - (_loop?.First ?? 0)), token);
            if (!changed.IsSuccess) throw new InvalidOperationException("This output could not seek. Stop playback and retry.");
        }
        _playhead = frame;
        _lastAdvance = Stopwatch.GetTimestamp();
        InvalidateTimeline();
    }

    private async Task PlayPauseAsync(CancellationToken token)
    {
        if (_shown is not { } project) return;
        if (_playing && _player is { } active)
        {
            var paused = await active.SetStateAsync(MediaPlaybackState.Paused, token);
            if (!paused.IsSuccess) throw new InvalidOperationException("The audio output could not pause.");
            _poll.Stop();
            _playing = false;
            _seekRevision++;
            return;
        }
        if (_player is null)
        {
            var first = _loop?.First ?? 0;
            var last = _loop?.Last ?? Duration;
            var position = _playhead >= last || _playhead < first ? first : _playhead;
            _player = await _engine.OpenAudioPreviewAsync((path, ct) => _store.Render(project, path, first, last - first, ct), token);
            if (position > first)
            {
                var prepared = await _player.SetStateAsync(MediaPlaybackState.Paused, token);
                if (!prepared.IsSuccess) throw new InvalidOperationException("The output could not prepare the mix.");
                // Seeking a playbin in its asynchronous READY → PAUSED
                // transition is unreliable. Wait for an actual position.
                var since = Stopwatch.GetTimestamp();
                while (!(await _player.GetPositionAsync(token)).IsSuccess)
                {
                    if (Stopwatch.GetElapsedTime(since) > TimeSpan.FromSeconds(3))
                        throw new InvalidOperationException("The audio output did not become ready.");
                    await Task.Delay(35, token);
                }
                await SeekAsync(position, token);
            }
            else _playhead = first;
        }
        var started = await _player.SetStateAsync(MediaPlaybackState.Playing, token);
        if (!started.IsSuccess) throw new InvalidOperationException("Playback could not start. Check your audio output.");
        _lastAdvance = Stopwatch.GetTimestamp();
        _playing = true;
        _poll.Start();
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (!_playing || !_active || _busy || _player is null || _originalPosition is { IsCompleted: false }) return;
        var actual = _player;
        var revision = _seekRevision;
        _originalPosition = ReadPositionAsync(actual, revision);
        await _originalPosition;
    }

    private async Task ReadPositionAsync(IMediaPlaybackSession actual, int revision)
    {
        try
        {
            var read = await actual.GetPositionAsync();
            if (_busy || !_playing || actual != _player || revision != _seekRevision || !_active) return;
            if (read.IsSuccess)
            {
                var frame = read.Value.ConvertTo(MediaTimebase.SamplesPerSecond(Rate)).Ticks + (_loop?.First ?? 0);
                if (frame != _playhead) _lastAdvance = Stopwatch.GetTimestamp();
                _playhead = Math.Clamp(frame, 0, Duration);
                InvalidateTimeline();
                if (_loop is { } loop && _playhead >= loop.Last - 1)
                {
                    await SeekAsync(loop.First, _life.Token);
                    return;
                }
                if (_playhead >= Duration - 1)
                {
                    await StopAsync(reset: false);
                    Present();
                    return;
                }
            }
            if (Stopwatch.GetElapsedTime(_lastAdvance) > TimeSpan.FromSeconds(3))
            {
                await StopAsync();
                Status("The audio output did not advance. Check your device or export WAV.");
                Present();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _poll.Stop();
            _playing = false;
            Status("Could not read the playback position. Stop the transport and retry.");
            Present();
        }
    }

    private async Task StopAsync(bool reset = true)
    {
        _poll.Stop();
        _seekRevision++;
        _playing = false;
        if (_player is { } player)
        {
            await player.DisposeAsync();
            if (ReferenceEquals(_player, player)) _player = null;
        }
        if (reset) _playhead = _loop?.First ?? 0;
        if (_active) InvalidateTimeline();
    }
}
#endif
