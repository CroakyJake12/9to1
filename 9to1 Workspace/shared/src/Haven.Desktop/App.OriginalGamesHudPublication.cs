#if !ANDROID
using System.Runtime.InteropServices;
using Haven.Application;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;

namespace Haven.Desktop;

public sealed partial class App
{
    // The Windows-named original host also provides the established local Linux
    // Home/Files owners. This resolver only borrows its exact retained instance.
    private IEnumerable<ICanonicalResourceAccessResolver> OriginalGamesHudResolvers()
    {
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            yield return new OriginalGamesHudResolver(() => _windowsDeveloperSelections);
    }

    private static IEnumerable<IHomeActionPolicySource> OriginalGamesHudPolicies()
    {
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            yield return new HomeGamesHudAttachmentActionPolicySource();
    }

    private sealed class OriginalGamesHudResolver(Func<FilesDeveloperOriginalSourceSelection?> original)
        : IOriginalCanonicalWriteResolver
    {
        public string ResourceKind => HomeGamesHudAttachmentIntent.RequiredResourceKind;

        public ValueTask<ResourceAccessDecision> EvaluateAsync(AuthenticatedResourceActor actor, string action,
            ResourceScope scope, CancellationToken token) => ValueTask.FromResult(Refused(actor, scope));

        public bool IsIssuedOriginalWrite(IOriginalCanonicalWriteContext context, AuthenticatedResourceActor actor,
            string action, ResourceScope scope) => original()?.GetOriginalGamesHudWriteScopeResolver()
                .IsIssuedOriginalWrite(context, actor, action, scope) == true;

        public ValueTask<ResourceAccessDecision> EvaluateOriginalWriteAsync(IOriginalCanonicalWriteContext context,
            AuthenticatedResourceActor actor, string action, ResourceScope scope, CancellationToken token)
            => original()?.GetOriginalGamesHudWriteScopeResolver().EvaluateOriginalWriteAsync(context, actor, action, scope, token)
                ?? ValueTask.FromResult(Refused(actor, scope));

        private static ResourceAccessDecision Refused(AuthenticatedResourceActor actor, ResourceScope scope)
            => new(false, "ORIGINAL_GAMES_HUD_OWNER_NOT_AVAILABLE", actor.ActorId, scope.Revision, actor.OrganisationId);
    }
}
#endif
