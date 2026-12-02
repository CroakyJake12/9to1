using System.Text.Json.Nodes;
using HavenOS.Apps.Dev.Autonomous;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

// Software boundary checks: the scripted model only selects actions. Git worktrees,
// persistence, edit tools and admission/refusal paths are the actual production types.
// These checks are not evidence of a real-model autonomous development run.
public sealed class DeveloperMissionPolicyTests
{
    [Fact]
    public async Task Search_reports_a_git_failure_instead_of_empty_matches()
    {
        var root = Directory.CreateTempSubdirectory("9to1-search-no-repo-");
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DeveloperAutonomousWorkspaceTools.SearchFilesAsync(root.FullName, "baseline"));
            Assert.Contains("Search failed", error.Message);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Search_distinguishes_real_matches_from_no_matches_and_respects_literal_scope()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var repo = fixture.Options.RepositoryRoot;
        Directory.CreateDirectory(Path.Combine(repo, "literal[1]"));
        Directory.CreateDirectory(Path.Combine(repo, "literal1"));
        File.WriteAllText(Path.Combine(repo, "literal[1]", "inside.cs"), "// scoped needle\n");
        File.WriteAllText(Path.Combine(repo, "literal1", "outside.cs"), "// scoped needle\n");
        await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);

        Assert.Equal("No matches found.", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "nonexistent-needle"));
        Assert.Contains("src/TestNamedImplementation.cs:1:", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "baseline", "src"));
        var result = await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "scoped needle", "literal[1]");
        Assert.Contains("literal[1]/inside.cs:1:", result);
        Assert.DoesNotContain("outside.cs", result);
        Assert.Equal("No matches found.", await DeveloperAutonomousWorkspaceTools.SearchFilesAsync(repo, "scoped needle", "literal*"));
    }

    [Fact]
    public async Task Selected_policy_persists_exact_files_and_verification_across_resume()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        string missionId;
        await using (var engine = fixture.Engine())
        {
            missionId = (await engine.InitializeOrResumeAsync()).MissionId;
            await engine.RunSingleStepAsync();
            var task = engine.CurrentMission!.ActiveTask!;
            Assert.Equal(["src/TestNamedImplementation.cs"], task.AllowedSourcePaths);
            Assert.Equal(["tests/Acceptance.cs"], task.AllowedTestPaths);
            Assert.Equal("src/App.csproj", task.BuildProject);
            Assert.Equal("tests/Acceptance.csproj", task.TestProject);
            Assert.Equal("FullyQualifiedName~Policy", task.TestFilter);
        }

        Assert.True(DeveloperAutonomousInvocationPolicy.Equivalent(fixture.Options.RepositoryRoot,
            fixture.Options.InvocationPolicy, fixture.Store.LoadMission(missionId)!.InvocationPolicy));
        await using var resumed = fixture.Engine();
        var restored = await resumed.InitializeOrResumeAsync(missionId);
        Assert.Equal("src/App.csproj", restored.ActiveTask!.BuildProject);
        Assert.Equal("tests/Acceptance.cs", Assert.Single(restored.ActiveTask.AllowedTestPaths));
    }

    [Fact]
    public async Task Caller_cannot_mutate_the_policy_after_engine_construction()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var source = new[] { "src/TestNamedImplementation.cs" };
        var options = fixture.Options with
        {
            InvocationPolicy = fixture.Options.InvocationPolicy! with { AllowedSourcePaths = source }
        };
        await using var engine = fixture.Engine(options);
        source[0] = "README.md";
        await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        Assert.Equal("src/TestNamedImplementation.cs", Assert.Single(engine.CurrentMission!.ActiveTask!.AllowedSourcePaths));
        Assert.Equal("src/TestNamedImplementation.cs", Assert.Single(engine.CurrentMission.InvocationPolicy!.AllowedSourcePaths));
    }

    [Theory]
    [InlineData("source")]
    [InlineData("tests")]
    [InlineData("build")]
    [InlineData("test-project")]
    [InlineData("traversal")]
    [InlineData("directory")]
    [InlineData("project-edit")]
    [InlineData("overlap")]
    [InlineData("filter")]
    public async Task Incomplete_or_unsafe_selected_policy_fails_before_mission_creation(string fault)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var policy = fixture.Options.InvocationPolicy!;
        policy = fault switch
        {
            "source" => policy with { AllowedSourcePaths = [] },
            "tests" => policy with { AllowedTestPaths = [] },
            "build" => policy with { BuildProject = "" },
            "test-project" => policy with { TestProject = "" },
            "traversal" => policy with { AllowedSourcePaths = ["../outside.cs"] },
            "directory" => policy with { AllowedSourcePaths = ["src"] },
            "project-edit" => policy with { AllowedSourcePaths = ["src/App.csproj"] },
            "overlap" => policy with { AllowedTestPaths = policy.AllowedSourcePaths },
            _ => policy with { TestFilter = "Policy; run something else" }
        };
        var error = Record.Exception(() => fixture.Engine(fixture.Options with { InvocationPolicy = policy }));
        Assert.True(error is ArgumentException or UnauthorizedAccessException, error?.ToString() ?? "Policy was accepted.");
        Assert.Empty(Directory.GetDirectories(fixture.Options.StoreDirectory!));
        Assert.Empty(fixture.Gateway.Requests);
    }

    [Theory]
    [InlineData("run_build", "project", "src/Alternative.csproj")]
    [InlineData("run_tests", "project", "src/Alternative.csproj")]
    [InlineData("run_tests", "test_project", "tests/Alternative.csproj")]
    [InlineData("run_tests", "filter", "FullyQualifiedName~Different")]
    [InlineData("run_tests", "filter", "")]
    [InlineData("complete_task", "build_project", "src/Alternative.csproj")]
    [InlineData("complete_task", "test_project", "tests/Alternative.csproj")]
    [InlineData("complete_task", "test_filter", "FullyQualifiedName~Different")]
    public async Task Model_cannot_override_pinned_verification_before_any_command_starts(
        string operation, string field, string value)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        await using var engine = fixture.Engine();
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        fixture.Gateway.Reply(new JsonObject { ["op"] = operation, [field] = value });
        await engine.RunSingleStepAsync();

        Assert.Contains("pinned build project, test project and filter", fixture.LastReceipt(mission.MissionId));
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "verification_started");
        Assert.Null(engine.CurrentMission!.ActiveTask!.Verification);
        Assert.Equal("src/App.csproj", engine.CurrentMission.ActiveTask.BuildProject);
        Assert.Equal("tests/Acceptance.csproj", engine.CurrentMission.ActiveTask.TestProject);
    }

    [Theory]
    [InlineData("edit_file", "README.md")]
    [InlineData("create_file", "tests/Unassigned.cs")]
    [InlineData("create_file", "src/TestNamedImplementation.cs/nested.cs")]
    public async Task Model_writes_are_limited_to_exact_assigned_files(string operation, string path)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        await using var engine = fixture.Engine();
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        var worktree = engine.CurrentMission!.ActiveTask!.WorktreePath!;
        fixture.Gateway.Reply(new JsonObject { ["op"] = operation, ["path"] = path,
            ["old"] = "baseline", ["new"] = "changed", ["content"] = "// unassigned" });
        await engine.RunSingleStepAsync();

        Assert.Contains("explicit file scope", fixture.LastReceipt(mission.MissionId));
        Assert.Equal("baseline\n", File.ReadAllText(Path.Combine(worktree, "README.md")));
        Assert.Empty((await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(worktree)).ChangedPaths);
    }

    [Fact]
    public async Task Selected_policy_still_allows_real_source_edits_and_assigned_new_test_files()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var options = fixture.Options with { InvocationPolicy = fixture.Options.InvocationPolicy! with
            { AllowedTestPaths = ["tests/Acceptance.cs", "tests/NewPolicyTest.cs"] } };
        await using var engine = fixture.Engine(options);
        await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        var worktree = engine.CurrentMission!.ActiveTask!.WorktreePath!;
        fixture.Gateway.Reply(new JsonObject { ["op"] = "edit_file", ["path"] = "src/TestNamedImplementation.cs",
            ["old"] = "// baseline", ["new"] = "// actual edit" });
        await engine.RunSingleStepAsync();
        fixture.Gateway.Reply(new JsonObject { ["op"] = "create_file", ["path"] = "tests/NewPolicyTest.cs",
            ["content"] = "// assigned test file\n" });
        await engine.RunSingleStepAsync();
        Assert.Equal("// actual edit\n", File.ReadAllText(Path.Combine(worktree, "src/TestNamedImplementation.cs")));
        Assert.Equal("// assigned test file\n", File.ReadAllText(Path.Combine(worktree, "tests/NewPolicyTest.cs")));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("src/App.csproj")]
    public async Task Completion_rejects_existing_out_of_scope_changes_before_verification(string path)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        await using var engine = fixture.Engine();
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        File.AppendAllText(Path.Combine(engine.CurrentMission!.ActiveTask!.WorktreePath!, path), "changed\n");
        fixture.Gateway.Reply(new JsonObject { ["op"] = "complete_task", ["summary"] = "Attempted completion" });
        await engine.RunSingleStepAsync();
        Assert.Contains("explicit file scope", fixture.LastReceipt(mission.MissionId));
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "verification_started");
        Assert.Empty(engine.CurrentMission.CompletedTasks);
    }

    [Fact]
    public async Task Test_named_source_file_does_not_replace_the_assigned_test_change()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        await using var engine = fixture.Engine();
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        File.AppendAllText(Path.Combine(engine.CurrentMission!.ActiveTask!.WorktreePath!, "src/TestNamedImplementation.cs"), "// change\n");
        fixture.Gateway.Reply(new JsonObject { ["op"] = "complete_task" });
        await engine.RunSingleStepAsync();
        Assert.Contains("add or update a focused automated test file", fixture.LastReceipt(mission.MissionId));
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "verification_started");
    }

    [Fact]
    public async Task Completion_checks_the_deleted_source_of_a_rename_into_an_allowed_file()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var options = fixture.Options with { InvocationPolicy = fixture.Options.InvocationPolicy! with
            { AllowedTestPaths = ["tests/Acceptance.cs", "tests/NewPolicyTest.cs"] } };
        await using var engine = fixture.Engine(options);
        var mission = await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        await DeveloperAutonomousWorkspaceTools.RunGitAsync(engine.CurrentMission!.ActiveTask!.WorktreePath!,
            ["mv", "README.md", "tests/NewPolicyTest.cs"]);
        fixture.Gateway.Reply(new JsonObject { ["op"] = "complete_task" });
        await engine.RunSingleStepAsync();
        Assert.Contains("README.md", fixture.LastReceipt(mission.MissionId));
        Assert.Contains("explicit file scope", fixture.LastReceipt(mission.MissionId));
        Assert.DoesNotContain(fixture.Store.ReadEvents(mission.MissionId), item => item.Kind == "verification_started");
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("added")]
    [InlineData("source")]
    [InlineData("test-path")]
    [InlineData("build")]
    [InlineData("test-project")]
    [InlineData("filter")]
    [InlineData("repository")]
    public async Task Resume_cannot_remove_add_or_change_the_persisted_policy(string change)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var original = change == "added" ? fixture.Options with { InvocationPolicy = null } : fixture.Options;
        string missionId;
        await using (var engine = fixture.Engine(original))
            missionId = (await engine.InitializeOrResumeAsync()).MissionId;
        var policy = fixture.Options.InvocationPolicy!;
        var changed = change switch
        {
            "removed" => null,
            "source" => policy with { AllowedSourcePaths = ["README.md"] },
            "test-path" => policy with { AllowedTestPaths = ["tests/NewPolicyTest.cs"] },
            "build" => policy with { BuildProject = "src/Alternative.csproj" },
            "test-project" => policy with { TestProject = "tests/Alternative.csproj" },
            "filter" => policy with { TestFilter = null },
            _ => policy
        };
        var path = Path.Combine(fixture.Store.GetMissionDirectory(missionId), "mission.json");
        var before = File.ReadAllBytes(path);
        var resumedOptions = fixture.Options with { InvocationPolicy = changed };
        if (change == "repository")
        {
            var anotherRoot = fixture.Options.RepositoryRoot + "-other";
            Directory.CreateDirectory(anotherRoot);
            resumedOptions = resumedOptions with { RepositoryRoot = anotherRoot };
        }
        await using var resumed = fixture.Engine(resumedOptions);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resumed.InitializeOrResumeAsync(missionId));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(fixture.Gateway.Requests);
    }

    [Fact]
    public async Task Resume_rejects_persisted_task_scope_widening_without_rewriting_history()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        DeveloperAutonomousMission saved;
        await using (var engine = fixture.Engine())
        {
            await engine.InitializeOrResumeAsync();
            await engine.RunSingleStepAsync();
            saved = engine.CurrentMission!;
        }
        fixture.Store.SaveMission(saved with { ActiveTask = saved.ActiveTask! with { AllowedSourcePaths = [] } });
        var path = Path.Combine(fixture.Store.GetMissionDirectory(saved.MissionId), "mission.json");
        var before = File.ReadAllBytes(path);
        await using var resumed = fixture.Engine();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resumed.InitializeOrResumeAsync(saved.MissionId));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(fixture.Gateway.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Integration_rechecks_actual_paths_even_if_a_saved_verification_claims_success(bool rename)
    {
        using var fixture = await PolicyFixture.CreateAsync();
        var options = fixture.Options with { InvocationPolicy = fixture.Options.InvocationPolicy! with
            { AllowedTestPaths = ["tests/Acceptance.cs", "tests/NewPolicyTest.cs"] } };
        DeveloperAutonomousMission saved;
        await using (var engine = fixture.Engine(options))
        {
            await engine.InitializeOrResumeAsync();
            await engine.RunSingleStepAsync();
            saved = engine.CurrentMission!;
        }
        var task = saved.ActiveTask!;
        if (rename)
            await DeveloperAutonomousWorkspaceTools.RunGitAsync(task.WorktreePath!, ["mv", "README.md", "tests/NewPolicyTest.cs"]);
        else File.AppendAllText(Path.Combine(task.WorktreePath!, "README.md"), "outside scope\n");
        var diff = await DeveloperAutonomousWorkspaceTools.CaptureDiffAsync(task.WorktreePath!);
        // Deliberately injected software-test evidence: the integration boundary
        // must still reject the real out-of-scope worktree, without making a commit.
        var verification = new DeveloperBuildVerificationReport(true, true, 0, 0, 1, 0, 0,
            task.BuildProject!, task.TestProject, task.TestFilter, "software test seed", [],
            DateTimeOffset.UtcNow, diff.DiffSha256, 0);
        fixture.Store.SaveMission(saved with { ActiveTask = task with
            { ChangedPaths = diff.ChangedPaths, DiffText = diff.UnifiedDiff, DiffSha256 = diff.DiffSha256, Verification = verification } });
        await using var resumed = fixture.Engine(options);
        await resumed.InitializeOrResumeAsync(saved.MissionId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resumed.ApproveAndIntegrateActiveTaskAsync());
        Assert.Empty(resumed.CurrentMission!.CompletedTasks);
        Assert.Equal(saved.CurrentRevision, await DeveloperAutonomousWorkspaceTools.RunGitAsync(
            saved.RepositoryRoot, ["rev-parse", "refs/heads/" + saved.IntegrationBranch]));
    }

    [Fact]
    public async Task Unselected_policy_preserves_existing_interactive_project_defaults()
    {
        using var fixture = await PolicyFixture.CreateAsync();
        await using var engine = fixture.Engine(fixture.Options with { InvocationPolicy = null });
        await engine.InitializeOrResumeAsync();
        await engine.RunSingleStepAsync();
        var task = engine.CurrentMission!.ActiveTask!;
        Assert.Null(engine.CurrentMission.InvocationPolicy);
        Assert.Empty(task.AllowedSourcePaths);
        Assert.Empty(task.AllowedTestPaths);
        Assert.Equal("src/Alternative.csproj", task.BuildProject);
        Assert.Equal("tests/Alternative.csproj", task.TestProject);
        Assert.Null(task.TestFilter);
    }

    private sealed class ActionGateway : IDeveloperModelGateway
    {
        private readonly Queue<string> _actions = new();
        internal List<DeveloperCompletionRequest> Requests { get; } = [];
        internal void Reply(JsonObject action) => _actions.Enqueue(action.ToJsonString());
        public Task<DeveloperDulcheStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DeveloperDulcheStatus("ready", false,
                [new("worker", "Software test worker", "loaded", null, 32768, 1, null, null),
                 new("reviewer", "Software test reviewer", "loaded", null, 32768, 1, null, null)],
                new(24000, 64000, 100L * 1024 * 1024 * 1024, null, []), 0));
        public Task<int> CountTokensAsync(string modelId, IReadOnlyList<DeveloperChatMessage> messages,
            CancellationToken cancellationToken = default) => Task.FromResult(512);
        public Task<DeveloperCompletionResult> StreamCompletionAsync(DeveloperCompletionRequest request,
            Action<DeveloperStreamChunk>? onChunk = null, Action<string>? onRunStarted = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            onRunStarted?.Invoke("software-policy-test");
            return Task.FromResult(new DeveloperCompletionResult("software-policy-test", request.ModelId,
                _actions.Dequeue(), "", "stop", 512, 32, 1, TimeSpan.Zero));
        }
        public Task StopRunAsync(string dulcheRunId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class PolicyFixture(DirectoryInfo root, DeveloperAutonomousMissionOptions options) : IDisposable
    {
        internal DeveloperAutonomousMissionOptions Options { get; } = options;
        internal DeveloperAutonomousMissionStore Store { get; } = new(options.StoreDirectory!);
        internal ActionGateway Gateway { get; } = new();
        internal DeveloperAutonomousMissionEngine Engine(DeveloperAutonomousMissionOptions? options = null) =>
            new(options ?? Options, Gateway, Store);
        internal string LastReceipt(string missionId) => Store.ReadTranscript(missionId)[^1].Content;

        internal static async Task<PolicyFixture> CreateAsync()
        {
            var root = Directory.CreateTempSubdirectory("9to1-policy-software-test-");
            try
            {
                var repo = Path.Combine(root.FullName, "repo");
                var programme = Path.Combine(root.FullName, "programme");
                Directory.CreateDirectory(Path.Combine(repo, "src"));
                Directory.CreateDirectory(Path.Combine(repo, "tests"));
                Directory.CreateDirectory(programme);
                foreach (var file in new[] { "src/App.csproj", "src/Alternative.csproj", "tests/Acceptance.csproj", "tests/Alternative.csproj" })
                    File.WriteAllText(Path.Combine(repo, file), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
                File.WriteAllText(Path.Combine(repo, "src/TestNamedImplementation.cs"), "// baseline\n");
                File.WriteAllText(Path.Combine(repo, "tests/Acceptance.cs"), "// baseline\n");
                File.WriteAllText(Path.Combine(repo, "README.md"), "baseline\n");
                File.WriteAllText(Path.Combine(programme, "policy.md"), "## DEV-POLICY-001 — Keep the selected invocation boundaries\n");
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["init", "-b", "main"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo, ["add", "-A"]);
                await DeveloperAutonomousWorkspaceTools.RunGitAsync(repo,
                    ["-c", "user.name=Policy Software Test", "-c", "user.email=test@local", "-c", "commit.gpgsign=false", "commit", "-m", "initial"]);
                return new PolicyFixture(root, new DeveloperAutonomousMissionOptions
                {
                    RepositoryRoot = repo, ProgrammeDirectory = programme, StoreDirectory = Path.Combine(root.FullName, "store"),
                    WorkerModelId = "worker", SupervisorModelId = "reviewer", GuardedIntegration = false,
                    RequireSupervisorReview = false, MaxCompletionTokens = 128,
                    SdkLockPath = Path.Combine(root.FullName, "sdk.lock"),
                    // Any rejected verification that accidentally starts a process fails the test.
                    DotNetExecutable = Path.Combine(root.FullName, "must-not-run-dotnet"),
                    DefaultBuildProject = "src/Alternative.csproj", DefaultTestProject = "tests/Alternative.csproj",
                    InvocationPolicy = new()
                    {
                        AllowedSourcePaths = ["src/TestNamedImplementation.cs"], AllowedTestPaths = ["tests/Acceptance.cs"],
                        BuildProject = "src/App.csproj", TestProject = "tests/Acceptance.csproj", TestFilter = "FullyQualifiedName~Policy"
                    }
                });
            }
            catch { root.Delete(true); throw; }
        }

        public void Dispose() => root.Delete(true);
    }
}
