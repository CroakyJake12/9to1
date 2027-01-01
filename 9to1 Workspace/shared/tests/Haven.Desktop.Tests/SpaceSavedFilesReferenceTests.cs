using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Application;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Spaces;
using Haven.Infrastructure;
using HavenOS.Apps.Spaces.Builder;
using HavenOS.Files;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Desktop.Tests;

public sealed class SpaceSavedFilesReferenceTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(20);

    [AvaloniaFact]
    public async Task Actual_saved_Builder_row_uses_original_Files_metadata_and_shared_CUI_after_save_and_reopen()
    {
        await using var rig = await Rig.CreateAsync(persistReference: false);
        var page = await rig.OpenAsync();
        await SelectSetupLevelAsync(page, "Advanced");
        await ClickAsync(page, "space-builder-browse-files");
        await ClickAsync(page, "space-builder-attach-files-source");
        Assert.True(page.State.HasChanges);
        await OpenFilesAsync(page);
        Assert.False(Find<Button>(page, "space-builder-inspect-saved-file").IsEffectivelyEnabled);
        var before = rig.Principal.Reads;
        await Assert.ThrowsAsync<InvalidOperationException>(() => page.InspectSavedFilesReferenceAsync(Request(page), rig.Token));
        Assert.Equal(before, rig.Principal.Reads); // Unsaved UI rows never acquire Home or Files authority.
        Assert.Null(Display(page));
        Assert.True(await page.SaveAsync(rig.Token));
        Dispatcher.UIThread.RunJobs();
        var savedReference = Assert.Single(page.State.Draft.ContextReferences);
        var settingsBefore = await File.ReadAllBytesAsync(rig.SettingsPath, rig.Token);
        var filesBefore = await File.ReadAllBytesAsync(rig.DrivePath, rig.Token);

        await ClickAsync(page, "space-builder-inspect-saved-file");
        AssertSharedDisplay(page, savedReference, "saved-reference.txt");
        Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(rig.SettingsPath, rig.Token));
        Assert.Equal(filesBefore, await File.ReadAllBytesAsync(rig.DrivePath, rig.Token));
        Assert.Equal(rig.Body, await File.ReadAllTextAsync(rig.BodyPath, rig.Token));
        await rig.ClosePageAsync(page);

        var reopened = await rig.OpenAsync();
        await OpenFilesAsync(reopened);
        Assert.Equal(savedReference, Assert.Single(reopened.State.Draft.ContextReferences));
        await ClickAsync(reopened, "space-builder-inspect-saved-file");
        AssertSharedDisplay(reopened, savedReference, "saved-reference.txt");
        Find<Button>(reopened, "space-builder-hide-saved-file-reference").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Null(Display(reopened));
    }

    [AvaloniaTheory]
    [InlineData("saved-draft")]
    [InlineData("active-space")]
    [InlineData("removed-context")]
    [InlineData("file-revision")]
    public async Task Actual_saved_caller_refuses_changed_original_owners_without_publishing_or_rewriting_the_draft(string change)
    {
        await using var rig = await Rig.CreateAsync();
        var page = await rig.OpenAsync(); await OpenFilesAsync(page);
        var captured = Request(page);
        var draft = page.State.Draft;
        var current = (await rig.Registry.ReadExistingAsync(rig.SpaceId, rig.Token))!;
        if (change is "saved-draft" or "removed-context")
            await rig.Registry.SaveDraftAsync(current.Id, current.DraftConfiguration! with
            {
                Description = "newer saved draft",
                ContextReferences = change == "removed-context" ? [] : current.DraftConfiguration.ContextReferences
            }, current.Revision, current.DraftConfigurationRevision, current.ActiveConfigurationRevision, rig.Token);
        else if (change == "active-space")
            await rig.Registry.UpdateAsync(current with { Name = "Newer Space" }, current.Revision, rig.Token);
        else await rig.ReplaceFileAsync();
        var settingsBefore = await File.ReadAllBytesAsync(rig.SettingsPath, rig.Token);
        var filesBefore = await File.ReadAllBytesAsync(rig.DrivePath, rig.Token);

        await rig.ExpectFailureAsync(page.InspectSavedFilesReferenceAsync(captured, rig.Token), cause =>
            change == "file-revision"
                ? cause is InvalidOperationException && cause.Message == "The original registered Files item now has another parent, kind or revision."
                : cause is SpaceRequestPolicyBlockedException { Code: "SPACE_REFERENCE_NOT_SAVED" });
        Assert.Null(Display(page));
        Assert.Same(draft, page.State.Draft);
        Assert.Equal(settingsBefore, await File.ReadAllBytesAsync(rig.SettingsPath, rig.Token));
        Assert.Equal(filesBefore, await File.ReadAllBytesAsync(rig.DrivePath, rig.Token));
    }

    [AvaloniaTheory]
    [InlineData("draft-edit")]
    [InlineData("authentication")]
    [InlineData("close")]
    [InlineData("cancel")]
    public async Task Held_actual_authority_read_cannot_publish_after_a_new_draft_authentication_or_page_lifetime(string change)
    {
        await using var rig = await Rig.CreateAsync();
        var page = await rig.OpenAsync(); await OpenFilesAsync(page);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(rig.Token);
        rig.Principal.Arm();
        var inspection = page.InspectSavedFilesReferenceAsync(Request(page), caller.Token);
        Task? close = null;
        string? newerDraftStatus = null;
        try
        {
            await rig.Principal.Entered.Task.WaitAsync(Bound, rig.Token);
            Assert.False(inspection.IsCompleted);
            if (change == "draft-edit")
            {
                Assert.True(page.TryEdit(SpaceBuilderField.Description, "Keep this newer unsaved description"));
                newerDraftStatus = page.State.StatusMessage;
            }
            if (change == "authentication") rig.Principal.Deny = true;
            if (change == "cancel") caller.Cancel();
            if (change == "close")
            {
                page.RequestRetirement();
                close = page.CloseAndDrainAsync();
                Assert.False(close.IsCompleted); // The physical source task remains owed despite cancellation.
            }
            rig.Principal.Release.TrySetResult();
            await rig.ExpectFailureAsync(inspection, cause => change switch
            {
                "authentication" => cause is SpaceRequestPolicyBlockedException { Code: "SPACE_POLICY_PROFILE_UNAVAILABLE" },
                "close" or "cancel" => cause is OperationCanceledException cancellation && cancellation.CancellationToken.IsCancellationRequested,
                _ => cause is SpaceRequestPolicyBlockedException { Code: "SPACE_REFERENCE_PRESENTATION_CHANGED" } ||
                    cause is InvalidOperationException { Message: "The original conversation presentation was replaced." }
            });
            if (close is not null) await rig.ObserveCloseAsync(close);
            Assert.Null(Display(page));
            if (change == "draft-edit")
            {
                Assert.Equal("Keep this newer unsaved description", page.State.Draft.Description);
                Assert.Equal(newerDraftStatus, page.State.StatusMessage);
            }
        }
        finally { rig.Principal.Release.TrySetResult(); rig.Principal.Deny = false; }
    }

    [AvaloniaFact]
    public async Task Display_is_withdrawn_when_the_current_draft_or_expert_section_changes()
    {
        await using var rig = await Rig.CreateAsync();
        var page = await rig.OpenAsync(); await OpenFilesAsync(page);
        await ClickAsync(page, "space-builder-inspect-saved-file"); Assert.NotNull(Display(page));
        Assert.True(page.TryEdit(SpaceBuilderField.Description, "new draft"));
        Dispatcher.UIThread.RunJobs(); Assert.Null(Display(page));
        Assert.True(await page.DiscardChangesAsync(rig.Token));
        await OpenFilesAsync(page);
        await ClickAsync(page, "space-builder-inspect-saved-file"); Assert.NotNull(Display(page));
        await ClickAsync(page, "space-builder-expert-details");
        Assert.Null(Display(page));
    }

    private static SpaceBuilderSavedFilesReferenceRequest Request(SpaceBuilderPage page)
    {
        var state = page.State; var context = Assert.Single(state.Draft.ContextReferences);
        return new(new(state.SpaceId, state.SpaceRevision!.Value, context, Guid.Parse(context.RevisionToken!)),
            state.DraftRevision!.Value, state.ActiveRevision!.Value);
    }
    private static Control? Display(SpaceBuilderPage page) => page.GetVisualDescendants().OfType<ContentControl>()
        .FirstOrDefault(control => control.Name == "space-builder-saved-file-reference") is { IsVisible: true, Content: Control content }
            ? content : null;
    private static void AssertSharedDisplay(SpaceBuilderPage page, SpaceContextReference reference, string name)
    {
        var display = Assert.IsAssignableFrom<Control>(Display(page));
        var rendered = display.GetVisualDescendants().Prepend(display).OfType<TextBlock>()
            .Single(control => control.Name == "artifact-" + reference.ContextId.ToString("N") ||
                AutomationProperties.GetAutomationId(control) == "artifact-" + reference.ContextId.ToString("N"));
        Assert.Equal(name + " · Files file", rendered.Text);
        Assert.Equal("Referenced artifact: " + name, AutomationProperties.GetName(rendered));
        Assert.DoesNotContain(display.GetVisualDescendants().OfType<TextBlock>(), control =>
            control.Text?.Contains("PRIVATE BODY", StringComparison.Ordinal) == true);
    }
    internal static async Task SelectSetupLevelAsync(SpaceBuilderPage page, string label)
    {
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(page));
        window.UpdateLayout();
        var levels = Find<ComboBox>(page, "space-builder-view");
        Assert.True(levels.IsEffectivelyEnabled && levels.IsEffectivelyVisible);
        int index = levels.Items.IndexOf(label);
        Assert.True(index >= 0, label + " is missing from Space setup.");
        levels.SelectedIndex = index;
        await page.Host.CaptureOriginalActionSettlement(page.Show!).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(label, page.State.EditorView.ToString());
    }

    private static async Task OpenFilesAsync(SpaceBuilderPage page)
    { await SelectSetupLevelAsync(page, "Expert"); await ClickAsync(page, "space-builder-expert-files"); }
    private static T Find<T>(SpaceBuilderPage page, string id) where T : Control => page.GetVisualDescendants().Prepend(page)
        .OfType<T>().Single(control => control.Name == id || AutomationProperties.GetAutomationId(control) == id);
    private static async Task ClickAsync(SpaceBuilderPage page, string id)
    {
        (TopLevel.GetTopLevel(page) as Window)?.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var button = Find<Button>(page, id); Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await page.Host.CaptureOriginalActionSettlement(page.Show!).WaitAsync(Bound, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(page));
        window.UpdateLayout();
        if (id == "space-builder-inspect-saved-file")
        {
            var host = Find<ContentControl>(page, "space-builder-saved-file-reference");
            Assert.True(host.IsEffectivelyVisible);
            Assert.IsAssignableFrom<Control>(host.Content);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "saved-files-reference-" + Guid.NewGuid().ToString("N"));
        internal CancellationToken Token => TestContext.Current.CancellationToken;
        internal readonly PrincipalSource Principal = new();
        internal HomeNativeWindowsComposition Home = null!;
        internal VersionedAtomicSettingsStore Settings = null!;
        internal SpaceRegistry Registry = null!;
        internal NativeFilesWorkspaceAuthority Authority = null!;
        internal NativeFilesWorkspace Workspace = null!;
        internal OriginalSpaceRequestPolicySource Source = null!;
        internal Guid SpaceId;
        internal string Body => "PRIVATE BODY: the shared reference display must never read or render this text.";
        internal string BodyPath = "";
        internal string SettingsPath => Path.Combine(_root, "settings.json");
        internal string DrivePath => Path.Combine(Workspace.Configuration.RootDirectory, ".9to1-files", "drive.json");
        private ServiceProvider _services = null!;
        private FilesUploadedContent _file = null!;
        private readonly List<(SpaceBuilderPage Page, Window Window)> _pages = [];
        private readonly HashSet<(Type Type, string Message)> _expectedFailures = [];

        internal static async Task<Rig> CreateAsync(bool persistReference = true)
        {
            var rig = new Rig();
            try
            {
                var paths = new Paths(rig._root);
                rig.Settings = new(paths); rig.Registry = new(rig.Settings);
                var space = await rig.Registry.CreateAsync("Saved Files metadata", cancellationToken: rig.Token);
                rig.SpaceId = space.Id;
                var evidence = new SpacesLocalStoreEvidenceProvider(rig.Settings);
                NativeFilesWorkspaceService? files = null; FilesArtifactResourceResolver? resolver = null;
                rig.Home = new(new FileHomeCoreStateStore(Path.Combine(rig._root, "home.json")), rig.Principal, paths,
                    new("saved-files-reference-test." + Guid.NewGuid().ToString("N")),
                    originalActionPolicies: [new FilesNativeBrowserActionPolicySource()],
                    configureOriginalStores: identity =>
                    {
                        files = new(identity.StateStore, identity.Profiles);
                        return new([files, evidence], new Dictionary<Type, object>
                        {
                            [typeof(NativeFilesWorkspaceService)] = files,
                            [typeof(IVersionedSettingsStore)] = rig.Settings,
                            [typeof(SpacesLocalStoreEvidenceProvider)] = evidence
                        });
                    },
                    configureOriginalResolvers: ownership =>
                    {
                        rig.Authority = new(files!, ownership.Identity.Profiles, ownership.Ownership);
                        resolver = new(rig.Authority);
                        return new([resolver], new Dictionary<Type, object>
                        { [typeof(NativeFilesWorkspaceAuthority)] = rig.Authority, [typeof(FilesArtifactResourceResolver)] = resolver });
                    });
                await rig.Home.StartOriginalAsync();
                var storeId = (await rig.Settings.ExportAsync(rig.Token)).StoreIdentity!.StoreId.ToString("D");
                var import = await rig.Home.LocalStoreOwnership.RequestImportAsync("spaces", storeId, "saved-reference-fixture", rig.Token);
                Assert.NotNull(import.RequestId);
                Assert.True((await rig.Home.Permissions.DecideAsync(import.RequestId!, HomeApprovalChoice.Accept,
                    cancellationToken: rig.Token)).Succeeded);
                await rig.Home.LocalStoreOwnership.CompleteImportAsync(import.RequestId!, rig.Token);

                var empty = Path.Combine(rig._root, "explicit-empty-files"); Directory.CreateDirectory(empty);
                var configured = await files!.ConfigureNewAsync(empty, rig.Home.LocalStoreOwnership, rig.Token);
                rig.Workspace = await rig.Authority.GetCurrentAsync(configured.Configuration.StoreId, rig.Token)
                    ?? throw new InvalidOperationException("The fixture's original Files workspace is unavailable.");
                var services = new ServiceCollection();
                services.AddSingleton(rig.Home); services.AddSingleton(rig.Registry);
                services.AddSingleton<IVersionedSettingsStore>(rig.Settings);
                services.AddSingleton<IHomeCoreStateStore>(rig.Home.StateStore);
                services.AddSingleton(rig.Home.Profiles);
                services.AddSingleton<IAuthenticatedResourceActorSource>(rig.Home.Profiles);
                services.AddSingleton(rig.Home.Resources); services.AddSingleton(rig.Home.Broker);
                services.AddSingleton(files); services.AddSingleton(rig.Authority); services.AddSingleton(resolver!);
                services.AddFilesNativeHost(); services.AddSingleton<OriginalSpaceRequestPolicySource>();
                rig._services = services.BuildServiceProvider();
                rig.Source = rig._services.GetRequiredService<OriginalSpaceRequestPolicySource>();
                await rig.UploadAsync();
                if (persistReference)
                {
                    var choices = await rig.Source.GetOriginalFilesContextChoicesAsync(rig.Registry, space.Id, space.Revision,
                        () => true, body => body(), rig.Token);
                    var choice = Assert.Single(choices, item => item.Id.EndsWith(rig._file.FileId.Value.ToString("D"), StringComparison.Ordinal));
                    var reference = await rig.Source.ResolveOriginalFilesContextChoiceAsync(choice.Input, rig.Registry,
                        space.Id, space.Revision, () => true, body => body(), rig.Token);
                    await rig.Registry.SaveDraftAsync(space.Id, SpaceConfigurationDocument.From(space) with { ContextReferences = [reference] },
                        space.Revision, space.DraftConfigurationRevision, space.ActiveConfigurationRevision, rig.Token);
                }
                return rig;
            }
            catch { await rig.DisposeAsync(); throw; }
        }
        private async Task UploadAsync()
        {
            var folder = Workspace.Configuration.AppFolders["write"];
            var directory = (await Workspace.Directories.ResolveProfileAsync(Guid.Parse(Workspace.Actor.ProfileId), "write", Token)).Value!.DirectoryPath;
            BodyPath = Path.Combine(directory, "saved-reference.txt"); var bytes = Encoding.UTF8.GetBytes(Body);
            await File.WriteAllBytesAsync(BodyPath, bytes, Token);
            var parent = (await Workspace.Provider.GetAsync(folder, Token)).Value!;
            _file = new(HostedItemId.New(), folder, "saved-reference.txt", "text/plain", new(Guid.NewGuid()), null,
                Workspace.Actor.ActorId, DateTimeOffset.UtcNow, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), "saved-reference.txt");
            var authority = await Authority.CaptureCommitAuthorityAsync(Workspace.Actor, Workspace.Provider, () => true, Token);
            Assert.True((await Workspace.Provider.CommitUploadedContentAsync(_file,
                [new(folder, parent.CurrentRevisionId)], authority, Token)).IsSuccess);
        }
        internal async Task ReplaceFileAsync()
        {
            var folder = _file.ParentFolderId ?? throw new InvalidOperationException("The fixture file has no original parent.");
            var parent = (await Workspace.Provider.GetAsync(folder, Token)).Value!;
            var current = (await Workspace.Provider.GetAsync(_file.FileId, Token)).Value!;
            var replacement = _file with { RevisionId = new(Guid.NewGuid()), ExpectedRevision = current.CurrentRevisionId };
            var authority = await Authority.CaptureCommitAuthorityAsync(Workspace.Actor, Workspace.Provider, () => true, Token);
            Assert.True((await Workspace.Provider.CommitUploadedContentAsync(replacement,
                [new(_file.FileId, current.CurrentRevisionId), new(folder, parent.CurrentRevisionId)], authority, Token)).IsSuccess);
        }
        internal async Task<SpaceBuilderPage> OpenAsync()
        {
            var page = new SpaceBuilderPage(Registry, SpaceId, new PresentationOnlyReadiness());
            page.BindOriginalFilesContextSource(Source);
            var window = new Window { Width = 1200, Height = 1000, Content = page };
            _pages.Add((page, window)); window.Show(); await page.ActivateAsync(Token); return page;
        }
        internal async Task ExpectFailureAsync(Task actual, Func<Exception, bool> expected)
        {
            var error = await Record.ExceptionAsync(() => actual.WaitAsync(Bound, Token)); Assert.NotNull(error);
            var causes = Causes(actual.Exception ?? error).ToArray();
            Assert.All(causes, cause => Assert.True(expected(cause), "Unexpected operation failure: " + cause));
            foreach (var cause in causes) _expectedFailures.Add((cause.GetType(), cause.Message));
        }
        internal async Task ObserveCloseAsync(Task close)
        {
            var error = await Record.ExceptionAsync(() => close.WaitAsync(Bound, Token));
            if (error is null) return;
            Assert.All(Causes(close.Exception ?? error), cause =>
                Assert.True(_expectedFailures.Contains((cause.GetType(), cause.Message)), "Unexpected close failure: " + cause));
        }
        internal async Task ClosePageAsync(SpaceBuilderPage page)
        {
            var row = _pages.Single(item => ReferenceEquals(item.Page, page));
            await ObserveCloseAsync(page.CloseAndDrainAsync()); row.Window.Content = null; row.Window.Close(); _pages.Remove(row);
        }
        public async ValueTask DisposeAsync()
        {
            Principal.Release.TrySetResult(); Principal.Deny = false;
            try
            {
                foreach (var row in _pages.ToArray()) await ClosePageAsync(row.Page);
            }
            finally
            {
                try { if (Home is not null) await Home.CloseAndDrainAsync(); }
                finally
                {
                    if (_services is not null) await _services.DisposeAsync();
                    if (Directory.Exists(_root)) Directory.Delete(_root, true);
                }
            }
        }
        private static IEnumerable<Exception> Causes(Exception error) => error is AggregateException group
            ? group.InnerExceptions.SelectMany(Causes) : [error];
    }
    private sealed class PrincipalSource : ITrustedHostPrincipalSource
    {
        private int _armed;
        internal bool Deny;
        internal int Reads;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Arm() => Interlocked.Exchange(ref _armed, 1);
        public async ValueTask<string?> GetPrincipalAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Reads);
            var original = await new OperatingSystemPrincipalSource().GetPrincipalAsync(token);
            if (Interlocked.Exchange(ref _armed, 0) != 0)
            { Entered.TrySetResult(); await Release.Task; } // Controlled genuine source task deliberately outlives cancellation.
            return Deny ? null : original;
        }
    }
    private sealed class PresentationOnlyReadiness : ICuiSceneReadiness
    {
        public ValueTask<CuiSceneAvailability> CheckAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); return new(new CuiSceneAvailability(CuiSceneAvailabilityState.Ready, "REFERENCE_FIXTURE", "Disposable native presentation only.")); }
    }
    private sealed record Paths(string DataDirectory) : IAppPaths
    {
        public string DatabasePath => Path.Combine(DataDirectory, "unused.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "browser");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");
    }
}
