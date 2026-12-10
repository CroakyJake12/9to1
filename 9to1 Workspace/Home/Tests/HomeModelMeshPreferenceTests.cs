using HavenOS.Home;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.Tests;

/// <summary>V7 s13.C.21 per-profile Mesh preferences: the two independent switches in order,
/// honest remote-only and disabled explanations, and profile/model-scoped durable CAS.</summary>
public sealed class HomeModelMeshPreferenceTests
{
    [Fact]
    public void Mesh_exposes_the_two_authored_switches_in_order_with_a_profile_only_remote_explanation()
    {
        Assert.Equal(
        [
            "Sync weights and profile across your Mesh",
            "Use as remote endpoint for other devices on the Mesh",
        ], HomeModelMeshPreferenceEditor.SwitchLabels);

        var remoteOnly = HomeModelMeshPreferenceEditor.Validate(true, false, providerHasNoTransferableWeights: true);
        Assert.True(remoteOnly.Succeeded);
        Assert.Contains("no weights can be copied", remoteOnly.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("credentials", HomeModelMeshPreferenceEditor.SyncExplanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not download weights", HomeModelMeshPreferenceEditor.EndpointExplanation,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not delete", HomeModelMeshPreferenceEditor.DisabledExplanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Each_switch_is_independent_and_disabling_both_states_the_retained_profile()
    {
        var sync = HomeModelMeshPreferenceEditor.Validate(true, false, false);
        var endpoint = HomeModelMeshPreferenceEditor.Validate(false, true, false);
        var both = HomeModelMeshPreferenceEditor.Validate(true, true, false);
        var off = HomeModelMeshPreferenceEditor.Validate(false, false, false);
        var remoteOnlyEndpoint = HomeModelMeshPreferenceEditor.Validate(true, true, true);

        Assert.True(sync.Succeeded && endpoint.Succeeded && both.Succeeded && off.Succeeded &&
            remoteOnlyEndpoint.Succeeded);
        Assert.Contains("Synchronise the profile", sync.Explanation, StringComparison.Ordinal);
        Assert.Contains("remote inference endpoint", endpoint.Explanation, StringComparison.Ordinal);
        Assert.Contains("Synchronise the profile", both.Explanation, StringComparison.Ordinal);
        Assert.Contains("remote inference endpoint", both.Explanation, StringComparison.Ordinal);
        Assert.Contains("does not delete", off.Explanation, StringComparison.Ordinal);
        Assert.Contains("Profile configuration can synchronise", remoteOnlyEndpoint.Explanation,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mesh_choices_are_durable_owned_by_the_profile_and_use_compare_and_swap()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-mesh-{Guid.NewGuid():N}.json");
        try
        {
            var modelKey = "provider:model:current";
            var repository = new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path));
            var key = HomeModelMeshPreferenceRepository.ProfileKey("profile-a", modelKey);
            var first = await repository.SaveAsync(new(key, "profile-a", modelKey,
                SyncWeightsAndProfile: true, RemoteEndpoint: false, Revision: 1), expectedRevision: 0);
            Assert.NotNull(first);
            Assert.True(first!.SyncWeightsAndProfile);
            Assert.False(first.RemoteEndpoint);

            var reopened = new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path));
            var read = await reopened.GetAsync(key);
            Assert.NotNull(read);
            Assert.Equal(1, read!.Revision);

            var stale = await reopened.SaveAsync(new(key, "profile-a", modelKey,
                SyncWeightsAndProfile: false, RemoteEndpoint: true, Revision: 2), expectedRevision: 0);
            Assert.Null(stale);
            Assert.True((await reopened.GetAsync(key))!.SyncWeightsAndProfile);

            var updated = await reopened.SaveAsync(new(key, "profile-a", modelKey,
                SyncWeightsAndProfile: false, RemoteEndpoint: true, Revision: 2), expectedRevision: 1);
            Assert.NotNull(updated);
            Assert.False(updated!.SyncWeightsAndProfile);
            Assert.True(updated.RemoteEndpoint);

            // Another local profile cannot share or overwrite this choice.
            var otherKey = HomeModelMeshPreferenceRepository.ProfileKey("profile-b", modelKey);
            Assert.NotEqual(key, otherKey);
            Assert.Null(await reopened.GetAsync(otherKey));
            // Claiming another profile's key is refused rather than overwriting it.
            Assert.Null(await reopened.SaveAsync(new(key, "profile-b", modelKey,
                SyncWeightsAndProfile: true, RemoteEndpoint: true, Revision: 2), expectedRevision: 1));
            Assert.True((await reopened.GetAsync(key))!.SyncWeightsAndProfile == false);
            Assert.Null(await reopened.GetAsync(otherKey));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task A_mismatched_identity_or_revision_is_refused_without_overwriting_the_choice()
    {
        var path = Path.Combine(Path.GetTempPath(), $"home-model-mesh-{Guid.NewGuid():N}.json");
        try
        {
            var repository = new HomeModelMeshPreferenceRepository(new FileHomeCoreStateStore(path));
            var key = HomeModelMeshPreferenceRepository.ProfileKey("profile-a", "provider:model:current");
            Assert.NotNull(await repository.SaveAsync(new(key, "profile-a", "provider:model:current",
                SyncWeightsAndProfile: true, RemoteEndpoint: true, Revision: 1), expectedRevision: 0));

            // A different model identity reusing another key is refused by the durable decode/key check.
            Assert.Null(await repository.SaveAsync(new(key, "profile-a", "provider:model:other",
                SyncWeightsAndProfile: false, RemoteEndpoint: false, Revision: 2), expectedRevision: 1));
            Assert.True((await repository.GetAsync(key))!.RemoteEndpoint);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
