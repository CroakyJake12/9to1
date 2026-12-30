namespace Haven.Application;

/// <summary>One monotonic timer per admitted participant or sandbox command.
/// A nested action shares every earlier cutoff. Waiting for another permission
/// or changing the wall clock cannot renew the available time.</summary>
internal sealed class ChatActionDeadline(TimeSpan duration, ChatActionDeadline? parent)
{
    private readonly long _started = TimeProvider.System.GetTimestamp();

    internal TimeSpan Remaining(TimeSpan maximum)
    {
        var left = duration - TimeProvider.System.GetElapsedTime(_started);
        if (left <= TimeSpan.Zero) return TimeSpan.Zero;
        var cap = left < maximum ? left : maximum;
        return parent?.Remaining(cap) ?? cap;
    }
}
