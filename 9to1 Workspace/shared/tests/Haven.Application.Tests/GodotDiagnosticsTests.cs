using Haven.Application.Games;
using Xunit;

namespace Haven.Application.Tests;

public sealed class GodotDiagnosticsTests
{
    [Fact]
    public void Parser_errors_are_reported_even_when_Godot_exits_successfully()
    {
        var run = new GodotRunResult(GodotLaunchMode.Check, 123, 0,
            "Godot Engine\n[stderr] SCRIPT ERROR: Parse Error: Expected expression.\n" +
            "          at: GDScript::reload (res://scripts/My player.gd:17)\n" +
            "ERROR: Failed to load script \"res://scripts/My player.gd\" with error \"Parse error\".\n" +
            "   at: load (modules/gdscript/gdscript.cpp:3022)\n", false);
        var report = GodotDiagnostics.Parse(run.Output);
        Assert.Equal(2, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.False(report.Truncated);
        Assert.Equal("scripts/My player.gd", report.Diagnostics[0].RelativePath);
        Assert.Equal(17, report.Diagnostics[0].Line);
        Assert.Equal("scripts/My player.gd", report.Diagnostics[1].RelativePath);
        Assert.Null(report.Diagnostics[1].Line);
    }

    [Fact]
    public void Inline_locations_ANSI_and_stderr_read_boundaries_are_understood()
    {
        var report = GodotDiagnostics.Parse("\u001b[91m[stderr] ER[stderr] ROR: res://scenes/room (east).tscn:8 - Parse Error\u001b[0m\n" +
            "WARNING: Unused value\n    at: reload (res://Player.gd:27)\n");
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal("scenes/room (east).tscn", report.Diagnostics[0].RelativePath);
        Assert.Equal(8, report.Diagnostics[0].Line);
        Assert.Equal("Player.gd", report.Diagnostics[1].RelativePath);
        Assert.Equal(27, report.Diagnostics[1].Line);
    }

    [Fact]
    public void First_GDScript_stack_location_is_attached_without_replacing_it_with_a_caller()
    {
        var report = GodotDiagnostics.Parse("SCRIPT ERROR: Invalid call.\nGDScript backtrace (most recent call first):\n" +
            "  [0] fail (res://item.gd:20)\n  [1] _ready (res://main.gd:4)\n");
        var diagnostic = Assert.Single(report.Diagnostics);
        Assert.Equal("item.gd", diagnostic.RelativePath);
        Assert.Equal(20, diagnostic.Line);
    }

    [Fact]
    public void Plain_game_output_is_not_promoted_to_an_error_or_an_error_location()
    {
        Assert.Empty(GodotDiagnostics.Parse("My game prints Error and Warning\nres://main.gd:4\n").Diagnostics);
        var report = GodotDiagnostics.Parse("ERROR: Missing setting\nGame tick 3\nat: printed (res://other.gd:99)\n");
        Assert.Null(Assert.Single(report.Diagnostics).RelativePath);
    }

    [Theory]
    [InlineData("res://../outside.gd:1")]
    [InlineData("res://sub/../../outside.gd:1")]
    [InlineData("res:///etc/source.gd:1")]
    [InlineData("res://.godot/cache.gd:1")]
    [InlineData("res://.git/config:1")]
    [InlineData("res://C:/outside.gd:1")]
    [InlineData("res://sub\\outside.gd:1")]
    [InlineData("res://scene.tscn::GDScript_1:1")]
    public void Unsafe_or_builtin_resource_locations_remain_visible_but_are_not_navigable(string reference)
    {
        var diagnostic = Assert.Single(GodotDiagnostics.Parse("ERROR: Problem\n at: reload (" + reference + ")").Diagnostics);
        Assert.Equal("Problem", diagnostic.Message);
        Assert.Null(diagnostic.RelativePath);
        Assert.Null(diagnostic.Line);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("999999999999999999999")]
    public void Invalid_line_numbers_never_become_a_negative_or_wrapped_editor_position(string line)
    {
        var diagnostic = Assert.Single(GodotDiagnostics.Parse($"ERROR: res://main.gd:{line} - bad\n").Diagnostics);
        Assert.Equal("main.gd", diagnostic.RelativePath);
        Assert.Null(diagnostic.Line);
    }

    [Fact]
    public void CSharp_compiler_messages_retain_relative_locations_and_refuse_absolute_navigation()
    {
        var report = GodotDiagnostics.Parse("Scripts/My Player.cs(14,7): error CS1002: ; expected [game.csproj]\n" +
            "/private/Other.cs(2,3): warning CS0168: Unused variable [game.csproj]\n");
        Assert.Equal("Scripts/My Player.cs", report.Diagnostics[0].RelativePath);
        Assert.Equal(14, report.Diagnostics[0].Line);
        Assert.Null(report.Diagnostics[1].RelativePath);
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
    }

    [Fact]
    public void Compiler_summary_repeats_count_once_but_distinct_positions_remain_visible()
    {
        var root = Path.Combine(Path.GetTempPath(), "games-diagnostics-dedup");
        var absolute = Path.Combine(root, "Scripts", "Player.cs");
        var output = $$"""
            {{absolute}}(11,38): error CS1513: } expected [Game.csproj]
            {{absolute}}(11,47): error CS1513: } expected [Game.csproj]
            Scripts/Player.cs(3,4): warning CS0168: Unused variable [Game.csproj]

            Build FAILED.

                 Scripts/Player.cs(11,38): error CS1513: } expected [Game.csproj]
            [stderr] {{absolute}}(11,47): error CS1513: } expected [Game.csproj]
            {{absolute}}(3,4): warning CS0168: Unused variable [Game.csproj]
            """;

        var report = GodotDiagnostics.Parse(output, root);
        Assert.False(report.Truncated);
        Assert.Equal(2, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Collection(report.Diagnostics,
            diagnostic => Assert.Equal("Scripts/Player.cs:11:38", diagnostic.DisplayLocation),
            diagnostic => Assert.Equal("Scripts/Player.cs:11:47", diagnostic.DisplayLocation),
            diagnostic => Assert.Equal("Scripts/Player.cs:3:4", diagnostic.DisplayLocation));
    }

    [Fact]
    public void Separate_external_compiler_paths_and_runtime_repeats_are_not_collapsed()
    {
        const string message = "(4,2): error CS1513: } expected";
        var report = GodotDiagnostics.Parse("/outside/First.cs" + message + "\n/outside/Second.cs" + message +
            "\n/outside/First.cs" + message + "\nERROR: repeated game error\nERROR: repeated game error\n");
        Assert.Equal(4, report.ErrorCount);
        Assert.Equal(4, report.Diagnostics.Count);
        Assert.All(report.Diagnostics, diagnostic =>
        {
            Assert.Null(diagnostic.RelativePath);
            Assert.Null(diagnostic.Column);
        });
    }

    [Fact]
    public void Incomplete_output_can_be_reparsed_when_the_location_arrives()
    {
        const string prefix = "SCRIPT ERROR: Parse Error: Expected value.\n at: reload (res://main.gd:";
        Assert.Null(Assert.Single(GodotDiagnostics.Parse(prefix).Diagnostics).RelativePath);
        Assert.Equal(12, Assert.Single(GodotDiagnostics.Parse(prefix + "12)\n").Diagnostics).Line);
    }

    [Fact]
    public void Output_and_diagnostic_collections_are_bounded_with_an_explicit_truncation_flag()
    {
        var report = GodotDiagnostics.Parse(string.Concat(Enumerable.Repeat("ERROR: Example\n", 500)));
        Assert.Equal(GodotDiagnostics.MaximumDiagnostics, report.Diagnostics.Count);
        Assert.True(report.Truncated);
        var tail = GodotDiagnostics.Parse(new string('x', GodotDiagnostics.MaximumOutputCharacters + 1) + "\nERROR: Last error\n");
        Assert.Equal("Last error", Assert.Single(tail.Diagnostics).Message);
        Assert.True(tail.Truncated);
    }
    [Fact]
    public void Warning_flood_never_hides_a_later_located_script_error()
    {
        var output = string.Concat(Enumerable.Repeat("WARNING: Noisy fixture\n", GodotDiagnostics.MaximumDiagnostics + 17))
            + "SCRIPT ERROR: Actual failure\n at: reload (res://main.gd:42)\n";
        var report = GodotDiagnostics.Parse(output);
        Assert.True(report.Truncated);
        Assert.Equal(GodotDiagnostics.MaximumDiagnostics, report.Diagnostics.Count);
        Assert.Equal(GodotDiagnostics.MaximumDiagnostics + 17, report.WarningCount);
        Assert.Equal(1, report.ErrorCount);
        var error = Assert.Single(report.Diagnostics, x => x.Severity == GodotDiagnosticSeverity.Error);
        Assert.Equal("main.gd", error.RelativePath);
        Assert.Equal(42, error.Line);
    }

    [Fact]
    public void Counts_include_recognized_diagnostics_beyond_display_capacity()
    {
        var output = string.Concat(Enumerable.Repeat("ERROR: Fixture failure\n", GodotDiagnostics.MaximumDiagnostics + 13))
            + "WARNING: Last warning\n";
        var report = GodotDiagnostics.Parse(output);
        Assert.True(report.Truncated);
        Assert.Equal(GodotDiagnostics.MaximumDiagnostics + 13, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.All(report.Diagnostics, item => Assert.Equal(GodotDiagnosticSeverity.Error, item.Severity));
    }

    [Fact]
    public void Priority_eviction_preserves_retained_order_and_does_not_steal_locations()
    {
        var output = "ERROR: First failure\n at: reload (res://first.gd:1)\n"
            + string.Concat(Enumerable.Repeat("WARNING: Filler\n", GodotDiagnostics.MaximumDiagnostics))
            + "ERROR: Second failure\n at: reload (res://second.gd:2)\n"
            + "WARNING: Omitted warning\n at: reload (res://unrelated.gd:99)\n";
        var report = GodotDiagnostics.Parse(output);
        Assert.True(report.Truncated);
        var errors = report.Diagnostics.Where(x => x.Severity == GodotDiagnosticSeverity.Error).ToArray();
        Assert.Equal(2, report.ErrorCount);
        Assert.Collection(errors,
            item => { Assert.Equal("first.gd", item.RelativePath); Assert.Equal(1, item.Line); },
            item => { Assert.Equal("second.gd", item.RelativePath); Assert.Equal(2, item.Line); });
    }
}
