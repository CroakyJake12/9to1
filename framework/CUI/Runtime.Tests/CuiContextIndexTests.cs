using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Xunit;

namespace CakeOS.Cui.Runtime.Tests;

/// <summary>
/// Live behavior across the structural mutations that invalidate context lookup
/// membership. These are rendering regressions, not timing or hardware claims.
/// </summary>
public sealed class CuiContextIndexTests
{
    private const string RowsMarkup = """
        <Container Type="Vertical Stack">
          <Repeat Source="{Binding Rows}" As="row" Key="{Binding row.Id}">
            <Text Text="{Binding row.Text}" />
            <If Condition="{Binding row.Visible}"><Text Text="{Binding row.Detail}" /></If>
            <Text Text="{Binding row.Marker}" />
          </Repeat>
        </Container>
        """;

    [Fact]
    public async Task Warm_scope_lookup_observes_new_conditional_bindings_and_parent_selection()
    {
        await InSession(() =>
        {
            var first = new Row("first", "First");
            var second = new Row("second", "Second");
            var state = new State { Rows = [first, second], Selected = "first" };
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(state);
            var root = Load(loader, RowsMarkup);
            first.SetText("First warm"); // Populate the exact-scope lookup.
            Assert.Contains("First warm", Texts(root));
            Assert.Contains("selected:first", Texts(root));

            first.SetVisible(true); // Adds a new binding inside a retained row.
            first.SetText("First changed");
            Assert.Contains("First changed detail", Texts(root));
            second.Reads = 0;
            first.SetText("Only first");
            Assert.Equal(0, second.Reads);

            first.SetVisible(false);
            Assert.DoesNotContain("Only first detail", Texts(root));
            first.SetVisible(true); // LastValue changed without a new condition object.
            first.SetText("First restored");
            Assert.Contains("First restored detail", Texts(root));
            state.Selected = "second";
            state.Notify(null);
            Assert.Contains("unselected:first", Texts(root));
            Assert.Contains("selected:second", Texts(root));
        });
    }

    [Fact]
    public async Task Equal_key_replacement_keeps_controls_but_uses_current_item_and_retires_old_owner()
    {
        await InSession(() =>
        {
            var old = new Row("same", "Original");
            var state = new State { Rows = [old] };
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(state);
            var root = Load(loader, RowsMarkup);
            old.SetText("Warm original");
            var label = TextControls(root).Single(control => control.Text == "Warm original");
            var replacement = new Row("same", "Replacement");
            state.Rows = [replacement];
            state.Notify("Rows");
            Assert.Same(label, TextControls(root).Single(control => control.Text == "Replacement"));
            Assert.Equal(0, old.Observers);
            Assert.Equal(1, replacement.Observers);
            old.SetText("Retired text");
            Assert.Equal("Replacement", label.Text);
            replacement.SetVisible(true);
            replacement.SetText("Current text");
            Assert.Contains("Current text detail", Texts(root));

            state.Rows = [];
            state.Notify("Rows");
            Assert.Empty(Texts(root));
            Assert.Equal(0, replacement.Observers);
            replacement.Reads = 0;
            replacement.SetText("Removed text");
            Assert.Equal(0, replacement.Reads);
        });
    }

    [Fact]
    public async Task Context_rebase_uses_reference_identity_and_updates_recreated_branches()
    {
        await InSession(() =>
        {
            var first = new State { Title = "First", Visible = true };
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(first);
            var root = Load(loader, """
                <Container Type="Vertical Stack">
                  <Text Text="{Binding Title}" />
                  <If Condition="{Binding Visible}"><Text Text="{Binding Detail}" /></If>
                </Container>
                """);
            loader.RefreshBindings();
            var second = new State { Title = "Second", Visible = false };
            Assert.Equal(first, second); // Value equality must not select an old scope.
            loader.SetBindingContext(second);
            Assert.Contains("Second", Texts(root));
            Assert.DoesNotContain("First detail", Texts(root));
            first.Title = "Retired";
            first.Notify(null);
            Assert.DoesNotContain("Retired", Texts(root));
            second.Visible = true;
            second.Notify(null);
            second.Title = "Second changed";
            second.Notify(null);
            Assert.Contains("Second changed detail", Texts(root));
        });
    }

    [Theory]
    [InlineData("reload")]
    [InlineData("dispose")]
    [InlineData("conditional")]
    public async Task Warm_membership_does_not_retain_retired_item_notifications(string retirement)
    {
        await InSession(() =>
        {
            var item = new Row("row", "Owned");
            var state = new State { Rows = [item], Visible = true };
            using var loader = new CuiControlLoader();
            loader.SetBindingContext(state);
            var root = Load(loader, "<Container Type=\"Vertical Stack\"><If Condition=\"{Binding Visible}\">" +
                RowsMarkup + "</If></Container>");
            item.SetVisible(true);
            item.SetText("Warm owned");
            Assert.Contains("Warm owned detail", Texts(root));
            if (retirement == "reload")
            {
                var replacement = Load(loader, "<Container Type=\"Vertical Stack\"><Text Text=\"{Binding Title}\" /></Container>");
                state.Title = "New scene";
                state.Notify(null);
                Assert.Contains("New scene", Texts(replacement));
            }
            else if (retirement == "dispose") loader.Dispose();
            else { state.Visible = false; state.Notify(null); }
            Assert.Equal(0, item.Observers);
            item.Reads = 0;
            item.SetText("Retired publication");
            Assert.Equal(0, item.Reads);
        });
    }

    [Fact]
    public async Task Contextless_live_bindings_keep_global_fallback_refresh()
    {
        await InSession(() =>
        {
            using var loader = new CuiControlLoader();
            var root = Load(loader, """
                <Container Type="Vertical Stack">
                  <Text Text="{Binding Absent, fallback=Fallback}" />
                  <If Condition="{Binding Visible, fallback=false}"><Text Text="Hidden" /></If>
                </Container>
                """);
            loader.RefreshBindings();
            Assert.Contains("Fallback", Texts(root));
            Assert.DoesNotContain("Hidden", Texts(root));
        });
    }

    private static async Task InSession(Action action)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(CuiBundledFontTestApplication));
        await session.Dispatch(action, CancellationToken.None);
    }

    private static Control Load(CuiControlLoader loader, string markup)
    {
        var (root, diagnostics) = loader.LoadMarkup(markup);
        Assert.Empty(diagnostics);
        Assert.NotNull(root);
        loader.WireBindings(root!);
        return root!;
    }

    private static TextBlock[] TextControls(Control root) =>
        new[] { root }.Concat(root.GetLogicalDescendants().OfType<Control>()).OfType<TextBlock>().ToArray();

    private static string?[] Texts(Control root) => TextControls(root).Select(control => control.Text).ToArray();

    private sealed class State : ICuiBindingContext, ICuiRepeatItemBindingContext, INotifyPropertyChanged
    {
        public Row[] Rows = [];
        public string Selected = "", Title = "State";
        public bool Visible;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Notify(string? property) => PropertyChanged?.Invoke(this, new(property));
        public override bool Equals(object? other) => other is State;
        public override int GetHashCode() => throw new InvalidOperationException("Binding context value hashing is forbidden");
        public bool TryGetValue(string path, out object? value)
        {
            value = path switch { "Rows" => Rows, "Visible" => Visible, "Title" => Title, "Detail" => Title + " detail", _ => null };
            return value is not null;
        }
        public bool TryGetItemValue(object item, string path, out object? value)
        {
            if (item is Row row)
            {
                if (path == "Marker") { value = (Selected == row.Id ? "selected:" : "unselected:") + row.Id; return true; }
                return row.TryGetValue(path, out value);
            }
            value = null;
            return false;
        }
        public bool TrySetItemValue(object item, string path, object? value) => false;
    }

    private sealed class Row(string id, string text) : ICuiBindingContext, INotifyPropertyChanged
    {
        private PropertyChangedEventHandler? _changed;
        private string _text = text;
        private bool _visible;
        public string Id => id;
        public int Reads;
        public int Observers => _changed?.GetInvocationList().Length ?? 0;
        public event PropertyChangedEventHandler? PropertyChanged
        { add => _changed += value; remove => _changed -= value; }
        public void SetText(string value) { _text = value; _changed?.Invoke(this, new(null)); }
        public void SetVisible(bool value) { _visible = value; _changed?.Invoke(this, new("Visible")); }
        public bool TryGetValue(string path, out object? value)
        {
            Reads++;
            value = path switch { "Id" => Id, "Text" => _text, "Visible" => _visible, "Detail" => _text + " detail", _ => null };
            return value is not null;
        }
    }
}
