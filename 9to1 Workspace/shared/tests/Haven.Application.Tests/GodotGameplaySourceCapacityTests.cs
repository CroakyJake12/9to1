using System.Text;
using Haven.Application.Games;
using Haven.Core.Games;
using Haven.Infrastructure.Games;

namespace Haven.Application.Tests;

public sealed class GodotGameplaySourceCapacityTests
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "9to1-source-capacity-" + Guid.NewGuid().ToString("N"));
        public LocalGodotProjectWorkspace Workspace { get; } = new();
        public GodotGameplayGraphService Service => new(Workspace, Workspace);

        public Rig()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, "project.godot"), "config_version=5\n", Utf8);
            File.WriteAllText(Path.Combine(Root, "hand.cs"), "using Godot;\n\npublic partial class hand : Node2D\n{\n}\n", Utf8);
        }

        public Dictionary<string, byte[]> Files() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(Root, path), File.ReadAllBytes);

        public void AssertUnchanged(Dictionary<string, byte[]> expected)
        {
            var actual = Files();
            Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
            foreach (var (path, bytes) in expected) Assert.Equal(bytes, actual[path]);
            Assert.False(Directory.Exists(Path.Combine(Root, ".godot")));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Root, ".9to1-save-*", SearchOption.AllDirectories));
        }

        public void Dispose() => Directory.Delete(Root, true);
    }

    private class RecordingFiles(IGodotProjectFileOperations inner, Action? beforeCreate = null) : IGodotProjectFileOperations
    {
        public int CreateCalls { get; private set; }
        public virtual Task<GodotSourceSnapshot> CreateSourceAsync(string root, string path, string text, CancellationToken token = default)
        {
            CreateCalls++;
            beforeCreate?.Invoke();
            return inner.CreateSourceAsync(root, path, text, token);
        }
        public Task CreateDirectoryAsync(string root, string path, CancellationToken token = default) => inner.CreateDirectoryAsync(root, path, token);
        public Task<GodotProjectFile> ImportAssetAsync(string root, string source, string path, CancellationToken token = default) => inner.ImportAssetAsync(root, source, path, token);
        public Task<GodotAssetPreview> ReadAssetPreviewAsync(string root, string path, CancellationToken token = default) => inner.ReadAssetPreviewAsync(root, path, token);
    }

    private sealed class CapacityFiles(IGodotProjectFileOperations inner, long capacity, Action? beforeCreate = null)
        : RecordingFiles(inner, beforeCreate), IGodotSourceWriteCapacity
    {
        public long MaximumSourceUtf8Bytes => capacity;
        public override Task<GodotSourceSnapshot> CreateSourceAsync(string root, string path, string text, CancellationToken token = default)
        {
            if (Utf8.GetByteCount(text) > capacity)
                throw new InvalidDataException("The test writer rejected its actual source capacity.");
            return base.CreateSourceAsync(root, path, text, token);
        }
    }

    // Reading a graph is not evidence that this object's separate write capacity applies
    // to the actual destination writer supplied to GodotGameplayGraphService.
    private sealed class Reader(IGodotProjectWorkspace inner, Action? afterRead = null)
        : IGodotProjectWorkspace, IGodotSourceWriteCapacity
    {
        public long MaximumSourceUtf8Bytes => 0;
        public int ReadCalls { get; private set; }
        public Task<GodotProjectSnapshot> OpenAsync(string path, CancellationToken token = default) => inner.OpenAsync(path, token);
        public async Task<GodotSourceSnapshot> ReadAsync(string root, string path, CancellationToken token = default)
        {
            ReadCalls++;
            var source = await inner.ReadAsync(root, path, token);
            afterRead?.Invoke();
            return source;
        }
        public Task<GodotSourceSnapshot> SaveAsync(string root, GodotSourceSnapshot expected, string text, CancellationToken token = default)
            => inner.SaveAsync(root, expected, text, token);
    }

    private static GamesGameplayGraph Prints(string text, int count)
    {
        var graph = GamesGameplayGraph.Create(Guid.NewGuid());
        var ready = Guid.NewGuid();
        List<GamesGraphNode> nodes = [new(ready, GamesGameplayGraph.OnReady)];
        List<GamesGameplayNodeState> states = [new(ready, 0, 0)];
        List<GamesGraphConnection> edges = [];
        var literal = Guid.NewGuid();
        if (count > 0)
        {
            nodes.Add(new(literal, GamesGameplayGraph.Text));
            states.Add(new(literal, 0, 100, Text: text));
        }
        var previous = ready;
        for (var i = 0; i < count; i++)
        {
            var print = Guid.NewGuid();
            nodes.Add(new(print, GamesGameplayGraph.PrintText));
            states.Add(new(print, i * 100, 200));
            edges.Add(new(Guid.NewGuid(), previous, "next", print, "in"));
            edges.Add(new(Guid.NewGuid(), literal, "value", print, "text"));
            previous = print;
        }
        return (graph with { Graph = graph.Graph with { Nodes = nodes, Connections = edges, Revision = 123 }, States = states }).Capture();
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("abc")]
    [InlineData("é")]
    [InlineData("🌍")]
    [InlineData("\"quoted\"\r\n# code remains data 🌍")]
    public void Canonical_source_fits_exact_bytes_and_refuses_one_byte_less(string text)
    {
        var graph = Prints(text, 3);
        var original = graph.Serialize();
        var generated = graph.CompileCsharp("generated", graph.Graph.Revision);
        var bytes = Utf8.GetByteCount(generated);
        Assert.Equal(generated.Length, bytes);
        Assert.All(generated, character => Assert.InRange((int)character, 0, 127));
        Assert.Equal(generated, graph.CompileCsharp("generated", graph.Graph.Revision, bytes, TestContext.Current.CancellationToken));
        var error = Assert.Throws<InvalidDataException>(() =>
            graph.CompileCsharp("generated", graph.Graph.Revision, bytes - 1, TestContext.Current.CancellationToken));
        Assert.Contains("destination writer's UTF-8 source capacity", error.Message, StringComparison.Ordinal);
        Assert.Equal(original, graph.Serialize());
    }

    [Fact]
    public void Ready_only_source_counts_header_revision_and_pass_without_inventing_a_default_capacity()
    {
        var graph = Prints("unused", 0);
        var expected = $"// Generated by 9to1 Gameplay graph {graph.Graph.GraphID:D} revision 123\nusing Godot;\n\n"
            + "public partial class Generated : Node2D\n{\n    public override void _Ready()\n    {\n    }\n}\n";
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(expected, graph.CompileCsharp("Generated", graph.Graph.Revision, expected.Length, token));
        Assert.Equal(expected, graph.CompileCsharp("Generated", graph.Graph.Revision, null, token));
        Assert.Throws<InvalidDataException>(() => graph.CompileCsharp("Generated", graph.Graph.Revision, 0, token));
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.CompileCsharp("Generated", graph.Graph.Revision, -1, token));
    }

    [Fact]
    public async Task Export_refuses_a_gdscript_destination_without_reading_or_creating_anything()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", Prints("legacy", 1), token);
        var before = rig.Files();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Service.ExportNewScriptAsync(saved, "legacy.gd", token));
        Assert.Contains("new .cs gameplay script destination", error.Message, StringComparison.Ordinal);
        rig.AssertUnchanged(before);
    }

    [Fact]
    public void A_generated_class_name_cannot_carry_source_or_a_keyword()
    {
        var graph = Prints("text", 1);
        Assert.Throws<ArgumentException>(() => graph.CompileCsharp("Bad Name", graph.Graph.Revision));
        Assert.Throws<ArgumentException>(() => graph.CompileCsharp("a; D", graph.Graph.Revision));
        Assert.Throws<ArgumentException>(() => graph.CompileCsharp("class", graph.Graph.Revision));
        // A file stem is made into the matching loadable identifier rather than refused.
        Assert.Equal("_2d_player", GamesCsharpScript.ClassNameForPath("scripts/2d player.cs"));
        Assert.Equal("_class", GamesCsharpScript.ClassNameForPath("scripts/class.cs"));
        Assert.Equal("GameScript", GamesCsharpScript.ClassNameForPath("scripts/🌍.cs"));
        var generated = graph.CompileCsharp(GamesCsharpScript.ClassNameForPath("scripts/2d player.cs"), graph.Graph.Revision);
        Assert.Contains("public partial class _2d_player : Node2D", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("GDScript", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("extends Node2D", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("func _ready", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repeated_large_literal_refuses_before_output_allocation_or_file_creation()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        const int repetitions = 128;
        var text = new string('x', 128 * 1024);
        var graph = Prints(text, repetitions);
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", graph, token);
        Assert.True(new FileInfo(Path.Combine(rig.Root, saved.Source.RelativePath)).Length < LocalGodotProjectWorkspace.MaximumSourceBytes);
        var filesBefore = rig.Files();
        var literalPayloadBytes = 4L * ((Utf8.GetByteCount(text) + 2L) / 3L) * repetitions;
        Assert.True(literalPayloadBytes > LocalGodotProjectWorkspace.MaximumSourceBytes);

        // This bound is the fixture's actual expanded payload, not a timing or memory quota.
        // Materialising even one complete ASCII output would exceed it in a UTF-16 string.
        _ = Prints("warm", 1).CompileCsharp("Generated", 123, LocalGodotProjectWorkspace.MaximumSourceBytes, token);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var compileError = Assert.Throws<InvalidDataException>(() =>
            graph.CompileCsharp("Generated", graph.Graph.Revision, LocalGodotProjectWorkspace.MaximumSourceBytes, token));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Contains("destination writer's UTF-8 source capacity", compileError.Message, StringComparison.Ordinal);
        Assert.True(allocated < literalPayloadBytes, $"Allocated {allocated} bytes for a {literalPayloadBytes}-byte payload that cannot fit.");

        var exportError = await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Service.ExportNewScriptAsync(saved, "generated.cs", token));
        Assert.Contains("destination writer's UTF-8 source capacity", exportError.Message, StringComparison.Ordinal);
        rig.AssertUnchanged(filesBefore);
    }

    [Fact]
    public async Task Export_uses_actual_writer_capacity_and_preserves_exact_fitting_output_and_collisions()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var graph = Prints("Unicode 🌍 and \"quoted\" source", 2);
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", graph, token);
        var generated = graph.CompileCsharp("generated", graph.Graph.Revision);
        var bytes = Utf8.GetBytes(generated);
        var originals = rig.Files();
        var tooSmall = new CapacityFiles(rig.Workspace, bytes.Length - 1);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new GodotGameplayGraphService(rig.Workspace, tooSmall).ExportNewScriptAsync(saved, "generated.cs", token));
        Assert.Contains("destination writer's UTF-8 source capacity", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, tooSmall.CreateCalls);
        rig.AssertUnchanged(originals);

        var exact = new CapacityFiles(rig.Workspace, bytes.Length);
        var service = new GodotGameplayGraphService(new Reader(rig.Workspace), exact);
        var created = await service.ExportNewScriptAsync(saved, "generated.cs", token);
        Assert.Equal(1, exact.CreateCalls);
        Assert.False(created.Utf8Bom);
        Assert.Equal(generated, created.Text);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(rig.Root, "generated.cs")));
        Assert.Equal(created, await rig.Workspace.ReadAsync(rig.Root, "generated.cs", token));
        var afterCreate = rig.Files();
        await Assert.ThrowsAsync<IOException>(() => service.ExportNewScriptAsync(saved, "hand.cs", token));
        await Assert.ThrowsAsync<IOException>(() => service.ExportNewScriptAsync(saved, "generated.cs", token));
        rig.AssertUnchanged(afterCreate);
        foreach (var (path, original) in originals) Assert.Equal(original, afterCreate[path]);
    }

    [Fact]
    public async Task Unadvertised_writer_remains_compatible_and_does_not_inherit_reader_capacity()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var graph = Prints("legacy writer", 1);
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", graph, token);
        var files = new RecordingFiles(rig.Workspace);
        var service = new GodotGameplayGraphService(new Reader(rig.Workspace), files);
        var created = await service.ExportNewScriptAsync(saved, "legacy.cs", token);
        Assert.Equal(1, files.CreateCalls);
        Assert.Equal(graph.CompileCsharp("legacy", graph.Graph.Revision), created.Text);
        Assert.Equal(Utf8.GetBytes(created.Text), File.ReadAllBytes(Path.Combine(rig.Root, "legacy.cs")));
    }

    [Fact]
    public async Task Unadvertised_writer_does_not_gain_an_invented_default_limit()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var text = new string('x', LocalGodotProjectWorkspace.MaximumSourceBytes / 4);
        var graph = Prints(text, 4);
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", graph, token);
        var before = rig.Files();
        Assert.True(4L * ((Utf8.GetByteCount(text) + 2L) / 3L) * 4 > LocalGodotProjectWorkspace.MaximumSourceBytes);
        var files = new RecordingFiles(rig.Workspace);
        var service = new GodotGameplayGraphService(rig.Workspace, files);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.ExportNewScriptAsync(saved, "unknown.cs", token));
        // This delegating writer did not forward capacity. The real Local writer still
        // refuses publication, but the compiler must not invent a default for the wrapper.
        Assert.Equal(1, files.CreateCalls);
        Assert.Equal("This source exceeds the 2 MiB editor limit.", error.Message);
        rig.AssertUnchanged(before);
    }

    [Fact]
    public async Task Local_advertised_capacity_matches_multibyte_new_source_payload_and_final_admission()
    {
        using var rig = new Rig();
        var token = TestContext.Current.CancellationToken;
        var capacity = ((IGodotSourceWriteCapacity)rig.Workspace).MaximumSourceUtf8Bytes;
        Assert.Equal((long)LocalGodotProjectWorkspace.MaximumSourceBytes, capacity);
        var text = new string('é', checked((int)(capacity / 2)));
        Assert.Equal(capacity, (long)Utf8.GetByteCount(text));
        var created = await rig.Workspace.CreateSourceAsync(rig.Root, "fitting.gd", text, token);
        Assert.False(created.Utf8Bom);
        Assert.Equal(capacity, new FileInfo(Path.Combine(rig.Root, "fitting.gd")).Length);
        Assert.Equal(created, await rig.Workspace.ReadAsync(rig.Root, "fitting.gd", token));
        var before = rig.Files();
        await Assert.ThrowsAsync<InvalidDataException>(() => rig.Workspace.CreateSourceAsync(rig.Root, "oversized.gd", text + "x", token));
        rig.AssertUnchanged(before);
    }

    [Theory]
    [InlineData("before-export")]
    [InlineData("after-read")]
    [InlineData("before-publication")]
    public async Task Cancellation_preserves_all_existing_files_and_never_leaves_an_export(string point)
    {
        using var rig = new Rig();
        var saved = await rig.Service.CreateAsync(rig.Root, "logic.9to1graph.json", Prints("cancel", 2), TestContext.Current.CancellationToken);
        var before = rig.Files();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var reader = new Reader(rig.Workspace, point == "after-read" ? () => cancellation.Cancel() : null);
        var files = new CapacityFiles(rig.Workspace, LocalGodotProjectWorkspace.MaximumSourceBytes,
            point == "before-publication" ? () => cancellation.Cancel() : null);
        var service = new GodotGameplayGraphService(reader, files);
        if (point == "before-export") await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExportNewScriptAsync(saved, "cancelled.cs", cancellation.Token));
        Assert.Equal(point == "before-export" ? 0 : 1, reader.ReadCalls);
        Assert.Equal(point == "before-publication" ? 1 : 0, files.CreateCalls);
        rig.AssertUnchanged(before);
    }
}
