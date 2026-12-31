using System.Xml.Linq;
using CakeOS.Cui;
using CakeOS.Cui.Language;
using HavenOS.Files.NativeUI;

namespace HavenOS.Files.NativeUI.Tests;

public sealed class FilesDonorLayoutTests
{
    [Fact]
    public void Authored_Files_shell_keeps_one_item_owner_with_view_controls_and_contextual_details()
    {
        using var stream = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream("HavenOS.Files.NativeUI.UI.FilesBrowser.cui");
        Assert.NotNull(stream);
        var doc = XDocument.Load(stream);
        XElement Find(string id) => Assert.Single(doc.Descendants(), element => (string?)element.Attribute("id") == id);
        var shell = Find("files-browser-shell");
        var main = Find("files-main-shell");
        var bar = Find("files-command-bar");
        var location = Find("files-location-row");
        var navigation = Find("files-navigation");
        var commands = Find("files-command-row");
        var content = Find("files-content-layout");
        var status = Find("files-status-bar");
        // Long paths must not push New or the selected item's actions out
        // of reach. The folder navigation and file actions have separate rows.
        Assert.Equal("1fr", (string?)shell.Attribute("RowSizes"));
        Assert.Equal("{Binding ShellColumns}", (string?)shell.Attribute("ColumnSizes"));
        Assert.Same(shell, Find("files-sidebar").Parent);
        Assert.Same(shell, main.Parent);
        Assert.Equal("{Binding MainColumn}", (string?)main.Attribute("Column"));
        Assert.Equal("Auto 1fr Auto", (string?)main.Attribute("RowSizes"));
        Assert.Same(main, bar.Parent);
        Assert.Equal("Auto Auto", (string?)bar.Attribute("RowSizes"));
        Assert.Same(bar, location.Parent);
        Assert.Equal("1fr Auto", (string?)location.Attribute("ColumnSizes"));
        Assert.Same(location, navigation.Parent);
        Assert.Same(location, Find("files-search-bar").Parent);
        Assert.Equal("1", (string?)Find("files-search-bar").Attribute("Column"));
        Assert.Same(bar, commands.Parent);
        Assert.Equal("1", (string?)commands.Attribute("Row"));
        Assert.Equal("1fr Auto", (string?)commands.Attribute("ColumnSizes"));
        Assert.Same(commands, Find("files-action-group").Parent);
        Assert.Same(commands, Find("files-view-group").Parent);
        Assert.Same(Find("files-action-group"), Find("files-new").Parent);
        Assert.Same(Find("files-action-group"), Find("files-item-actions").Parent);
        Assert.Equal("True", (string?)navigation.Attribute("HorizontalScrolling"));
        Assert.Same(navigation, Find("files-address").Parent);
        Assert.Equal("32", (string?)Find("files-address").Attribute("Height"));
        foreach (var (id, command, enabled) in new[]
        {
            ("back", "Back", "CanBack"), ("forward", "Forward", "CanForward"),
            ("up", "Up", "CanUp"), ("refresh", "Refresh", "CanNavigate")
        })
        {
            var button = Find("files-" + id);
            Assert.Same(navigation, button.Parent);
            Assert.Equal("9to1.Files." + command, (string?)button.Attribute("Action"));
            Assert.Equal("{Binding " + enabled + "}", (string?)button.Attribute("Interactive"));
            Assert.Equal("32", (string?)button.Attribute("MinHeight"));
            Assert.False(string.IsNullOrWhiteSpace((string?)button.Attribute("AccessibleName")));
        }
        Assert.Same(main, content.Parent);
        Assert.Equal("1", (string?)content.Attribute("Row"));
        Assert.Same(content, Find("files-details-pane").Parent);
        Assert.Same(main, status.Parent);
        Assert.Equal("2", (string?)status.Attribute("Row"));
        Assert.Same(status, Find("files-status").Parent);
        Assert.Equal("{Binding Status}", (string?)Find("files-status").Attribute("Text"));
        Assert.Equal("{Binding SidebarWidth}", (string?)Find("files-sidebar").Attribute("Width"));
        Assert.Equal("{Binding SidebarVisible}", (string?)Find("files-sidebar").Attribute("IsVisible"));
        Assert.Equal("{Binding DetailsShown}", (string?)Find("files-details-pane").Attribute("IsVisible"));
        Assert.Equal("List", (string?)Find("files-canonical-list").Attribute("Type"));
        Assert.Equal("30", (string?)Find("files-list-header").Attribute("Height"));
        Assert.Equal("{Binding ItemColumns}", (string?)Find("files-list-header").Attribute("ColumnSizes"));
        Assert.Equal("{Binding ListHeaderVisible}", (string?)Find("files-list-header").Attribute("IsVisible"));
        Assert.Equal("{Binding ListMargin}", (string?)Find("files-canonical-list").Attribute("Margin"));
        Assert.Equal("32", (string?)Find("files-status").Parent!.Attribute("MinHeight"));
        Assert.Equal("9to1.Files.View.List", (string?)Find("files-view-list").Attribute("Action"));
        Assert.Equal("9to1.Files.View.Grid", (string?)Find("files-view-grid").Attribute("Action"));
        Assert.Equal("9to1.Files.Open", (string?)Find("files-details-open").Attribute("Action"));
        Assert.Equal("{Binding ReviewVisible}", (string?)Find("files-review-panel").Attribute("IsVisible"));
        Assert.Equal("Availability", (string?)Find("files-availability-heading").Attribute("Text"));
        Assert.Single(doc.Descendants("Input"), element => (string?)element.Attribute("Type") == "List");
        Assert.Equal("True", (string?)Assert.Single(doc.Descendants("Page")).Attribute("OwnsBackdrop"));
        Assert.Contains(doc.Descendants("Action"), action => (string?)action.Attribute("name") == "OpenSidebarFolder" &&
            (string?)action.Attribute("command") == "9to1.Files.OpenSidebarFolder");
        Assert.Equal("9to1.Files.Preview", (string?)Find("files-preview").Attribute("Action"));
        Assert.Equal("{Binding CanPreviewText}", (string?)Find("files-preview").Attribute("Interactive"));
        Assert.Equal("9to1.Files.Apply", (string?)Find("files-apply").Attribute("Action"));
        Assert.Equal("{Binding CanApply}", (string?)Find("files-apply").Attribute("Interactive"));
        Assert.Equal("{Binding SelectedRootIndex, Mode=TwoWay}", (string?)Find("files-root-selector").Attribute("SelectedIndex"));
        Assert.Equal("9to1.Files.Drive.Connect", (string?)Find("files-compact-drive").Attribute("Action"));
        Assert.Equal("{Binding DriveHasGrant}", (string?)Find("files-drive-google-disconnect").Attribute("IsVisible"));
        foreach (var (id, command, shown) in new[]
        {
            ("drive-cancel", "Drive.Cancel", "ShowDriveCancel"), ("drive-retry", "Drive.Retry", "ShowDriveRetry"),
            ("drive-sign-in-once", "Drive.ConnectOnce", "ShowDriveTabSignIn"), ("load-more", "More", "ShowMoreItems")
        })
        {
            var button = Find("files-" + id);
            Assert.Same(status, button.Parent!.Parent);
            Assert.Equal("9to1.Files." + command, (string?)button.Attribute("Action"));
            Assert.Equal("{Binding " + shown + "}", (string?)button.Attribute("IsVisible"));
        }
        using var artwork = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream("HavenOS.Files.NativeUI.Assets.FolderIcon.png");
        Assert.NotNull(artwork);
    }

    [Theory]
    [InlineData("FilesBrowser.cui")]
    [InlineData("FilesDetailsRow.cui")]
    public void Canonical_Files_documents_have_no_parser_errors_or_duplicate_stable_identities(string file)
    {
        using var stream = typeof(FilesNativeBrowserSurface).Assembly.GetManifestResourceStream("HavenOS.Files.NativeUI.UI." + file);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var parser = new CuiRichParser();
        var document = parser.Parse(reader.ReadToEnd(), file);
        Assert.NotEmpty(document.Components);
        Assert.DoesNotContain(parser.Diagnostics.Diagnostics, diagnostic => diagnostic.Severity == CuiDiagnosticSeverity.Error);
    }
}
