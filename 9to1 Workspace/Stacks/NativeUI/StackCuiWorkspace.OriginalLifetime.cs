namespace HavenOS.Apps.Stacks.NativeUI;

public sealed partial class StackCuiWorkspace
{
    private readonly object _originalGate = new();
    private readonly Dictionary<Task, Task<bool>> _originalSources = new(ReferenceEqualityComparer.Instance);
    private Task? _originalCommand, _originalClose;
    private bool _readingHistory;
    private FileTarget? _historySelection;
    private bool CanSelectDuringHistory => _busy && _readingHistory && _registeredProjectId.HasValue &&
        _initialized && !_failed && !IsRetiring && !HasDraft;
    public Task? OriginalCommand { get { lock (_originalGate) return _originalCommand; } }
    public Task? OriginalClose { get { lock (_originalGate) return _originalClose; } }
    private const int MaximumOriginalSources = 128;
    private sealed class Invocation(StackCuiWorkspace owner, Invocation? parent)
    { internal StackCuiWorkspace Owner { get; } = owner; internal Invocation? Parent { get; } = parent; internal bool Active = true; }
    private static readonly AsyncLocal<Invocation?> Logical = new();
    [ThreadStatic] private static Invocation? Physical;
    private sealed class Scope(Invocation invocation, Invocation? prior, bool physical) : IDisposable
    {
        public void Dispose() { invocation.Active = false; if (physical) Physical = prior; else Logical.Value = prior; }
    }
    private IDisposable EnterDriver()
    { var prior = Logical.Value; var current = new Invocation(this, prior); Logical.Value = current; return new Scope(current, prior, false); }
    private IDisposable EnterPhysical()
    { var prior = Physical; var current = new Invocation(this, prior); Physical = current; return new Scope(current, prior, true); }
    private void DemandExternalJoin()
    {
        for (var current = Logical.Value; current is not null; current = current.Parent)
            if (current.Active && ReferenceEquals(current.Owner, this)) throw new InvalidOperationException("A Stacks operation cannot join its own owner close.");
        for (var current = Physical; current is not null; current = current.Parent)
            if (current.Active && ReferenceEquals(current.Owner, this)) throw new InvalidOperationException("A Stacks callback cannot join its own owner close.");
    }
    private void CheckSourceCapacity()
    {
        foreach (var pair in _originalSources.Where(p => p.Value.IsCompletedSuccessfully && p.Value.Result).ToArray()) _originalSources.Remove(pair.Key);
        if (_originalSources.Count >= MaximumOriginalSources) throw new InvalidOperationException("Retained Stacks operations require recovery before further work.");
    }
    private void RetainOriginal(Task original)
    {
        lock (_originalGate)
        {
            if (_originalSources.ContainsKey(original)) return;
            CheckSourceCapacity();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _originalSources.Add(original, ObserveOriginalAsync(original, gate.Task)); gate.SetResult();
        }
    }
    private static async Task<bool> ObserveOriginalAsync(Task original, Task gate)
    { await gate.ConfigureAwait(false); try { await original.ConfigureAwait(false); return true; } catch (Exception) { return false; } }
    private Task<T> SourceAsync<T>(Func<Task<T>> acquire)
    {
        lock (_originalGate) CheckSourceCapacity();
        using var physical = EnterPhysical();
        var original = acquire() ?? throw new InvalidOperationException("Stacks did not return its actual operation.");
        RetainOriginal(original); return original;
    }
    private Task SourceAsync(Func<Task> acquire)
    {
        lock (_originalGate) CheckSourceCapacity();
        using var physical = EnterPhysical();
        var original = acquire() ?? throw new InvalidOperationException("Stacks did not return its actual operation.");
        RetainOriginal(original); return original;
    }
    private Task AdmitOriginalCommand(string command, object? parameter, CancellationToken token)
    {
        lock (_originalGate)
        {
            // A read-only history toggle keeps the same snapshot and row identities.
            // Fold the latest exact selection into that read, never into a refresh,
            // domain switch, edit or any other operation that can replace the source.
            if (command == "9to1.Stacks.SelectFile" && CanSelectDuringHistory &&
                _originalCommand is { IsCompleted: false } reading)
            {
                token.ThrowIfCancellationRequested();
                _historySelection = DemandRow<FileTarget>(parameter);
                return reading;
            }
            // An input dispatched in the frame before the workspace visibly
            // locks has acquired no access or operation. Keep the original in
            // charge and never replay a click against a refreshed selection.
            if (_busy && _initialized && !_failed && !IsRetiring && command is
                ("9to1.Stacks.SelectFile" or "9to1.Stacks.SelectDomain" or "9to1.Stacks.OpenProject" or
                 "9to1.Stacks.History" or "9to1.Stacks.FilterChanges" or "9to1.Stacks.FilterDiff" or
                 "9to1.Stacks.Refresh" or "9to1.Stacks.Back" or "9to1.Stacks.Forward"))
                return Task.CompletedTask;
            if (IsActionAvailable(command) != true) return Task.FromException(new InvalidOperationException("This Stacks action is currently unavailable."));
            if (command == "9to1.Stacks.OpenProject") _ = DemandRow<ProjectTarget>(parameter);
            else if (command == "9to1.Stacks.SelectDomain") _ = DemandRow<DomainTarget>(parameter);
            else if (command == "9to1.Stacks.SelectFile") _ = DemandRow<FileTarget>(parameter);
            else if (command == "9to1.Stacks.ConflictShow") _ = DemandRow<ConflictProposalTarget>(parameter);
            else if (command is "9to1.Stacks.ConflictReject" or "9to1.Stacks.ConflictAccept" or "9to1.Stacks.ConflictMerge")
                _ = DemandActiveConflictReview(parameter);
            else if (parameter is not null) return Task.FromException(new InvalidOperationException("This Stacks action does not accept a row target."));
            CheckSourceCapacity();
            if (command == "9to1.Stacks.OpenInBuild")
                parameter = CaptureSelectedBorrowedSourceAsync(token);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _readingHistory = _registeredProjectId.HasValue && command == "9to1.Stacks.History";
            _busy = true;
            var original = _originalCommand = RunPublishedCommandAsync(gate.Task, command, parameter, token);
            RetainOriginal(original); gate.SetResult(); return original;
        }
    }
    private async Task RunPublishedCommandAsync(Task gate, string command, object? parameter, CancellationToken token)
    {
        using var invocation = EnterDriver(); await gate;
        var failures = new List<Exception>();
        using var linked = _borrowedAuthority.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(token, _borrowedAuthority) : null;
        var effectiveToken = linked?.Token ?? token;
        try
        {
            Changed();
            effectiveToken.ThrowIfCancellationRequested();
            if (_demandBorrowedAuthority is { } demand)
                await SourceAsync(() => demand(effectiveToken));
            effectiveToken.ThrowIfCancellationRequested();
            await RunCommandAsync(command, parameter, effectiveToken);
            if (_demandBorrowedAuthority is { } revalidate)
                await SourceAsync(() => revalidate(effectiveToken));
            if (CanSelectDuringHistory && _historySelection is { } row)
            {
                effectiveToken.ThrowIfCancellationRequested();
                _readingHistory = false;
                SelectFile(DemandRow<FileTarget>(row).Path);
                PublishRows();
                if (_demandBorrowedAuthority is { } confirm)
                    await SourceAsync(() => confirm(effectiveToken));
            }
        }
        catch (Exception failure) { _failed = true; failures.Add(failure); _status = failure.Message; }
        finally
        {
            _readingHistory = false;
            _historySelection = null;
            _busy = false;
            try { Changed(); } catch (Exception failure) { _failed = true; failures.Add(failure); }
        }
        if (failures.Count == 1) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Stacks retains operation and presentation failures.", failures);
    }
    public Task CloseOriginalAsync()
    {
        DemandExternalJoin();
        lock (_originalGate)
        {
            if (_originalClose is not null) return _originalClose;
            if (HasDraft && !_failed) throw new InvalidOperationException("Apply or discard pending text before closing this Stacks workspace.");
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _retiring = true; _originalClose = ClosePublishedAsync(gate.Task); gate.SetResult(); return _originalClose;
        }
    }
    private async Task ClosePublishedAsync(Task gate)
    {
        using var invocation = EnterDriver(); await gate.ConfigureAwait(false);
        var joined = new HashSet<Task>(ReferenceEqualityComparer.Instance); var failures = new List<Exception>();
        while (true)
        {
            Task[] originals;
            lock (_originalGate) originals = _originalSources.Keys.Append(OriginalInitialization)
                .Concat(_originalCommand is null ? [] : new[] { _originalCommand }).Where(t => !joined.Contains(t)).ToArray();
            if (originals.Length == 0) break;
            foreach (var original in originals)
            {
                joined.Add(original);
                try { await original.ConfigureAwait(false); }
                catch (Exception failure) { failures.Add(original.Exception ?? failure); }
            }
        }
        Task<bool>[] observations; lock (_originalGate) observations = _originalSources.Values.ToArray();
        foreach (var observation in observations)
            try { await observation.ConfigureAwait(false); } catch (Exception failure) { failures.Add(observation.Exception ?? failure); }
        if (failures.Count != 0) throw new AggregateException("Stacks retains its original failed operations.", failures);
        // Engines, Home grants and stores are borrowed. Their actual provider owner closes them separately.
    }
    public ValueTask DisposeAsync() => new(CloseOriginalAsync());
}
