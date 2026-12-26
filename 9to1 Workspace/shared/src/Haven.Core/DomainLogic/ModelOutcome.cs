namespace Haven.Core;

/// <summary>Presentation choices for the next operation. They do not
/// change the provider's capabilities or grant permission to use tools.</summary>
public enum ModelOutcome
{
    QuickResponse = 0,
    CarefulResponse = 1,
    ThoroughResponse = 2,
    QuickTask = 3,
    ComplexTask = 4,
    DifficultTask = 5,
    AutonomousWork = 6
}

public static class ModelOutcomeScale
{
    public const ModelOutcome Initial = ModelOutcome.CarefulResponse;

    public static string Label(this ModelOutcome outcome) => outcome switch
    {
        ModelOutcome.QuickResponse => "Quick Response",
        ModelOutcome.CarefulResponse => "Careful Response",
        ModelOutcome.ThoroughResponse => "Thorough Response",
        ModelOutcome.QuickTask => "Quick Task",
        ModelOutcome.ComplexTask => "Complex Task",
        ModelOutcome.DifficultTask => "Difficult Task",
        ModelOutcome.AutonomousWork => "Autonomous Work",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    public static string Mark(this ModelOutcome outcome) =>
        outcome == ModelOutcome.AutonomousWork ? "∞" : $"{outcome.RequestedPercent()}%";

    public static bool StartsTask(this ModelOutcome outcome) => outcome is ModelOutcome.QuickTask or
        ModelOutcome.ComplexTask or ModelOutcome.DifficultTask or ModelOutcome.AutonomousWork;

    // Infinity applies to the objective, never to the amount of compute.
    public static int RequestedPercent(this ModelOutcome outcome) => outcome switch
    {
        ModelOutcome.AutonomousWork => 100,
        _ when Enum.IsDefined(outcome) => (int)outcome * 20,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    public static int? AdvertisedOrdinal(this ModelOutcome outcome, int count) =>
        ReasoningScale.TryMapRequestedToEffectiveOrdinal(outcome.RequestedPercent(), count, out var ordinal)
            ? ordinal : null;

    // Optional, read-only passes after the initial answer. They never issue
    // actions, repeat tool calls, or stand in for the continuing goal loop.
    public static int SoftwareReviewPasses(this ModelOutcome outcome) => outcome switch
    {
        ModelOutcome.CarefulResponse or ModelOutcome.ComplexTask => 1,
        ModelOutcome.ThoroughResponse or ModelOutcome.DifficultTask => 2,
        _ => 0
    };

    public static bool TryReadStop(double position, out ModelOutcome outcome)
    {
        outcome = Initial;
        if (!double.IsFinite(position) || position < 0 || position > 6) return false;
        outcome = (ModelOutcome)(int)Math.Round(position, MidpointRounding.AwayFromZero);
        return true;
    }
}
