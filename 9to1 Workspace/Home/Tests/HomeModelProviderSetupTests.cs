using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 s13.C.1 blank model profile: the authored provider choices, the honest
/// reachability/inference-readiness distinction, editable incomplete drafts and the picker guard.</summary>
public sealed class HomeModelProviderSetupTests
{
    private static HomeModelProviderSetupDraft Draft(
        HomeModelProviderKind kind,
        string name = "My profile",
        string endpoint = "",
        string artifact = "",
        string cli = "",
        string handle = "",
        bool entitlement = false,
        bool artifactValidated = false,
        HomeModelProviderConnectionState connection = HomeModelProviderConnectionState.Untested,
        string detail = "",
        long revision = 1,
        string profileId = "profile-a",
        string draftId = "draft-a") =>
        new(HomeModelProviderSetupEditor.DraftKey(profileId, draftId), profileId, kind, name,
            endpoint, artifact, cli, handle, entitlement, artifactValidated, connection, detail, revision);

    [Fact]
    public void Provider_choices_are_the_five_authored_choices_in_order_with_guidance_boundary()
    {
        Assert.Equal(
        [
            HomeModelProviderKind.LocalGgufZip,
            HomeModelProviderKind.RemoteServerApiKey,
            HomeModelProviderKind.NineToOneCloud,
            HomeModelProviderKind.CliProvider,
            HomeModelProviderKind.Unsure,
        ], HomeModelProviderSetupEditor.Choices.Select(choice => choice.Kind).ToArray());
        Assert.Equal("Local GGUF/Zip", HomeModelProviderSetupEditor.Label(HomeModelProviderKind.LocalGgufZip));
        Assert.Equal("Remote Server/API Key", HomeModelProviderSetupEditor.Label(HomeModelProviderKind.RemoteServerApiKey));
        Assert.Equal("9to1 Cloud (Subscription Required)", HomeModelProviderSetupEditor.Label(HomeModelProviderKind.NineToOneCloud));
        Assert.Equal("CLI Provider", HomeModelProviderSetupEditor.Label(HomeModelProviderKind.CliProvider));
        Assert.Equal("Unsure", HomeModelProviderSetupEditor.Label(HomeModelProviderKind.Unsure));
        Assert.Contains("Do not enter API keys", HomeModelProviderSetupEditor.CredentialNotice);
        Assert.Contains("does not collect credentials", HomeModelProviderSetupEditor.CredentialNotice);
        foreach (var choice in HomeModelProviderSetupEditor.Choices)
            Assert.False(string.IsNullOrWhiteSpace(choice.Description));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_provider_draft_requires_a_profile_name(string? name)
    {
        var decision = HomeModelProviderSetupEditor.Validate(Draft(HomeModelProviderKind.Unsure, name!));

        Assert.False(decision.Succeeded);
        Assert.Equal("ProviderProfileNameRequired", decision.Code);
    }

    [Fact]
    public void Unsure_only_opens_guidance_and_never_becomes_a_picker_profile()
    {
        var draft = Draft(HomeModelProviderKind.Unsure);

        var decision = HomeModelProviderSetupEditor.Validate(draft);

        Assert.False(decision.Succeeded);
        Assert.False(decision.IsComplete);
        Assert.Equal("ProviderSetupGuidance", decision.Code);
        Assert.Contains("guidance", decision.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(draft));
    }

    [Fact]
    public void A_local_artifact_is_complete_only_after_real_local_validation()
    {
        var missing = Draft(HomeModelProviderKind.LocalGgufZip, artifact: "");
        var unvalidated = Draft(HomeModelProviderKind.LocalGgufZip, artifact: "/models/gemma.gguf");
        var validated = unvalidated with { ArtifactValidated = true };

        Assert.Equal("LocalArtifactRequired", HomeModelProviderSetupEditor.Validate(missing).Code);
        var pending = HomeModelProviderSetupEditor.Validate(unvalidated);
        Assert.True(pending.Succeeded);
        Assert.False(pending.IsComplete);
        Assert.False(pending.CanTestConnection);
        Assert.Equal("LocalArtifactUnvalidated", pending.Code);
        Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(unvalidated));

        var complete = HomeModelProviderSetupEditor.Validate(validated);
        Assert.True(complete.Succeeded);
        Assert.True(complete.IsComplete);
        Assert.False(complete.CanTestConnection);
        Assert.Equal("LocalArtifactValidated", complete.Code);
        Assert.True(HomeModelProviderSetupEditor.IsPickerEligible(validated));
        Assert.False(HomeModelProviderSetupEditor.MarkLocalArtifactValidated(
            Draft(HomeModelProviderKind.RemoteServerApiKey), true).ArtifactValidated);
    }

    [Fact]
    public void A_remote_server_distinguishes_reachability_from_verified_inference_readiness()
    {
        var noEndpoint = Draft(HomeModelProviderKind.RemoteServerApiKey, handle: "handle-1");
        var noCredential = Draft(HomeModelProviderKind.RemoteServerApiKey, endpoint: "https://server.example/v1");
        var untested = Draft(HomeModelProviderKind.RemoteServerApiKey,
            endpoint: "https://server.example/v1", handle: "handle-1");
        var reachable = untested with { Connection = HomeModelProviderConnectionState.Reachable };
        var ready = untested with { Connection = HomeModelProviderConnectionState.InferenceReady };
        var failed = untested with { Connection = HomeModelProviderConnectionState.Failed };

        Assert.Equal("RemoteEndpointRequired", HomeModelProviderSetupEditor.Validate(noEndpoint).Code);
        Assert.Equal("RemoteCredentialRequired", HomeModelProviderSetupEditor.Validate(noCredential).Code);

        var pending = HomeModelProviderSetupEditor.Validate(untested);
        Assert.True(pending.Succeeded);
        Assert.False(pending.IsComplete);
        Assert.True(pending.CanTestConnection);
        Assert.Equal("RemoteUntested", pending.Code);

        var answering = HomeModelProviderSetupEditor.Validate(reachable);
        Assert.True(answering.Succeeded);
        Assert.False(answering.IsComplete);
        Assert.Equal("RemoteReachableOnly", answering.Code);
        Assert.Contains("not verified", answering.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(reachable));

        var verified = HomeModelProviderSetupEditor.Validate(ready);
        Assert.True(verified.IsComplete);
        Assert.Equal("RemoteInferenceReady", verified.Code);
        Assert.True(HomeModelProviderSetupEditor.IsPickerEligible(ready));

        var broken = HomeModelProviderSetupEditor.Validate(failed);
        Assert.True(broken.Succeeded);
        Assert.False(broken.IsComplete);
        Assert.Equal("RemoteTestFailed", broken.Code);
        Assert.True(broken.CanTestConnection);
    }

    [Theory]
    [InlineData("server.example/v1")]
    [InlineData("ftp://server.example/v1")]
    [InlineData("not a uri")]
    public void A_remote_endpoint_must_be_an_absolute_http_or_https_url(string endpoint)
    {
        var decision = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.RemoteServerApiKey, endpoint: endpoint, handle: "handle-1"));

        Assert.False(decision.Succeeded);
        Assert.Equal("RemoteEndpointInvalid", decision.Code);
    }

    [Fact]
    public void Credentials_are_refused_in_ordinary_fields_and_issuer_userinfo_endpoints()
    {
        var embedded = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.RemoteServerApiKey,
            endpoint: "https://user:password@server.example/v1", handle: "handle-1"));
        var pasted = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.RemoteServerApiKey,
            endpoint: "https://server.example/v1?api_key=sk-abcdefghijklmnop", handle: "handle-1"));
        // A name that merely contains the letters is not treated as a credential.
        var ordinaryName = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.LocalGgufZip, name: "Task-force review", artifact: "/models/a.gguf",
            artifactValidated: true));

        Assert.Equal("ProviderCredentialInDraft", embedded.Code);
        Assert.False(embedded.Succeeded);
        Assert.Contains("secure field", embedded.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("ProviderCredentialInDraft", pasted.Code);
        Assert.True(ordinaryName.Succeeded);
        Assert.False(HomeModelProviderSetupEditor.ContainsCredentialMaterial("Task-force review"));
        Assert.True(HomeModelProviderSetupEditor.ContainsCredentialMaterial("sk-abcdefghijklmnop"));
    }

    [Fact]
    public void Cloud_requires_the_hosts_actual_entitlement_and_cli_requires_a_verified_provider()
    {
        var cloudPending = HomeModelProviderSetupEditor.Validate(Draft(HomeModelProviderKind.NineToOneCloud));
        var cloudReady = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.NineToOneCloud, entitlement: true));
        var cliMissing = HomeModelProviderSetupEditor.Validate(Draft(HomeModelProviderKind.CliProvider));
        var cliUntested = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.CliProvider, cli: "Codex"));
        var cliReachable = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.CliProvider, cli: "Codex",
            connection: HomeModelProviderConnectionState.Reachable));
        var cliReady = HomeModelProviderSetupEditor.Validate(Draft(
            HomeModelProviderKind.CliProvider, cli: "Codex",
            connection: HomeModelProviderConnectionState.InferenceReady));

        Assert.True(cloudPending.Succeeded);
        Assert.False(cloudPending.IsComplete);
        Assert.Equal("CloudSubscriptionRequired", cloudPending.Code);
        Assert.True(cloudReady.IsComplete);
        Assert.Equal("CloudEntitlementReported", cloudReady.Code);

        Assert.Equal("CliProviderRequired", cliMissing.Code);
        Assert.False(cliUntested.IsComplete);
        Assert.False(cliReachable.IsComplete);
        Assert.True(cliReady.IsComplete);
        Assert.Equal("CliInferenceReady", cliReady.Code);
    }

    [Fact]
    public void A_probe_only_upgrades_connection_capable_kinds_and_keeps_an_honest_fallback()
    {
        var remote = Draft(HomeModelProviderKind.RemoteServerApiKey,
            endpoint: "https://server.example/v1", handle: "handle-1");
        var probed = HomeModelProviderSetupEditor.ApplyProbe(remote,
            new(HomeModelProviderConnectionState.InferenceReady, "  Verified with one real completion.  "));
        var reached = HomeModelProviderSetupEditor.ApplyProbe(remote,
            new(HomeModelProviderConnectionState.Reachable, ""));
        var local = Draft(HomeModelProviderKind.LocalGgufZip, artifact: "/models/a.gguf");

        Assert.Equal(HomeModelProviderConnectionState.InferenceReady, probed.Connection);
        Assert.Equal("Verified with one real completion.", probed.ConnectionDetail);
        Assert.True(HomeModelProviderSetupEditor.Validate(probed).IsComplete);
        Assert.Equal(HomeModelProviderConnectionState.Reachable, reached.Connection);
        Assert.Contains("not verified", reached.ConnectionDetail, StringComparison.OrdinalIgnoreCase);
        Assert.False(HomeModelProviderSetupEditor.Validate(reached).IsComplete);
        Assert.Equal(local, HomeModelProviderSetupEditor.ApplyProbe(local,
            new(HomeModelProviderConnectionState.InferenceReady, "ignored")));
    }

    [Fact]
    public async Task A_provider_setup_draft_is_durable_editable_and_profile_owned()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-provider-setup-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelProviderSetupRepository(new FileHomeCoreStateStore(path));
            var pending = Draft(HomeModelProviderKind.RemoteServerApiKey,
                name: "Work server", endpoint: "https://server.example/v1", handle: "handle-1");
            var saved = await repository.SaveAsync(pending, expectedRevision: 0);
            Assert.NotNull(saved);
            Assert.Equal(1, saved!.Revision);

            var reopened = new HomeModelProviderSetupRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(pending.StableKey);
            Assert.NotNull(read);
            Assert.Equal("Work server", read!.DisplayName);
            Assert.Equal("handle-1", read.CredentialHandle);
            Assert.Equal("RemoteUntested", HomeModelProviderSetupEditor.Validate(read).Code);

            // A stale revision cannot overwrite the editable attempt.
            var stale = await reopened.SaveAsync(pending with { DisplayName = "Elsewhere", Revision = 2 },
                expectedRevision: 0);
            Assert.Null(stale);
            Assert.Equal("Work server", (await reopened.GetAsync(pending.StableKey))!.DisplayName);

            var completed = await reopened.SaveAsync(pending with
            {
                Connection = HomeModelProviderConnectionState.InferenceReady,
                ConnectionDetail = "Verified inference readiness.",
                Revision = 2,
            }, expectedRevision: 1);
            Assert.NotNull(completed);
            Assert.True(HomeModelProviderSetupEditor.IsPickerEligible(completed!));

            // Another authenticated profile cannot read or overwrite this attempt.
            var otherKey = HomeModelProviderSetupEditor.DraftKey("profile-b", "draft-a");
            Assert.Null(await reopened.GetAsync(otherKey));
            Assert.Empty(await reopened.ListAsync("profile-b"));
            Assert.Null(await reopened.SaveAsync(pending with
            {
                StableKey = otherKey, ProfileId = "profile-b", Revision = 3,
            }, expectedRevision: 1));

            var listed = await reopened.ListAsync("profile-a");
            Assert.Single(listed);
            Assert.Equal(HomeModelProviderSetupEditor.DraftKey("profile-a", "draft-a"), listed[0].StableKey);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task A_credential_shaped_inline_field_is_refused_by_the_durable_store()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-provider-setup-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelProviderSetupRepository(new FileHomeCoreStateStore(path));
            var refused = await repository.SaveAsync(Draft(
                HomeModelProviderKind.RemoteServerApiKey,
                endpoint: "https://server.example/v1", handle: "sk-abcdefghijklmnop"), expectedRevision: 0);

            Assert.Null(refused);
            Assert.Null(await repository.GetAsync(
                HomeModelProviderSetupEditor.DraftKey("profile-a", "draft-a")));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Only_complete_setups_are_eligible_for_the_picker()
    {
        Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(
            Draft(HomeModelProviderKind.RemoteServerApiKey, endpoint: "https://server.example/v1", handle: "handle-1")));
        Assert.False(HomeModelProviderSetupEditor.IsPickerEligible(
            Draft(HomeModelProviderKind.LocalGgufZip, artifact: "/models/a.gguf")));
        Assert.True(HomeModelProviderSetupEditor.IsPickerEligible(
            Draft(HomeModelProviderKind.LocalGgufZip, artifact: "/models/a.gguf", artifactValidated: true)));
    }
}
