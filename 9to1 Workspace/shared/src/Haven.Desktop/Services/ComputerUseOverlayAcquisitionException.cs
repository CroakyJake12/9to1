namespace Haven.Desktop.Services;

// Failed construction does not make an already returned native product disappear.
// Its initiating host must retain/join this exact cleanup original before borrowed services retire.
internal sealed class ComputerUseOverlayAcquisitionException(Exception original, Task originalRetirement)
    : Exception("The actual Computer Use overlay acquisition failed; its partial-product cleanup remains owned.", original)
{
    internal Task OriginalRetirement { get; } = originalRetirement;
}
