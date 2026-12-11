namespace Haven.Desktop.Tests;

using Haven.Desktop.Views.Pages.Home;

/// <summary>
/// Focused tests for the typed unavailable-reason registry that replaces the generic
/// "This app has no available native workspace" message in the New Tab / Apps destinations.
/// </summary>
public class HomeAppAvailabilityReasonTests
{
    [Fact]
    public void MissingPlatformRuntime_ProducesSpecificMessage()
    {
        var message = HomeAppUnavailableReason.MissingPlatformRuntime.ToMessage();
        Assert.Contains("platform runtime", message);
        Assert.DoesNotContain("no available native workspace", message);
    }

    [Fact]
    public void NotYetImplemented_ProducesSpecificMessage()
    {
        var message = HomeAppUnavailableReason.NotYetImplemented.ToMessage();
        Assert.Contains("not been implemented", message);
        Assert.DoesNotContain("no available native workspace", message);
    }

    [Fact]
    public void RequiresSetup_ProducesSpecificMessage()
    {
        var message = HomeAppUnavailableReason.RequiresSetup.ToMessage();
        Assert.Contains("setup", message);
        Assert.DoesNotContain("no available native workspace", message);
    }

    [Fact]
    public void DisabledInProfile_ProducesSpecificMessage()
    {
        var message = HomeAppUnavailableReason.DisabledInProfile.ToMessage();
        Assert.Contains("disabled", message);
        Assert.DoesNotContain("no available native workspace", message);
    }

    [Fact]
    public void UnknownDestination_ProducesSpecificMessage()
    {
        var message = HomeAppUnavailableReason.UnknownDestination.ToMessage();
        Assert.Contains("not recognised", message);
        Assert.DoesNotContain("no available native workspace", message);
    }

    [Fact]
    public void EveryEnumValue_HasDistinctMessage()
    {
        var messages = Enum.GetValues<HomeAppUnavailableReason>()
            .Select(r => r.ToMessage())
            .ToArray();
        // Every typed reason must produce a unique, non-empty message.
        Assert.All(messages, m => Assert.False(string.IsNullOrWhiteSpace(m)));
        Assert.Equal(messages.Length, messages.Distinct().Count());
    }

    [Fact]
    public void HomeAppItem_WithUnavailableReason_UsesTypedMessage()
    {
        var item = new HomeAppItem("test", "Test App", "desc", "icon",
            IsAvailable: false, IsInstalled: false,
            UnavailableReason: HomeAppUnavailableReason.MissingPlatformRuntime);
        Assert.Contains("platform runtime", item.Detail);
        Assert.DoesNotContain("no available native workspace", item.Detail);
    }

    [Fact]
    public void HomeAppItem_WithoutUnavailableReason_FallsBackToAvailabilityNote()
    {
        var item = new HomeAppItem("test", "Test App", "desc", "icon",
            IsAvailable: false, IsInstalled: false,
            AvailabilityNote: "Custom note here.");
        Assert.Equal("Custom note here.", item.Detail);
    }

    [Fact]
    public void HomeAppItem_Available_UsesDescription()
    {
        var item = new HomeAppItem("test", "Test App", "A great app", "icon",
            IsAvailable: true);
        Assert.Equal("A great app", item.Detail);
    }

    [Fact]
    public void Catalogue_MissingSpec_HasNotYetImplementedReason()
    {
        // When a spec in the Standard hub has no matching actual record,
        // the catalogue should produce an item with NotYetImplemented reason.
        var empty = Array.Empty<HomeAppItem>();
        var result = HomeAppHubCatalogue.Catalogue(empty);
        // All standard apps should be unavailable with a typed reason.
        Assert.All(result, app =>
        {
            Assert.False(app.IsAvailable);
            Assert.NotNull(app.UnavailableReason);
        });
    }

    [Fact]
    public void ResolvePlacement_UnknownIdentity_HasUnknownDestinationReason()
    {
        var empty = Array.Empty<HomeAppItem>();
        var resolved = HomeAppHubCatalogue.ResolvePlacement(empty, "reference:nonexistent");
        Assert.False(resolved.IsAvailable);
        Assert.Equal(HomeAppUnavailableReason.UnknownDestination, resolved.UnavailableReason);
    }

    [Fact]
    public void ResolvePlacement_ReferenceToKnownSpec_HasNotYetImplementedReason()
    {
        var empty = Array.Empty<HomeAppItem>();
        // "voice" is a known spec key in the Standard hubs.
        var resolved = HomeAppHubCatalogue.ResolvePlacement(empty, "reference:voice");
        Assert.False(resolved.IsAvailable);
        Assert.Equal(HomeAppUnavailableReason.NotYetImplemented, resolved.UnavailableReason);
    }
}
