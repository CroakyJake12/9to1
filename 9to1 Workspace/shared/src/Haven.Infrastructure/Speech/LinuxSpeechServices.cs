using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Haven.Application;
using Haven.Core;
using Whisper.net;

namespace Haven.Infrastructure;

/// <summary>One explicit recording at a time. Arming a session does not
/// open a microphone. Only BeginPushToTalk starts the owned PipeWire client.
/// Samples never leave process memory or enter the saved transcript.</summary>
public sealed class LinuxSpeechInput : ISpeechInputService, IAsyncDisposable
{
    private const string Recorder = "/usr/bin/pw-record";
    private const int Rate = 16000, Limit = Rate * 45;
    private readonly object _gate = new();
    private Armed? _armed;
    private sealed class Armed(SpeechInputOptions options, Func<SpeechInputEvent, CancellationToken, Task> receive,
        CancellationToken token) : IDisposable
    {
        internal readonly SpeechModelInfo Model = options.Model!;
        internal readonly Func<SpeechInputEvent, CancellationToken, Task> Receive = receive;
        internal readonly CancellationTokenSource Lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        internal CancellationTokenSource? Finish;
        internal Task<float[]>? Capture;
        internal bool Processing;
        public void Dispose()
        {
            Finish?.Dispose();
            Lifetime.Dispose();
        }
    }

    private static string? Runtime => Environment.GetEnvironmentVariable("PIPEWIRE_RUNTIME_DIR") ??
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
    public bool IsAvailable => OperatingSystem.IsLinux() && File.Exists(Recorder) &&
        Runtime is { Length: > 0 } dir && Path.IsPathFullyQualified(dir) && File.Exists(Path.Combine(dir, "pipewire-0"));
    public string? UnavailableReason => IsAvailable ? null : "Microphone input needs an active PipeWire session.";
    public IReadOnlyList<CallAudioDevice> Devices => IsAvailable ? [new("default", "System microphone", true)] : [];

    public async Task StartAsync(SpeechInputOptions options, Func<SpeechInputEvent, CancellationToken, Task> receive,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(receive);
        if (!IsAvailable || options.InputMode != CallInputMode.PushToTalk ||
            options.DeviceId is not (null or "default") || options.Model is not { IsInstalled: true } model)
            throw new InvalidOperationException("Choose push to talk and install a local transcription model.");
        await WhisperModelManager.VerifyAsync(model, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_armed != null) throw new InvalidOperationException("The microphone is in use.");
            _armed = new(options, receive, cancellationToken);
        }
    }

    public async Task BeginPushToTalkAsync(CancellationToken cancellationToken)
    {
        Task<float[]> capture;
        Armed started;
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var active = _armed ?? throw new InvalidOperationException("Start microphone input first.");
            active.Lifetime.Token.ThrowIfCancellationRequested();
            if (active.Capture != null || active.Processing)
                throw new InvalidOperationException("Finish the current recording first.");
            var start = new ProcessStartInfo(Recorder)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            };
            // Keep the child on the same audio server even if that server
            // goes away. Never fall back from a private session to a system mic.
            if (!IsAvailable) throw new IOException("Audio session disconnected.");
            start.Environment["XDG_RUNTIME_DIR"] = Runtime;
            start.Environment["PIPEWIRE_RUNTIME_DIR"] = Runtime;
            foreach (var part in new[] { "--rate", "16000", "--channels", "1", "--format", "s16", "--media-role", "Communication", "-" })
                start.ArgumentList.Add(part);
            var child = Process.Start(start) ?? throw new IOException("Couldn’t start microphone capture.");
            active.Finish = CancellationTokenSource.CreateLinkedTokenSource(active.Lifetime.Token);
            active.Finish.CancelAfter(TimeSpan.FromSeconds(45));
            started = active;
            capture = active.Capture = CaptureAsync(child, active, active.Finish.Token);
        }
        // A missing PipeWire target can close the child immediately. Surface
        // that failure on Start and never display a recording that did not begin.
        await Task.WhenAny(capture, Task.Delay(240, cancellationToken)).ConfigureAwait(false);
        if (capture.IsCompleted && !capture.IsCompletedSuccessfully)
        {
            lock (_gate)
            {
                if (_armed == started && !started.Processing && started.Capture == capture)
                {
                    started.Capture = null;
                    started.Finish?.Dispose();
                    started.Finish = null;
                }
            }
            await capture.ConfigureAwait(false);
        }
    }

    private static async Task<float[]> CaptureAsync(Process child, Armed active, CancellationToken token)
    {
        using (child)
        {
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var samples = new float[Limit];
            var count = 0;
            try
            {
                var buffer = new byte[Rate / 5]; // 100 ms of signed 16-bit mono
                var carry = 0;
                while (!token.IsCancellationRequested && count < samples.Length)
                {
                    var received = await child.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(carry), token).ConfigureAwait(false);
                    if (received == 0) throw new IOException("The microphone stream ended.");
                    var length = received + carry;
                    var peak = 0d;
                    for (var i = 0; i + 1 < length && count < samples.Length; i += 2)
                    {
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i)) / 32768f;
                        samples[count++] = sample;
                        peak = Math.Max(peak, Math.Abs(sample));
                    }
                    carry = length % 2;
                    if (carry == 1) buffer[0] = buffer[length - 1];
                    if (count % 1600 < received / 2)
                        await active.Receive(new(SpeechInputEventKind.AudioLevel, AudioLevel: peak), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync().ConfigureAwait(false);
                await errors.ConfigureAwait(false);
            }
            active.Lifetime.Token.ThrowIfCancellationRequested();
            return samples[..count];
        }
    }

    public async Task EndPushToTalkAsync(CancellationToken cancellationToken)
    {
        Armed active;
        Task<float[]> capture;
        CancellationTokenSource finish;
        CancellationTokenSource operation;
        lock (_gate)
        {
            if (_armed is not { Capture: not null, Finish: not null, Processing: false } current) return;
            active = current;
            capture = current.Capture;
            finish = current.Finish;
            current.Processing = true;
            operation = CancellationTokenSource.CreateLinkedTokenSource(current.Lifetime.Token, cancellationToken);
        }
        using (operation)
        {
            var token = operation.Token;
            try
            {
                finish.Cancel();
                var samples = await capture.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                try
                {
                    var transcript = samples.Length < Rate / 5 ? "" :
                        await Task.Run(() => TranscribeAsync(active.Model, samples, token), token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(transcript))
                        await active.Receive(new(SpeechInputEventKind.SpeechEnded), token).ConfigureAwait(false);
                    else
                    {
                        await active.Receive(new(SpeechInputEventKind.SpeechStarted), token).ConfigureAwait(false);
                        await active.Receive(new(SpeechInputEventKind.FinalTranscript, transcript), token).ConfigureAwait(false);
                    }
                }
                finally { Array.Clear(samples); }
            }
            finally
            {
                lock (_gate)
                {
                    active.Processing = false;
                    active.Capture = null;
                    active.Finish = null;
                    finish.Dispose();
                    if (_armed != active) active.Dispose();
                }
            }
        }
    }

    private static async Task<string> TranscribeAsync(SpeechModelInfo model, float[] samples, CancellationToken token)
    {
        await WhisperModelManager.VerifyAsync(model, token).ConfigureAwait(false);
        using var factory = WhisperFactory.FromPath(model.LocalPath);
        using var recognizer = factory.CreateBuilder().WithLanguage("auto").Build();
        var text = new StringBuilder();
        await foreach (var segment in recognizer.ProcessAsync(samples, token).ConfigureAwait(false))
            if (!string.IsNullOrWhiteSpace(segment.Text)) text.Append(segment.Text);
        return text.ToString().Trim();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Armed? active;
        Task<float[]>? captured;
        lock (_gate)
        {
            active = _armed;
            if (active == null) return;
            _armed = null;
            active.Lifetime.Cancel();
            // A final transcript can itself cause EndAsync. Its original caller
            // owns and joins the recognition/turn task, never join it from itself.
            if (active.Processing) return;
            captured = active.Capture;
        }
        try
        {
            if (captured != null) Array.Clear(await captured.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (active.Lifetime.IsCancellationRequested) { }
        finally { active.Dispose(); }
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);
}

/// <summary>Submit plain text to the system voice through stdin only.
/// Cancelling a turn retires this client's process, not other readers.</summary>
public sealed class LinuxSpeechOutput : ISpeechOutputService, IAsyncDisposable
{
    private const string Speaker = "/usr/bin/spd-say";
    private readonly object _gate = new();
    private CancellationTokenSource? _speaking;
    public bool IsAvailable => OperatingSystem.IsLinux() && File.Exists(Speaker);
    public string? UnavailableReason => IsAvailable ? null : "Speech Dispatcher isn’t installed.";
    public IReadOnlyList<CallAudioDevice> Devices => IsAvailable ? [new("default", "System speakers", true)] : [];
    public IReadOnlyList<CallVoice> Voices => IsAvailable ?
        [new("default", "System voice", null, true), new("female1", "Voice 1"), new("male1", "Voice 2")] : [];

    public async Task SpeakAsync(string text, string? voiceName, string? outputDeviceId, CancellationToken cancellationToken)
    {
        if (!IsAvailable || outputDeviceId is not (null or "default")) throw new NotSupportedException(UnavailableReason);
        if (string.IsNullOrWhiteSpace(text)) return;
        var start = new ProcessStartInfo(Speaker)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("--wait");
        start.ArgumentList.Add("--pipe-mode");
        start.ArgumentList.Add("--application-name=9to1");
        if (voiceName is "female1" or "male1") start.ArgumentList.Add("--voice-type=" + voiceName);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_gate)
        {
            _speaking?.Cancel();
            _speaking = lifetime;
        }
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            using var child = Process.Start(start) ?? throw new IOException("The system voice could not start.");
            var output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var errors = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                var line = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Replace("!-!", "! - !", StringComparison.Ordinal);
                await child.StandardInput.WriteLineAsync(line.AsMemory(), lifetime.Token).ConfigureAwait(false);
                child.StandardInput.Close();
                await child.WaitForExitAsync(lifetime.Token).ConfigureAwait(false);
                if (child.ExitCode != 0) throw new IOException("The system voice is unavailable.");
            }
            finally
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(output, errors).ConfigureAwait(false);
            }
        }
        finally { lock (_gate) if (_speaking == lifetime) _speaking = null; }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate) _speaking?.Cancel();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);
}
