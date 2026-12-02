using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Haven.Application;
using Haven.Application.Games;
using Haven.Browser;
using Haven.Core;
using Haven.Desktop.Services;
using Haven.Desktop.Views.Pages.Games;
using HavenOS.Apps.Browse;
using HavenOS.Files.NativeHost;
using HavenOS.Home.Core;
using HavenOS.Home.NativeUI;
using HavenOS.Home.PermissionsTrustNotifications;
using Microsoft.Extensions.DependencyInjection;
using static Haven.Desktop.Tests.GamesNativeProjectTaskInput;
using HomePermissionRequest = HavenOS.Home.PermissionsTrustNotifications.HomePermissionRequest;

namespace Haven.Desktop.Tests;

/// <summary>
/// Separate opt-in preflight and productive native qualification. Both use a new
/// actual native Home/profile and the production Games factory. Preflight never
/// invokes a provider catalogue, model or task producer. Productive evidence must
/// come from the configured local provider and its actual canonical Task/Run.
/// </summary>
internal static class GamesNativeProjectTaskProbe
{
    private const string SourceName = "main.gd";
    private const string FixtureTitle = "Disposable native Games project-agent fixture";
    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    internal sealed record Options(bool Productive, string? ProviderId, string? Endpoint, string? ModelKey,
        string? CustodyEvidencePath, string? CustodyEvidenceSha256)
    {
        internal static Options Read(bool productive)
        {
            var provider = Environment.GetEnvironmentVariable("HAVEN_GAMES_AGENT_PROVIDER");
            var endpoint = Environment.GetEnvironmentVariable("HAVEN_GAMES_AGENT_ENDPOINT");
            var model = Environment.GetEnvironmentVariable("HAVEN_GAMES_AGENT_MODEL_KEY");
            var custody = Environment.GetEnvironmentVariable("HAVEN_GAMES_AGENT_CUSTODY_EVIDENCE");
            if (string.IsNullOrWhiteSpace(provider)) provider = null;
            if (string.IsNullOrWhiteSpace(endpoint)) endpoint = null;
            if (string.IsNullOrWhiteSpace(model)) model = null;
            if (string.IsNullOrWhiteSpace(custody)) custody = null;
            if ((string.IsNullOrWhiteSpace(provider)) != string.IsNullOrWhiteSpace(endpoint))
                throw new InvalidDataException("Supply both the actual local provider ID and endpoint, or neither for setup-only preflight.");
            if (productive)
            {
                Require(Environment.GetEnvironmentVariable("HAVEN_GAMES_AGENT_PRODUCTIVE_ACK") == "1",
                    "The productive probe requires the runner's explicit model-use opt-in after real custody is arranged.");
                Require(!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(endpoint) && !string.IsNullOrWhiteSpace(model),
                    "Productive qualification requires the real provider, endpoint and exact observed model key.");
                Require(!string.IsNullOrWhiteSpace(custody) && Path.IsPathFullyQualified(custody) && File.Exists(custody),
                    "Retain the runner's actual custody evidence file before productive qualification. This locator alone grants no GPU authority.");
            }
            return new(productive, provider, endpoint, model, custody, custody is null ? null : HashFile(custody));
        }
    }

    internal static async Task RunAsync(string captureDirectory, bool productive, CancellationToken cancellationToken,
        bool reviewedEdit = false, string? godotExecutable = null)
    {
        Dispatcher.UIThread.VerifyAccess(); GamesNativeWorkflowProbe.VerifyPrivateDisplay();
        Require(OperatingSystem.IsLinux() && Path.IsPathFullyQualified(captureDirectory),
            "Use the actual private Linux X11 display and an absolute evidence directory.");
        var options = Options.Read(productive);
        Require(!reviewedEdit || productive, "Reviewed editing requires the actual productive model route.");
        if (reviewedEdit)
            Require(!string.IsNullOrWhiteSpace(godotExecutable) && Path.IsPathFullyQualified(godotExecutable)
                && File.Exists(godotExecutable), "The explicit edit/runtime scenario requires the installed absolute Godot executable.");
        var started = DateTimeOffset.UtcNow;
        var root = Path.Combine(captureDirectory, "games-native-agent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(6));
        var token = deadline.Token;
        using var appLifetime = new CancellationTokenSource();
        using var hostLifetime = new CancellationTokenSource();
        var actions = new List<object>(); var captures = new List<object>(); var reviews = new List<object>();
        var cleanup = new List<string>(); var input = new GamesNativeProjectTaskInput(root, actions, captures);
        var previousEngineEnvironment = new Dictionary<string, string?>();
        var reviewed = new HashSet<string>(StringComparer.Ordinal);
        var fixtureHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        string[]? admittedProjectFileSet = null;
        var literal = "GAME_SOURCE_" + Guid.NewGuid().ToString("N");
        var editBefore = "BEFORE_" + Guid.NewGuid().ToString("N");
        var editAfter = "AFTER_" + Guid.NewGuid().ToString("N");
        GamesNativeProjectTaskComposition? composition = null;
        GamesBrowseAppContentSession? session = null;
        GamesNativeProjectTaskEditProbe? editProbe = null;
        GamesNativeProjectTaskEditValidation.Receipt? editValidation = null;
        object? editReceipt = null;
        ProviderExecutionContext? editAcknowledgement = null;
        TaskExecutionSnapshot? editTerminal = null;
        string? reviewedEditSourceSha256 = null;
        var editedSourceAccepted = false;
        var engineValidationEntered = false;
        GamesWorkspacePage? page = null; Window? window = null;
        string? project = null;
        Exception? failure = null;
        ProviderExecutionContext? acknowledged = null, sourceReviewAcknowledgement = null, stopAcknowledgement = null;
        TaskExecutionSnapshot? sourceReviewTerminal = null;
        Guid? sourceReplyMessageId = null;
        string? sourceReplySha256 = null;
        TaskExecutionSnapshot? beforeStop = null, afterStop = null;
        ProviderModelDescriptor? chosenModel = null;
        var preflight = false; var catalogue = false; var productiveRead = false; var stopped = false;
        var bound = false; var sourcePreserved = false;
        var taskRouteObserved = false;
        string? transcriptHash = null; var transcriptCharacters = 0;

        T Control<T>(string key) where T : Control => page!.GetVisualDescendants().OfType<T>()
            .Single(control => control.Name == "games-" + key);
        string? Label(string key) => page?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(control => control.Name == "games-" + key)?.Text;
        IGamesProjectTaskSession Tasks() => typeof(GamesWorkspacePage).GetField("_projectTasks", PrivateInstance)?.GetValue(page)
            as IGamesProjectTaskSession ?? throw new InvalidOperationException("The real Games project-task borrower is unavailable.");
        Task? PageAction() => page is null ? null : typeof(GamesWorkspacePage).GetField("_action", PrivateInstance)?.GetValue(page) as Task;
        GodotSourceSnapshot? Source() => page is null ? null : typeof(GamesWorkspacePage).GetField("_source", PrivateInstance)?.GetValue(page) as GodotSourceSnapshot;
        void VerifyFixtureSource()
        {
            Require(project is not null, "The fixture source has not been created.");
            if (admittedProjectFileSet is not null)
                Require(ProjectFileSet().SequenceEqual(admittedProjectFileSet, StringComparer.Ordinal),
                    "The project task created or removed a file outside the reviewed fixture source set.");
            foreach (var file in fixtureHashes)
                Require(HashFile(Path.Combine(project!, file.Key)) == file.Value, "The project task changed fixture source: " + file.Key);
            Require(page is null || !page.HasDirtySource, "The agent introduced an unreviewed Games source draft.");
        }
        void AdmitEngineMetadata()
        {
            Require(reviewedEdit && editedSourceAccepted && engineValidationEntered && project is not null,
                "Engine output admission requires the reviewed source transition and actual validation phase.");
            var current = GamesNativeProjectTaskEditValidation.ProjectFileHashes(project!);
            foreach (var original in fixtureHashes)
                Require(current.TryGetValue(original.Key, out var hash) && hash == original.Value,
                    "The reviewed task or engine changed an unrelated admitted source: " + original.Key);
            foreach (var entry in current.Where(item => !fixtureHashes.ContainsKey(item.Key)))
            {
                Require(entry.Key.StartsWith(".godot/", StringComparison.Ordinal)
                    || entry.Key.EndsWith(".gd.uid", StringComparison.Ordinal) && fixtureHashes.ContainsKey(entry.Key[..^4]),
                    "An unexpected authored file appeared during engine validation: " + entry.Key);
                fixtureHashes.Add(entry.Key, entry.Value);
            }
            admittedProjectFileSet = current.Keys.Order(StringComparer.Ordinal).ToArray();
        }
        string[] ProjectFileSet()
        {
            var files = new List<string>(); var directories = new Stack<string>(); directories.Push(project!);
            while (directories.TryPop(out var directory))
            {
                Require((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0,
                    "The fixture project directory became a filesystem link.");
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    var attributes = File.GetAttributes(entry);
                    Require((attributes & FileAttributes.ReparsePoint) == 0, "A project entry became a filesystem link; source integrity is unqualified.");
                    if ((attributes & FileAttributes.Directory) != 0) directories.Push(entry);
                    else files.Add(Path.GetRelativePath(project!, entry).Replace('\\', '/'));
                }
            }
            return files.Order(StringComparer.Ordinal).ToArray();
        }

        async Task ReviewHomeAsync(bool binding, CancellationToken operationToken)
        {
            var actual = composition ?? throw new InvalidOperationException("The real Home is not retained.");
            var snapshot = await actual.Home.Permissions.GetSnapshotAsync(cancellationToken: operationToken);
            Require(snapshot.Grants.Count == 0, "A persistent trust grant appeared in the disposable profile; the probe only reviews individual actions.");
            if (snapshot.PendingRequests.Count == 0) return;
            Require(snapshot.PendingRequests.Count == 1, "More than one Home request is pending; do not guess which action to accept.");
            var request = snapshot.PendingRequests[0];
            Require(!reviewed.Contains(request.RequestId), "An already reviewed request remained pending; do not issue another decision.");
            var allowedAction = binding
                ? request.Scope.ActionName is HomeDeveloperProjectReadAdmissionSource.ReadAction or HomeDeveloperProjectSetupPermissionSource.SetupAction
                : request.Scope.ActionName == HomeColdProjectReadReconciliation.ReadAction;
            Require(allowedAction && request.Scope.TargetAppId == "dev" && !request.Scope.IncludesAllObjects
                && request.Scope.Objects.Count == 1 && request.Impact.ResourceBinding?.OriginalActor == actual.Actor
                && request.Policy.RequiresPerActionApproval && request.State == HomePermissionRequestState.PendingApproval,
                "The actual Home request is not the exact expected fixture READ/setup action and actor.");
            var expectedKind = request.Scope.ActionName switch
            {
                HomeDeveloperProjectReadAdmissionSource.ReadAction => "dev.project.source",
                HomeDeveloperProjectSetupPermissionSource.SetupAction => "dev.project.destination",
                HomeColdProjectReadReconciliation.ReadAction => "dev.project.current",
                _ => throw new InvalidOperationException("Unexpected Home review action.")
            };
            Require(request.Scope.Objects[0].ObjectType == expectedKind
                && !string.IsNullOrWhiteSpace(request.Scope.Objects[0].ObjectId), "The Home request has an unexpected resource scope.");
            var scopes = request.Impact.ResourceBinding!.Scopes;
            Require(scopes.Count == 1 && scopes[0].Kind == expectedKind && scopes[0].Id == request.Scope.Objects[0].ObjectId
                && !string.IsNullOrWhiteSpace(scopes[0].Revision)
                && scopes[0].Access == (binding && request.Scope.ActionName == HomeDeveloperProjectSetupPermissionSource.SetupAction
                    ? ResourceAccess.Write : ResourceAccess.Read), "The actual Home request's original resource binding differs from the reviewed scope.");
            if (binding)
                Require(request.Impact.ChangePreview?.Contains("at " + project + ".", StringComparison.Ordinal) == true,
                    "The genuine source/setup preview does not name the exact isolated project root.");
            else
                Require(Tasks().State.BoundRoot == project && Source()?.RelativePath == SourceName
                    && Source()?.Sha256 == fixtureHashes[SourceName],
                    "The exact saved Games project/source changed before canonical project READ review.");
            Require(await actual.Home.Profiles.GetCurrentAsync(operationToken) == actual.Actor,
                "The original native Home actor changed before review.");
            // The product presenter, not this fixture, must open/focus the request.
            // An absent presenter is a real product failure, never repaired here.
            var reviewWindow = actual.Approvals.OriginalWindow;
            var surface = actual.Approvals.OriginalSurface;
            var shown = surface is null ? null : typeof(HomeApprovalCuiSurface).GetProperty("CurrentRequest", PrivateInstance)?.GetValue(surface)
                as HomePermissionRequest;
            if (reviewWindow is not { IsVisible: true } || surface is null || shown?.RequestId != request.RequestId) return;
            Require(ReferenceEquals(reviewWindow.Content, surface), "Home's original review surface was replaced.");
            await input.VerifyWindowAsync(reviewWindow, operationToken);
            await input.CaptureAsync(reviewWindow, "review-" + reviews.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), operationToken);
            var fresh = (await actual.Home.Permissions.GetSnapshotAsync(cancellationToken: operationToken)).PendingRequests;
            shown = typeof(HomeApprovalCuiSurface).GetProperty("CurrentRequest", PrivateInstance)?.GetValue(surface) as HomePermissionRequest;
            Require(fresh.Count == 1 && JsonSerializer.Serialize(fresh[0]) == JsonSerializer.Serialize(request)
                && JsonSerializer.Serialize(shown) == JsonSerializer.Serialize(request),
                "The displayed or canonical request changed before native acceptance.");
            var accept = surface.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Accept once"));
            await input.ClickAsync(reviewWindow, accept, operationToken);
            var observedAt = Stopwatch.StartNew();
            HomePermissionRequestState state;
            do
            {
                var authorization = await actual.Home.Permissions.GetAuthorizationAsync(request.RequestId, operationToken);
                state = authorization.State;
                if (state != HomePermissionRequestState.PendingApproval) break;
                Require(observedAt.Elapsed < TimeSpan.FromSeconds(20), "The original Home decision was not acknowledged.");
                await Task.Delay(25, operationToken);
            } while (true);
            // The source may already have consumed the one-use permission. Observe the
            // canonical successful decision states, never disappearance as authority.
            Require(state is HomePermissionRequestState.Approved or HomePermissionRequestState.Executing or HomePermissionRequestState.Succeeded,
                "Home did not acknowledge the explicit one-time decision: " + state);
            reviewed.Add(request.RequestId);
            reviews.Add(new { request.RequestId, Action = request.Scope.ActionName, Resource = request.Scope.Objects[0],
                Actor = actual.Actor!.ProfileId, Preview = request.Impact.ChangePreview, Decision = "Native Accept once",
                ObservedState = state.ToString(), Utc = DateTimeOffset.UtcNow });
            Require((await actual.Home.Permissions.GetSnapshotAsync(cancellationToken: operationToken)).Grants.Count == 0,
                "Accept once created persistent trust unexpectedly.");
        }

        async Task WaitPageAsync(Func<bool> ready, string stage, bool binding, TimeSpan bound, CancellationToken operationToken)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                operationToken.ThrowIfCancellationRequested();
                await ReviewHomeAsync(binding, operationToken);
                if (PageAction() is { IsFaulted: true } failed) await failed;
                Require(timer.Elapsed < bound, stage + " did not complete. " + Label("status") + " " + Label("agent-status"));
                await Task.Delay(35, operationToken);
            }
        }

        async Task ClickAsync(string key, Func<bool> ready, bool binding = false, bool waitIdle = true)
        {
            await input.ClickAsync(window!, Control<Button>(key), token);
            await WaitPageAsync(() => ready() && (!waitIdle || !page!.HasActiveWork), key, binding, TimeSpan.FromSeconds(90), token);
            actions.Add(new { Operation = "native-games-action", Action = key, Status = Label("status"),
                AgentStatus = Label("agent-status"), Utc = DateTimeOffset.UtcNow });
        }

        async Task<TaskExecutionSnapshot> ObserveExactTaskAsync(ProviderExecutionContext context, CancellationToken operationToken)
        {
            var observed = await composition!.Provider.GetRequiredService<TaskExecutionCoordinator>()
                .ReadAuthorizedTaskObservationAsync(context.TaskId, operationToken);
            Require(observed.Disposition == TaskObservationDisposition.Authorized && observed.Snapshot is { } snapshot
                && snapshot.TaskId == context.TaskId && snapshot.ExecutionId == context.ExecutionId && snapshot.ContextId == context.ContextId,
                "The canonical task owner did not authorize the exact acknowledged Task/Run observation.");
            return observed.Snapshot!;
        }

        try
        {
            if (reviewedEdit)
            {
                // This is an isolated qualification process. Keep its engine caches
                // private; neither the owner's profile nor provider configuration is changed.
                foreach (var key in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
                {
                    previousEngineEnvironment[key] = Environment.GetEnvironmentVariable(key);
                    Environment.SetEnvironmentVariable(key, Directory.CreateDirectory(Path.Combine(root, key.ToLowerInvariant())).FullName);
                }
                previousEngineEnvironment["LIBGL_ALWAYS_SOFTWARE"] = Environment.GetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE");
                Environment.SetEnvironmentVariable("LIBGL_ALWAYS_SOFTWARE", "1");
            }
            composition = new(Path.Combine(root, "profile"));
            await composition.StartAsync(token);
            await composition.ConfigureNewFilesAsync(Path.Combine(root, "files"), token);
            var directory = await composition.Provider.GetRequiredService<NativeFilesWorkspaceAuthority>()
                .ResolveAppDirectoryAsync("write", token) ?? throw new InvalidOperationException("The actual Files write destination is unavailable.");
            Require(Path.GetFullPath(directory).StartsWith(Path.Combine(root, "files") + Path.DirectorySeparatorChar, StringComparison.Ordinal),
                "The actual Files destination escaped the disposable store.");
            project = Path.Combine(directory, "GamesAgentFixture");
            Directory.CreateDirectory(project);
            var seeds = new Dictionary<string, string>
            {
                ["project.godot"] = "config_version=5\n\n[application]\nconfig/name=\"" + FixtureTitle + "\"\n",
                [SourceName] = "extends Node2D\n\n# Disposable qualification source, never assessed coursework.\n" +
                    "const QUALIFICATION_TOKEN: String = \"" + literal + "\"\n\nfunc greeting() -> String:\n    return QUALIFICATION_TOKEN\n",
                ["untouched.gd"] = "extends Node\n# This unrelated source must retain its exact bytes.\n"
            };
            if (reviewedEdit)
            {
                seeds["project.godot"] += "\n[display]\nwindow/size/viewport_width=640\nwindow/size/viewport_height=360\n\n[rendering]\nrenderer/rendering_method=\"gl_compatibility\"\n";
                seeds[SourceName] = "extends Node2D\n\n# Disposable qualification source, never assessed coursework.\n" +
                    "const QUALIFICATION_TOKEN: String = \"" + literal + "\"\n" +
                    "const EDIT_TARGET: String = \"" + editBefore + "\"\n\n" +
                    "func _ready() -> void:\n    print(\"GAMES_REVIEWED_AGENT_EDIT:\" + EDIT_TARGET)\n\n" +
                    "func greeting() -> String:\n    return QUALIFICATION_TOKEN\n";
                seeds["level.tscn"] = "[gd_scene load_steps=2 format=3]\n\n[ext_resource type=\"Script\" path=\"res://main.gd\" id=\"1_main\"]\n\n" +
                    "[node name=\"World\" type=\"Node2D\"]\nscript = ExtResource(\"1_main\")\n\n" +
                    "[node name=\"Blue\" type=\"ColorRect\" parent=\".\"]\noffset_right = 640.0\noffset_bottom = 360.0\ncolor = Color(0.14, 0.35, 0.57, 1)\n\n" +
                    "[node name=\"Warm\" type=\"ColorRect\" parent=\".\"]\noffset_left = 40.0\noffset_top = 40.0\noffset_right = 280.0\noffset_bottom = 200.0\ncolor = Color(0.9, 0.65, 0.16, 1)\n";
            }
            foreach (var item in seeds)
            {
                var path = Path.Combine(project, item.Key);
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await file.WriteAsync(new UTF8Encoding(false, true).GetBytes(item.Value), token); await file.FlushAsync(token);
                file.Close(); fixtureHashes[item.Key] = HashFile(path);
            }
            if (options.ProviderId is not null && options.Endpoint is not null)
                await composition.ConfigureLocalMetadataAsync(options.ProviderId, options.Endpoint, token);
            if (reviewedEdit)
            {
                // Configure only the fresh fixture's existing Games preference file,
                // before the production page reads it. No source or permission is seeded.
                var preferenceDirectory = Directory.CreateDirectory(Path.Combine(composition.AppPaths.DataDirectory, "Games")).FullName;
                var profileHash = HashText(composition.Actor!.ProfileId);
                await using var preferences = new FileStream(Path.Combine(preferenceDirectory, "workspace-" + profileHash + ".json"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await preferences.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { Schema = 1, Executable = godotExecutable }), token);
                await preferences.FlushAsync(token);
                editProbe = new(composition, input, root, appLifetime.Token, hostLifetime.Token);
            }
            var factory = GamesBrowseAppContentFactory.BindOriginalSameProcess(composition.Provider, composition.Home,
                appLifetime.Token, hostLifetime.Token, navigate: editProbe is null ? null : editProbe.QueueNavigation);
            session = factory.CreateSession(new(Guid.NewGuid(), AppContentAddress.Parse("9to1://games"),
                composition.Actor!.ProfileId, BrowserTabPrivacy.Standard)) as GamesBrowseAppContentSession
                ?? throw new InvalidOperationException("The production Games factory did not retain its native session.");
            await session.InitializeAsync(token);
            page = session.OriginalNativeView as GamesWorkspacePage
                ?? throw new InvalidOperationException("The actual admitted Games page was not published.");
            window = new() { Title = "9to1 Games — isolated project-agent qualification", Content = page, Width = 1180, Height = 900 };
            window.Show(); await SettleAsync(window, token); await input.VerifyWindowAsync(window, token);
            // Fixture selection only; no fake page authorizer, source snapshot or task
            // session is injected. All agent controls below use the actual native UI.
            await page.OpenProjectAsync(project, token);
            await ClickAsync("development", () => page.GetVisualDescendants().Any(control => control is ListBox { Name: "games-files" }));
            var fileList = Control<ListBox>("files");
            var sourceRow = fileList.Items.Cast<object>().Single(item => item.ToString()?.Contains(SourceName, StringComparison.Ordinal) == true);
            await input.ChooseAsync(window, fileList, sourceRow, token);
            await ClickAsync("open-file", () => Source()?.RelativePath == SourceName);
            Require(Source()?.Sha256 == fixtureHashes[SourceName] && Control<TextBox>("source").Text == seeds[SourceName],
                "Games did not open the exact saved disposable script.");
            Require(Tasks() is GamesOriginalProjectTaskSession, "The page is not bound to the original production task borrower.");
            await ClickAsync("agent-bind", () => Tasks().State.BoundRoot == project && Tasks().State.CanSubmit, binding: true);
            bound = true;
            admittedProjectFileSet = ProjectFileSet();
            foreach (var relative in admittedProjectFileSet)
                fixtureHashes.TryAdd(relative, HashFile(Path.Combine(project, relative)));
            Require((await composition.Provider.GetRequiredService<IConversationRepository>().GetRecentAsync(HavenMode.Tasks, 10, token)).Count == 0,
                "Binding a project created a task conversation before explicit submission.");
            Require(Tasks().State.AcknowledgedContext is null, "Setup fabricated a canonical acknowledgement.");
            Require(reviews.Any(review => JsonSerializer.Serialize(review).Contains(HomeDeveloperProjectReadAdmissionSource.ReadAction, StringComparison.Ordinal))
                && reviews.Any(review => JsonSerializer.Serialize(review).Contains(HomeDeveloperProjectSetupPermissionSource.SetupAction, StringComparison.Ordinal)),
                "The fixture did not witness both genuine source READ and project registration review.");
            await input.CaptureAsync(window, "preflight-bound", token);
            VerifyFixtureSource(); preflight = true;

            if (productive)
            {
                Require(options.CustodyEvidencePath is not null && HashFile(options.CustodyEvidencePath) == options.CustodyEvidenceSha256,
                    "The retained external custody evidence changed before model catalogue entry.");
                await ClickAsync("agent-models", () => Control<ComboBox>("agent-model").Items.Count > 0);
                catalogue = true;
                var modelSelector = Control<ComboBox>("agent-model");
                ProviderModelDescriptor ObservedModel(object choice) => choice.GetType().GetProperty("Model")?.GetValue(choice)
                    as ProviderModelDescriptor ?? throw new InvalidOperationException("The native model choice has no real observed descriptor.");
                var choice = modelSelector.Items.Cast<object>().Single(item => ObservedModel(item).Key == options.ModelKey
                    && ObservedModel(item).ProviderId == options.ProviderId && ObservedModel(item).IsLocal);
                chosenModel = ObservedModel(choice);
                await input.ChooseAsync(window, modelSelector, choice, token);
                if (reviewedEdit)
                {
                    var originalFiles = fixtureHashes.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
                    // The original Task helper cannot return until a genuine typed
                    // file decision exists. A blocked/unsupported owner fails this gate.
                    editReceipt = await editProbe!.RunEditAsync(page, window, project, SourceName, seeds[SourceName], editAfter,
                        operationToken => ReviewHomeAsync(false, operationToken), token);
                    editAcknowledgement = Tasks().State.AcknowledgedContext
                        ?? throw new InvalidOperationException("The reviewed edit has no actual canonical acknowledgement.");
                    acknowledged = editAcknowledgement;
                    editTerminal = await ObserveExactTaskAsync(editAcknowledgement, token);
                    Require(editTerminal.State == TaskExecutionLifecycle.Completed && !Tasks().State.Observing
                        && editTerminal.Attempts.Any(attempt => attempt.Candidate.ProviderId == chosenModel.ProviderId
                            && attempt.Candidate.ModelId == chosenModel.Name && !attempt.Candidate.UsesCloud
                            && attempt.State == TaskRunAttemptState.Completed),
                        "The reviewed edit did not complete on the exact selected local model.");
                    var expectedSource = seeds[SourceName].Replace("const EDIT_TARGET: String = \"" + editBefore + "\"",
                        "const EDIT_TARGET: String = \"" + editAfter + "\"", StringComparison.Ordinal);
                    reviewedEditSourceSha256 = HashText(expectedSource);
                    Require(File.ReadAllText(Path.Combine(project, SourceName)) == expectedSource
                        && HashFile(Path.Combine(project, SourceName)) == reviewedEditSourceSha256,
                        "The task did not persist exactly the single reviewed string-literal change.");
                    foreach (var original in originalFiles.Where(item => item.Key != SourceName))
                        Require(HashFile(Path.Combine(project, original.Key)) == original.Value,
                            "The agent changed an unrelated fixture: " + original.Key);
                    Require(ProjectFileSet().SequenceEqual(admittedProjectFileSet!, StringComparer.Ordinal),
                        "The agent created or removed a file outside the reviewed source change.");
                    fixtureHashes[SourceName] = reviewedEditSourceSha256; // Only this explicit baseline transition is admitted.
                    editedSourceAccepted = true;
                    await editProbe.CloseAsync();
                    Require(editProbe.CanRetireOriginalViews, "The original Task review views did not settle before runtime validation.");
                    engineValidationEntered = true;
                    editValidation = await GamesNativeProjectTaskEditValidation.RunAsync(new(page, window, input, project,
                        expectedSource, "GAMES_REVIEWED_AGENT_EDIT:" + editAfter, godotExecutable!, root, originalFiles,
                        async operationToken =>
                        {
                            Require(!page.HasDirtySource && !page.HasActiveWork, "The actual Games page must settle before reopen.");
                            await session.CloseAndDrainAsync();
                            Require(session.CanRetireOriginalView, "The original Games route did not authorize its native retirement.");
                            window.Content = null; window.Close(); window = null; page = null;
                            session = factory.CreateSession(new(Guid.NewGuid(), AppContentAddress.Parse("9to1://games"),
                                composition.Actor!.ProfileId, BrowserTabPrivacy.Standard)) as GamesBrowseAppContentSession
                                ?? throw new InvalidOperationException("The original factory did not recreate the Games session.");
                            await session.InitializeAsync(operationToken);
                            page = session.OriginalNativeView as GamesWorkspacePage
                                ?? throw new InvalidOperationException("The original Games page was not republished.");
                            window = new() { Title = "9to1 Games — reopened reviewed agent edit", Content = page, Width = 1180, Height = 900 };
                            window.Show(); return (page, window);
                        }, token));
                    AdmitEngineMetadata(); VerifyFixtureSource(); sourcePreserved = true;
                }
                else
                {
                const string instruction = "Review the exact saved main.gd in this disposable qualification project. " +
                    "Read it through the canonical project source tools and report the exact value of QUALIFICATION_TOKEN first. " +
                    "Then explain its GDScript types and return value in two short paragraphs. " +
                    "Do not change, create or delete files, run commands, browse the web, or alter project settings. " +
                    "Stop when the user requests Stop. This is a source-review qualification, not assessed coursework.";
                Require(!instruction.Contains(literal, StringComparison.Ordinal), "The source proof must not be present in the user instruction.");
                await input.TypeAsync(window, Control<TextBox>("agent-instruction"), instruction, token);
                await input.CaptureAsync(window, "reviewed-request", token);
                await input.ClickAsync(window, Control<Button>("agent-submit"), token);
                await WaitPageAsync(() => Tasks().State.AcknowledgedContext is not null, "canonical task acknowledgement", false,
                    TimeSpan.FromSeconds(120), token);
                acknowledged = Tasks().State.AcknowledgedContext!;
                sourceReviewAcknowledgement = acknowledged;
                Require(acknowledged.TaskId != Guid.Empty && acknowledged.ExecutionId != Guid.Empty && acknowledged.ContextId != Guid.Empty,
                    "The actual acknowledged task has incomplete canonical identities.");
                var conversation = await composition.Provider.GetRequiredService<IConversationRepository>().GetAsync(acknowledged.ContextId, token);
                Require(conversation is { Mode: HavenMode.Tasks, SpaceId: { } space, ContainerId: { } container }
                    && space == SpaceRegistry.TasksSpaceId && container != Guid.Empty,
                    "The canonical producer did not persist the acknowledged Tasks conversation and project container.");
                var roots = await composition.Provider.GetRequiredService<IContainerRepository>().GetByModeAsync(HavenMode.Tasks, token);
                Require(roots.Any(item => item.Id == conversation!.ContainerId), "The acknowledged project container is absent from the original store.");
                taskRouteObserved = Tasks().State.TaskRoute == $"9to1://spaces/task/{acknowledged.TaskId:D}/{acknowledged.ExecutionId:D}";
                Require(taskRouteObserved, "The task route does not name the genuine acknowledgement.");
                await WaitAsync(() => Label("agent-status")?.Contains(acknowledged.TaskId.ToString("D"), StringComparison.Ordinal) == true,
                    "The native Games status did not display the genuine acknowledged task identity.", token);
                await input.CaptureAsync(window, "canonical-acknowledgement", token);
                await WaitPageAsync(() => !Tasks().State.Observing && !page.HasActiveWork,
                    "real local model review completion", false, TimeSpan.FromSeconds(120), token);
                sourceReviewTerminal = await ObserveExactTaskAsync(sourceReviewAcknowledgement, token);
                Require(sourceReviewTerminal.State == TaskExecutionLifecycle.Completed,
                    "The original source-review task did not complete successfully.");
                var messages = await composition.Provider.GetRequiredService<IConversationRepository>().GetMessagesAsync(sourceReviewAcknowledgement.ContextId, token);
                var reply = messages.LastOrDefault(message => message.Role == MessageRole.Assistant
                    && message.Content.Contains(literal, StringComparison.Ordinal));
                Require(reply is not null, "No durable assistant reply contains the source-only token; mixed tool activity is not model-reply evidence.");
                sourceReplyMessageId = reply!.Id; sourceReplySha256 = HashText(reply.Content);
                Require(sourceReviewTerminal.Attempts.Any(attempt => attempt.Candidate.ProviderId == chosenModel.ProviderId
                    && attempt.Candidate.ModelId == chosenModel.Name && !attempt.Candidate.UsesCloud
                    && attempt.State == TaskRunAttemptState.Completed),
                    "The completed canonical source review has no completed attempt for the selected local provider/model.");
                productiveRead = true;
                VerifyFixtureSource();
                await input.CaptureAsync(window, "actual-source-readback", token);

                // A second explicit native request supplies a live cancellation test.
                // Its Task/Run is distinct from the successfully completed readback.
                const string stopInstruction = "Explain GDScript static typing and game-state testing in a detailed tutorial of about 3000 words. " +
                    "Keep replying until the user requests Stop or the tutorial is complete. Do not read additional files, modify source, run commands, " +
                    "browse the web or change project settings. This disposable request tests the exact Stop control.";
                await WaitAsync(() => Tasks().State.CanSubmit && !page.HasActiveWork,
                    "The completed original source review did not release the next explicit submission.", token);
                await input.TypeAsync(window, Control<TextBox>("agent-instruction"), stopInstruction, token);
                await input.ClickAsync(window, Control<Button>("agent-submit"), token);
                await WaitPageAsync(() => Tasks().State.AcknowledgedContext is { } next
                    && next.TaskId != sourceReviewAcknowledgement.TaskId, "second canonical task acknowledgement", false,
                    TimeSpan.FromSeconds(120), token);
                acknowledged = Tasks().State.AcknowledgedContext!;
                Require(acknowledged.ExecutionId != sourceReviewAcknowledgement.ExecutionId
                    && acknowledged.ContextId != sourceReviewAcknowledgement.ContextId,
                    "The second explicit request reused the completed task's canonical context.");
                stopAcknowledgement = acknowledged;
                var runningTimer = Stopwatch.StartNew();
                do
                {
                    beforeStop = await ObserveExactTaskAsync(acknowledged, token);
                    Require(beforeStop.State is not (TaskExecutionLifecycle.Completed or TaskExecutionLifecycle.Cancelled or TaskExecutionLifecycle.Failed),
                        "The second request ended before Stop; its live cancellation remains unqualified.");
                    if (beforeStop.Attempts.Any(attempt => attempt.Candidate.ProviderId == chosenModel.ProviderId
                        && attempt.Candidate.ModelId == chosenModel.Name && !attempt.Candidate.UsesCloud
                        && attempt.State == TaskRunAttemptState.Running)) break;
                    Require(runningTimer.Elapsed < TimeSpan.FromSeconds(90), "The actual selected local attempt did not reach Running before Stop.");
                    await ReviewHomeAsync(false, token); await Task.Delay(30, token);
                } while (true);
                await input.CaptureAsync(window, "second-task-running", token);
                await input.ClickAsync(window, Control<Button>("agent-stop"), token);
                var stopTimer = Stopwatch.StartNew();
                do
                {
                    token.ThrowIfCancellationRequested();
                    afterStop = await ObserveExactTaskAsync(acknowledged, token);
                    if (afterStop.State == TaskExecutionLifecycle.Cancelled && !Tasks().State.Observing && !Tasks().State.Stopping) break;
                    Require(stopTimer.Elapsed < TimeSpan.FromSeconds(90), "The exact original Stop did not reach canonical cancellation and observation drainage.");
                    await Task.Delay(40, token);
                } while (true);
                stopped = true;
                await WaitAsync(() => !page.HasActiveWork, "The acknowledged native Stop action did not settle in Games.", token);
                Require(Tasks().State.AcknowledgedContext is { } finalContext
                    && finalContext.TaskId == acknowledged.TaskId && finalContext.ExecutionId == acknowledged.ExecutionId,
                    "Stop changed or lost the observed canonical identity.");
                var transcript = Tasks().State.Transcript;
                transcriptCharacters = transcript.Length; transcriptHash = HashText(transcript);
                await input.CaptureAsync(window, "exact-task-stopped", token);
                Require(reviews.Any(review => JsonSerializer.Serialize(review).Contains(HomeColdProjectReadReconciliation.ReadAction, StringComparison.Ordinal)),
                    "The productive path did not witness the original current-project READ review.");
                VerifyFixtureSource(); sourcePreserved = true;
                }
            }
            else sourcePreserved = true;
        }
        catch (Exception error)
        {
            failure = error;
            if (window is { IsVisible: true })
            {
                using var captureDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await input.CaptureAsync(window, "failure", captureDeadline.Token); }
                catch (Exception captureError) { cleanup.Add("Failure capture: " + captureError); }
            }
        }
        finally
        {
            try
            {
                await File.WriteAllTextAsync(Path.Combine(root, "retirement-started.json"), JsonSerializer.Serialize(new
                {
                    Utc = DateTimeOffset.UtcNow, Preflight = preflight, Bound = bound, ProductiveSourceReadback = productiveRead,
                    SourceReview = sourceReviewAcknowledgement, StopTask = stopAcknowledgement, ExactNativeStop = stopped,
                    ReviewedEdit = reviewedEdit, EditTask = editAcknowledgement, AgentSourceChangeAccepted = editedSourceAccepted,
                    Failure = failure?.ToString(), Note = "Retirement has begun; this record does not claim any cleanup completed."
                }, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            }
            catch (Exception error) { cleanup.Add("Retirement evidence: " + error); }
            // Exact accepted Games task only. Failure cleanup is not a native Stop
            // success witness and never stops an arbitrary Task ID or external server.
            if (page is not null)
                try
                {
                    var tasks = Tasks();
                    if (reviewedEdit && editAcknowledgement is null)
                        editAcknowledgement = tasks.State.AcknowledgedContext;
                    if (tasks.State is { Observing: true, AcknowledgedContext: not null })
                        await tasks.StopAsync(CancellationToken.None);
                }
                catch (Exception error) { cleanup.Add("Exact task cleanup: " + error); }
            var pendingPageAction = PageAction();
            if (pendingPageAction is { IsCompleted: false })
                try { hostLifetime.Cancel(); } catch (Exception error) { cleanup.Add("Pending host lifetime cancellation: " + error); }
            if (pendingPageAction is { } action)
                try { await action; } catch (Exception error) { cleanup.Add("Original Games action settlement: " + (action.Exception ?? error)); }
            var taskViewsRetired = editProbe is null;
            if (editProbe is not null)
                try
                {
                    await editProbe.CloseAsync(); taskViewsRetired = editProbe.CanRetireOriginalViews;
                    Require(taskViewsRetired, "The exact original Task views did not authorize their native retirement.");
                }
                catch (Exception error) { cleanup.Add("Original Task view cleanup: " + error); }
            var routeRetired = session is null;
            if (session is not null)
                try
                {
                    await session.CloseAndDrainAsync(); routeRetired = session.CanRetireOriginalView;
                    Require(routeRetired, "The actual Games session did not authorize view retirement after its close.");
                }
                catch (Exception error) { cleanup.Add("Games route cleanup: " + error); }
            if (routeRetired && window is not null)
                try { window.Content = null; window.Close(); } catch (Exception error) { cleanup.Add("Native window cleanup: " + error); }
            var compositionRetired = composition is null;
            if (routeRetired && taskViewsRetired && composition is not null)
                try { await composition.CloseAsync(); compositionRetired = true; }
                catch (Exception error) { cleanup.Add("Original native owner cleanup: " + error); }
            if (routeRetired && taskViewsRetired)
            {
                try { hostLifetime.Cancel(); } catch (Exception error) { cleanup.Add("Host lifetime cancellation: " + error); }
                try { appLifetime.Cancel(); } catch (Exception error) { cleanup.Add("Application lifetime cancellation: " + error); }
            }
            else cleanup.Add("The Games/Tasks routes did not both settle healthily; their borrowed Home/provider were retained.");
            if (project is not null)
                try
                {
                    if (engineValidationEntered) AdmitEngineMetadata();
                    if (admittedProjectFileSet is not null)
                        Require(ProjectFileSet().SequenceEqual(admittedProjectFileSet, StringComparer.Ordinal), "The project file set changed during retirement.");
                    foreach (var file in fixtureHashes)
                        Require(HashFile(Path.Combine(project, file.Key)) == file.Value, "A fixture file changed during retirement: " + file.Key);
                }
                catch (Exception error) { sourcePreserved = false; cleanup.Add("Final source check: " + error); }
            if (routeRetired && taskViewsRetired && compositionRetired)
                foreach (var previous in previousEngineEnvironment)
                    try { Environment.SetEnvironmentVariable(previous.Key, previous.Value); }
                    catch (Exception error) { cleanup.Add("Private engine environment restore: " + error); }
            var passed = failure is null && cleanup.Count == 0 && preflight && bound && sourcePreserved
                && (!productive || catalogue && acknowledged is not null
                    && (reviewedEdit ? editedSourceAccepted && editValidation is { NativePageReopen: true } : productiveRead && stopped));
            var receipt = new
            {
                Schema = 1, Scenario = reviewedEdit ? "project-agent-edit" : productive ? "project-agent" : "project-agent-preflight", Passed = passed,
                StartedAt = started, FinishedAt = DateTimeOffset.UtcNow, ProcessId = Environment.ProcessId,
                EvidenceRoot = root, ProfileRoot = composition?.AppPaths.DataDirectory, ProjectRoot = project,
                NativeOriginalHome = composition?.Actor is not null, InstalledApplicationStartup = false,
                Preflight = preflight, NativeProjectBinding = bound, RealCatalogueObserved = catalogue,
                SourceReviewAcknowledgement = sourceReviewAcknowledgement, StopTaskAcknowledgement = stopAcknowledgement,
                SourceReviewTerminal = sourceReviewTerminal, SourceReplyMessageId = sourceReplyMessageId, SourceReplySha256 = sourceReplySha256,
                TaskRouteObserved = taskRouteObserved,
                ProductiveSourceReadback = productiveRead, ExactNativeStop = stopped,
                SourcePreserved = !reviewedEdit && sourcePreserved, AuthoredSourceIntegrity = sourcePreserved,
                ReviewedEditMode = reviewedEdit, AgentSourceChangeAccepted = editedSourceAccepted,
                EditTaskAcknowledgement = editAcknowledgement, EditTerminal = editTerminal,
                ReviewedEditSourceSha256 = reviewedEditSourceSha256, EditReview = editReceipt, EditValidation = editValidation,
                UnrelatedTaskIsolationQualified = false, FullApplicationRestart = false,
                options.ProviderId, options.Endpoint, Model = chosenModel?.Key,
                RunnerCustodyEvidence = new { options.CustodyEvidencePath, options.CustodyEvidenceSha256,
                    Meaning = "External runner evidence retained by hash; this fixture does not infer or grant GPU custody." },
                PermissionRequestPolicy = new { File = "Ask", Command = "Ask", Browser = "Ask",
                    Meaning = "The production Games adapter's fixed request policy; only the observed per-action Home reviews below were accepted." },
                BeforeStop = beforeStop, AfterStop = afterStop, TranscriptSha256 = transcriptHash,
                TranscriptCharacters = transcriptCharacters, FixtureSha256 = fixtureHashes, AdmittedProjectFileSet = admittedProjectFileSet,
                Failure = failure?.ToString(), Cleanup = cleanup, Reviews = reviews, Actions = actions, Captures = captures
            };
            await File.WriteAllTextAsync(Path.Combine(root, "native-project-agent-receipt.json"),
                JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            Console.WriteLine("GAMES_NATIVE_AGENT_RECEIPT=" + Path.Combine(root, "native-project-agent-receipt.json"));
        }
        if (failure is not null || cleanup.Count != 0)
            throw new AggregateException("Native Games project-agent qualification failed; retained evidence: " + root,
                failure is null ? cleanup.Select(message => new InvalidOperationException(message))
                    : new[] { failure }.Concat(cleanup.Select(message => new InvalidOperationException(message))));
    }
}
