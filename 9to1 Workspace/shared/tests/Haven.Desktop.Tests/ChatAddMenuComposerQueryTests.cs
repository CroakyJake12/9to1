using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Haven.Core;
using Haven.Desktop.Views.Pages.Chat;
using Haven.Desktop.Views.Shell.TopRail;
using Haven.UI;
using HavenOS.Apps.Assistants.Contracts;
using HavenButton = Haven.UI.Components.Button;

namespace Haven.Desktop.Tests;

public sealed partial class ChatAddMenuAtlasTests
{
    [AvaloniaTheory]
    [InlineData(400, 640)]
    [InlineData(900, 760)]
    public async Task Empty_composer_keeps_native_focus_and_category_geometry_between_pointer_press_and_release(
        int width, int height)
    {
        await using var rig = await Rig.CreateAsync(width, height, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create();
        rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        rig.Scene.ShowAddMenu();
        await rig.SettleAsync();

        var input = rig.Message;
        var host = rig.PopupHost;
        var category = Assert.Single(Results(rig.Scene), row => Title(row) == "Document reader");
        Assert.Equal("", input.Text);
        Assert.True(input.IsFocused);
        Assert.False(host.Focusable);
        Assert.False(rig.Scene.AddMenuPopup!.TakesFocusFromNativeControl);
        AssertInViewport(host, category);
        var composerOrigin = rig.Scene.ComposerView.TranslatePoint(default, rig.Window);
        var composerSize = rig.Scene.ComposerView.Bounds.Size;
        var categoryBounds = category.Bounds;
        var hostWindow = Assert.IsType<Window>(TopLevel.GetTopLevel(host));
        var point = category.TranslatePoint(new Point(categoryBounds.Width / 2, categoryBounds.Height / 2), hostWindow)!.Value;

        hostWindow.MouseMove(point);
        hostWindow.MouseDown(point, MouseButton.Left);
        await rig.SettleAsync();
        Assert.Same(input, rig.Message);
        Assert.True(input.IsFocused);
        Assert.Equal(composerOrigin, rig.Scene.ComposerView.TranslatePoint(default, rig.Window));
        Assert.Equal(composerSize, rig.Scene.ComposerView.Bounds.Size);
        Assert.Equal(categoryBounds, category.Bounds);
        // Release outside the row so a geometry check cannot accept the resource.
        var outside = host.TranslatePoint(new Point(2, 2), hostWindow)!.Value;
        hostWindow.MouseMove(outside);
        hostWindow.MouseUp(outside, MouseButton.Left);
        await rig.SettleAsync();

        Assert.Contains(Results(rig.Scene), row => Title(row) == "Document reader");
        Assert.Contains(Results(rig.Scene), row => Title(row) == "Unavailable integration");
        Assert.True(input.IsFocused);
        Assert.Equal("", input.Text);
        Assert.Empty(owner.Accepted);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task Composer_query_filters_only_new_middle_text_and_Enter_accepts_the_highlight_without_sending()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create();
        rig.Scene.SetCatalogue(catalogue.Agents, catalogue.Capabilities, catalogue.Skills, catalogue.Apps);
        rig.Scene.SetAttachmentChips([new("existing-file", "Saved source", "file")]);
        const string draft = "Existing Boards text. Keep this tail.";
        const int caret = 22;
        rig.Scene.Input.Text = draft; rig.Scene.Input.SetSelection(caret, caret);
        await OpenAttachAsync(rig);
        Assert.True(rig.Message.IsFocused);
        Assert.Equal(draft, rig.Scene.Input.Text);
        Assert.Equal(caret, rig.Scene.Input.CaretIndex);
        Assert.Contains(Results(rig.Scene), item => Title(item) == "Document reader");
        Assert.Contains(Results(rig.Scene), item => Title(item) == "Boards");
        Assert.Contains(Results(rig.Scene), item => Title(item) == "Unavailable integration");

        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        Assert.Equal(draft.Insert(caret, "Document"), rig.Scene.Input.Text);
        Assert.Equal("Document reader", Title(Assert.Single(Results(rig.Scene))));
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        Assert.True(IsSelected(Assert.Single(Results(rig.Scene))));
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
        await rig.SettleAsync();

        Assert.Same(catalogue.Capabilities[0], Assert.Single(owner.Accepted).Item);
        Assert.Equal(draft, rig.Scene.Input.Text);
        Assert.Equal(caret, rig.Scene.Input.CaretIndex);
        Assert.True(rig.Message.IsFocused);
        Assert.False(rig.Scene.AddMenuPopup!.IsOpen);
        Assert.Equal("existing-file", Assert.Single(rig.Scene.ComposerSource.Chips).Id);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opening_preserves_the_native_selection_and_first_query_typing_inserts_at_its_caret(bool backwards)
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create();
        rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        const string draft = "Alpha keep Omega";
        rig.Message.Text = draft;
        rig.Message.SelectionStart = backwards ? 10 : 6;
        rig.Message.SelectionEnd = backwards ? 6 : 10;
        var caret = rig.Message.CaretIndex;
        await OpenAttachAsync(rig);
        Assert.Equal("keep", rig.Message.SelectedText);
        Assert.Equal(caret, rig.Message.CaretIndex);
        Assert.True(rig.Message.IsFocused);

        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        Assert.Equal(draft.Insert(caret, "Document"), rig.Message.Text);
        rig.Click(Assert.Single(Results(rig.Scene)));
        await rig.SettleAsync();
        Assert.Single(owner.Accepted);
        Assert.Equal(draft, rig.Message.Text);
        Assert.Equal(caret, rig.Message.CaretIndex);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaTheory]
    [InlineData(false, RawInputModifiers.None)]
    [InlineData(false, RawInputModifiers.Control)]
    [InlineData(false, RawInputModifiers.Alt)]
    [InlineData(true, RawInputModifiers.None)]
    public async Task Empty_result_Enter_never_sends_and_dismissal_retains_query_as_ordinary_draft(
        bool pointerClose, RawInputModifiers modifiers)
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        rig.Message.Text = "Before  after"; rig.Scene.Input.SetSelection(7, 7);
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("unmatched query");
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter, modifiers);
        Assert.True(rig.Scene.AddMenuPopup!.IsOpen);
        Assert.Empty(owner.Accepted);
        Assert.Equal(0, owner.Sends);
        if (pointerClose)
        {
            var outside = new Point(rig.Window.ClientSize.Width - 12, 12);
            rig.Window.MouseMove(outside);
            rig.Window.MouseDown(outside, MouseButton.Left);
            rig.Window.MouseUp(outside, MouseButton.Left);
        }
        else PressQueryKey(rig, Key.Escape, PhysicalKey.Escape);
        await rig.SettleAsync();
        Assert.False(rig.Scene.AddMenuPopup.IsOpen);
        Assert.Equal("Before unmatched query after", rig.Message.Text);
        Assert.Equal(7 + "unmatched query".Length, rig.Message.CaretIndex);
        Assert.True(rig.Message.IsFocused);
    }

    [AvaloniaFact]
    public async Task Assistant_navigation_retains_the_query_even_when_a_caller_acknowledges_the_event()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var assistant = new AssistantDefinitionSnapshot(
            new AssistantIdentity("fixture-den", "personal", "configured-helper"), 7,
            ConfiguredIdentityKind.Assistant,
            new AssistantConfiguration { Name = "Configured Helper", Description = "Open its existing workspace." }, []);
        await OpenAttachAsync(rig);
        rig.Scene.SetAssistantCatalogue([assistant]);
        await rig.SettleAsync();
        rig.Window.KeyTextInput("Helper");
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
        await rig.SettleAsync();
        Assert.Same(assistant, Assert.Single(owner.Accepted).Item);
        Assert.Equal("Helper", rig.Message.Text);
        Assert.False(rig.Scene.AddMenuPopup!.IsOpen);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task Catalogue_refresh_retires_the_highlight_before_Enter_can_accept_a_replaced_resource()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var capability = Catalogue.Create().Capabilities[0];
        var replacement = capability with { Id = Guid.NewGuid() };
        rig.Scene.SetCatalogue([], [capability], [], []);
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        rig.Scene.SetCatalogue([], [replacement], [], []);
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
        Assert.Empty(owner.Accepted);
        Assert.Equal("Document", rig.Message.Text);
        Assert.True(rig.Scene.AddMenuPopup!.IsOpen);
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
        await rig.SettleAsync();
        Assert.Same(replacement, Assert.Single(owner.Accepted).Item);
        Assert.Equal("", rig.Message.Text);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Popup_close_cannot_publish_a_resource_or_chooser_after_its_target_changes_or_reopens(
        bool reopen, bool files)
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create();
        rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        var chooserActions = new List<AddMenu.AddMenuAction>();
        rig.Scene.AddActionSelected += (_, action) => chooserActions.Add(action);
        await OpenAttachAsync(rig);
        var query = files ? "device" : "Document";
        rig.Window.KeyTextInput(query);
        await rig.SettleAsync();
        EventHandler<EventArgs>? onClosed = null;
        onClosed = (_, _) =>
        {
            rig.Scene.AddMenuPopup!.Closed -= onClosed;
            if (reopen) rig.Scene.ShowAddMenu();
            else owner.Identity = new object();
        };
        rig.Scene.AddMenuPopup!.Closed += onClosed;
        rig.Click(Assert.Single(Results(rig.Scene)));
        await rig.SettleAsync();
        Assert.Equal(0, owner.Attempts);
        Assert.Empty(owner.Accepted);
        Assert.Empty(chooserActions);
        Assert.Equal(query, rig.Message.Text);
        Assert.Equal(reopen, rig.Scene.AddMenuPopup.IsOpen);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task Native_IME_preedit_keeps_candidate_arrows_and_Enter_out_of_Attach_admission()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var capability = Catalogue.Create().Capabilities[0];
        rig.Scene.SetCatalogue([], [capability,
            capability with { Id = Guid.NewGuid(), Name = "Document second" }], [], []);
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        var highlighted = Assert.Single(Results(rig.Scene), IsSelected);
        var presenter = Assert.Single(rig.Message.GetVisualDescendants().OfType<TextPresenter>());
        presenter.PreeditText = "uncommitted";
        try
        {
            PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
            Assert.Same(highlighted, Assert.Single(Results(rig.Scene), IsSelected));
            PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
            await rig.SettleAsync();
            Assert.Empty(owner.Accepted);
            Assert.Equal(0, owner.Attempts);
            Assert.Equal(0, owner.Sends);
            Assert.Contains("Document", rig.Message.Text);
        }
        finally { presenter.PreeditText = string.Empty; }
    }

    [AvaloniaTheory]
    [InlineData("identity")]
    [InlineData("caret")]
    [InlineData("surrounding-text")]
    public async Task Stale_query_cannot_accept_a_resource_or_consume_the_newer_draft(string change)
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create();
        rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        rig.Message.Text = "Before  after"; rig.Scene.Input.SetSelection(7, 7);
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        var draft = rig.Message.Text;
        if (change == "identity") owner.Identity = new object();
        else if (change == "caret") rig.Scene.Input.SetSelection(0, 0);
        else
        {
            draft = "Newer " + draft;
            rig.Message.Text = draft;
            await rig.SettleAsync();
            Assert.False(rig.Scene.AddMenuPopup!.IsOpen);
        }
        if (rig.Scene.AddMenuPopup!.IsOpen) rig.Click(Assert.Single(Results(rig.Scene)));
        await rig.SettleAsync();
        Assert.Equal(draft, rig.Message.Text);
        Assert.Empty(owner.Accepted);
        Assert.Equal(0, owner.Sends);
        Assert.False(rig.Scene.AddMenuPopup.IsOpen);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_without_real_acceptance_or_during_owner_retirement_retains_the_query(bool retires)
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene) { Acknowledge = false };
        var catalogue = Catalogue.Create(); rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        if (retires) owner.BeforeApply = _ => owner.Current = false;
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        rig.Click(Assert.Single(Results(rig.Scene)));
        await rig.SettleAsync();
        Assert.Equal("Document", rig.Message.Text);
        Assert.Equal(1, owner.Attempts);
        Assert.Equal(retires ? 0 : 1, owner.Accepted.Count);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task A_newer_edit_after_selection_acknowledgement_is_never_overwritten_by_query_removal()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create(); rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        owner.AfterApply = _ => rig.Message.Text = "Newer " + rig.Message.Text;
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        rig.Click(Assert.Single(Results(rig.Scene)));
        await rig.SettleAsync();
        Assert.Single(owner.Accepted);
        Assert.Equal("Newer Document", rig.Message.Text);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task Reopening_attach_retains_unselected_queries_and_has_one_selection_owner()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        using var owner = new AttachQueryOwner(rig.Scene);
        var catalogue = Catalogue.Create(); rig.Scene.SetCatalogue([], catalogue.Capabilities, [], []);
        for (var i = 0; i < 3; i++)
        {
            await OpenAttachAsync(rig);
            rig.Window.KeyTextInput("kept ");
            PressQueryKey(rig, Key.Escape, PhysicalKey.Escape);
            await rig.SettleAsync();
        }
        Assert.Equal("kept kept kept ", rig.Message.Text);
        await OpenAttachAsync(rig);
        rig.Window.KeyTextInput("Document");
        await rig.SettleAsync();
        PressQueryKey(rig, Key.Down, PhysicalKey.ArrowDown);
        PressQueryKey(rig, Key.Enter, PhysicalKey.Enter);
        await rig.SettleAsync();
        Assert.Equal(4, owner.Starts);
        Assert.Equal(1, owner.Attempts);
        Assert.Single(owner.Accepted);
        Assert.Equal("kept kept kept ", rig.Message.Text);
        Assert.Equal(0, owner.Sends);
    }

    [AvaloniaFact]
    public async Task Mention_search_distinguishes_same_named_skill_and_app_by_their_source()
    {
        await using var rig = await Rig.CreateAsync(900, 760, "Professional", _token);
        try
        {
            var now = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
            var skill = new PromptDefinition(Guid.NewGuid(), "Build", "Build skill", "skills", "Use examples", false, true, true, now);
            var app = new ModeDefinition(Guid.NewGuid(), "build", "Build", "Reopen saved development projects", "apps", HavenMode.Chat, "[]", "[]", "[]", "[]", "", ModeSource.BuiltIn, ModeInstallState.BuiltIn, "9to1", "1", "[]", now, now);
            rig.Scene.SetCatalogue([], [], [skill], [app]);
            rig.Scene.ShowMentionSearch("Bu");
            await rig.SettleAsync();
            var labels = Results(rig.Scene).Where(item => Title(item) == "Build")
                .Select(Avalonia.Automation.AutomationProperties.GetName).ToArray();
            Assert.Equal(2, labels.Length);
            Assert.Contains(labels, label => label?.Contains(skill.Description) == true);
            Assert.Contains(labels, label => label?.Contains(app.Description) == true);
        }
        catch (Exception error) { rig.PrimaryFailure = error; throw; }
    }

    [Fact]
    public void Query_range_requires_the_exact_surrounding_text_and_never_treats_reference_markers_as_query()
    {
        var range = ChatAttachQueryRange.Capture("same same", 5);
        Assert.True(range.TryRead("same Doc same", out var query));
        Assert.Equal("Doc ", query);
        Assert.False(range.TryRead("new same Doc same", out _));
        Assert.False(range.TryRead("same Doc changed", out _));
        Assert.False(range.TryRead("same \uFFFCsame", out _));
    }

    private static async Task OpenAttachAsync(Rig rig)
    {
        rig.Scene.ShowAddMenu(); await rig.SettleAsync();
        Assert.True(rig.Scene.AddMenuPopup!.IsOpen);
        Assert.True(rig.Message.IsFocused);
        Assert.Empty(rig.PopupHost.GetVisualDescendants().OfType<Avalonia.Controls.TextBox>());
    }

    private static void PressQueryKey(Rig rig, Key key, PhysicalKey physical,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        rig.Window.KeyPress(key, modifiers, physical, null);
        rig.Window.KeyRelease(key, modifiers, physical, null);
    }

    // This component fixture acknowledges only the exact resource received by the
    // real scene event. Production makes the same acknowledgement after its real
    // ApplyAddSelection, and supplies its retiring conversation's liveness guard.
    private sealed class AttachQueryOwner : IDisposable
    {
        private readonly ChatHavenScene _scene;
        internal bool Current = true, Acknowledge = true;
        internal object Identity = new();
        internal int Starts, Attempts, Sends;
        internal List<AddMenuSelection> Accepted { get; } = [];
        internal Action<AddMenuSelection>? BeforeApply, AfterApply;
        internal AttachQueryOwner(ChatHavenScene scene)
        {
            _scene = scene;
            scene.ConfigureAttachQueryOwner(() => Current);
            scene.ComposerSource.ActionContextIdentity = () => Identity;
            scene.SetSending(false, true);
            scene.AttachQueryStarted += OnStarted;
            scene.CatalogItemSelected += OnSelection;
            scene.SendRequested += OnSend;
        }
        private void OnStarted(object? sender, EventArgs e) => Starts++;
        private void OnSend(object? sender, EventArgs e) => Sends++;
        private void OnSelection(object? sender, AddMenuSelection selected)
        {
            Attempts++; BeforeApply?.Invoke(selected);
            if (!Current) return;
            Accepted.Add(selected);
            if (Acknowledge) _scene.AcknowledgeAttachQuerySelection(selected);
            AfterApply?.Invoke(selected);
        }
        public void Dispose()
        {
            Current = false;
            _scene.AttachQueryStarted -= OnStarted;
            _scene.CatalogItemSelected -= OnSelection;
            _scene.SendRequested -= OnSend;
        }
    }
}
