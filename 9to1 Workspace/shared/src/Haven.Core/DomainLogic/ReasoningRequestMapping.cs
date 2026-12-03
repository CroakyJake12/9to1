namespace Haven.Core;

/// <summary>
/// The state of one requested-effort mapping for a model's genuinely advertised reasoning levels.
/// </summary>
public enum ReasoningRequestState
{
    /// <summary>The model advertises no usable reasoning scale, so nothing can be applied.</summary>
    Unavailable,
    /// <summary>The model has a real off level and the request is zero.</summary>
    Off,
    /// <summary>The model has exactly one supported level; the request cannot vary.</summary>
    Fixed,
    /// <summary>The request was mapped to one of the model's supported levels.</summary>
    Mapped
}

/// <summary>
/// The V7 requested reasoning scale mapped onto a model's actual advertised provider levels.
///
/// The requested scale runs from 0 to 100 in steps of 10 (<see cref="RequestedStep"/>) and is shown
/// as a Quick-to-Deep slider. The effective value is one of the model's supported advertised levels,
/// never a fabricated provider level and never a claim of measured compute. Zero chooses the lowest
/// supported level unless the provider really has an off level; a single supported level is fixed;
/// a model with no advertised levels is unavailable with an explanation. The mapping is a pure
/// function of the requested percentage and the model's advertised level IDs, so a model change can
/// revalidate it while the caller retains the requested percentage where it is still meaningful.
/// </summary>
public sealed record ReasoningRequestMapping(
    int RequestedPercentage,
    ReasoningRequestState State,
    int? EffectiveOrdinal,
    string? EffectiveLevelId,
    int? EffectivePercentage,
    string Explanation)
{
    public const int RequestedStep = 10;
    public const int RequestedMinimum = 0;
    public const int RequestedMaximum = 100;

    /// <summary>True when a supported provider level was resolved for this request.</summary>
    public bool HasEffectiveLevel => State is ReasoningRequestState.Mapped or ReasoningRequestState.Fixed;

    /// <summary>Snaps a slider/typed value onto the V7 requested scale (0–100 in steps of 10).
    /// Non-finite values are refused rather than silently replaced.</summary>
    public static bool TrySnapRequestedPercentage(double value, out int percentage)
    {
        if (!double.IsFinite(value))
        {
            percentage = 0;
            return false;
        }
        var clamped = Math.Clamp(value, RequestedMinimum, RequestedMaximum);
        var step = (int)Math.Round(clamped / RequestedStep, MidpointRounding.AwayFromZero);
        percentage = Math.Clamp(step * RequestedStep, RequestedMinimum, RequestedMaximum);
        return true;
    }

    /// <summary>The canonical requested-scale values in ascending order.</summary>
    public static IReadOnlyList<int> RequestedPercentages { get; } = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100];

    /// <summary>
    /// Maps a V7 requested percentage onto the actual advertised level IDs. The advertised list is
    /// ordered from the lowest supported level to the highest. <paramref name="hasActualOff"/> must
    /// only be true when the provider really reports an off level; it is never inferred from an ID
    /// spelling. The mapping never fabricates an off level, a scale or a percentage.
    /// </summary>
    public static ReasoningRequestMapping Map(
        int requestedPercentage,
        IReadOnlyList<string>? advertisedLevelIds,
        bool hasActualOff = false)
    {
        if (requestedPercentage is < RequestedMinimum or > RequestedMaximum
            || requestedPercentage % RequestedStep != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedPercentage), requestedPercentage,
                "The requested reasoning percentage must be 0–100 in steps of 10.");
        }

        var ids = advertisedLevelIds ?? [];
        if (ids.Count == 0)
        {
            // An unusable capability mapping makes reasoning unavailable with an explanation.
            return new(requestedPercentage, ReasoningRequestState.Unavailable, null, null, null,
                "This model does not advertise reasoning levels.");
        }

        if (hasActualOff && requestedPercentage == 0)
        {
            return new(requestedPercentage, ReasoningRequestState.Off, null, null, 0,
                "Off is this model's actual no-reasoning level.");
        }

        if (ids.Count == 1)
        {
            return new(requestedPercentage, ReasoningRequestState.Fixed, 0, ids[0], null,
                "This model has one supported reasoning level, so the request is fixed.");
        }

        var tiers = ReasoningScale.TierPercentages(ids.Count);
        if (tiers.Count != ids.Count)
        {
            // A pathological scale (e.g. colliding labels) must not invent an effective level.
            return new(requestedPercentage, ReasoningRequestState.Unavailable, null, null, null,
                "This model's advertised reasoning levels cannot be mapped to the requested scale.");
        }

        var ordinal = requestedPercentage == 0
            ? 0
            : NearestOrdinal(tiers, requestedPercentage);
        var effective = tiers[ordinal];
        var explanation = requestedPercentage == 0
            ? "Zero uses the lowest supported level because this model has no Off level."
            : effective == requestedPercentage
                ? "The requested level is supported by this model."
                : $"Requested {requestedPercentage}% maps to the nearest supported level ({effective}%).";
        return new(requestedPercentage, ReasoningRequestState.Mapped, ordinal, ids[ordinal], effective, explanation);
    }

    private static int NearestOrdinal(IReadOnlyList<int> tiers, int requested)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < tiers.Count; i++)
        {
            var distance = Math.Abs(tiers[i] - requested);
            // Ties go to the lower supported level so the request never overstates the level.
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }
        return best;
    }
}
