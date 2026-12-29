using System.ComponentModel;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using CakeOS.Cui.Runtime;

namespace Haven.Desktop.Views.Pages.Spaces;

/// <summary>The single authored close decision surface used by both original Space editors.</summary>
internal static class SpaceEditorCloseDecisionDocument
{
    internal static CuiDocument Load()
    {
        using var stream = typeof(SpaceEditorCloseDecisionDocument).Assembly.GetManifestResourceStream("Haven.Desktop.Spaces.SpaceDetailsDecision.cui")
            ?? throw new InvalidOperationException("The authored details decision is missing.");
        using var reader = new StreamReader(stream);
        return new CuiRichParser().Parse(reader.ReadToEnd(), "SpaceDetailsDecision.cui");
    }
}

/// <summary>Shared presentation and exact decision observations, not an operation or retirement
/// owner. The acquiring page retains this original host, its typed lease and command settlement,
/// and supplies its own gate, state reads and admitted decision dispatch.</summary>
internal sealed class SpaceEditorCloseDecision<TLease> where TLease : class
{
    internal SpaceEditorCloseDecision(object gate, Func<bool> isLive, Func<string> status,
        Func<bool> canSave, Func<bool> canDiscard,
        Func<SpaceEditorCloseDecision<TLease>, string, Task> dispatch)
        => Bindings = new(gate, isLive, status, canSave, canDiscard, dispatch, this);

    internal CuiSceneHost Host { get; } = new();
    internal DecisionBindings Bindings { get; }
    internal Task<CuiSceneAvailability>? Show;
    internal Task? Close;
    internal TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal List<Task> Commands { get; } = [];
    internal bool Done;
    internal bool Busy;
    internal TLease? Lease;

    internal sealed class DecisionBindings(object gate, Func<bool> isLive, Func<string> status,
        Func<bool> canSave, Func<bool> canDiscard,
        Func<SpaceEditorCloseDecision<TLease>, string, Task> dispatch, SpaceEditorCloseDecision<TLease> decision)
        : ICuiBindingContext, ICuiActionDispatcher, ICuiActionAvailability, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new(null));
        public bool TryGetValue(string path, out object? value)
        {
            lock (gate)
            {
                var available = isLive() && !decision.Done && !decision.Busy;
                value = path switch
                {
                    "decision.status" => status(),
                    "decision.canSave" => available && canSave(),
                    "decision.canDiscard" => available && canDiscard(),
                    "decision.canCancel" => available,
                    _ => null
                };
                return value is not null;
            }
        }
        public bool? IsActionAvailable(string command)
        {
            var path = command switch
            {
                "space-details.close.save" => "decision.canSave",
                "space-details.close.discard" => "decision.canDiscard",
                "space-details.close.cancel" => "decision.canCancel",
                _ => null
            };
            return path is not null && TryGetValue(path, out var value) ? value as bool? : null;
        }
        public ValueTask DispatchAsync(string command, object? parameter, CancellationToken cancellationToken = default)
        {
            if (IsActionAvailable(command) != true) throw new InvalidOperationException("This details decision action is unavailable.");
            return new(dispatch(decision, command));
        }
    }
}
