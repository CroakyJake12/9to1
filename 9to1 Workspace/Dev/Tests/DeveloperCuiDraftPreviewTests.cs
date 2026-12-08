using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperCuiDraftPreviewTests
{
    [Fact]
    public void Existing_reviewed_new_file_CUI_template_is_immediately_previewable()
    {
        var prepared = DeveloperNewSourceFile.Prepare("NewPage.cui", true);
        Assert.True(prepared.Succeeded, prepared.Error?.Message);
        var template = prepared.Value!;
        var preview = DeveloperCuiDraftPreviewCompiler.Compile(template.RelativePath, template.Text);
        Assert.True(preview.Succeeded, string.Join(Environment.NewLine, preview.Diagnostics));
        var page = Assert.Single(preview.Document!.Components); Assert.Equal("page", page.AuthoredId);
        var title = Assert.Single(Assert.Single(page.Children).Children);
        Assert.True(title.TryGetLiteralAttribute("text", out var value)); Assert.Equal("New CUI page", value);
    }

    [Fact]
    public void Actual_compiler_and_V2_admission_preserve_exact_draft_identity_and_typed_literals()
    {
        const string source = "<Cui id='draft' version='1'>\r\n<!-- keep &amp; comments -->\r\n<Page id='page'><Container id='body' Type='Vertical Stack' margin='12' CellGap='4' background='#112233'><Text id='label' text='One &amp; &quot;two&quot;' foreground='#FF445566' font-family='monospace' font-size='18' /></Container></Page></Cui>";
        var preview = DeveloperCuiDraftPreviewCompiler.Compile("src/Draft.cui", source);
        Assert.True(preview.Succeeded, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.Equal("src/Draft.cui", preview.RelativePath);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant(), preview.SourceSha256);
        var page = Assert.Single(preview.Document!.Components); Assert.Equal("Page", page.Type);
        var body = Assert.Single(page.Children); Assert.Equal("body", body.AuthoredId);
        var text = Assert.Single(body.Children); Assert.Equal("Text", text.Type);
        Assert.True(text.TryGetLiteralAttribute("text", out var value)); Assert.Equal("One & \"two\"", value);
        Assert.Empty(preview.Document.Imports); Assert.Empty(preview.Document.Actions); Assert.Empty(preview.Document.Effects);
        Assert.Empty(preview.Document.Variables); Assert.Empty(preview.Document.Resources);
    }

    private const string StaticOverlapGrid = """
        <Cui><Page id="page">
          <Container id="grid" Type="Grid" RowSizes="Auto 24 1fr" Columns="2">
            <Container id="first" Type="Vertical Stack" Row="1" Column="0" ColumnSpan="2" OverlapEffect="Hide">
              <Text id="first-text" text="First grid child" />
            </Container>
            <Container id="second" Type="Vertical Stack" Row="1" Column="0" ColumnSpan="2">
              <Text id="second-text" text="Overlapping grid child" />
            </Container>
          </Container>
          <Container id="canvas" Type="Canvas" Width="100" Height="100">
            <Container id="canvas-child" Type="Vertical Stack" Width="32" Height="32" />
          </Container>
        </Page></Cui>
        """;

    [Fact]
    public void Rendering_compiles_the_same_literal_grid_and_overlap_properties_with_no_side_effects()
    {
        var preview = DeveloperCuiDraftPreviewCompiler.CompileForRendering("Grid.cui", StaticOverlapGrid);
        Assert.True(preview.Succeeded, string.Join(Environment.NewLine, preview.Diagnostics));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(StaticOverlapGrid))).ToLowerInvariant(), preview.SourceSha256);
        var doc = preview.Document!;
        var grid = Assert.Single(Assert.Single(doc.Components).Children, value => value.AuthoredId == "grid");
        Assert.True(grid.TryGetLiteralAttribute("Type", out var layout)); Assert.Equal("Grid", layout);
        Assert.True(grid.TryGetLiteralAttribute("RowSizes", out var rows)); Assert.Equal("Auto 24 1fr", rows);
        Assert.True(grid.TryGetLiteralAttribute("Columns", out var columns)); Assert.Equal("2", columns);
        Assert.Equal(2, grid.Children.Count);
        Assert.All(grid.Children, child =>
        {
            Assert.True(child.TryGetLiteralAttribute("Row", out var row)); Assert.Equal("1", row);
            Assert.True(child.TryGetLiteralAttribute("ColumnSpan", out var span)); Assert.Equal("2", span);
        });
        Assert.True(grid.Children[0].TryGetLiteralAttribute("OverlapEffect", out var overlap)); Assert.Equal("Hide", overlap);
        Assert.Empty(doc.Imports); Assert.Empty(doc.Actions); Assert.Empty(doc.Effects); Assert.Empty(doc.Resources);
    }

    [Fact]
    public void Rendering_admission_does_not_enlarge_static_add_remove_or_canvas_mutation()
    {
        const string path = "Grid.cui";
        Assert.True(DeveloperCuiDraftPreviewCompiler.CompileForRendering(path, StaticOverlapGrid).Succeeded);
        Assert.False(DeveloperCuiDraftPreviewCompiler.Compile(path, StaticOverlapGrid).Succeeded);
        var stack = DeveloperCuiPropertyEditor.Inspect(path, StaticOverlapGrid, "first");
        Assert.False(stack.CanAddStaticLayoutChild);
        Assert.Null(stack.RemovableLayoutDescendantCount);
        Assert.Equal(StaticOverlapGrid, DeveloperCuiPropertyEditor.AddVerticalStackChild(stack, StaticOverlapGrid, "new", "Text").Text);
        Assert.Equal(StaticOverlapGrid, DeveloperCuiPropertyEditor.RemoveStaticLayoutChild(stack, StaticOverlapGrid, 1).Text);
        var child = DeveloperCuiPropertyEditor.Inspect(path, StaticOverlapGrid, "canvas-child");
        Assert.Equal(StaticOverlapGrid, DeveloperCuiPropertyEditor.MoveCanvasChild(child, StaticOverlapGrid, new(10, 0)).Text);
    }

    [Theory]
    [InlineData("Rows='0'", "")]
    [InlineData("Columns='33'", "")]
    [InlineData("Rows='2' RowSizes='Auto Auto'", "")]
    [InlineData("RowSizes='1* Auto'", "")]
    [InlineData("ColumnSizes='4097fr'", "")]
    [InlineData("RowSizes='NaN'", "")]
    [InlineData("Rows='2'", "Row='-1'")]
    [InlineData("Rows='2'", "Row='2'")]
    [InlineData("Rows='2'", "Row='1' RowSpan='2'")]
    [InlineData("Columns='2'", "ColumnSpan='0'")]
    [InlineData("", "Column='1'")]
    [InlineData("Rows='{Binding PrivateRows}'", "")]
    public void Rendering_refuses_unbounded_or_out_of_grid_literals(string grid, string child)
    {
        var result = DeveloperCuiDraftPreviewCompiler.CompileForRendering("Grid.cui",
            $"<Cui><Page><Container Type='Grid' {grid}><Text text='item' {child} /></Container></Page></Cui>");
        Assert.False(result.Succeeded);
        Assert.Null(result.Document);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "DEVCP003");
    }

    [Fact]
    public void Rendering_rejects_placement_on_non_grid_children_and_keeps_action_import_refusals()
    {
        foreach (var source in new[]
        {
            "<Cui><Page><Container Type='Grid'><Container Type='Vertical Stack'><Text Row='0' text='Not in Grid' /></Container></Container></Page></Cui>",
            "<Cui><Page><Container Type='Grid' action='app.run' /></Page></Cui>",
            "<Cui><Import Source='https://example.test/ui.cui' /><Page><Container Type='Grid' /></Page></Cui>"
        })
        {
            var result = DeveloperCuiDraftPreviewCompiler.CompileForRendering("Grid.cui", source);
            Assert.False(result.Succeeded);
            Assert.Null(result.Document);
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "DEVCP003");
        }
    }

    [Theory]
    [InlineData("<Cui><Page><Button action='app.run' /></Page></Cui>")]
    [InlineData("<Cui><Import Source='https://example.test/ui.cui' /><Page /></Cui>")]
    [InlineData("<Cui><Page><Image Source='https://example.test/picture.png' /></Page></Cui>")]
    [InlineData("<Cui><Page><Object Type='ReadOnlyText' text='host content' /></Page></Cui>")]
    [InlineData("<Cui><Page><Text text='{Binding PrivateText}' /></Page></Cui>")]
    [InlineData("<Cui><Page><Text text='&#123;Resource Secret&#125;' /></Page></Cui>")]
    [InlineData("<Cui><Page><Text font-family='https://example.test/font.ttf#Font' /></Page></Cui>")]
    [InlineData("<Cui><Page><Container background='url(https://example.test/pixel)' /></Page></Cui>")]
    [InlineData("<Cui><Page onload='app.run' /></Cui>")]
    [InlineData("<Cui><Page /><Page /></Cui>")]
    [InlineData("<Cui><Page><Container width='Infinity' /></Page></Cui>")]
    [InlineData("<Cui><Page><Text font-size='9000' /></Page></Cui>")]
    public void Unsupported_or_effectful_source_is_a_diagnostic_without_a_scene(string source)
    {
        var preview = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", source);
        Assert.False(preview.Succeeded); Assert.Null(preview.Document); Assert.NotEmpty(preview.Diagnostics);
        Assert.All(preview.Diagnostics, diagnostic => Assert.Equal("DEVCP003", diagnostic.Code));
    }

    [Fact]
    public void Syntax_and_duplicate_identity_are_rejected_by_the_maintained_language_owner()
    {
        var malformed = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", "<Cui><Page>");
        Assert.False(malformed.Succeeded); Assert.Null(malformed.Document); Assert.NotEmpty(malformed.Diagnostics);
        var duplicate = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", "<Cui><Page><Text id='same' text='one' /><Text id='same' text='two' /></Page></Cui>");
        Assert.False(duplicate.Succeeded); Assert.Null(duplicate.Document);
        Assert.Contains(duplicate.Diagnostics, diagnostic => diagnostic.Code.StartsWith("CUI", StringComparison.Ordinal));
    }

    [Fact]
    public void DTD_depth_node_and_size_bounds_refuse_before_scene_acquisition()
    {
        var sources = new[]
        {
            "<!DOCTYPE Cui [<!ENTITY external SYSTEM 'file:///not-authorised'>]><Cui><Page><Text>&external;</Text></Page></Cui>",
            "<Cui><Page>" + string.Concat(Enumerable.Repeat("<Container>", 40)) + string.Concat(Enumerable.Repeat("</Container>", 40)) + "</Page></Cui>",
            "<Cui><Page>" + string.Concat(Enumerable.Repeat("<Text />", 500)) + "</Page></Cui>",
            new string(' ', DeveloperCuiDraftPreviewCompiler.MaximumSourceLength + 1)
        };
        foreach (var source in sources)
        {
            var preview = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", source);
            Assert.False(preview.Succeeded); Assert.Null(preview.Document); Assert.NotEmpty(preview.Diagnostics);
        }
    }

    [Fact]
    public void Cancelled_compilation_does_not_return_an_admitted_scene_or_change_an_earlier_result()
    {
        const string source = "<Cui><Page><Text text='valid' /></Page></Cui>";
        var valid = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", source);
        Assert.True(valid.Succeeded, string.Join(Environment.NewLine, valid.Diagnostics));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>((Action)(() => { _ = DeveloperCuiDraftPreviewCompiler.Compile("Draft.cui", source, cancelled.Token); }));
        Assert.True(valid.Succeeded); Assert.Single(valid.Document!.Components);
    }
}
