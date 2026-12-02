using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CakeOS.Cui.Runtime;
using Haven.Core;
using HavenOS.Home.Core;
using Xunit;

namespace HavenOS.Home.NativeUI.Tests;

/// <summary>Actual CUI/native input and pure shared-handler fixtures. No Home approval, Files
/// persistence, Flow registration, platform IME service or durable commit is simulated here.</summary>
public sealed class HomeProductivityCuiNotesRunSessionTests
{
    [Fact]
    public async Task Selected_rich_run_uses_native_input_and_proposes_only_that_run_without_losing_its_paragraph()
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await using var mounted = await MountedRun.CreateAsync(owner);
            var session = mounted.Session;
            var original = session.CaptureOriginalParagraph();
            var presenter = mounted.Presenter;
            Assert.Equal("middle", mounted.Input.Text);
            Assert.Equal("middle", LayoutText(presenter));
            Assert.False(session.IsDirty);
            var rich = At(presenter, 1);
            Assert.Equal(FontWeight.Bold, rich.Typeface.Weight);
            Assert.Equal(FontStyle.Italic, rich.Typeface.Style);
            Assert.Equal(24, rich.FontRenderingEmSize);
            Assert.Equal(Colors.Red, Assert.IsAssignableFrom<ISolidColorBrush>(rich.ForegroundBrush).Color);
            Assert.Equal(Colors.Yellow, Assert.IsAssignableFrom<ISolidColorBrush>(rich.BackgroundBrush).Color);
            Assert.Contains(rich.TextDecorations!, item => item.Location == TextDecorationLocation.Underline);
            Assert.Contains(rich.TextDecorations!, item => item.Location == TextDecorationLocation.Strikethrough);

            // Actual native selection replacement, not a test-only setter on session state.
            mounted.Input.SelectionStart = 1;
            mounted.Input.SelectionEnd = 4;
            mounted.Window.KeyTextInput("XYZ");
            mounted.Window.UpdateLayout();
            Assert.Equal("mXYZle", mounted.Input.Text);
            Assert.Equal("mXYZle", session.DraftText);
            Assert.True(session.IsDirty);
            Assert.Same(presenter, mounted.Presenter);
            Assert.Equal(4, mounted.Input.CaretIndex);
            Assert.Equal(4, mounted.Input.SelectionStart);
            Assert.Equal(4, mounted.Input.SelectionEnd);
            Assert.Equal(FontWeight.Bold, At(presenter, 2).Typeface.Weight);

            var proposal = session.CaptureTextProposal();
            Assert.Equal("text.run.text", proposal.ActionId);
            Assert.Equal(1, proposal.Version);
            Assert.Equal("text.paragraph", proposal.ObjectType);
            Assert.Equal(original.ObjectId, Assert.Single(proposal.ObjectIds));
            Assert.Equal(owner.Original.SelectedRunId, proposal.Arguments.GetProperty("runId").GetGuid());
            Assert.Equal("mXYZle", proposal.Arguments.GetProperty("text").GetString());
            Assert.Equal(owner.Original.Context.CanonicalRevision, proposal.CanonicalExpectedRevision);
            Assert.Null(proposal.CanonicalExpectedRevision.Sequence);
            Assert.NotNull(proposal.CanonicalExpectedRevision.VersionId);
            Assert.True(session.IsDirty); // a proposal has not been saved

            var transformed = new HomeNotesObjectHandler("text.paragraph").Transform(original, proposal);
            var runs = transformed.Content.GetProperty("Runs");
            Assert.Equal(3, runs.GetArrayLength());
            AssertJson(original.Content.GetProperty("Runs")[0], runs[0]);
            AssertJson(original.Content.GetProperty("Runs")[2], runs[2]);
            Assert.Equal(owner.Original.SelectedRunId, runs[1].GetProperty("Id").GetGuid());
            Assert.True(runs[1].GetProperty("Bold").GetBoolean());
            Assert.True(runs[1].GetProperty("Italic").GetBoolean());
            AssertJson(original.Content.GetProperty("Runs")[1].GetProperty("FutureRun"), runs[1].GetProperty("FutureRun"));
            Assert.Equal("before mXYZle after", transformed.Content.GetProperty("PlainText").GetString());
            AssertJson(original.Content.GetProperty("Paragraph"), transformed.Content.GetProperty("Paragraph"));
            AssertJson(original.Content.GetProperty("FutureParagraph"), transformed.Content.GetProperty("FutureParagraph"));
            AssertJson(original.Formatting, transformed.Formatting);
            AssertJson(original.Accessibility, transformed.Accessibility);
            AssertJson(original.Layout, transformed.Layout);
            Assert.Equal(original.AssetReferences, transformed.AssetReferences);
            AssertJson(original.Extensions!["futureEnvelope"], transformed.Extensions!["futureEnvelope"]);
            AssertJson(original.Content, session.CaptureOriginalParagraph().Content);
            AssertJson(original.Content, owner.Current!.Paragraph.Content);
            var admission = new HomeProductivityEngine().ApplyAction(session.Context, proposal);
            Assert.False(admission.Succeeded);
            Assert.Equal("ArtifactExecutionRequired", admission.Code);
            Assert.Equal(HomeProductivityArtifactOutcome.NotExecuted, admission.Outcome);
        });
    }

    [Theory]
    [InlineData("नमस्ते 👩‍💻 — e\u0301 عربي")]
    [InlineData("")]
    public async Task Unicode_and_empty_native_edits_keep_run_identity_and_prior_proposals_are_immutable(string replacement)
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await using var mounted = await MountedRun.CreateAsync(owner);
            mounted.ReplaceText(replacement);
            var captured = mounted.Session.CaptureTextProposal();
            Assert.Equal(replacement, mounted.Session.DraftText);
            Assert.Equal(replacement, captured.Arguments.GetProperty("text").GetString());
            var presentation = CuiFormattedTextInput.GetPresentation(mounted.Input);
            Assert.NotNull(presentation);
            Assert.Equal(replacement, presentation.Text);
            Assert.Equal(replacement, string.Concat(presentation.Runs.Select(run => run.Text)));
            if (replacement.Length == 0) Assert.Empty(presentation.Runs);
            mounted.Append("!");
            var next = mounted.Session.CaptureTextProposal();
            Assert.Equal(replacement, captured.Arguments.GetProperty("text").GetString());
            Assert.Equal(replacement + "!", next.Arguments.GetProperty("text").GetString());
            Assert.Equal(captured.Arguments.GetProperty("runId").GetGuid(), next.Arguments.GetProperty("runId").GetGuid());
            Assert.Equal(captured.CanonicalExpectedRevision, next.CanonicalExpectedRevision);
            var transformed = new HomeNotesObjectHandler("text.paragraph").Transform(mounted.Session.CaptureOriginalParagraph(), captured);
            Assert.Equal("before " + replacement + " after", transformed.Content.GetProperty("PlainText").GetString());
        });
    }

    [Fact]
    public async Task Native_preedit_remains_uncommitted_and_cannot_be_published_as_a_finished_proposal()
    {
        await InNativeUi(async () =>
        {
            await using var mounted = await MountedRun.CreateAsync(new ObservedParagraph());
            mounted.Input.CaretIndex = 2;
            mounted.Input.SelectionStart = 2;
            mounted.Input.SelectionEnd = 2;
            var presenter = mounted.Presenter;
            // Exercises the actual native presenter's composition path. This does not claim
            // that an operating-system input-method service was driven by the headless test.
            presenter.PreeditText = "あ";
            mounted.Window.UpdateLayout();
            Assert.True(mounted.Session.HasActiveComposition);
            Assert.Equal("miあddle", LayoutText(presenter));
            Assert.Equal("middle", mounted.Input.Text);
            Assert.Equal("middle", mounted.Session.DraftText);
            Assert.False(mounted.Session.IsDirty);
            Assert.Equal(FontWeight.Bold, At(presenter, 2).Typeface.Weight);
            Assert.Contains(At(presenter, 2).TextDecorations!, item => item.Location == TextDecorationLocation.Underline);
            Assert.Throws<InvalidOperationException>(() => mounted.Session.CaptureTextProposal());
            Assert.Null(mounted.Session.RetiredReason);
            presenter.PreeditText = null;
            mounted.Window.KeyTextInput("é");
            mounted.Window.UpdateLayout();
            Assert.False(mounted.Session.HasActiveComposition);
            Assert.Equal("miéddle", mounted.Session.CaptureTextProposal().Arguments.GetProperty("text").GetString());
            Assert.Same(presenter, mounted.Presenter);
            Assert.Equal(3, mounted.Input.CaretIndex);
        });
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("app")]
    [InlineData("artifact")]
    [InlineData("selection")]
    [InlineData("run")]
    [InlineData("content")]
    [InlineData("formatting")]
    [InlineData("assets")]
    [InlineData("extensions")]
    public async Task Current_owner_drift_refuses_proposal_and_retains_the_original_draft_without_rebase(string change)
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await using var mounted = await MountedRun.CreateAsync(owner);
            mounted.Append(" unsaved");
            var original = mounted.Session.CaptureOriginalParagraph();
            var prior = owner.Current!;
            owner.Current = change switch
            {
                "revision" => prior with { Context = prior.Context with { ArtifactRevision = new(VersionId: Guid.NewGuid()) } },
                "app" => prior with { Context = prior.Context with { AppId = "another-app" } },
                "artifact" => prior with { Context = prior.Context with { ArtifactId = "another-artifact" } },
                "selection" => prior with { Context = prior.Context with { SelectedObjectIds = [Guid.NewGuid()] } },
                "run" => prior with { SelectedRunId = prior.Paragraph.Content.GetProperty("Runs")[0].GetProperty("Id").GetGuid() },
                "content" => prior with { Paragraph = prior.Paragraph with { Content = WithContentField(prior.Paragraph.Content, "FutureOwnerState", "changed") } },
                "formatting" => prior with { Paragraph = prior.Paragraph with { Formatting = Json("{\"owner\":\"changed\"}") } },
                "assets" => prior with { Paragraph = prior.Paragraph with { AssetReferences = ["another-asset"] } },
                "extensions" => prior with { Paragraph = prior.Paragraph with { Extensions = new Dictionary<string, JsonElement> { ["futureEnvelope"] = Json("false") } } },
                _ => throw new InvalidOperationException("Unknown drift fixture.")
            };
            // Capture must do its own fresh check even when the host has not called RefreshSource.
            Assert.Throws<InvalidOperationException>(() => mounted.Session.CaptureTextProposal());
            Assert.False(mounted.Input.IsEffectivelyEnabled);
            Assert.Equal("middle unsaved", mounted.Session.DraftText);
            Assert.True(mounted.Session.IsDirty);
            AssertJson(original.Content, mounted.Session.CaptureOriginalParagraph().Content);
            Assert.Equal(prior.Context.CanonicalRevision, mounted.Session.Context.CanonicalRevision);
            owner.Current = prior;
            Assert.False(mounted.Session.RefreshSource());
            Assert.Throws<InvalidOperationException>(() => mounted.Session.CaptureTextProposal());
            Assert.Equal("middle unsaved", mounted.Session.DraftText);
        });
    }

    [Fact]
    public async Task Mutable_caller_collections_and_disposed_json_cannot_rewrite_the_captured_source_or_proposal()
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            var selected = new[] { owner.Original.Paragraph.ObjectId };
            var supported = new HashSet<string>(StringComparer.Ordinal) { "text.paragraph", "table" };
            var assets = new[] { "asset:original" };
            var extensions = new Dictionary<string, JsonElement> { ["futureEnvelope"] = Json("{\"value\":7}") };
            using var content = JsonDocument.Parse(owner.Original.Paragraph.Content.GetRawText());
            var mutableOriginal = owner.Original with
            {
                Context = owner.Original.Context with { SelectedObjectIds = selected, SupportedObjectTypes = supported },
                Paragraph = owner.Original.Paragraph with { Content = content.RootElement, AssetReferences = assets, Extensions = extensions }
            };
            var bindings = new HomeProductivityNotesBinding[]
            { new("notes-" + mutableOriginal.Paragraph.ObjectId.ToString("N"), mutableOriginal.Paragraph.ObjectId, content.RootElement) };
            var rendered = new HomeProductivityEngine().RenderObject(mutableOriginal.Paragraph) with { NotesBindings = bindings };
            // The live owner has an independent equal snapshot, while the original argument's
            // arrays/dictionary/document are deliberately still owned by the caller.
            owner.Current = mutableOriginal with
            {
                Context = mutableOriginal.Context with { SelectedObjectIds = selected.ToArray(), SupportedObjectTypes = supported.ToHashSet(StringComparer.Ordinal) },
                Paragraph = mutableOriginal.Paragraph with
                { Content = content.RootElement.Clone(), AssetReferences = assets.ToArray(), Extensions = new Dictionary<string, JsonElement>(extensions) }
            };
            await using var mounted = await MountedRun.CreateAsync(owner, mutableOriginal, rendered);
            selected[0] = Guid.NewGuid();
            supported.Clear();
            assets[0] = "asset:replaced";
            extensions["futureEnvelope"] = Json("null");
            bindings[0] = bindings[0] with { ObjectId = Guid.NewGuid() };
            content.Dispose();
            mounted.Append("!");
            var proposal = mounted.Session.CaptureTextProposal();
            Assert.Equal(mutableOriginal.Paragraph.ObjectId, Assert.Single(mounted.Session.Context.SelectedObjectIds));
            Assert.Contains("text.paragraph", mounted.Session.Context.SupportedObjectTypes);
            var captured = mounted.Session.CaptureOriginalParagraph();
            Assert.Equal("asset:original", Assert.Single(captured.AssetReferences));
            Assert.Equal(7, captured.Extensions!["futureEnvelope"].GetProperty("value").GetInt32());
            Assert.Equal("middle!", proposal.Arguments.GetProperty("text").GetString());
            Assert.Throws<NotSupportedException>(() => ((IList<Guid>)proposal.ObjectIds)[0] = Guid.NewGuid());
            Assert.Throws<NotSupportedException>(() => ((IList<Guid>)mounted.Session.Context.SelectedObjectIds)[0] = Guid.NewGuid());
            Assert.Throws<NotSupportedException>(() => ((IList<string>)captured.AssetReferences)[0] = "replacement");
            Assert.Throws<NotSupportedException>(() => captured.Extensions!["futureEnvelope"] = Json("false"));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_callback_cannot_publish_after_reentrantly_cancelling_or_disposing_the_mount(bool dispose)
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await using var mounted = await MountedRun.CreateAsync(owner);
            mounted.Append(" retained");
            Task? actualClose = null;
            owner.BeforeObserve = dispose ? () => { actualClose = mounted.Session.CloseAndDrainAsync(); } : mounted.CancelLifetime;
            if (dispose)
                Assert.Throws<ObjectDisposedException>(() => mounted.Session.CaptureTextProposal());
            else
                Assert.Throws<InvalidOperationException>(() => mounted.Session.CaptureTextProposal());
            Assert.Equal("middle retained", mounted.Session.DraftText);
            Assert.True(mounted.Session.IsDirty);
            Assert.NotNull(mounted.Session.RetiredReason);
            owner.BeforeObserve = null;
            if (actualClose is not null) await actualClose;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("middle retained", mounted.Session.DraftText);
            if (dispose)
                Assert.Throws<ObjectDisposedException>(() => mounted.Session.CaptureTextProposal());
            else
            {
                Assert.False(mounted.Input.IsEffectivelyEnabled);
                Assert.False(mounted.Session.RefreshSource());
            }
        });
    }

    [Fact]
    public async Task Unobservable_or_cancelled_source_keeps_the_draft_and_disposal_detaches_input_callbacks()
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await using var mounted = await MountedRun.CreateAsync(owner);
            mounted.Append(" retained");
            var observationFailure = new IOException("Fixture owner is unavailable.");
            owner.BeforeObserve = () => throw observationFailure;
            Assert.Same(observationFailure, Assert.Throws<IOException>(() => mounted.Session.CaptureTextProposal()));
            Assert.False(mounted.Input.IsEffectivelyEnabled);
            Assert.Equal("middle retained", mounted.Session.DraftText);
            await mounted.Session.CloseAndDrainAsync();
            // A late holder of the native control cannot mutate the disposed session's recovery draft.
            mounted.Input.Text = "late external write";
            mounted.CancelLifetime();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("middle retained", mounted.Session.DraftText);
            Assert.Throws<ObjectDisposedException>(() => mounted.Session.CaptureTextProposal());
        });
    }

    [Fact]
    public async Task Terminal_close_is_once_only_and_joins_real_CUI_cleanup_without_discarding_the_draft()
    {
        await InNativeUi(async () =>
        {
            await using var mounted = await MountedRun.CreateAsync(new ObservedParagraph());
            mounted.Append(" recoverable");
            var close = mounted.Session.CloseAndDrainAsync();
            Assert.Same(close, mounted.Session.CloseAndDrainAsync());
            Assert.Throws<ObjectDisposedException>(() => mounted.Session.CaptureTextProposal());
            await close;
            Assert.True(close.IsCompletedSuccessfully);
            Assert.True(mounted.Input.IsReadOnly);
            Assert.Equal("middle recoverable", mounted.Session.DraftText);
            mounted.Input.Text = "late holder";
            Assert.Equal("middle recoverable", mounted.Session.DraftText);
            Assert.Same(close, mounted.Session.CloseAndDrainAsync());
        });
    }

    [Fact]
    public async Task A_source_failure_after_materialization_is_returned_only_through_the_awaited_creation_and_cleanup()
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            var failure = new IOException("Owner withdrew during the final opening check.");
            owner.BeforeObserve = () =>
            {
                if (owner.ObservationCount == 2) throw failure;
            };
            using var lifetime = new CancellationTokenSource();
            var creation = HomeProductivityCuiNotesRunSession.CreateAsync(owner.Rendered, owner.Original, owner.Observe, lifetime.Token);
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => creation));
            Assert.Equal(2, owner.ObservationCount); // the second check follows acquisition of both actual loaders
            lifetime.Cancel();
            Dispatcher.UIThread.RunJobs();
            owner.BeforeObserve = null;
            await using var reopened = await MountedRun.CreateAsync(owner);
            reopened.Append(" usable");
            Assert.Equal("middle usable", reopened.Session.CaptureTextProposal().Arguments.GetProperty("text").GetString());
        });
    }

    [Theory]
    [InlineData("missing-target")]
    [InlineData("duplicate-run-id")]
    [InlineData("sequence-revision")]
    [InlineData("binding-content")]
    [InlineData("unbound-cui")]
    [InlineData("extra-action")]
    public async Task Malformed_identity_binding_or_source_is_refused_before_a_native_view_is_exposed(string invalid)
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            var original = owner.Original;
            var rendered = owner.Rendered;
            switch (invalid)
            {
                case "missing-target": original = original with { SelectedRunId = Guid.NewGuid() }; break;
                case "duplicate-run-id":
                    var content = JsonNode.Parse(original.Paragraph.Content.GetRawText())!;
                    content["Runs"]![0]!["Id"] = original.SelectedRunId;
                    original = original with { Paragraph = original.Paragraph with { Content = JsonSerializer.SerializeToElement(content) } };
                    break;
                case "sequence-revision": original = original with { Context = original.Context with { ArtifactRevision = new(Sequence: 12) } }; break;
                case "binding-content":
                    rendered = rendered with { NotesBindings = [rendered.NotesBindings[0] with { CanonicalBlock = Json("{}") }] };
                    break;
                case "unbound-cui": rendered = rendered with { CuiSource = "<Cui><Object Type='spe.notes' id='unbound'/></Cui>" }; break;
                case "extra-action":
                    rendered = rendered with { CuiSource = rendered.CuiSource.Replace("</Cui>", "<Button Action='save' /></Cui>", StringComparison.Ordinal) };
                    break;
            }
            owner.Current = original;
            using var lifetime = new CancellationTokenSource();
            await Assert.ThrowsAsync<InvalidDataException>(() => HomeProductivityCuiNotesRunSession.CreateAsync(rendered, original, owner.Observe, lifetime.Token));
            Assert.Equal(0, owner.ObservationCount); // invalid binding/payload is rejected before owner callbacks
        });
    }

    [Fact]
    public async Task A_real_mount_lifetime_is_required_and_an_already_cancelled_mount_cannot_open()
    {
        await InNativeUi(async () =>
        {
            var owner = new ObservedParagraph();
            await Assert.ThrowsAsync<ArgumentException>(() => HomeProductivityCuiNotesRunSession.CreateAsync(owner.Rendered, owner.Original, owner.Observe, CancellationToken.None));
            using var lifetime = new CancellationTokenSource();
            lifetime.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => HomeProductivityCuiNotesRunSession.CreateAsync(owner.Rendered, owner.Original, owner.Observe, lifetime.Token));
            Assert.Equal(0, owner.ObservationCount);
        });
    }

    [Fact]
    public async Task Native_dispatch_waits_for_the_actual_async_body_and_retains_its_late_failure()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new IOException("The actual native test body failed after its await.");
        var actual = InNativeUi(async () =>
        {
            Dispatcher.UIThread.VerifyAccess();
            entered.SetResult();
            await release.Task;
            Dispatcher.UIThread.VerifyAccess();
            throw failure;
        });
        Exception? assertionFailure = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(actual.IsCompleted);
        }
        catch (Exception error) { assertionFailure = error; }
        finally { release.TrySetResult(); }
        var observed = await Record.ExceptionAsync(() => actual);
        if (assertionFailure is not null)
        {
            if (observed is not null)
                throw new AggregateException("The dispatch ownership assertion and its actual body both failed.", assertionFailure, observed);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(assertionFailure).Throw();
        }
        Assert.Same(failure, observed);
    }

    private static async Task InNativeUi(Func<Task> action)
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HomeNotesRunTestApplication));
        try
        {
            // The maintained API has no Dispatch(Func<Task>) overload. Without an explicit
            // result this would select T=Task, return Task<Task>, and retire the UI scope
            // before the actual asynchronous body and its owned cleanup had completed.
            await session.Dispatch<bool>(async () => { await action(); return true; }, CancellationToken.None);
        }
        catch (Exception original)
        {
            try { await session.DisposeAsync(); }
            catch (Exception cleanup)
            { throw new AggregateException("The native test body and its dispatcher cleanup both failed.", original, cleanup); }
            throw;
        }
        await session.DisposeAsync();
    }

    private sealed class ObservedParagraph
    {
        public HomeProductivityNotesRunObservation Original { get; }
        public HomeProductivityObjectRenderResult Rendered { get; }
        public HomeProductivityNotesRunObservation? Current { get; set; }
        public Action? BeforeObserve { get; set; }
        public int ObservationCount { get; private set; }

        public ObservedParagraph()
        {
            var block = new NotesBlock
            {
                PlainText = "before middle after",
                Runs =
                [
                    new() { Text = "before ", FontSize = 12 },
                    new() { Text = "middle", FontSize = 24, Bold = true, Italic = true, Underline = true,
                        StrikeThrough = true, Foreground = "#FFFF0000", Background = "#FFFFFF00", Language = "en-GB" },
                    new() { Text = " after", FontSize = 16, Link = "https://example.test/retained" }
                ],
                Paragraph = new() { IndentLeft = 8, KeepWithNext = true, LineSpacing = 1.75 },
                Metadata = new() { ["owner"] = "retained" }
            };
            var source = HomeNotesSharedObjects.Project(block);
            var content = JsonNode.Parse(source.Content.GetRawText())!;
            content["FutureParagraph"] = JsonNode.Parse("{\"nested\":[1,\"untouched\"]}");
            content["Runs"]![1]!["FutureRun"] = JsonNode.Parse("{\"version\":9,\"payload\":\"untouched\"}");
            content["Paragraph"]!["FutureSpacing"] = 4;
            source = source with
            {
                Content = JsonSerializer.SerializeToElement(content),
                Formatting = Json("{\"futureStyle\":\"retain\"}"),
                Accessibility = Json("{\"label\":\"retained paragraph\"}"),
                Layout = Json("{\"futureLayout\":7}"),
                AssetReferences = ["asset:original"],
                Extensions = new Dictionary<string, JsonElement> { ["futureEnvelope"] = Json("{\"version\":3}") }
            };
            var context = new HomeProductivityContext("paragraph-binding-test", "artifact-" + Guid.NewGuid().ToString("N"), 0,
                [source.ObjectId], new HashSet<string>(StringComparer.Ordinal) { "text.paragraph", "table" })
            { ArtifactRevision = new(VersionId: Guid.NewGuid()) };
            Current = Original = new(context, source, block.Runs[1].Id);
            Rendered = new HomeProductivityEngine().RenderObject(source);
        }

        public HomeProductivityNotesRunObservation? Observe()
        {
            ObservationCount++;
            BeforeObserve?.Invoke();
            return Current;
        }
    }

    private sealed class MountedRun : IAsyncDisposable
    {
        private readonly CancellationTokenSource _lifetime = new();
        public HomeProductivityCuiNotesRunSession Session { get; private set; } = null!;
        public TextBox Input { get; private set; } = null!;
        public Window Window { get; private set; } = null!;
        public CuiFormattedTextPresenter Presenter => Assert.Single(Input.GetVisualDescendants().OfType<CuiFormattedTextPresenter>());

        private MountedRun() { }

        public static async Task<MountedRun> CreateAsync(ObservedParagraph owner, HomeProductivityNotesRunObservation? original = null,
            HomeProductivityObjectRenderResult? rendered = null)
        {
            var mounted = new MountedRun();
            try
            {
                mounted.Session = await HomeProductivityCuiNotesRunSession.CreateAsync(
                    rendered ?? owner.Rendered, original ?? owner.Original, owner.Observe, mounted._lifetime.Token);
                mounted.Input = Assert.IsType<TextBox>(mounted.Session.View);
                mounted.Window = new() { Content = mounted.Input, Width = 620, Height = 180 };
                mounted.Window.Show();
                mounted.Input.Focus();
                mounted.Window.UpdateLayout();
                return mounted;
            }
            catch (Exception creationFailure)
            {
                try { await mounted.DisposeAsync(); }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException("The native fixture and its acquired cleanup both failed.", creationFailure, cleanupFailure);
                }
                throw;
            }
        }

        public void ReplaceText(string text)
        {
            Input.SelectAll();
            if (text.Length == 0)
            {
                Window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
                Window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.None, null);
            }
            else Window.KeyTextInput(text);
            Window.UpdateLayout();
        }

        public void Append(string text)
        {
            Input.CaretIndex = Input.Text?.Length ?? 0;
            Input.SelectionStart = Input.CaretIndex;
            Input.SelectionEnd = Input.CaretIndex;
            Window.KeyTextInput(text);
            Window.UpdateLayout();
        }

        public void CancelLifetime() => _lifetime.Cancel();

        public async ValueTask DisposeAsync()
        {
            var failures = new List<Exception>();
            try
            {
                if (Session is not null) await Session.CloseAndDrainAsync();
            }
            catch (Exception error) { failures.Add(error); }
            try { Window?.Close(); }
            catch (Exception error) { failures.Add(error); }
            try { _lifetime.Dispose(); }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count == 1 && failures[0] is not OperationCanceledException)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count != 0)
                throw new AggregateException("The native fixture retained all original cleanup failures.", failures);
        }
    }

    private static JsonElement WithContentField(JsonElement source, string name, string value)
    {
        var content = JsonNode.Parse(source.GetRawText())!;
        content[name] = value;
        return JsonSerializer.SerializeToElement(content);
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static void AssertJson(JsonElement expected, JsonElement actual) => Assert.True(JsonElement.DeepEquals(expected, actual));

    private static string LayoutText(CuiFormattedTextPresenter presenter) =>
        string.Concat(presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns)
            .OfType<ShapedTextRun>().Select(run => run.Text.ToString()));

    private static TextRunProperties At(CuiFormattedTextPresenter presenter, int index)
    {
        var offset = 0;
        foreach (var run in presenter.TextLayout.TextLines.SelectMany(line => line.TextRuns).OfType<ShapedTextRun>())
        {
            if (index < offset + run.Length) return run.Properties;
            offset += run.Length;
        }
        throw new InvalidOperationException("Expected character is absent from the actual shaped native layout.");
    }
}

public sealed class HomeNotesRunTestApplication : Avalonia.Application
{
    public override void Initialize() => CuiNativeHost.InitialisePrimitiveTheme(this);

    public static AppBuilder BuildAvaloniaApp() => CuiNativeHost.ConfigureFonts(AppBuilder.Configure<HomeNotesRunTestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }));
}
