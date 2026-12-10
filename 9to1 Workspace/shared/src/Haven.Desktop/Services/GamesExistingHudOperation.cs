using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Threading;
using Haven.Application;
using Haven.Application.Games;
using Haven.Infrastructure.Games;
using HavenOS.Apps.Dev;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Services;

internal sealed class GamesExistingHudOperation(IServiceProvider services, HomeNativeWindowsComposition home,
    string profile, CancellationToken hostLifetime)
{
    internal async Task<GodotSourceSnapshot?> ReviewAndAttachAsync(string root, GodotSourceSnapshot displayedScene, string asset,
        string action, Func<CancellationToken, Task> demandGamesCurrent, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, hostLifetime);
        token = lifetime.Token;
        await demandGamesCurrent(token);
        WindowsHomeSameProcessRuntimeObservation.DemandOriginalBinding(services, home);
        var actor = await home.Profiles.GetCurrentAsync(token)
            ?? throw new UnauthorizedAccessException("The original local game owner is unavailable.");
        if (actor.ProfileId != profile)
            throw new UnauthorizedAccessException("The active profile does not own this game setup.");
        var files = services.GetRequiredService<NativeFilesWorkspaceService>();
        var selections = services.GetRequiredService<FilesDeveloperOriginalSourceSelection>();
        var reads = services.GetRequiredService<HomeDeveloperProjectReadAdmissionSource>();
        var nativeCapture = services.GetRequiredService<IDeveloperProjectOriginalPhysicalCaptureSource>();
        var approval = services.GetRequiredService<HomeNativeApprovalWindowOwner>();
        if (!approval.IsBoundToOriginalComposition(home))
            throw new UnauthorizedAccessException("The original native approval window is unavailable.");
        var configured = await files.GetConfigurationAsync(token)
            ?? throw new UnauthorizedAccessException("Open Files and register this game in Build before attaching a HUD.");
        var project = await ResolveExistingProjectAsync(root, token);
        await using var selected = await selections.OpenOriginalGamesHudSelectionAsync(configured.StoreId, project, token);
        var selection = selected.OriginalSelection;
        var descriptor = selections.GetOriginalRegisteredDescriptor(selection);
        if (descriptor.OriginalActor != actor || !selections.HasOriginalRegisteredReadTrustIdentity(selection, descriptor))
            throw new UnauthorizedAccessException("Choose the same locally registered game and scene.");

        await using var read = await reads.AcquireOriginalAsync(selection, token, PresentAsync);
        var captured = await selections.CaptureOriginalAsync(selection, read, token);
        var projectFile = captured.OriginalFiles.Where(item => item.RelativePath.EndsWith(".csproj", StringComparison.Ordinal)
            && !item.RelativePath.Contains('/')).Select(item => item.RelativePath).Take(2).ToArray();
        if (projectFile is not [var csproj] || captured.OriginalFiles.Count(item =>
                item.RelativePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) != 1)
            throw new InvalidDataException("This setup needs one saved C# project at the game folder’s root.");
        var originalCsharp = await ReadExactAsync(csproj, token);
        var originalScene = await ReadExactAsync(displayedScene.RelativePath, token);
        if (Digest(originalScene) != displayedScene.Sha256 || originalScene != displayedScene.Text)
            throw new UnauthorizedAccessException("The scene changed on disk. Reopen it before attaching the HUD.");
        var savedHud = await ReadExactAsync(asset, token);
        var engineProject = await ReadExactAsync("project.godot", token);
        var document = GodotSceneDocument.Parse(root, displayedScene.RelativePath, originalScene);
        var rootScript = document.ReadHudRootScript();
        var allScripts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in captured.OriginalFiles.Where(item => item.RelativePath.EndsWith(".cs", StringComparison.Ordinal)))
        {
            if (allScripts.Count == 62 || item.RelativePath == GamesSavedHudPlayDeclaration.CompanionPath)
                throw new InvalidDataException("This game already has HUD support or exceeds the supported review scope.");
            allScripts.Add(item.RelativePath, await ReadExactAsync(item.RelativePath, token));
        }
        if (!allScripts.TryGetValue(rootScript, out var reviewedActionScript))
            throw new InvalidDataException("Attach the saved root C# action script to the scene first.");
        var operationId = Guid.NewGuid();
        var draftDeclaration = new GamesSavedHudPlayDeclaration(asset, Digest(savedHud), action,
            GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256);
        var planned = GamesHudExistingProjectEdit.Prepare(document, draftDeclaration, csproj, originalCsharp, rootScript,
            GamesSavedHudPlayDeclaration.CompanionSha256, GamesSavedHudPlayDeclaration.PinnedRuntimeManifestSha256, operationId);
        await demandGamesCurrent(token);
        var built = await GamesHudSetupBuildProof.CompileAsync(csproj, planned.ProjectText, root, engineProject, rootScript,
            action, allScripts, token);
        await demandGamesCurrent(token);
        await nativeCapture.RevalidateOriginalCaptureAsync(captured, token);
        await read.RevalidateOriginalAsync(token);
        if (Digest(built.CompanionText) != planned.Effects[0].AfterSha256 || Digest(built.RuntimeManifestText) != planned.Effects[1].AfterSha256)
            throw new InvalidDataException("The installed HUD runtime changed before the project review.");
        var intent = new HomeGamesHudAttachmentIntent(operationId, configured.StoreId, descriptor.ProjectId,
            descriptor.ProjectRevision.ToString(CultureInfo.InvariantCulture),
            selections.GetOriginalReadScopes(selection).Single().Revision, asset, Digest(savedHud), action,
            built.AssemblySha256, built.ReceiptSha256, built.PackageSha256, built.SignerSha256, built.SignatureSha256,
            DateTimeOffset.UtcNow.AddMinutes(7), planned.Effects.ToImmutableArray(), rootScript, Digest(reviewedActionScript));
        var original = await selections.GetOriginalGamesHudWriteScopeResolver()
            .ObserveExactReviewAsync(selection, captured, intent, token);
        await using var owned = (IAsyncDisposable)original;
        var scope = intent.DescribeHomeScope();
        var args = intent.DescribeHomeArguments();
        var request = await home.Broker.AuthorizeOriginalWriteForActorAsync(actor, original, "games", HomeGamesHudAttachmentIntent.HomeAction,
            [scope], args, DescribeHudAttachReview(asset, displayedScene.RelativePath, action, planned.Effects), null,
            "games-hud-" + operationId.ToString("N"), token);
        if (string.IsNullOrWhiteSpace(request.RequestId))
            throw new UnauthorizedAccessException("Home could not open the exact HUD setup review.");
        HomeResourceExecutionCapability? capability = null;
        Exception? beforeBeginFailure = null;
        try
        {
            if (request.State != HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.PendingApproval)
                return null; // No pre-approved or trusted request substitutes for the new exact Accept.
            if (!await WaitForExactHudApprovalAsync(approval, request.RequestId, actor, intent.ExpiresAtUtc,
                async current =>
                {
                    await demandGamesCurrent(current);
                    if (!approval.IsBoundToOriginalComposition(home))
                        throw new UnauthorizedAccessException("The original approval window changed.");
                }, token))
                return null;
            await demandGamesCurrent(token);
            if (DateTimeOffset.UtcNow >= intent.ExpiresAtUtc || await home.Profiles.GetCurrentAsync(token) != actor)
                return null;
            capability = await home.Broker.BeginExecutionCapabilityAsync(request.RequestId, args, token);
            if (capability is null) return null;
        }
        catch (Exception failure) { beforeBeginFailure = failure; throw; }
        finally
        {
            // A closed/declined/expired/stale review must not leave an unused approval behind.
            // Begin and withdrawal both consume this exact broker binding, never a different one.
            if (capability is null)
            {
                using var withdrawal = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await home.Broker.WithdrawUnstartedGamesHudReviewAsync(request.RequestId, actor, original,
                        intent, withdrawal.Token);
                }
                catch (Exception settlement) when (beforeBeginFailure is not null)
                { throw new AggregateException("The HUD review and its original Home settlement failed.", beforeBeginFailure, settlement); }
            }
        }
        var claimed = await home.Broker.ClaimExecutionObservedAsync(capability, "games",
            HomeGamesHudAttachmentIntent.HomeAction, [scope], args, token);
        if (claimed.Disposition != HomeResourceClaimDisposition.Claimed) return null;
        HomeGamesHudAttachmentCheckpoint completed;
        try
        {
            await demandGamesCurrent(token);
            completed = await home.Broker.PublishReviewedGamesHudAsync(home.StateStore, home.Profiles, capability, actor,
                original, intent, [built.CompanionText, built.RuntimeManifestText, planned.ProjectText, planned.SceneText], token);
        }
        catch (Exception failure)
        {
            try
            {
                var failed = await home.Broker.CompleteExecutionAsync(capability,
                    new(HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Failed,
                        "GAMES_HUD_SETUP_HELD", "The HUD setup did not acknowledge completion. Inspect its original review; no changes are retried.",
                        []), CancellationToken.None);
                if (!failed.Succeeded)
                    throw new IOException("Home could not record the held HUD operation. Do not repeat it.");
            }
            catch (Exception audit) { throw new AggregateException("The HUD operation and its Home audit require inspection.", failure, audit); }
            throw;
        }
        var outcome = await home.Broker.CompleteExecutionAsync(capability, new(
            HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequestState.Succeeded,
            HomeGamesHudAttachmentIntent.CompletedOutcomeCode, "The individually reviewed HUD was attached and saved.", [new(scope.Kind, scope.Id)]),
            CancellationToken.None);
        if (!outcome.Succeeded || !completed.Cursor.Terminal || completed.ArmedEffect is not null)
            throw new IOException("The saved HUD setup needs its original Home review checked. Do not attach it again.");
        // The ordinary page may rebind only to these exact acknowledged scene bytes.
        // This snapshot carries no Home approval, effect permit, or replay authority.
        var savedScene = completed.Receipts.Single(receipt => receipt.Path == displayedScene.RelativePath);
        return new(displayedScene.RelativePath, planned.SceneText, savedScene.AfterSha256, Utf8Bom: false);

        async Task<string> ReadExactAsync(string relative, CancellationToken current)
        {
            var entry = captured.OriginalFiles.SingleOrDefault(item => item.RelativePath == relative)
                ?? throw new InvalidDataException("The selected source is not part of this registered game.");
            if (entry.SizeBytes <= 0 || entry.SizeBytes > GodotSceneDocument.MaximumSourceBytes)
                throw new InvalidDataException("The selected saved file is outside the bounded HUD review.");
            var text = await nativeCapture.ReadOriginalCapturedFileTextAsync(captured, read, relative, current);
            if (text is null || Digest(text) != entry.ContentSha256)
                throw new InvalidDataException("The saved project source changed or is not supported as canonical UTF-8.");
            return text;
        }

        Task PresentAsync(string requestId, CancellationToken current) => Dispatcher.UIThread.InvokeAsync<Task>(async () =>
        {
            await demandGamesCurrent(current);
            if (!approval.IsBoundToOriginalComposition(home))
                throw new UnauthorizedAccessException("The original approval window changed.");
            await approval.OpenOriginalAsync(requestId, current, expectedActor: actor);
        }).GetTask().Unwrap();
    }

    internal static string DescribeHudAttachReview(string asset, string scene, string action,
        IEnumerable<GamesHudRecoveryFileEffect> effects) =>
        $"Attach {asset} to {scene} using action {action}. This saves the attachment without starting the game.\n"
        + string.Join("\n", effects.Select(effect =>
            (effect.BeforeSha256 is null ? "Create " : "Update ") + effect.Path));

    internal static async Task<bool> WaitForExactHudApprovalAsync(HomeNativeApprovalWindowOwner approval,
        string requestId, AuthenticatedResourceActor actor, DateTimeOffset expiresAt,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        var remaining = expiresAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return false;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(remaining);
        var dispatch = Dispatcher.UIThread.InvokeAsync<Task<Task<HomeNativeApprovalDecisionObservation>>>(async () =>
        {
            await demandCurrent(wait.Token);
            return approval.OpenAndObserveDecisionOriginalAsync(requestId, wait.Token);
        }, DispatcherPriority.Normal, wait.Token).GetTask();
        var opening = dispatch.Unwrap();
        Task<HomeNativeApprovalDecisionObservation> original;
        try { original = await opening.ConfigureAwait(false); }
        catch (OperationCanceledException) when (opening.IsCanceled && wait.IsCancellationRequested) { return false; }
        HomeNativeApprovalDecisionObservation decision;
        try { decision = await original.ConfigureAwait(false); }
        catch (OperationCanceledException) when (original.IsCanceled) { return false; }
        return !wait.IsCancellationRequested && DateTimeOffset.UtcNow < expiresAt &&
            decision.IsRecordedAcceptFor(requestId, actor);
    }

    private async Task<DeveloperResolvedProject> ResolveExistingProjectAsync(string root, CancellationToken token)
    {
        var workspaces = services.GetRequiredService<IDeveloperWorkspaceStore>();
        var list = await workspaces.ListAsync(token);
        if (!list.Succeeded || list.Value is null)
            throw new UnauthorizedAccessException("The original registered games could not be read.");
        var source = DeveloperSavedProjectChoices.Build(list.Value, token);
        if (!source.Succeeded || source.Value is null)
            throw new UnauthorizedAccessException("Register this existing game with Build before attaching its HUD.");
        var choices = source.Value.Where(choice => list.Value.Any(workspace => workspace.WorkspaceId == choice.Reference.WorkspaceId
                && workspace.Roots.Any(folder => folder.RootId == choice.Reference.RootId && folder.Location == root
                    && folder.EnvironmentId == "local"))).Select(choice => choice.Reference).Take(2).ToArray();
        if (choices is not [var reference])
            throw new UnauthorizedAccessException("This game needs one existing local registration in Build. Nothing was created.");
        var resolved = await services.GetRequiredService<DeveloperTaskWorkspaceService>().ResolveAsync(reference, token);
        return resolved.Succeeded && resolved.Value is { } value ? value
            : throw new UnauthorizedAccessException("The original registration changed. Reopen the game before attaching.");
    }

    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false, true).GetBytes(value)));
}
