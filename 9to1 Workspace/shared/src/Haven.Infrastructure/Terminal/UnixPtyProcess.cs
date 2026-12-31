using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Haven.Infrastructure.Terminal;

/// <summary>
/// Unix adapter backed by forkpty(3). Windows support intentionally belongs in a separate ConPTY
/// adapter; this class never substitutes redirected pipes for a PTY.
/// </summary>
public sealed class UnixPtyProcessFactory : IPtyProcessFactory
{
    public bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    public string AdapterName => "Unix forkpty";
    public string? UnavailableReason => IsSupported
        ? null
        : "Interactive PTY sessions require the Unix forkpty adapter. Windows requires a separate ConPTY adapter.";

    public Task<IPtyProcess> StartAsync(PtyProcessStartOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported) throw new PlatformNotSupportedException(UnavailableReason);
        Validate(options);
        return Task.FromResult<IPtyProcess>(UnixPtyProcess.Start(options));
    }

    internal static void Validate(PtyProcessStartOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(options.FileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.WorkingDirectory);
        if (!Path.IsPathRooted(options.FileName) || !File.Exists(options.FileName))
            throw new FileNotFoundException("The PTY executable must be an existing absolute path.", options.FileName);
        if (!Path.IsPathRooted(options.WorkingDirectory))
            throw new ArgumentException("The PTY working directory must be absolute.", nameof(options));
        if (!Directory.Exists(options.WorkingDirectory)) throw new DirectoryNotFoundException(options.WorkingDirectory);
        if (options.Arguments.Any(static value => value is null))
            throw new ArgumentException("PTY arguments cannot contain null values.", nameof(options));
    }
}

/// <summary>The desktop adapter requires the packaged native bridge. Never fall back
/// to managed execution in a forked multithreaded Linux process.</summary>
public sealed class DesktopLinuxPtyFactory : IPtyProcessFactory
{
    [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
    private static extern uint EffectiveUser();
    [DllImport("libc", EntryPoint = "getuid", ExactSpelling = true)]
    private static extern uint RealUser();

    public bool IsSupported
    {
        get
        {
            if (!OperatingSystem.IsLinux()) return false;
            var user = EffectiveUser();
            return user != 0 && user == RealUser() &&
                File.Exists(Path.Combine(AppContext.BaseDirectory, "libnine_terminal.so"));
        }
    }
    public string AdapterName => "Linux PTY";
    public string? UnavailableReason => IsSupported ? null : "Interactive Terminal is unavailable on this device.";

    public Task<IPtyProcess> StartAsync(PtyProcessStartOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported) throw new PlatformNotSupportedException(UnavailableReason);
        UnixPtyProcessFactory.Validate(options);
        return Task.FromResult<IPtyProcess>(UnixPtyProcess.Start(options, packagedLinux: true));
    }
}

internal sealed class UnixPtyProcess : IPtyProcess
{
    private const int SigInt = 2;
    private const int SigTerm = 15;
    private const int SigKill = 9;
    private readonly object _sync = new();
    private readonly SafeFileHandle _master;
    private readonly PtyOutputBuffer _output = new();
    private readonly CancellationTokenSource _readCancellation = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly TaskCompletionSource<PtyProcessExit> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _readTask;
    private readonly Task _waitTask;
    private PtySize _size;
    private PtyProcessState _state = PtyProcessState.Running;
    private int _disposed;

    private UnixPtyProcess(int processId, int masterFd, PtySize size)
    {
        ProcessId = processId;
        _size = size;
        _master = new SafeFileHandle((IntPtr)masterFd, ownsHandle: true);
        _readTask = Task.Run(ReadOutputAsync);
        _waitTask = Task.Run(WaitForChild);
    }

    public int ProcessId { get; }
    public PtySize Size { get { lock (_sync) return _size; } }
    public PtyProcessState State { get { lock (_sync) return _state; } }
    public event EventHandler<PtyOutputChunk>? OutputReceived
    {
        add => _output.OutputReceived += value;
        remove => _output.OutputReceived -= value;
    }
    public event EventHandler<PtyProcessStateChange>? StateChanged;

    internal static UnixPtyProcess Start(PtyProcessStartOptions options, bool packagedLinux = false)
    {
        var allocations = new List<IntPtr>();
        try
        {
            var executable = AllocateUtf8(options.FileName, allocations);
            var workingDirectory = AllocateUtf8(options.WorkingDirectory, allocations);
            var argumentPointers = new IntPtr[options.Arguments.Count + 2];
            argumentPointers[0] = executable;
            for (var index = 0; index < options.Arguments.Count; index++)
                argumentPointers[index + 1] = AllocateUtf8(options.Arguments[index], allocations);
            var argv = Marshal.AllocHGlobal(IntPtr.Size * argumentPointers.Length);
            allocations.Add(argv);
            Marshal.Copy(argumentPointers, 0, argv, argumentPointers.Length);

            var window = new NativeWindowSize(options.InitialSize.Rows, options.InitialSize.Columns, 0, 0);
            int master;
            int pid;
            if (packagedLinux)
            {
                var env = new List<string>
                {
                    "HOME=" + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "USER=" + Environment.UserName, "TERM=xterm-256color", "COLORTERM=truecolor",
                    "PATH=/usr/local/bin:/usr/bin:/bin", "LANG=C.UTF-8", "SHELL=" + options.FileName
                };
                // Retain explicit software-only restrictions without copying
                // unrelated process secrets, GPU identities or display access.
                foreach (var (key, value) in new[] { ("CUDA_VISIBLE_DEVICES", "-1"),
                    ("NVIDIA_VISIBLE_DEVICES", "none"), ("LIBGL_ALWAYS_SOFTWARE", "1"), ("VK_DRIVER_FILES", "/dev/null") })
                    if (Environment.GetEnvironmentVariable(key) == value) env.Add(key + "=" + value);
                var environment = env.Select(item => AllocateUtf8(item, allocations)).Append(IntPtr.Zero).ToArray();
                pid = UnixNative.Spawn(out master, ref window, workingDirectory, executable, argv, environment);
            }
            else pid = UnixNative.ForkPty(out master, ref window);
            if (pid == 0)
            {
                if (UnixNative.Chdir(workingDirectory) != 0) UnixNative.Exit(126);
                UnixNative.ExecVp(executable, argv);
                UnixNative.Exit(127);
            }
            if (pid < 0) throw new IOException("forkpty failed.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
            var flags = UnixNative.Fcntl(master, 3, 0);
            if (flags < 0 || UnixNative.Fcntl(master, 4, flags | (OperatingSystem.IsMacOS() ? 4 : 2048)) < 0 ||
                UnixNative.Fcntl(master, 2, 1) < 0)
            {
                using var failed = new SafeFileHandle(master, ownsHandle: true);
                UnixNative.Kill(pid, SigKill);
                UnixNative.WaitPid(pid, out _, 0);
                throw new IOException("Could not configure the terminal stream.");
            }
            return new UnixPtyProcess(pid, master, options.InitialSize);
        }
        finally
        {
            foreach (var pointer in allocations) Marshal.FreeHGlobal(pointer);
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        if (bytes.IsEmpty) return;
        ThrowIfNotRunning();
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfNotRunning();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _readCancellation.Token);
            while (!bytes.IsEmpty)
            {
                stop.Token.ThrowIfCancellationRequested();
                var part = bytes[..Math.Min(1024, bytes.Length)].ToArray();
                var count = UnixNative.Write(_master, part, (nuint)part.Length);
                if (count < 0 && Retry()) { await Task.Delay(5, stop.Token).ConfigureAwait(false); continue; }
                if (count <= 0) throw new IOException("The shell stopped accepting input.");
                bytes = bytes[(int)count..];
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public ValueTask ResizeAsync(PtySize size, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfNotRunning();
        var window = new NativeWindowSize(size.Rows, size.Columns, 0, 0);
        var request = OperatingSystem.IsMacOS() ? 0x80087467UL : 0x5414UL;
        if (UnixNative.Ioctl(_master, request, ref window) != 0)
            throw new IOException("The PTY could not be resized.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        lock (_sync) _size = size;
        return ValueTask.CompletedTask;
    }

    public ValueTask SignalAsync(PtySignal signal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfNotRunning();
        var nativeSignal = signal switch
        {
            PtySignal.Interrupt => SigInt,
            PtySignal.Terminate => SigTerm,
            PtySignal.Kill => SigKill,
            _ => throw new ArgumentOutOfRangeException(nameof(signal))
        };
        SignalProcessGroup(nativeSignal);
        return ValueTask.CompletedTask;
    }

    public Task<PtyProcessExit> WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _exit.Task.WaitAsync(cancellationToken);

    private async Task ReadOutputAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!_readCancellation.IsCancellationRequested)
            {
                var count = (int)UnixNative.Read(_master, buffer, (nuint)buffer.Length);
                if (count < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == 5) break; // Linux returns EIO when the last slave closes.
                    if (!Retry()) throw new IOException("The terminal stream disconnected.");
                    await Task.Delay(12, _readCancellation.Token).ConfigureAwait(false);
                    continue;
                }
                if (count == 0) break;
                _output.Publish(this, new(buffer.AsSpan(0, count).ToArray()));
            }
        }
        catch (OperationCanceledException) when (_readCancellation.IsCancellationRequested) { }
        catch (IOException) when (_exit.Task.IsCompleted || Volatile.Read(ref _disposed) != 0) { }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0) { }
        catch (Exception ex)
        {
            SetState(PtyProcessState.Faulted, ex.Message);
        }
    }

    private void WaitForChild()
    {
        int result, status;
        do result = UnixNative.WaitPid(ProcessId, out status, 0);
        while (result < 0 && Marshal.GetLastPInvokeError() == 4);
        PtyProcessExit exit;
        if (result < 0)
        {
            exit = new(null, null, DateTimeOffset.UtcNow);
            SetState(PtyProcessState.Faulted, "waitpid failed.");
        }
        else
        {
            var signal = status & 0x7f;
            exit = signal == 0
                ? new((status >> 8) & 0xff, null, DateTimeOffset.UtcNow)
                : new(null, signal, DateTimeOffset.UtcNow);
            SetState(PtyProcessState.Exited);
        }
        _exit.TrySetResult(exit);
    }

    private void SignalProcessGroup(int signal)
    {
        if (UnixNative.Kill(-ProcessId, signal) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != 3) // ESRCH: the child exited between the state check and signal.
                throw new IOException("The PTY process group could not be signalled.", new System.ComponentModel.Win32Exception(error));
        }
    }

    private void ThrowIfNotRunning()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (State != PtyProcessState.Running) throw new InvalidOperationException("The PTY process is not running.");
    }

    private static bool Retry() => Marshal.GetLastPInvokeError() is 4 or 11 or 35;

    private void SetState(PtyProcessState state, string? detail = null)
    {
        lock (_sync)
        {
            if (_state == PtyProcessState.Disposed) return;
            _state = state;
        }
        var handlers = StateChanged;
        if (handlers is null) return;
        foreach (EventHandler<PtyProcessStateChange> handler in handlers.GetInvocationList())
        {
            try { handler(this, new(state, detail)); }
            catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (!_exit.Task.IsCompleted)
        {
            try { SignalProcessGroup(SigTerm); } catch (IOException) { }
            if (await Task.WhenAny(_exit.Task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) != _exit.Task)
            {
                try { SignalProcessGroup(SigKill); } catch (IOException) { }
                await Task.WhenAny(_exit.Task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            }
        }
        _readCancellation.Cancel();
        _master.Dispose();
        try { await _readTask.ConfigureAwait(false); } catch { }
        try { await _waitTask.ConfigureAwait(false); } catch { }
        lock (_sync) _state = PtyProcessState.Disposed;
        _readCancellation.Dispose();
        // Concurrent cancelled writers may still be unwinding their gate.
        StateChanged?.Invoke(this, new(PtyProcessState.Disposed));
    }

    private static IntPtr AllocateUtf8(string value, ICollection<IntPtr> allocations)
    {
        var pointer = Marshal.StringToHGlobalAnsi(value);
        allocations.Add(pointer);
        return pointer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowSize(ushort rows, ushort columns, ushort width, ushort height)
    {
        public ushort Rows = rows;
        public ushort Columns = columns;
        public ushort PixelWidth = width;
        public ushort PixelHeight = height;
    }

    private static class UnixNative
    {
        [DllImport("nine_terminal", EntryPoint = "nine_spawn", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
        public static extern int Spawn(out int master, ref NativeWindowSize window, IntPtr directory, IntPtr executable, IntPtr argv, IntPtr[] env);

        [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
        public static extern int Fcntl(int fd, int command, int value);

        [DllImport("libc", EntryPoint = "read", SetLastError = true)]
        public static extern nint Read(SafeFileHandle file, [Out] byte[] bytes, nuint count);

        [DllImport("libc", EntryPoint = "write", SetLastError = true)]
        public static extern nint Write(SafeFileHandle file, byte[] bytes, nuint count);

        private delegate int ForkPtyDelegate(out int master, IntPtr name, IntPtr termios, ref NativeWindowSize window);
        private static readonly ForkPtyDelegate ForkPtyImplementation = LoadForkPty();

        public static int ForkPty(out int master, ref NativeWindowSize window) =>
            ForkPtyImplementation(out master, IntPtr.Zero, IntPtr.Zero, ref window);

        [DllImport("libc", EntryPoint = "chdir", SetLastError = true)]
        public static extern int Chdir(IntPtr path);

        [DllImport("libc", EntryPoint = "execvp", SetLastError = true)]
        public static extern int ExecVp(IntPtr file, IntPtr argv);

        [DllImport("libc", EntryPoint = "_exit")]
        public static extern void Exit(int status);

        [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
        public static extern int Ioctl(SafeFileHandle file, ulong request, ref NativeWindowSize window);

        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        public static extern int Kill(int processId, int signal);

        [DllImport("libc", EntryPoint = "waitpid", SetLastError = true)]
        public static extern int WaitPid(int processId, out int status, int options);

        private static ForkPtyDelegate LoadForkPty()
        {
            string[] libraries = OperatingSystem.IsMacOS()
                ? ["libutil.dylib", "/usr/lib/libutil.dylib", "libc"]
                : ["libutil.so.1", "libutil.so", "libc.so.6"];
            foreach (var library in libraries)
            {
                if (!NativeLibrary.TryLoad(library, out var handle)) continue;
                if (NativeLibrary.TryGetExport(handle, "forkpty", out var symbol))
                    return Marshal.GetDelegateForFunctionPointer<ForkPtyDelegate>(symbol);
                NativeLibrary.Free(handle);
            }
            throw new PlatformNotSupportedException("forkpty(3) was not found in the Unix runtime libraries.");
        }
    }
}
