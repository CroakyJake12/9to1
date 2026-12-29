using Haven.Desktop.Views.Shell;

namespace Haven.Desktop.Services;

public sealed partial class WorkspaceSessionCoordinator
{
    // Activity recreation is an actual MainView owner even on platforms where
    // the shell is not registered for persisted multi-window sessions. Weak
    // observations are presentation admission only, never a second session store.
    private readonly List<WeakReference<MainView>> _originalConversationHosts = [];
    private readonly HashSet<Guid> _originalConversationOrganisations = [];
    private readonly Dictionary<Guid, int> _originalConversationOpenings = [];

    internal void ObserveOriginalConversationHost(MainView actual)
    {
        lock (_gate)
        {
            DemandOriginalSpaceDeletionHostAdmissionUnderGate(actual);
            _originalConversationHosts.RemoveAll(item => !item.TryGetTarget(out _));
            if (!_originalConversationHosts.Any(item => item.TryGetTarget(out var same) && ReferenceEquals(same, actual)))
                _originalConversationHosts.Add(new(actual));
        }
    }

    // The existing session coordinator retains actual shell references. A
    // popup/unknown hosted presentation cannot be guessed from persisted IDs.
    internal IReadOnlyList<MainView>? CaptureOriginalConversationHosts(MainView requesting)
    {
        lock (_gate)
        {
            if (_popUps.Count != 0 || _shells.Keys.Any(source => source is not MainView))
                return null;
            _originalConversationHosts.RemoveAll(item => !item.TryGetTarget(out _));
            var actuals = _shells.Keys.OfType<MainView>()
                .Concat(_originalConversationHosts.Select(item => item.TryGetTarget(out var actual) ? actual : null).OfType<MainView>())
                .Distinct<MainView>(ReferenceEqualityComparer.Instance)
                .ToArray();
            return actuals.Any(actual => ReferenceEquals(requesting, actual)) ? actuals : null;
        }
    }

    internal IDisposable? TryBeginOriginalConversationOrganisation(Guid id)
    {
        if (id == Guid.Empty) return null;
        lock (_gate)
        {
            if (_finalSave is not null || _originalConversationOpenings.ContainsKey(id) ||
                !_originalConversationOrganisations.Add(id)) return null;
            return new OriginalConversationAdmission(this, id, organisation: true);
        }
    }

    internal IDisposable? TryBeginOriginalConversationOpening(Guid id)
    {
        if (id == Guid.Empty) return null;
        lock (_gate)
        {
            if (_finalSave is not null || _originalConversationOrganisations.Contains(id)) return null;
            _originalConversationOpenings[id] = _originalConversationOpenings.GetValueOrDefault(id) + 1;
            return new OriginalConversationAdmission(this, id, organisation: false);
        }
    }

    private sealed class OriginalConversationAdmission(WorkspaceSessionCoordinator owner, Guid id, bool organisation) : IDisposable
    {
        private int _settled;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _settled, 1) != 0) return;
            lock (owner._gate)
            {
                if (organisation) owner._originalConversationOrganisations.Remove(id);
                else if (owner._originalConversationOpenings.TryGetValue(id, out var count))
                {
                    if (count == 1) owner._originalConversationOpenings.Remove(id);
                    else owner._originalConversationOpenings[id] = count - 1;
                }
            }
        }
    }
}
