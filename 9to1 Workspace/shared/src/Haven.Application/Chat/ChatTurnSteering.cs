using Haven.Core;

namespace Haven.Application;

/// <summary>One live response, one pending user instruction. This object never
/// authorises an action. The original tool loop retains its model and checks.</summary>
public sealed class ChatTurnSteering
{
    private readonly object _gate = new();
    private readonly CancellationToken _lifetime;
    private readonly List<string> _received = [];
    private Pending? _incoming;
    private Pending? _inFlight;
    private bool _closed;

    internal sealed record Pending(Guid Receipt, string Text);

    internal ChatTurnSteering(Guid conversation, Guid branch, Guid input, Guid reply, Guid operation,
        ModelProviderIdentity identity, CancellationToken lifetime)
    {
        Conversation = conversation;
        Branch = branch;
        Input = input;
        Reply = reply;
        Operation = operation;
        Identity = identity;
        _lifetime = lifetime;
    }

    public Guid Conversation { get; }
    public Guid Branch { get; }
    public Guid Input { get; }
    public Guid Reply { get; }
    public Guid Operation { get; }
    internal ModelProviderIdentity Identity { get; }

    public bool Available
    {
        get { lock (_gate) return !_closed && !_lifetime.IsCancellationRequested && _received.Count < 8; }
    }

    public bool CanAccept
    {
        get { lock (_gate) return Available && _incoming is null && _inFlight is null; }
    }

    public Guid? Offer(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096 || text.Contains('\0')) return null;
        lock (_gate)
        {
            if (!CanAccept) return null;
            _incoming = new(Guid.NewGuid(), text);
            return _incoming.Receipt;
        }
    }

    internal bool IsWaiting { get { lock (_gate) return Available && _incoming is not null; } }

    // Only the original producer takes the instruction and only between
    // complete assistant/tool groups. Never split a pending question and answer.
    internal Pending? Take()
    {
        lock (_gate)
        {
            if (!Available || _incoming is null || _inFlight is not null) return null;
            _inFlight = _incoming;
            _incoming = null;
            return _inFlight;
        }
    }

    internal Guid Acknowledge(Pending exact, ProviderModelDescriptor? actual)
    {
        lock (_gate)
        {
            _lifetime.ThrowIfCancellationRequested();
            if (_closed || !ReferenceEquals(_inFlight, exact) || actual is null ||
                Identity != new ModelProviderIdentity(actual.ProviderId, actual.Name, actual.IsLocal))
                throw new InvalidOperationException("The steering response did not come from the original model.");
            _received.Add(exact.Text);
            _inFlight = null;
            return exact.Receipt;
        }
    }

    internal string[] Received() { lock (_gate) return _received.ToArray(); }
    internal void Close() { lock (_gate) { _closed = true; _incoming = _inFlight = null; } }
}
