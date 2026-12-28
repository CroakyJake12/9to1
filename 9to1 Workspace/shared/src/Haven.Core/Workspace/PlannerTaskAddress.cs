namespace Haven.Core;

/// <summary>Planner owns the grammar of its native task addresses. An address
/// identifies a task; it never carries profile, account or permission authority.</summary>
public static class PlannerTaskAddress
{
    public static AppContentAddress ForTask(Guid taskId)
    {
        if (taskId == Guid.Empty) throw new ArgumentException("Choose an existing task.", nameof(taskId));
        return AppContentAddress.Parse($"9to1://plan/tasks/{taskId:D}");
    }

    public static bool TryReadRoute(AppContentAddress address, out Guid? taskId)
    {
        taskId = null;
        if (address.Namespace != AppContentNamespace.NativeApp || address.Authority != "plan") return false;
        if (address.ResourceSegments.Count == 0) return true;
        if (address.ResourceSegments is not ["tasks", var id] || !Guid.TryParseExact(id, "D", out var parsed) ||
            parsed == Guid.Empty)
            return false;
        taskId = parsed;
        return true;
    }
}
