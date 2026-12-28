using Haven.Application;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using NineToOne.Cui.AI;
using Risk = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRisk;

namespace Haven.Desktop.Services;

/// <summary>A fresh Home decision is required for this one reviewed level revision.
/// Approval grants no access to other files, game scripts, Play or the UE editor.</summary>
internal sealed class GamesLevelAssistantOwner(IAppAiCoordinatorFactory factory, DesktopCloudModels cloud,
    HomeNativeWindowsComposition home, AuthenticatedResourceActor actor, Func<string, CancellationToken, Task> present)
{
    internal const string Action = "games.workforce.scene";
    internal IAppAiCoordinatorFactory Factory => factory;
    internal DesktopCloudModels Cloud => cloud;

    internal async Task DemandAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (await home.Profiles.GetCurrentAsync(token) != actor) throw new UnauthorizedAccessException();
    }

    internal async Task<bool> ApplyAsync(string digest, string summary, Func<CancellationToken, Task> apply, CancellationToken token)
    {
        await DemandAsync(token);
        var caller = new HomePermissionCallerIdentity(actor.ActorId, "Games Workforce", actor.ProfileId,
            actor.AuthenticationRevision, true);
        var target = new HomeObjectReference("games.scene", digest);
        var preview = "Save these edits to the scene and refresh its UE6 staging files? No code runs.\n" +
            summary + "\nReview ID " + digest[..12];
        var auth = await home.Permissions.AuthorizeAsync(new(null, caller, "games-scene-" + Guid.NewGuid().ToString("N"),
            new("games", Action, [target]), new(["games.scene"], 1, [target], false, preview, null, digest)), token);
        if (auth.State != HomePermissionRequestState.PendingApproval) return false;
        await present(auth.RequestId, token);
        var request = await home.Permissions.ReadRequestObservationAsync(auth.RequestId, token);
        if (request is not { State: HomePermissionRequestState.Approved, Policy: { Risk: Risk.High, RequiresPerActionApproval: true } } ||
            request.Caller != caller || request.Scope.TargetAppId != "games" || request.Scope.ActionName != Action ||
            request.Scope.IncludesAllObjects || request.Scope.Objects.Count != 1 || request.Scope.Objects[0] != target ||
            request.Impact.ArgumentsDigest != digest || request.AppliedGrantId != null)
            return false;
        await DemandAsync(token);
        if (!(await home.Permissions.BeginExecutionAsync(auth.RequestId, token)).IsAllowed) return false;
        var outcome = HomePermissionRequestState.Failed;
        try
        {
            await apply(token);
            outcome = HomePermissionRequestState.Succeeded;
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = HomePermissionRequestState.Cancelled;
            throw;
        }
        finally
        {
            var result = await home.Permissions.RecordExecutionAsync(auth.RequestId, new(outcome,
                "GAMES_SCENE_" + outcome.ToString().ToUpperInvariant(),
                outcome == HomePermissionRequestState.Succeeded ? "Saved the reviewed scene." : "Could not confirm scene save.",
                outcome == HomePermissionRequestState.Succeeded ? [target] : []), CancellationToken.None);
            if (!result.Succeeded) throw new InvalidOperationException("Home could not record this scene edit.");
        }
    }
}
