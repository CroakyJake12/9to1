using System.Runtime.InteropServices;

namespace HavenOS.Apps.Dev.Host;

internal static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        using var shutdown = new CancellationTokenSource();
        ConsoleCancelEventHandler interrupt = (_, context) => { context.Cancel = true; shutdown.Cancel(); };
        Console.CancelKeyPress += interrupt;
        using var termination = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
            ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; shutdown.Cancel(); })
            : null;
        try { return await HostApplication.ExecuteAsync(arguments, Console.Out, Console.Error, shutdown.Token).ConfigureAwait(false); }
        finally { Console.CancelKeyPress -= interrupt; }
    }
}
