using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperCuiStackReorderTests
{
    private const string Path = "UI/Stack.cui";
    private const string Prefix = "<Cui><Page id='page'><Container id='stack' Type='Vertical Stack'>\r\n  ";
    private const string Group = "<Container id='group' Type='Horizontal Stack'>\r\n    <Text Text='nested &amp; intact' />\r\n  </Container>";
    private const string Middle = "<Text id='middle' Text='middle' />";
    private const string End = "<Text id='end' Text='end' />";
    private const string FirstGap = "\r\n  <!-- comment stays in the first gap -->\r\n  ";
    private const string SecondGap = "\r\n\t";
    private const string Suffix = "\r\n</Container><Container id='other' Type='Vertical Stack'><Text id='outside' Text='other stack' /></Container></Page></Cui>";
    private const string Source = Prefix + Group + FirstGap + Middle + SecondGap + End + Suffix;

    [Fact]
    public void Vertical_stack_move_reorders_whole_subtrees_without_rewriting_unrelated_bytes()
    {
        var current = DeveloperCuiDraftPreviewCompiler.Compile(Path, Source);
        Assert.True(current.Succeeded, string.Join("; ", current.Diagnostics.Select(d => d.Message)));
        var selected = DeveloperCuiPropertyEditor.Inspect(Path, Source, "group");
        var moved = DeveloperCuiPropertyEditor.MoveVerticalStackChild(selected, Source, "stack", "end", DeveloperCuiStackDropPlacement.After);
        Assert.Null(moved.Error);
        Assert.Equal(Prefix + Middle + FirstGap + End + SecondGap + Group + Suffix, moved.Text);

        var reverseInspection = DeveloperCuiPropertyEditor.Inspect(Path, moved.Text, "group");
        var restored = DeveloperCuiPropertyEditor.MoveVerticalStackChild(reverseInspection, moved.Text, "stack", "middle", DeveloperCuiStackDropPlacement.Before);
        Assert.Null(restored.Error);
        Assert.Equal(Source, restored.Text);
    }

    [Fact]
    public void Vertical_stack_move_returns_same_text_for_the_existing_relative_order()
    {
        var selected = DeveloperCuiPropertyEditor.Inspect(Path, Source, "middle");
        var result = DeveloperCuiPropertyEditor.MoveVerticalStackChild(selected, Source, "stack", "end", DeveloperCuiStackDropPlacement.Before);
        Assert.Null(result.Error);
        Assert.Equal(Source, result.Text);
    }

    [Theory]
    [InlineData("stack", "outside")]
    [InlineData("other", "end")]
    [InlineData("stack", "group")]
    [InlineData("stack", "does-not-exist")]
    public void Vertical_stack_move_refuses_the_wrong_parent_or_sibling(string parent, string sibling)
    {
        var selected = DeveloperCuiPropertyEditor.Inspect(Path, Source, "group");
        var result = DeveloperCuiPropertyEditor.MoveVerticalStackChild(selected, Source, parent, sibling, DeveloperCuiStackDropPlacement.After);
        Assert.NotNull(result.Error);
        Assert.Equal(Source, result.Text);
    }

    [Fact]
    public void Vertical_stack_move_refuses_stale_code_and_nonstatic_source_without_changing_text()
    {
        var selected = DeveloperCuiPropertyEditor.Inspect(Path, Source, "group");
        var stale = Source + "\n";
        AssertRefused(selected, stale);
        foreach (var changed in new[]
        {
            Source.Replace("id='stack' Type='Vertical Stack'", "id='stack' Type='Horizontal Stack'"),
            Source.Replace("nested &amp; intact", "{Binding PrivateState}"),
            Source.Replace("id='middle' Text=", "id='middle' Action='example' Text="),
            Source.Replace("id='middle' ", ""),
            Source.Replace("id='middle' Text=", "id='middle' Background='#112233' Text=")
        })
            AssertRefused(DeveloperCuiPropertyEditor.Inspect(Path, changed, "group"), changed);

        static void AssertRefused(DeveloperCuiPropertyInspection inspection, string source)
        {
            var result = DeveloperCuiPropertyEditor.MoveVerticalStackChild(inspection, source, "stack", "end", DeveloperCuiStackDropPlacement.After);
            Assert.NotNull(result.Error);
            Assert.Equal(source, result.Text);
        }
    }
}
