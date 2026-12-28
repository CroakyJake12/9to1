namespace HavenOS.Home;

/// <summary>V7 first-time context policy. Auto prefers the generous 128,000-token target when the
/// selected model/admission path supports it and otherwise discloses the largest validated allocation.
/// Set Manually accepts an exact positive whole-token allocation within the model's actual capacity;
/// the arrows move between the common supported context levels. No unsupported allocation is invented
/// and no percentage is presented as a supported provider level.</summary>
public enum HomeModelContextPolicyMode
{
    Auto,
    Manual,
}

public sealed record HomeModelContextPolicyRequest(HomeModelContextPolicyMode Mode, int? RequestedTokens = null);

public sealed record HomeModelContextPolicyDecision(
    bool Succeeded,
    string Code,
    string Explanation,
    HomeModelContextPolicyMode Mode,
    int? RequestedTokens,
    int? EffectiveTokens,
    long? ModelCapacity)
{
    public bool HasEffectiveTokens => EffectiveTokens is > 0;
}

public static class HomeModelContextPolicy
{
    /// <summary>The generous auto target required by the V7 working draft. It is only selected when
    /// the model's actual capacity can support it; otherwise the feasible allocation is disclosed.</summary>
    public const int GenerousTargetTokens = 128_000;

    /// <summary>Common supported context levels offered by the Set Manually stepping arrows. These
    /// are ordinary allocation steps, not a claim that every model supports every level. A level is
    /// only reachable when the model's actual reported capacity can admit it.</summary>
    public static readonly IReadOnlyList<int> CommonSupportedLevels =
        [4_000, 8_000, 16_000, 32_000, 64_000, 128_000, 256_000, 512_000, 1_000_000];

    /// <summary>Maps an explicit Auto/Set Manually choice onto the model's actual reported capacity.
    /// A missing/zero capacity makes the choice unavailable with a concrete explanation rather than
    /// inventing a value. Auto never exceeds the model's capacity; manual rejects unsupported values.</summary>
    public static HomeModelContextPolicyDecision Evaluate(HomeModelContextPolicyRequest request, long? modelCapacity)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (modelCapacity is not > 0)
            return new(false, "ContextCapacityUnknown",
                "The selected model reports no usable context capacity, so a policy cannot be saved.",
                request.Mode, request.RequestedTokens, null, modelCapacity);

        var capacity = modelCapacity.Value;
        var effective = (int)Math.Min(capacity, int.MaxValue);
        switch (request.Mode)
        {
            case HomeModelContextPolicyMode.Auto:
                var auto = capacity >= GenerousTargetTokens ? GenerousTargetTokens : effective;
                var explanation = capacity >= GenerousTargetTokens
                    ? $"Auto selected {auto:N0} tokens; the model reports capacity for the generous {GenerousTargetTokens:N0}-token target. Device and runtime admission remain separate."
                    : $"Auto selected the largest allocation this model reports: {auto:N0} tokens. Device and runtime admission remain separate.";
                return new(true, "AutoSelected", explanation, request.Mode, request.RequestedTokens, auto, capacity);

            case HomeModelContextPolicyMode.Manual:
                if (request.RequestedTokens is not { } requested || requested <= 0)
                    return new(false, "ContextTokensRequired",
                        "Enter a positive whole number of tokens for the context policy.",
                        request.Mode, request.RequestedTokens, null, capacity);
                if (requested > capacity)
                    return new(false, "ContextTokensUnsupported",
                        $"This model supports at most {capacity:N0} tokens; {requested:N0} is not a supported allocation.",
                        request.Mode, requested, null, capacity);
                return new(true, "ManualSelected", $"Set manually to {requested:N0} tokens.",
                    request.Mode, requested, requested, capacity);

            default:
                return new(false, "ContextPolicyUnknown", "Choose Auto or Set Manually.",
                    request.Mode, request.RequestedTokens, null, capacity);
        }
    }

    // The user may impose a budget on a provider without published metadata.
    // This is never a capacity observation or permission to resize a local runtime.
    public static HomeModelContextPolicyDecision EvaluateProfile(HomeModelContextPolicyRequest request,
        long? reportedCapacity, bool remote)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!remote || reportedCapacity is > 0 || request.Mode != HomeModelContextPolicyMode.Manual)
            return Evaluate(request, reportedCapacity);
        if (request.RequestedTokens is not > 0)
            return new(false, "ContextTokensRequired", "Enter a positive whole number of tokens.",
                request.Mode, request.RequestedTokens, null, null);
        return new(true, "CloudBudget", "This is your limit. The provider may accept fewer tokens.",
            request.Mode, request.RequestedTokens, request.RequestedTokens, null);
    }

    public static bool AppliesTo(HomeModelContextPolicyRecord saved, long? currentCapacity, bool remote) =>
        saved.EffectiveTokens > 0 &&
        (!saved.CloudBudgetOnly || remote) &&
        (currentCapacity is > 0 ? saved.EffectiveTokens <= currentCapacity :
            remote && saved.CloudBudgetOnly && saved.Mode == HomeModelContextPolicyMode.Manual);

    /// <summary>The starting manual allocation for a model: the highest common supported level that
    /// its actual capacity can admit, or the capacity itself when it is below the smallest common
    /// level. Null when no capacity is reported, so the input is never seeded with an invented value.</summary>
    public static int? InitialManualTokens(long? modelCapacity)
    {
        if (modelCapacity is not > 0) return null;
        var capacity = modelCapacity.Value;
        for (var index = CommonSupportedLevels.Count - 1; index >= 0; index--)
            if (CommonSupportedLevels[index] <= capacity) return CommonSupportedLevels[index];
        return (int)Math.Min(capacity, int.MaxValue);
    }

    /// <summary>Moves to the next higher (+1) or lower (-1) common supported context level within
    /// the model's actual capacity. Exact custom values between common levels are preserved by the
    /// caller. Returns false when no adjacent common level is supported, so the arrow can be shown
    /// unavailable rather than silently clamping or inventing a level.</summary>
    public static bool TryStep(int currentTokens, long? modelCapacity, int direction, out int nextTokens)
    {
        nextTokens = currentTokens;
        if (modelCapacity is not > 0 || currentTokens <= 0 || direction is not (1 or -1)) return false;
        var capacity = modelCapacity.Value;
        if (direction > 0)
        {
            foreach (var level in CommonSupportedLevels)
                if (level > currentTokens && level <= capacity) { nextTokens = level; return true; }
            return false;
        }
        for (var index = CommonSupportedLevels.Count - 1; index >= 0; index--)
            if (CommonSupportedLevels[index] < currentTokens) { nextTokens = CommonSupportedLevels[index]; return true; }
        return false;
    }

    /// <summary>True when the model's actual capacity can support at least one common step in the
    /// requested direction from the current value.</summary>
    public static bool CanStep(int currentTokens, long? modelCapacity, int direction) =>
        TryStep(currentTokens, modelCapacity, direction, out _);
}
