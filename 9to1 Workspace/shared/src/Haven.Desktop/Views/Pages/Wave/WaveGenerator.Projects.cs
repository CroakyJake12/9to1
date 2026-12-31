#if !ANDROID
using System.Security.Cryptography;
using Avalonia.Controls;
using Haven.Application;
using Haven.Desktop.Services;
using HavenOS.Apps.Wave;

namespace Haven.Desktop.Views.Pages.Wave;

internal sealed partial class WaveGenerator
{
    private async Task OpenAsync(Guid id, CancellationToken token)
    {
        await StopAsync();
        var session = await _store.OpenAsync(id, token);
        await ShowAsync(session, session.Project.Tracks[0].TrackId, token);
        var speech = _shown?.Tracks.SelectMany(t => t.Clips).Select(c => c.Generated)
            .LastOrDefault(g => g?.Kind == "speech");
        if (speech is null) Set("script", "");
        else
        {
            Set("script", speech.Text ?? "");
            Set("voice", Math.Max(0, Array.FindIndex(DulcheKokoro.Voices, v => v.Key == speech.Voice)));
            Set("speed", Math.Max(0, Array.IndexOf(Speeds, speech.Speed ?? 1)));
        }
    }

    private async Task ShowAsync(WaveEditSession session, Guid selected, CancellationToken token)
    {
        var project = session.Project;
        var peaks = await _store.AnalyzeAsync(project, token);
        await DemandAsync(token);
        _shown = project; _session = session; _peaks = peaks;
        _playhead = 0; _loop = null;
        Set("loopStart", "0");
        Set("loopEnd", (Duration / (double)Rate).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture));
        _selected = project.Tracks.Any(t => t.TrackId == selected) ? selected : project.Tracks[^1].TrackId;
        Mixer();
        InvalidateTimeline();
    }

    private async Task ProduceAsync(bool install, CancellationToken token)
    {
        var work = _work;
        void Update(string status)
        {
            if (_active && ReferenceEquals(work, _work) && !token.IsCancellationRequested) Status(status);
        }
        if (install)
        {
            if (_ready || _panel != "speech" || TopLevel.GetTopLevel(this) is not Window window) return;
            var progress = new Progress<HuggingFaceInstallProgress>(p => Update(p.Phase == HuggingFaceInstallPhase.Importing ?
                "Verifying voices…" : $"Downloading {p.ReceivedBytes / 1_000_000d:N0} of {p.TotalBytes / 1_000_000d:N0} MB"));
            await _packages.InstallAsync(DulcheKokoro.Package, window, _actor, _home, _approvals, progress, token);
            _ready = true;
            Status("Voice model verified. Speech runs offline.");
            return;
        }
        string title;
        WaveGenerationInfo info;
        float[] samples;
        var overlay = _shown is not null && Choice("placement", 2) == 1;
        if (_panel == "speech")
        {
            if (!_ready) throw new InvalidOperationException("Download the local voice model first.");
            var speaker = DulcheKokoro.Voices[Choice("voice", DulcheKokoro.Voices.Length)];
            var rate = Speeds[Choice("speed", Speeds.Length)];
            var text = Field("script");
            if (text.Length == 0) throw new ArgumentException("Enter a line of text to speak.");
            title = speaker.Name.Split(" · ")[0] + " · " + string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.Length > 44) title = title[..(char.IsHighSurrogate(title[41]) ? 41 : 42)] + "…";
            info = new("speech", DulcheKokoro.Package.Id, DulcheKokoro.Package.Revision, text, speaker.Key, rate);
            Update("Waiting for Dulche…");
            samples = await _voice.SynthesizeAsync(new(text, speaker.Key, rate, new Progress<string>(Update)), token);
        }
        else if (_panel == "effects")
        {
            var effect = Choice("effect", WaveSoundDesign.Effects.Count);
            title = WaveSoundDesign.Effects[effect];
            var duration = Number("length", "Duration", .25, 60);
            var seed = RandomNumberGenerator.GetInt32(int.MaxValue);
            info = new("effect", title, "1", Seed: seed);
            Update("Rendering the waveform");
            samples = await Task.Run(() => WaveSoundDesign.Synthesize(effect, duration, seed, token), token);
        }
        else return;
        await DemandAsync(token);
        Update("Saving your track");
        // End cancellation before the revision write. From this point Save
        // owns the result and its receipt, even if the tab is being retired.
        _work = null;
        Present();
        var session = await _store.AddAsync(_session, title, info, samples, overlay, _life.Token);
        await ShowAsync(session, session.Project.Tracks[^1].TrackId, _life.Token);
        Status(_canPlay ? "Track saved. Use Play to hear the mix." : "Track saved. Export the mix to listen.");
    }

    private async Task EditAsync(string action, object? parameter, CancellationToken token)
    {
        if (_session is not { } session || _shown is null || Selected is null) return;
        var position = _playhead;
        var target = CurrentClip ?? throw new InvalidOperationException("Select a clip.");
        if (action == "Undo") session.Undo();
        else if (action == "Redo") session.Redo();
        else if (action is "Mute" or "Solo" && parameter is Guid id)
        {
            var track = _shown.Tracks.Single(t => t.TrackId == id);
            session.Apply(action, p => WaveProjectEdits.SetTrackMixer(p, p.Revision, id, track.Gain, track.Pan,
                action == "Mute" ? !track.Mute : track.Mute, action == "Solo" ? !track.Solo : track.Solo));
        }
        else if (action is "Split" or "TrimStart" or "TrimEnd")
        {
            var offset = position - target.TimelineStartFrame;
            if (offset <= 0 || offset >= target.FrameCount)
                throw new ArgumentException("Place the playhead inside this clip.");
            if (action == "Split")
            {
                if (_shown.Tracks.Sum(t => t.Clips.Count) >= 96) throw new ArgumentException("This project has 96 clips.");
                session.Apply("Split clip", p => WaveProjectEdits.Split(p, p.Revision, target.ClipId, position));
            }
            else
            {
                var start = action == "TrimStart" ? offset : 0;
                var end = action == "TrimEnd" ? target.FrameCount - offset : 0;
                if (target.FrameCount - start - end < target.FadeInFrames + target.FadeOutFrames)
                    throw new ArgumentException("Shorten the fades before trimming.");
                session.Apply("Trim clip", p => WaveProjectEdits.Trim(p, p.Revision, target.ClipId, start, end));
            }
        }
        else if (action == "RemovePart" && Selected.Clips.Count > 1)
            session.Apply("Remove clip", p => WaveProjectEdits.Delete(p, p.Revision, target.ClipId, ripple: false));
        else if (action == "Apply")
        {
            var selected = Selected;
            var clip = target;
            var offset = (long)Math.Round(Number("offset", "Start", 0, 1800) * Rate);
            var leading = (long)Math.Round(Number("fadein", "Fade in", 0, 180) * Rate);
            var trailing = (long)Math.Round(Number("fadeout", "Fade out", 0, 180) * Rate);
            var clipGain = Number("clipGain", "Clip gain", 0, 200) / 100;
            var gain = Number("gain", "Gain", 0, 200) / 100;
            if (leading + trailing > clip.FrameCount)
                throw new ArgumentException("The fades together must fit inside the clip.");
            if (offset + clip.FrameCount > Rate * 1800L)
                throw new ArgumentException("Choose a start that keeps the mix within 30 minutes.");
            session.Apply("Change mix", p =>
            {
                var moved = WaveProjectEdits.Move(p, p.Revision, clip.ClipId, offset);
                var faded = WaveProjectEdits.SetClipProcessing(moved, moved.Revision, clip.ClipId, clipGain, leading, trailing);
                return WaveProjectEdits.SetTrackMixer(faded, faded.Revision, selected.TrackId, gain, selected.Pan, selected.Mute, selected.Solo);
            });
        }
        if (!session.IsDirty) return;
        await DemandAsync(token);
        await session.SaveAsync(token);
        await ShowAsync(session, _selected, token);
        _playhead = Math.Min(position, Duration);
        Status("Mix saved.");
    }
}
#endif
