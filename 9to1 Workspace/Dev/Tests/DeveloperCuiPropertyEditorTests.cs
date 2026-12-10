using CakeOS.Cui;
using CakeOS.Cui.Language;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperCuiPropertyEditorTests
{
    [Fact]
    public void Grid_properties_refuse_a_lexically_valid_draft_rejected_by_the_renderer()
    {
        const string path = "Grid.cui";
        const string source = """
            <Cui><Page><Container Type="Grid" Rows="2" Columns="2">
              <Text id="target" Row="0" Column="0" Background="#225533" Text="Target" />
            </Container></Page></Cui>
            """;
        var preview = DeveloperCuiDraftPreviewCompiler.CompileForRendering(path, source);
        Assert.False(preview.Succeeded);
        Assert.Contains(preview.Diagnostics, diagnostic => diagnostic.Code == "CUIC013");

        var selected = DeveloperCuiPropertyEditor.Inspect(path, source, "target");
        Assert.Null(selected.UnavailableReason);
        Assert.False(Assert.Single(selected.Properties, property => property.Name == "Row").CanEdit);
        Assert.False(Assert.Single(selected.Properties, property => property.Name == "Column").CanEdit);
        Assert.True(Assert.Single(selected.Properties, property => property.Name == "Text").CanEdit);
        foreach (var property in new[] { "Row", "Column" })
        {
            var refused = DeveloperCuiPropertyEditor.Change(selected, source, property, "1");
            Assert.NotNull(refused.Error);
            Assert.Equal(source, refused.Text);
        }
    }

    [Fact]
    public void Grid_properties_replace_only_the_existing_token_and_preserve_structural_admission()
    {
        const string path = "UI/Grid.cui";
        const string original = """
            <Cui><Page id="page"><Container Type="Grid" Rows="3" ColumnSizes="Auto, 1fr, 24">
              <Text id="other" Row='0' Column="0" Text="Other" />
              <!-- keep spacing, quotes, and spans -->
              <Text id="target" Row='0' Column="0" RowSpan="2" Text="Target" />
            </Container></Page></Cui>
            """;
        var current = DeveloperCuiDraftPreviewCompiler.CompileForRendering(path, original);
        Assert.True(current.Succeeded, string.Join("; ", current.Diagnostics.Select(problem => problem.Code + ": " + problem.Message)));
        var selected = DeveloperCuiPropertyEditor.Inspect(path, original, "target");
        Assert.Null(selected.UnavailableReason);
        Assert.True(Assert.Single(selected.Properties, property => property.Name == "Row").CanEdit);
        Assert.True(Assert.Single(selected.Properties, property => property.Name == "Column").CanEdit);
        Assert.False(selected.CanDragCanvasChild);
        Assert.False(selected.CanAddStaticLayoutChild);

        var movedRow = DeveloperCuiPropertyEditor.Change(selected, original, "Row", "1");
        Assert.Null(movedRow.Error);
        Assert.Equal(original.Replace("id=\"target\" Row='0'", "id=\"target\" Row='1'", StringComparison.Ordinal), movedRow.Text);
        var movedColumn = DeveloperCuiPropertyEditor.Change(selected, original, "Column", "2");
        Assert.Null(movedColumn.Error);
        Assert.Equal(original.Replace("Column=\"0\" RowSpan", "Column=\"2\" RowSpan"), movedColumn.Text);
        Assert.True(DeveloperCuiDraftPreviewCompiler.CompileForRendering(path, movedColumn.Text).Succeeded);
        Assert.False(DeveloperCuiDraftPreviewCompiler.Compile(path, movedColumn.Text).Succeeded);

        var overflow = DeveloperCuiPropertyEditor.Change(selected, original, "Row", "2");
        Assert.NotNull(overflow.Error);
        Assert.Equal(original, overflow.Text);
        var stale = DeveloperCuiPropertyEditor.Change(selected, original + "\n", "Row", "1");
        Assert.NotNull(stale.Error);
        Assert.Equal(original + "\n", stale.Text);
    }

    [Theory]
    [InlineData("Type='Grid' Rows='2'", "Row = '0'")]
    [InlineData("Type='Grid' Rows='2'", "row='0'")]
    [InlineData("Type='Grid' Rows='2'", "Row='0' row='0'")]
    [InlineData("Type='Grid' Rows='2'", "Row='2'")]
    [InlineData("Type='Grid' Rows='2' RowSizes='Auto, 1fr'", "Row='0'")]
    [InlineData("Type='Vertical Stack'", "Row='0'")]
    [InlineData("Type='Grid' Rows='2'", "")]
    public void Grid_property_mutation_refuses_unproved_or_implicit_source(string parent, string placement)
    {
        var source = $"<Cui><Page><Container {parent}><Text id='target' {placement} Text='Target' /></Container></Page></Cui>";
        var selected = DeveloperCuiPropertyEditor.Inspect("Grid.cui", source, "target");
        Assert.DoesNotContain(selected.Properties, property => property.Name.Equals("Row", StringComparison.OrdinalIgnoreCase) && property.CanEdit);
        var refused = DeveloperCuiPropertyEditor.Change(selected, source, "Row", "1");
        Assert.NotNull(refused.Error);
        Assert.Equal(source, refused.Text);
    }

    [Fact]
    public void Static_layout_removal_splices_only_the_confirmed_multiline_layout_and_named_descendants()
    {
        const string path = "UI/Main.cui";
        const string prefix = "<Cui>\r\n<Page id='page'><Container Type='Canvas' id='host'>\r\n  <!-- before -->";
        const string group = "<Container id='target' Type='Vertical Stack'>\r\n  <!-- fake close </Container> -->" +
            "<Text id='child-one' Text='keep in Undo' /><Container id='nested' Type='Canvas' />\r\n</Container>";
        const string suffix = "<!-- after --><Text id='sibling' Text='unaffected' />\r\n</Container></Page></Cui>";
        var text = prefix + group + suffix;
        var admitted = DeveloperCuiDraftPreviewCompiler.Compile(path, text);
        Assert.True(admitted.Succeeded, string.Join("; ", admitted.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var inspection = DeveloperCuiPropertyEditor.Inspect(path, text, "target");
        Assert.Equal(2, inspection.RemovableLayoutDescendantCount);
        var removed = DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(inspection, text, 2);
        Assert.Null(removed.Error);
        Assert.Equal(prefix + suffix, removed.Text);
        var wrongCount = DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(inspection, text, 1);
        Assert.NotNull(wrongCount.Error); Assert.Equal(text, wrongCount.Text);
        var stale = DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(inspection, text + "\n", 2);
        Assert.NotNull(stale.Error); Assert.Equal(text + "\n", stale.Text);
    }

    [Theory]
    [InlineData("<Text Text='anonymous' />", "")]
    [InlineData("<Text id='same' Text='inside' />", "<Text id='same' Text='outside' />")]
    [InlineData("<Text id='bound' Text='{Binding Value}' />", "")]
    [InlineData("<Text id='action' Text='external' Action='external.run' />", "")]
    [InlineData("<Text id='child' Text='inside' />", "<Text id='reference' Text='outside' TargetId='target' />")]
    public void Static_layout_removal_declines_unproved_subtrees_and_keeps_original_source(string children, string siblings)
    {
        const string path = "UI/Main.cui";
        var text = $$"""
            <Cui><Page id="page"><Container Type="Canvas" id="parent"><Container Type="Canvas" id="target">{{children}}</Container>{{siblings}}</Container></Page></Cui>
            """;
        var inspection = DeveloperCuiPropertyEditor.Inspect(path, text, "target");
        Assert.Null(inspection.RemovableLayoutDescendantCount);
        var removed = DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(inspection, text, 1);
        Assert.NotNull(removed.Error); Assert.Equal(text, removed.Text);
    }

    [Fact]
    public void Canvas_resize_preserves_position_and_every_byte_except_both_original_size_values()
    {
        const string path = "UI/Main.cui";
        const string source = """
            <Cui><Page id="layout"><Container Type="Canvas" id="parent">
              <!-- preserve formatting, casing and anchor -->
              <Container id="group" Type="Canvas" width='320.00' Height="200" Position='26.5, 70' />
            </Container></Page></Cui>
            """;
        var preview = DeveloperCuiDraftPreviewCompiler.Compile(path, source);
        Assert.True(preview.Succeeded, string.Join("; ", preview.Diagnostics.Select(problem => problem.Code + ": " + problem.Message)));
        var selected = DeveloperCuiPropertyEditor.Inspect(path, source, "group");
        Assert.Equal(new Avalonia.Size(320, 200), Assert.IsType<Avalonia.Size>(selected.CanvasResizeSize));
        var updated = DeveloperCuiPropertyEditor.ResizeCanvasChild(selected, source, new(425.5, 260));
        Assert.Null(updated.Error);
        Assert.Equal(source.Replace("'320.00'", "'425.5'").Replace("Height=\"200\"", "Height=\"260\""), updated.Text);
        var oneAxis = DeveloperCuiPropertyEditor.ResizeCanvasChild(selected, source, new(320, 260));
        Assert.Null(oneAxis.Error);
        Assert.Equal(source.Replace("Height=\"200\"", "Height=\"260\""), oneAxis.Text);
        var stale = DeveloperCuiPropertyEditor.ResizeCanvasChild(selected, source + "\n", new(350, 180));
        Assert.NotNull(stale.Error);
        Assert.Equal(source + "\n", stale.Text);
        var invalid = DeveloperCuiPropertyEditor.ResizeCanvasChild(selected, source, new(350, 12));
        Assert.NotNull(invalid.Error);
        Assert.Equal(source, invalid.Text);
    }

    [Theory]
    [InlineData("Width='320'")]
    [InlineData("Width='320' Height='{Binding Size}'")]
    [InlineData("Width='320' Height='200' MaxWidth='400'")]
    [InlineData("Width='320' Height='200' Position='{Binding Anchor}'")]
    public void Canvas_resize_refuses_missing_bound_or_constrained_size_without_editing_either_axis(string attributes)
    {
        const string path = "UI/Main.cui";
        var source = $$"""
            <Cui><Page id="layout"><Container Type="Canvas" id="parent">
              <Container id="group" Type="Canvas" {{attributes}} />
            </Container></Page></Cui>
            """;
        var selected = DeveloperCuiPropertyEditor.Inspect(path, source, "group");
        Assert.Null(selected.CanvasResizeSize);
        var updated = DeveloperCuiPropertyEditor.ResizeCanvasChild(selected, source, new(425, 260));
        Assert.NotNull(updated.Error);
        Assert.Equal(source, updated.Text);
    }

    [Fact]
    public void Canvas_insertion_uses_exact_logical_bounds_and_an_editable_outline_without_dummy_children()
    {
        const string prefix = "<Cui>\r\n<Page id='page'><Container id='parent' Type='Canvas'>\r\n<!-- keep -->";
        const string suffix = "</Container></Page></Cui>";
        var original = prefix + suffix;
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", original, "parent");
        var added = DeveloperCuiPropertyEditor.AddCanvasChild(parent, original, "nested", " 320.5 ", "200");
        Assert.Null(added.Error);
        const string insertion = "<Container id=\"nested\" Type=\"Canvas\" Width=\"320.5\" Height=\"200\" border-brush=\"#767676\" border-thickness=\"1\" />";
        Assert.Equal(prefix + insertion + suffix, added.Text);
        var nested = DeveloperCuiPropertyEditor.Inspect("Main.cui", added.Text, "nested");
        Assert.True(nested.CanDragCanvasChild);
        Assert.True(nested.CanAddTextChild);
        Assert.True(nested.CanAddStaticLayoutChild);
        Assert.DoesNotContain(nested.Properties, property => property.Name == "Position");
        var border = Assert.Single(nested.Properties, property => property.Name == "border-thickness");
        Assert.True(border.CanEdit);
        var outlineRemoved = DeveloperCuiPropertyEditor.Change(nested, added.Text, border.Name, "0");
        Assert.Null(outlineRemoved.Error);
        Assert.Equal(added.Text.Replace("border-thickness=\"1\"", "border-thickness=\"0\"", StringComparison.Ordinal), outlineRemoved.Text);
        var filled = DeveloperCuiPropertyEditor.AddTextChild(nested, added.Text, "first", "First item");
        Assert.Null(filled.Error);
        Assert.True(DeveloperCuiDraftPreviewCompiler.Compile("Main.cui", filled.Text).Succeeded);
    }

    [Theory]
    [InlineData("\n", "  ")]
    [InlineData("\r\n", "\t")]
    public void Generated_Canvas_Text_and_Stack_match_local_source_indentation_without_rewriting_original_bytes(string newline, string step)
    {
        var one = step;
        var two = one + step;
        var three = two + step;
        var four = three + step;
        var five = four + step;
        var prefix = Join("<Cui version='1'>", one + "<Page id='page' accessible-name='New CUI page'>",
            two + "<Container id='content' Type='Vertical Stack' margin='16' CellGap='12'>",
            three + "<Text id='title' text='New CUI page' />", three + "<!-- do not move </Container> -->", "");
        var suffix = Join(two + "</Container>", one + "</Page>", "</Cui><!-- preserve trailing spaces -->  ", "");
        var source = prefix + suffix;
        const string canvas = "<Container id=\"canvas\" Type=\"Canvas\" Width=\"320\" Height=\"200\" border-brush=\"#767676\" border-thickness=\"1\" ";
        var addedCanvas = DeveloperCuiPropertyEditor.AddCanvasChild(Inspect(source, "content"), source, "canvas", "320", "200");
        Assert.Null(addedCanvas.Error);
        Assert.Equal(prefix + three + canvas + "/>" + newline + suffix, addedCanvas.Text);

        const string label = "<Text id=\"label\" text=\"A &amp; B\" />";
        var addedText = DeveloperCuiPropertyEditor.AddTextChild(Inspect(addedCanvas.Text, "canvas"), addedCanvas.Text, "label", "A & B");
        Assert.Null(addedText.Error);
        // Only the original slash-close changes. Importantly, its existing pre-slash space survives.
        Assert.Equal(prefix + Join(three + canvas + ">", four + label, three + "</Container>", "") + suffix, addedText.Text);

        var addedStack = DeveloperCuiPropertyEditor.AddVerticalStackChild(Inspect(addedText.Text, "canvas"), addedText.Text, "stack", "Items");
        Assert.Null(addedStack.Error);
        Assert.Equal(prefix + Join(three + canvas + ">", four + label, four + "<Container id=\"stack\" Type=\"Vertical Stack\">",
            five + "<Text id=\"stack-text\" text=\"Items\" />", four + "</Container>", three + "</Container>", "") + suffix, addedStack.Text);
        var preview = DeveloperCuiDraftPreviewCompiler.Compile("Main.cui", addedStack.Text);
        Assert.True(preview.Succeeded, string.Join(Environment.NewLine, preview.Diagnostics));

        string Join(params string[] lines) => string.Join(newline, lines);
        static DeveloperCuiPropertyInspection Inspect(string text, string id) => DeveloperCuiPropertyEditor.Inspect("Main.cui", text, id);
    }

    [Theory]
    [InlineData("0", "200")]
    [InlineData("320", "-2")]
    [InlineData("NaN", "320")]
    [InlineData("320", "Infinity")]
    [InlineData("4097", "200")]
    [InlineData("32,5", "80")]
    public void Canvas_insertion_refuses_unusable_dimensions_without_changing_source(string width, string height)
    {
        const string source = "<Cui><Page id='page' /></Cui>";
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "page");
        var refused = DeveloperCuiPropertyEditor.AddCanvasChild(parent, source, "canvas", width, height);
        Assert.NotNull(refused.Error);
        Assert.Equal(source, refused.Text);
    }

    [Fact]
    public void Vertical_stack_is_one_exact_splice_with_a_genuine_named_child_and_can_be_moved_or_extended()
    {
        const string prefix = "<Cui>\r\n<Page><Container id='canvas' Type='Canvas'>\r\n<!-- retain </Container> -->";
        const string suffix = "</Container></Page></Cui>";
        var original = prefix + suffix;
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", original, "canvas");
        Assert.True(parent.CanAddVerticalStackChild);
        var added = DeveloperCuiPropertyEditor.AddVerticalStackChild(parent, original, "stack", "A & B");
        const string child = "<Container id=\"stack\" Type=\"Vertical Stack\"><Text id=\"stack-text\" text=\"A &amp; B\" /></Container>";
        Assert.Null(added.Error);
        Assert.Equal(prefix + child + suffix, added.Text);
        var stack = DeveloperCuiPropertyEditor.Inspect("Main.cui", added.Text, "stack");
        Assert.True(stack.CanDragCanvasChild);
        Assert.True(stack.CanAddTextChild);
        Assert.DoesNotContain(stack.Properties, property => property.Name == "Position");
        var starter = DeveloperCuiPropertyEditor.Inspect("Main.cui", added.Text, "stack-text");
        Assert.Equal("Text", starter.ComponentType);
        Assert.False(starter.CanDragCanvasChild);

        var moved = DeveloperCuiPropertyEditor.MoveCanvasChild(stack, added.Text, new(10, -20));
        Assert.Null(moved.Error);
        Assert.Equal(added.Text.Replace(child, child.Insert("<Container".Length, " Position=\"60, 30\""), StringComparison.Ordinal), moved.Text);
        var extended = DeveloperCuiPropertyEditor.AddTextChild(stack, added.Text, "more-text", "Another row");
        Assert.Null(extended.Error);
        Assert.Contains("<Text id=\"more-text\" text=\"Another row\" /></Container>", extended.Text);
        Assert.True(DeveloperCuiDraftPreviewCompiler.Compile("Main.cui", extended.Text).Succeeded);
    }

    [Theory]
    [InlineData("existing")]
    [InlineData("derived")]
    [InlineData("invalid name")]
    public void Vertical_stack_refuses_conflicting_stack_and_starter_names_or_invalid_ID_without_changing_source(string id)
    {
        const string source = "<Cui><Page><Container id='canvas' Type='Canvas'>" +
            "<Text id='existing' text='A' /><Text id='derived-text' text='B' /></Container></Page></Cui>";
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "canvas");
        var rejected = DeveloperCuiPropertyEditor.AddVerticalStackChild(parent, source, id, "Starter");
        Assert.NotNull(rejected.Error);
        Assert.Equal(source, rejected.Text);
    }

    [Fact]
    public void Vertical_stack_rejects_overlong_derived_ID_blank_starter_and_scene_controlled_source()
    {
        const string source = "<Cui><Page><Container id='canvas' Type='Canvas' /></Page></Cui>";
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "canvas");
        foreach (var (id, text) in new[] { (new string('a', DeveloperCuiPropertyEditor.MaximumStackChildIdCharacters + 1), "Visible"), ("stack", "  ") })
        {
            var rejected = DeveloperCuiPropertyEditor.AddVerticalStackChild(parent, source, id, text);
            Assert.NotNull(rejected.Error);
            Assert.Equal(source, rejected.Text);
        }
        const string bound = "<Cui><Page><Container id='canvas' Type='Canvas'><Text Text='{Binding Value}' /></Container></Page></Cui>";
        var boundParent = DeveloperCuiPropertyEditor.Inspect("Main.cui", bound, "canvas");
        Assert.False(boundParent.CanAddVerticalStackChild);
        var refused = DeveloperCuiPropertyEditor.AddVerticalStackChild(boundParent, bound, "stack", "Visible");
        Assert.NotNull(refused.Error);
        Assert.Equal(bound, refused.Text);
    }

    [Fact]
    public void Canvas_Text_insertion_preserves_source_and_uses_implicit_position_until_first_drag()
    {
        const string prefix = "<Cui>\r\n<Page><Container Type='Vertical Stack'><Container id='canvas' type='Canvas'>\r\n" +
            "<!-- preserve this fake close </Container> -->\r\n<Text id='keep' text='keep' Position='25, 30' />\r\n";
        const string suffix = "</Container></Container></Page></Cui>";
        var original = prefix + suffix;
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", original, "canvas");
        Assert.True(parent.CanAddTextChild);
        var added = DeveloperCuiPropertyEditor.AddTextChild(parent, original, "added", "A & B");
        const string child = "<Text id=\"added\" text=\"A &amp; B\" />";
        Assert.Null(added.Error);
        Assert.Equal(prefix + child + suffix, added.Text);
        var selected = DeveloperCuiPropertyEditor.Inspect("Main.cui", added.Text, "added");
        Assert.True(selected.CanDragCanvasChild);
        Assert.DoesNotContain(selected.Properties, property => property.Name == "Position");
        var moved = DeveloperCuiPropertyEditor.MoveCanvasChild(selected, added.Text, new(15, -20));
        Assert.Null(moved.Error);
        Assert.Equal(prefix + "<Text Position=\"65, 30\"" + child[5..] + suffix, moved.Text);
    }

    [Theory]
    [InlineData("<Container id='canvas' Type='Canvas'><Text Text='{Binding Name}' /></Container>")]
    [InlineData("<Container id='canvas' Type='Canvas'/><Container id='canvas' Type='Canvas'/>")]
    [InlineData("<Container id='canvas' Type='{Binding Layout}'/>")]
    public void Canvas_Text_insertion_refuses_scene_controlled_or_ambiguous_parents(string contents)
    {
        var original = "<Cui><Page>" + contents + "</Page></Cui>";
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", original, "canvas");
        Assert.False(parent.CanAddTextChild);
        var refused = DeveloperCuiPropertyEditor.AddTextChild(parent, original, "added", "A");
        Assert.NotNull(refused.Error);
        Assert.Equal(original, refused.Text);
    }

    [Fact]
    public void Canvas_drag_inserts_exact_literal_from_default_anchor_and_moves_existing_lowercase_literal()
    {
        const string prefix = "<Cui>\r\n<!-- fake <Text id='target' /> -->\r\n<Page><Container Type='Canvas'><Text";
        const string suffix = " id='target'  text='Keep &amp; >' /></Container></Page></Cui>";
        var source = prefix + suffix;
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "target");
        Assert.True(inspection.CanDragCanvasChild);
        var added = DeveloperCuiPropertyEditor.MoveCanvasChild(inspection, source, new(12.5, -15));
        Assert.Null(added.Error);
        Assert.Equal(prefix + " Position=\"62.5, 35\"" + suffix, added.Text);

        var positioned = prefix + " position='20, 30'" + suffix;
        var moved = DeveloperCuiPropertyEditor.MoveCanvasChild(
            DeveloperCuiPropertyEditor.Inspect("Main.cui", positioned, "target"), positioned, new(12, -42));
        Assert.Null(moved.Error);
        Assert.Equal(prefix + " position='32, 0'" + suffix, moved.Text);
    }

    [Fact]
    public void Canvas_absolute_position_authors_the_defaulted_item_and_preserves_existing_literal_splice()
    {
        const string prefix = "<Cui><Page><Container id='canvas' Type='Canvas'><Text";
        const string suffix = " id='target'  text='Keep &amp; >' /></Container><!-- retain --></Page></Cui>";
        var original = prefix + suffix;
        var implicitPosition = DeveloperCuiPropertyEditor.Inspect("Main.cui", original, "target");
        Assert.True(DeveloperCuiPropertyEditor.TryGetCanvasChildPosition(implicitPosition, out var center));
        Assert.Equal(new Avalonia.Point(50, 50), center);
        Assert.Equal(original, DeveloperCuiPropertyEditor.SetCanvasChildPosition(implicitPosition, original, center).Text);
        var moved = DeveloperCuiPropertyEditor.SetCanvasChildPosition(implicitPosition, original, new(33.125, 74.25));
        Assert.Null(moved.Error);
        Assert.Equal(prefix + " Position=\"33.125, 74.25\"" + suffix, moved.Text);

        var authored = prefix + " position='20%, 30.12567%'" + suffix;
        var current = DeveloperCuiPropertyEditor.Inspect("Main.cui", authored, "target");
        Assert.True(DeveloperCuiPropertyEditor.TryGetCanvasChildPosition(current, out var position));
        Assert.Equal(new Avalonia.Point(20, 30.12567), position);
        var replacement = DeveloperCuiPropertyEditor.SetCanvasChildPosition(current, authored, new(0, position.Y));
        Assert.Null(replacement.Error);
        Assert.Equal(prefix + " position='0, 30.12567'" + suffix, replacement.Text);

        var outside = DeveloperCuiPropertyEditor.SetCanvasChildPosition(current, authored, new(100.01, 0));
        Assert.NotNull(outside.Error);
        Assert.Equal(authored, outside.Text);
        var stale = DeveloperCuiPropertyEditor.SetCanvasChildPosition(current, authored + " ", new(50, 50));
        Assert.NotNull(stale.Error);
        Assert.Equal(authored + " ", stale.Text);
    }

    [Theory]
    [InlineData("<Container Type='Canvas'><Text id='target' Position='{Binding Location}' /></Container>")]
    [InlineData("<Container Type='Canvas'><Text id='target' Position='{Resource Location}' /></Container>")]
    [InlineData("<Container Type='Canvas'><Text id='target' class='managed' /></Container>")]
    [InlineData("<Container Type='Canvas'><Container Type='Vertical Stack'><Text id='target' /></Container></Container>")]
    [InlineData("<Container Type='Canvas'><Text id='target' /><Text id='target' /></Container>")]
    public void Canvas_drag_never_rewrites_dynamic_ambiguous_or_non_direct_targets(string content)
    {
        var source = "<Cui><Page>" + content + "</Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "target");
        Assert.False(inspection.CanDragCanvasChild);
        var change = DeveloperCuiPropertyEditor.MoveCanvasChild(inspection, source, new(10, -10));
        Assert.NotNull(change.Error);
        Assert.Equal(source, change.Text);
        Assert.False(DeveloperCuiPropertyEditor.TryGetCanvasChildPosition(inspection, out _));
        var absolute = DeveloperCuiPropertyEditor.SetCanvasChildPosition(inspection, source, new(10, 10));
        Assert.NotNull(absolute.Error);
        Assert.Equal(source, absolute.Text);
    }

    [Fact]
    public void Text_child_insertion_preserves_every_character_outside_exact_closing_anchor_and_compiles_literal_entities()
    {
        const string prefix = "<Cui version='1'>\r\n<!-- keep <Container id='fake' /> exactly -->\r\n<Page id='page'><Container id='box' Type='Vertical Stack' margin='9' accessible-name='literal /> &amp; >'>\r\n<Text id='keep' text='A &amp; B' />\r\n";
        const string suffix = "</Container></Page>\r\n</Cui>";
        const string value = "New < & \" ' \t\r\n😀";
        var source = prefix + suffix; var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "box");
        var changed = DeveloperCuiPropertyEditor.AddTextChild(inspection, source, "new-child", value);
        Assert.Null(changed.Error); Assert.StartsWith(prefix, changed.Text); Assert.EndsWith(suffix, changed.Text);
        Assert.Equal(source, changed.Text.Remove(prefix.Length, changed.Text.Length - source.Length));
        var preview = DeveloperCuiDraftPreviewCompiler.Compile("Main.cui", changed.Text);
        Assert.True(preview.Succeeded, string.Join(Environment.NewLine, preview.Diagnostics));
        var parent = Assert.Single(Assert.Single(preview.Document!.Components).Children);
        var inserted = Assert.Single(parent.Children, node => node.AuthoredId == "new-child");
        Assert.True(inserted.TryGetLiteralAttribute("text", out var actual)); Assert.Equal(value, actual);
        Assert.Equal("keep", parent.Children[0].AuthoredId); Assert.Equal(2, parent.Children.Count);
    }

    [Fact]
    public void Empty_parent_expansion_changes_only_original_slash_close_and_preserves_quoted_fake_boundaries()
    {
        const string prefix = "<Cui><Page><Container id='box' Type='Vertical Stack' accessible-name='literal /> &amp; >' ";
        const string suffix = "</Page><!-- trailing -->\r\n</Cui>";
        var source = prefix + "/>" + suffix;
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "box");
        var changed = DeveloperCuiPropertyEditor.AddTextChild(inspection, source, "new-child", "Child");
        Assert.Null(changed.Error); Assert.Equal(prefix + "><Text id=\"new-child\" text=\"Child\" /></Container>" + suffix, changed.Text);
        Assert.True(DeveloperCuiDraftPreviewCompiler.Compile("Main.cui", changed.Text).Succeeded);
    }

    [Fact]
    public void Text_child_refuses_stale_inspection_duplicate_child_and_ambiguous_parent_without_source_loss()
    {
        const string source = "<Cui><Page><Container id='box' Type='Vertical Stack'><Text id='already' text='Keep' /></Container></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "box");
        var stale = DeveloperCuiPropertyEditor.AddTextChild(inspection, source + " ", "new-child", "Child");
        Assert.NotNull(stale.Error); Assert.Equal(source + " ", stale.Text);
        var duplicate = DeveloperCuiPropertyEditor.AddTextChild(inspection, source, "already", "Child");
        Assert.Contains("already exists", duplicate.Error!); Assert.Equal(source, duplicate.Text);
        const string ambiguous = "<Cui><Page><Container id='box' Type='Vertical Stack' /><Container id='box' Type='Vertical Stack' /></Page></Cui>";
        var refused = DeveloperCuiPropertyEditor.AddTextChild(DeveloperCuiPropertyEditor.Inspect("Main.cui", ambiguous, "box"), ambiguous, "new-child", "Child");
        Assert.NotNull(refused.Error); Assert.Equal(ambiguous, refused.Text);
    }

    [Fact]
    public void Text_child_proposed_source_must_pass_maintained_compiler_before_adoption()
    {
        const string source = "<Cui><Page><Container id='box' Type='Vertical Stack'><Text text='Keep' BogusDesignerProperty='x' /></Container></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "box");
        Assert.Null(inspection.UnavailableReason);
        var refused = DeveloperCuiPropertyEditor.AddTextChild(inspection, source, "new-child", "Child");
        Assert.Contains("did not compile", refused.Error!); Assert.Equal(source, refused.Text);
    }

    [Fact]
    public void Text_child_rejects_bindings_invalid_ID_unsupported_parent_and_exact_cancelled_request()
    {
        const string source = "<Cui><Page><Text id='title' text='Keep' /></Page></Cui>";
        var parent = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "title");
        foreach (var (id, text) in new[] { ("valid", "{Binding Secret}"), ("invalid id", "Child"), ("valid", "Child") })
        {
            var result = DeveloperCuiPropertyEditor.AddTextChild(parent, source, id, text);
            Assert.NotNull(result.Error); Assert.Equal(source, result.Text);
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>((Action)(() => { _ = DeveloperCuiPropertyEditor.AddTextChild(parent, source, "valid", "Child", cancelled.Token); }));
    }

    [Fact]
    public void Text_child_refuses_deep_or_oversized_trees_and_shorthand_without_rewriting_them()
    {
        var sources = new[]
        {
            "<Cui><Page id='page'>" + string.Concat(Enumerable.Repeat("<Container Type='Vertical Stack'>", 34)) + string.Concat(Enumerable.Repeat("</Container>", 34)) + "</Page></Cui>",
            "<Cui><Page id='page'>" + string.Concat(Enumerable.Repeat("<Text text='Keep' />", 500)) + "</Page></Cui>",
            "<Cui><Page id='page'><Text #title text='Keep' /></Page></Cui>"
        };
        foreach (var source in sources)
        {
            var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "page");
            var result = DeveloperCuiPropertyEditor.AddTextChild(inspection, source, "new-child", "Child");
            Assert.NotNull(result.Error); Assert.Equal(source, result.Text);
        }
    }

    [Theory]
    [InlineData('\'')]
    [InlineData('"')]
    public void Exact_literal_edit_preserves_comments_entities_quotes_spacing_and_other_source_characters(char quote)
    {
        var prefix = "<Cui>\r\n<!-- keep & raw comment spelling -->\r\n<Page><Text id='title'  text=" + quote;
        const string original = "A &amp; B &quot;quoted&quot;";
        var suffix = quote + "  font-size='18' accessible-name='keep &amp; this' /></Page>\r\n</Cui>";
        var source = prefix + original + suffix;
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "title");
        Assert.Null(inspection.UnavailableReason);
        var text = Assert.Single(inspection.Properties, property => property.Name == "text");
        Assert.True(text.CanEdit, text.UnavailableReason); Assert.Equal("A & B \"quoted\"", text.Value);
        const string value = "New < & \" ' \t\r\n😀";
        var changed = DeveloperCuiPropertyEditor.Change(inspection, source, "text", value);
        Assert.Null(changed.Error); Assert.StartsWith(prefix, changed.Text); Assert.EndsWith(suffix, changed.Text);
        var parser = new CuiRichParser(); var document = parser.Parse(changed.Text, "Main.cui");
        Assert.DoesNotContain(parser.Diagnostics.Diagnostics, problem => problem.Severity == CuiDiagnosticSeverity.Error);
        var again = DeveloperCuiPropertyEditor.Inspect("Main.cui", changed.Text, "title");
        Assert.Equal(value, Assert.Single(again.Properties, property => property.Name == "text").Value);
        Assert.Equal("18", Assert.Single(again.Properties, property => property.Name == "font-size").Value);
        Assert.Equal("keep & this", Assert.Single(again.Properties, property => property.Name == "accessible-name").Value);
        Assert.NotEmpty(document.Components);
    }

    [Fact]
    public void Stale_source_and_ambiguous_ids_are_refused_without_changing_any_source()
    {
        const string source = "<Cui><Page><Text id='title' text='before' /></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "title");
        var stale = source.Replace("before", "external", StringComparison.Ordinal);
        var refused = DeveloperCuiPropertyEditor.Change(inspection, stale, "text", "new");
        Assert.Equal(stale, refused.Text); Assert.Contains("changed after inspection", refused.Error!);
        var duplicates = source.Replace("</Page>", "<Text id='title' text='other' /></Page>", StringComparison.Ordinal);
        var ambiguous = DeveloperCuiPropertyEditor.Inspect("Main.cui", duplicates, "title");
        Assert.Contains("unique authored id", ambiguous.UnavailableReason!); Assert.Empty(ambiguous.Properties);
        Assert.Equal(duplicates, DeveloperCuiPropertyEditor.Change(ambiguous, duplicates, "text", "new").Text);
    }

    [Fact]
    public void Bindings_shorthand_identity_changes_and_invalid_typed_values_stay_code_defined()
    {
        const string source = "<Cui><Page><Text id='title' text='{Binding Title}' font-size='18' /></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "title");
        var binding = Assert.Single(inspection.Properties, property => property.Name == "text");
        Assert.False(binding.CanEdit); Assert.Contains("Bindings", binding.UnavailableReason!);
        Assert.NotNull(DeveloperCuiPropertyEditor.Change(inspection, source, "text", "new").Error);
        Assert.NotNull(DeveloperCuiPropertyEditor.Change(inspection, source, "id", "different").Error);
        foreach (var invalid in new[] { "-3", "NaN", "{Binding Size}", "huge" })
        {
            var result = DeveloperCuiPropertyEditor.Change(inspection, source, "font-size", invalid);
            Assert.NotNull(result.Error); Assert.Equal(source, result.Text);
        }
        const string shorthand = "<Cui><Page><Text#title text:Hello /></Page></Cui>";
        var unsupported = DeveloperCuiPropertyEditor.Inspect("Main.cui", shorthand, "title");
        Assert.Contains("shorthand", unsupported.UnavailableReason!);
        Assert.Equal(shorthand, DeveloperCuiPropertyEditor.Change(unsupported, shorthand, "text", "new").Text);
    }

    [Fact]
    public void Opaque_background_literal_is_editable_while_other_brush_forms_stay_code_defined()
    {
        const string source = "<Cui><Page><Button id='dev-heading-new' Content='New project' Background='#F6D47A' AccentRole='Primary' /></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("DeveloperLanding.cui", source, "dev-heading-new");
        Assert.Null(inspection.UnavailableReason);
        var background = Assert.Single(inspection.Properties, property => property.Name == "Background");
        Assert.True(background.CanEdit, background.UnavailableReason); Assert.Equal("#F6D47A", background.Value);
        Assert.Equal("brush", background.LanguageType);
        var changed = DeveloperCuiPropertyEditor.Change(inspection, source, "Background", "#7CE7BA");
        Assert.Null(changed.Error); Assert.Equal(source.Replace("#F6D47A", "#7CE7BA", StringComparison.Ordinal), changed.Text);
        Assert.Null(DeveloperCuiPropertyEditor.Inspect("DeveloperLanding.cui", changed.Text, "dev-heading-new").UnavailableReason);
        // Only an opaque #RRGGBB value is the supported edit; every other brush form keeps its meaning in source.
        foreach (var invalid in new[] { "Transparent", "Red", "#FFF", "#F6D47A80", "rgba(0,0,0,0.5)", "LinearGradient(#000,#FFF)", "{Resource CuiAccentBrush}" })
        {
            var refused = DeveloperCuiPropertyEditor.Change(inspection, source, "Background", invalid);
            Assert.NotNull(refused.Error); Assert.Equal(source, refused.Text);
        }
        const string themeOwned = "<Cui><Page><Button id='accent' Background='{Resource CuiAccentBrush}' /></Page></Cui>";
        var themed = DeveloperCuiPropertyEditor.Inspect("Main.cui", themeOwned, "accent");
        var themedBackground = Assert.Single(themed.Properties, property => property.Name == "Background");
        Assert.False(themedBackground.CanEdit); Assert.Contains("code-defined", themedBackground.UnavailableReason!);
        Assert.Equal(themeOwned, DeveloperCuiPropertyEditor.Change(themed, themeOwned, "Background", "#7CE7BA").Text);
    }

    [Fact]
    public void Cancellation_and_unchanged_values_preserve_the_complete_original_text()
    {
        const string source = "<Cui><Page><Text id='title' text='A &amp; B' /></Page></Cui>";
        var inspection = DeveloperCuiPropertyEditor.Inspect("Main.cui", source, "title");
        Assert.Equal(source, DeveloperCuiPropertyEditor.Change(inspection, source, "text", "A & B").Text);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DeveloperCuiPropertyEditor.Change(inspection, source, "text", "new", cancellation.Token));
    }
}
