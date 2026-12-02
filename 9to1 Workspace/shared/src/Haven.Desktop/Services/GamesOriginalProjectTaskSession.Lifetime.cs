using Haven.Application;
using Haven.Core;

namespace Haven.Desktop.Services;

internal sealed partial class GamesOriginalProjectTaskSession
{
    [ThreadStatic] private static List<GamesOriginalProjectTaskSession>? _physical;
    private Task? _stop;
    private bool _stopReserved;

    internal static async Task PublishOriginalEventWithinAdmissionAsync(DesktopOriginalWorkLifetime.Original original,
        Func<CancellationToken, Task> authorize, Action publish)
    {
        Task? admission = null;
        // This is a callback of an already admitted live observer. Normal retirement
        // suppresses its publication; it does not manufacture a new failed source call.
        original.RunAcceptedPublicationCallback(() => admission = authorize(original.Token));
        if (admission is null) return;
        try { await original.AwaitAsync(admission); }
        catch (OperationCanceledException cause) when (admission.IsCanceled && original.Token.IsCancellationRequested
            && cause.CancellationToken == original.Token && !original.IsPublicationCurrent)
        {
            // AwaitAsync already qualified this exact canceled raw source against its
            // owner's retirement. Faulted Tasks, foreign cancellation and actor refusals
            // never enter this branch and remain in the original failure ledger.
            original.ClearCooperativeOwnerCancellation(); return;
        }
        original.RunAcceptedPublicationCallback(publish);
    }

    private async Task<IReadOnlyList<ProviderModelDescriptor>> ReadOriginalModelsAsync(
        DesktopOriginalWorkLifetime.Original original, CancellationToken token)
    {
        var source = _owners.Models as IOriginalModelCatalogueSource
            ?? throw new NotSupportedException("This native host has no original model-catalogue source. No compatibility or remote catalogue was substituted.");
        var gate = new object();
        var retained = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance);
        Task<IReadOnlyList<ProviderModelDescriptor>>? read = null;
        IReadOnlyList<ProviderModelDescriptor>? result = null;
        void Retain(Task actual) { ArgumentNullException.ThrowIfNull(actual); lock (gate) retained.Add(actual); }
        try
        {
            try
            {
                Scope(original, () => read = source.GetModelsWithinOriginalSourceAsync(
                    new ModelCataloguePolicy(AllowLocal: true, AllowRemote: false),
                    original.RunAcceptedSourceCallback, Retain, token));
            }
            catch (Exception cause) { original.Retain(cause); }
            if (read is null)
            {
                original.ThrowRetained(); throw new InvalidOperationException("The original model catalogue supplied no actual read task.");
            }
            Retain(read); lock (gate) joined.Add(read);
            result = await original.AwaitAsync(read);
        }
        finally
        {
            while (true)
            {
                Task[] pending;
                lock (gate) pending = retained.Where(actual => joined.Add(actual)).ToArray();
                if (pending.Length == 0) break;
                foreach (var actual in pending)
                    try { await original.AwaitAsync(actual); }
                    catch (Exception cause) { original.Retain(cause); }
            }
        }
        original.ThrowRetained();
        return result ?? throw new InvalidOperationException("The original model catalogue returned no observation.");
    }

    private void Scope(DesktopOriginalWorkLifetime.Original original, Action callback)
    {
        original.DemandPublication();
        (_physical ??= []).Add(this);
        try { callback(); }
        catch (OperationCanceledException cause)
        { throw new AggregateException("An original synchronous Games task source failed before returning its task.", cause); }
        finally { _physical.RemoveAt(_physical.Count - 1); }
        original.DemandPublication();
    }

    private async Task<T> Acquire<T>(DesktopOriginalWorkLifetime.Original original, Func<Task<T>> factory)
    {
        Task<T>? actual = null; Exception? prefix = null;
        try { Scope(original, () => actual = factory()); }
        catch (Exception cause) { prefix = cause; original.Retain(cause); }
        if (actual is null) { original.ThrowRetained(); throw new InvalidOperationException("The original Games task source returned no task."); }
        var result = await original.AwaitAsync(actual);
        if (prefix is not null) original.ThrowRetained();
        return result;
    }

    private async Task Acquire(DesktopOriginalWorkLifetime.Original original, Func<Task> factory)
    {
        Task? actual = null; Exception? prefix = null;
        try { Scope(original, () => actual = factory()); }
        catch (Exception cause) { prefix = cause; original.Retain(cause); }
        if (actual is null) { original.ThrowRetained(); throw new InvalidOperationException("The original Games task source returned no task."); }
        await original.AwaitAsync(actual);
        if (prefix is not null) original.ThrowRetained();
    }

    public Task StopAsync(CancellationToken token)
    {
        Submission current;
        lock (_gate)
        {
            if (_stop is { IsCompleted: false }) return _stop;
            if (_stopReserved) throw new InvalidOperationException("The original task Stop is already being admitted.");
            current = _current ?? throw new InvalidOperationException("No original project task has been submitted.");
            if (current.Observer?.CurrentAcknowledgedContext is null)
                throw new InvalidOperationException("Wait for the original Task acknowledgement before using its Stop action.");
            _stopReserved = true;
        }
        try { return _work.RunAsync(async original =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, original.Token);
            await Acquire(original, () => _authorize(linked.Token)); _owners.DemandSame();
            lock (_gate)
                if (!ReferenceEquals(_current, current)) throw new InvalidOperationException("The selected original task changed before Stop.");
            var observer = current.Observer ?? throw new InvalidOperationException("The original task observer is unavailable.");
            var result = await original.AwaitAsync(observer.AcquireActualStop(linked.Token));
            Update(state => state with { Message = result.RequiresInspection
                ? "The original task Stop requires inspection. Open its retained outcome in Tasks."
                : "The original task owner recorded Stop. Its actual final events and result remain in Tasks." });
        }, actual =>
        {
            lock (_gate) { _stop = actual; _stopReserved = false; }
            current.Observer!.CaptureActualStopDriver(actual);
        }); }
        catch { lock (_gate) _stopReserved = false; throw; }
    }

    private async Task DetachObserversAsync()
    {
        Submission[] submissions; lock (_gate) submissions = _submissions.ToArray();
        var failures = new List<Exception>(); var closes = new List<Task>();
        foreach (var submission in submissions)
            if (submission.Observer is { } observer)
            {
                try { observer.RequestRetirement(); } catch (Exception cause) { failures.Add(cause); }
                try { closes.Add(observer.CloseAndDrainAsync()); } catch (Exception cause) { failures.Add(cause); }
            }
        foreach (var actual in closes)
            try { await actual; }
            catch (Exception cause) { failures.AddRange(actual.Exception?.InnerExceptions ?? new[] { cause }.AsEnumerable()); }
        if (failures.Count != 0) throw new AggregateException("Original Games task observers did not all detach cleanly.", failures);
        // No global Chat, Home, developer, model, journal or task owner is retired here.
        // The work lifetime also joins the real preparation/submission/Stop drivers and
        // their finally blocks, including any observer acquired after this snapshot.
    }

    public void RequestRetirement() => _work.RequestRetirement();

    public Task CloseAndDrainAsync()
    {
        if (_physical?.Any(owner => ReferenceEquals(owner, this)) == true)
            throw new InvalidOperationException("An original Games task callback must return before joining its route retirement.");
        _work.DemandExternalClose();
        Submission[] submissions; lock (_gate) submissions = _submissions.ToArray();
        foreach (var submission in submissions) submission.Observer?.DemandExternalClose();
        return _work.CloseAndDrainAsync();
    }
}
