namespace Haven.Infrastructure;

/// <summary>Reset only on a completed frame. Cancel the actual read and join it
/// before releasing the socket so Stop cannot leave a live reader behind.</summary>
public static class ProviderStreamDeadline
{
    public static readonly TimeSpan Idle = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan Response = TimeSpan.FromMinutes(3);

    public static async ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken token)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(Idle);
        try { return await reader.ReadLineAsync(timer.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            throw;
        }
        catch (OperationCanceledException error) when (timer.IsCancellationRequested)
        {
            throw new TimeoutException("The model stopped sending data for 90 seconds.", error);
        }
    }
}
