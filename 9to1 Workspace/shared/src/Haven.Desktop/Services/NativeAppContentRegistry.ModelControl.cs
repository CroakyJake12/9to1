using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Haven;
using Haven.Core;
using HavenOS.Apps.Browse;

namespace Haven.Desktop.Services;

internal enum ModelWorkCommand { Open, Pause, Resume, Stop }

// No provider actions are issued from projected strings or IDs. The controller
// holds this exact observation and revalidates its source at the point of use.
internal sealed record ModelWorkSnapshot(Guid Id, string Model, string Title, string Status,
    bool CanPause, bool CanResume, bool CanStop, object Original);

internal sealed record ModelWorkSource(Guid Tab, IBrowseAppContentSession Session, ModelWorkSnapshot Work);

internal sealed partial class NativeAppContentRegistry
{
    internal static void ApplyProfileSelection(IBrowseAppContentSession? original, Guid tab,
        AuthenticatedResourceActor actor, HavenModelProjectionSnapshot? snapshot)
    {
        if (original is RegisteredSession session)
            session.WithCurrentSpaces(tab, actor, spaces => spaces.ApplyProfileSelection(actor, snapshot));
    }

    internal static IReadOnlyList<ModelWorkSource> ObserveModelWork(BrowseChrome chrome, AuthenticatedResourceActor actor)
    {
        Dispatcher.UIThread.VerifyAccess();
        var active = new List<ModelWorkSource>();
        foreach (var tab in chrome.State.Tabs)
        {
            if (tab.Privacy != BrowserTabPrivacy.Standard || tab.ProfileId != actor.ProfileId ||
                chrome.ObserveOriginalAppContent(tab.Id) is not RegisteredSession session) continue;
            session.WithCurrentSpaces(tab.Id, actor, spaces =>
            {
                foreach (var work in spaces.ObserveModelWork(actor))
                    active.Add(new(tab.Id, session, work));
            });
        }
        return active;
    }

    internal static Task? ControlModelWork(BrowseChrome chrome, AuthenticatedResourceActor actor,
        ModelWorkSource source, ModelWorkCommand command, CancellationToken token)
    {
        Dispatcher.UIThread.VerifyAccess();
        token.ThrowIfCancellationRequested();
        Task? operation = null;
        if (source.Session is RegisteredSession session &&
            ReferenceEquals(chrome.ObserveOriginalAppContent(source.Tab), session))
            session.WithCurrentSpaces(source.Tab, actor, spaces =>
            {
                operation = spaces.ControlModelWork(actor, source.Work, command, token);
                // The originating page owns and joins provider/continuation work.
                // Never manufacture a fresh task from the displayed instruction.
            });
        return operation;
    }

    private sealed partial class RegisteredSession
    {
        internal void WithCurrentSpaces(Guid tab, AuthenticatedResourceActor actor, Action<SpacesBrowseAppContentSession> visit)
        {
            Dispatcher.UIThread.VerifyAccess();
            using var phase = CloudflareOriginalExecutionGuard.EnterOriginal(this);
            lock (_gate)
            {
                if (!MatchesOriginalProfile(tab, actor.ProfileId) || _request.Privacy != BrowserTabPrivacy.Standard ||
                    _activePreparation is not null || _inner is not SpacesBrowseAppContentSession spaces ||
                    !IsExactOwnerCurrent(spaces, WithinOriginal(() => spaces.Address))) return;
                WithinOriginal(() => { visit(spaces); return true; });
            }
        }
    }
}
