using System.Security.Cryptography;
using System.Text;
using Haven.Application;
using Xunit;

namespace HavenOS.Apps.Dev.Tests;

public sealed class DeveloperProjectViewSourceObservationTests
{
    private static readonly DeveloperProjectReference Project = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), 3,
        Guid.Parse("22222222-2222-2222-2222-222222222222"), 4,
        Guid.Parse("33333333-3333-3333-3333-333333333333"), "repository:original");

    [Fact]
    public void Same_content_has_stable_hash_despite_order_metadata_revisions_capture_receipts_and_requested_text_subset()
    {
        var firstFile = File("src/main.cui", "<Text>Original</Text>\n", "source:first");
        var secondFile = File("assets/empty.txt", "", "source:second");
        var first = Observe([firstFile, secondFile], ["src", "assets"]);
        var changedReference = Project with { WorkspaceRevision = 7, ProjectRevision = 8 };
        var second = Observe(
            [secondFile with { OriginalSourceReference = "source:new-second" },
                firstFile with { OriginalSourceReference = "source:new-first", ContentSha256 = firstFile.ContentSha256.ToUpperInvariant() }],
            ["assets", "src"], [new(firstFile.RelativePath, "<Text>Original</Text>\n")],
            changedReference, "capture:new", new string('c', 64));

        Assert.Equal(first.ContentRevisionSha256, second.ContentRevisionSha256);
        Assert.NotEqual(first.OriginalCaptureReference, second.OriginalCaptureReference);
        Assert.NotEqual(first.OriginalCaptureDigest, second.OriginalCaptureDigest);
        Assert.NotEqual(first.Files[1].OriginalSourceReference, second.Files[1].OriginalSourceReference);
        Assert.Same(Project, first.Project); Assert.Same(changedReference, second.Project);
        Assert.Equal("repository:original", second.Project.RepositoryBindingId);
        Assert.Equal(new[] { "assets", "src" }, second.FolderPaths);
        Assert.Equal(new[] { "assets/empty.txt", "src/main.cui" }, second.Files.Select(file => file.RelativePath));
        Assert.Empty(first.Texts); Assert.Equal("<Text>Original</Text>\n", Assert.Single(second.Texts).Value);
        Assert.Equal(firstFile.SizeBytes, second.TotalFileBytes);
    }

    [Fact]
    public void Content_changes_file_paths_lengths_case_and_empty_folders_each_change_the_fingerprint()
    {
        var file = File("source.txt", "old", "source:original");
        var original = Observe([file]);
        var changed = new[]
        {
            Observe([File("source.txt", "new", "source:original")]),
            Observe([file with { RelativePath = "renamed.txt" }]),
            Observe([file with { RelativePath = "Source.txt" }]),
            Observe([file with { SizeBytes = file.SizeBytes + 1 }]),
            Observe([file], ["empty"]),
            Observe([])
        };
        foreach (var observation in changed) Assert.NotEqual(original.ContentRevisionSha256, observation.ContentRevisionSha256);
        Assert.Equal(changed.Length, changed.Select(item => item.ContentRevisionSha256).Distinct().Count());
        Assert.Same(Project, changed[0].Project); // Content can change without metadata revision changes.
    }

    [Fact]
    public void A_content_hash_never_substitutes_for_another_projects_exact_reference()
    {
        var file = File("source.txt", "same");
        var other = Project with { ProjectId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            RootId = Guid.Parse("55555555-5555-5555-5555-555555555555"), RepositoryBindingId = "repository:other" };
        var first = Observe([file]); var second = Observe([file], project: other);
        Assert.Equal(first.ContentRevisionSha256, second.ContentRevisionSha256);
        Assert.NotEqual(first.Project, second.Project); Assert.Same(other, second.Project);
    }

    [Fact]
    public void Snapshot_copies_inputs_and_retains_exact_ordinal_paths_receipts_and_utf8_text()
    {
        const string text = "\uFEFFcafé — original\r\n";
        string[] folders = ["folder with spaces"];
        DeveloperProjectCapturedSourceFile[] files =
        [File("folder with spaces/Source.txt", text, "source:exact"), File("folder with spaces/source.txt", "different", "source:lowercase")];
        var texts = new Dictionary<string, string> { [files[0].RelativePath] = text };
        var captured = Observe(files, folders, texts);
        var oldFile = files[0];
        folders[0] = "replacement"; files[0] = File("replacement.txt", "changed"); texts.Clear();
        Assert.Equal("folder with spaces", Assert.Single(captured.FolderPaths));
        Assert.Equal(oldFile, captured.Files[0]); Assert.NotSame(oldFile, captured.Files[0]);
        Assert.Equal("source:exact", captured.Files[0].OriginalSourceReference);
        Assert.Equal(text, captured.Texts[oldFile.RelativePath]);
        Assert.Equal(oldFile.SizeBytes + Encoding.UTF8.GetByteCount("different"), captured.TotalFileBytes);
        var separatelyChanged = captured.Texts.SetItem(oldFile.RelativePath, "another value");
        Assert.Equal(text, captured.Texts[oldFile.RelativePath]); Assert.NotEqual(captured.Texts, separatelyChanged);
    }

    [Fact]
    public void Empty_existing_project_is_a_complete_deterministic_observation()
    {
        var empty = Observe([]);
        Assert.Empty(empty.Files); Assert.Empty(empty.FolderPaths); Assert.Empty(empty.Texts);
        Assert.Equal(0, empty.TotalFileBytes);
        Assert.Equal(64, empty.ContentRevisionSha256.Length);
        Assert.Equal(empty.ContentRevisionSha256, Observe([], captureReference: "capture:another").ContentRevisionSha256);
        Assert.NotEqual(empty.ContentRevisionSha256, Observe([], ["empty-folder"]).ContentRevisionSha256);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/root.txt")]
    [InlineData("folder//file.txt")]
    [InlineData("folder/")]
    [InlineData("folder\\file.txt")]
    [InlineData("./file.txt")]
    [InlineData("../file.txt")]
    [InlineData("folder/../file.txt")]
    [InlineData("C:/file.txt")]
    [InlineData("line\nbreak.txt")]
    public void Noncanonical_paths_are_refused_without_normalizing_to_different_source(string path)
    {
        Assert.Throws<InvalidDataException>(() => Observe([File(path, "data")]));
        Assert.Throws<ArgumentException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths([path]));
    }

    [Fact]
    public void Duplicated_paths_missing_parent_folders_and_reused_source_references_are_refused()
    {
        var first = File("source.txt", "content", "source:original");
        Assert.Throws<InvalidDataException>(() => Observe([first, first with { OriginalSourceReference = "source:other" }]));
        Assert.Throws<InvalidDataException>(() => Observe([first], ["source.txt"]));
        Assert.Throws<InvalidDataException>(() => Observe([first], ["folder", "folder"]));
        Assert.Throws<InvalidDataException>(() => Observe([first with { RelativePath = "missing/source.txt" }]));
        Assert.Throws<InvalidDataException>(() => Observe([], ["missing/child"]));
        Assert.Throws<InvalidDataException>(() => Observe([first, first with { RelativePath = "other.txt" }]));
    }

    [Fact]
    public void Invalid_hash_length_provenance_and_file_lengths_never_produce_a_partial_observation()
    {
        var file = File("source.txt", "data");
        foreach (var invalid in new[]
        {
            file with { ContentSha256 = "not-a-hash" }, file with { ContentSha256 = new string('z', 64) },
            file with { SizeBytes = -1 }, file with { SizeBytes = DeveloperProjectSetupIntent.MaximumFileBytes + 1 },
            file with { OriginalSourceReference = "" }, file with { OriginalSourceReference = "invalid\nreceipt" }
        }) Assert.Throws<InvalidDataException>(() => Observe([invalid]));
        Assert.Throws<InvalidDataException>(() => Observe([file], captureReference: ""));
        Assert.Throws<InvalidDataException>(() => Observe([file], captureDigest: "invalid"));
        Assert.Throws<InvalidDataException>(() => Observe([file], project: Project with { WorkspaceId = Guid.Empty }));
        Assert.Throws<InvalidDataException>(() => Observe([file], project: Project with { ProjectRevision = 0 }));
    }

    [Fact]
    public void Manifest_count_and_total_byte_bounds_are_complete_refusals()
    {
        Assert.Throws<InvalidDataException>(() => Observe(Enumerable.Range(0, DeveloperProjectSetupIntent.MaximumFiles + 1)
            .Select(index => File($"file-{index}.txt", "", $"source:{index}"))));
        Assert.Throws<InvalidDataException>(() => Observe([], Enumerable.Range(0, DeveloperProjectSetupIntent.MaximumFolders + 1)
            .Select(index => $"folder-{index}")));
        Assert.Throws<InvalidDataException>(() => Observe(Enumerable.Range(0, 5).Select(index =>
            File($"file-{index}.txt", "", $"source:{index}") with { SizeBytes = DeveloperProjectSetupIntent.MaximumFileBytes })));
    }

    [Fact]
    public void Requested_text_must_match_an_exact_captured_file_byte_length_and_content_hash()
    {
        var file = File("Source.txt", "data");
        foreach (var supplied in new KeyValuePair<string, string>[][]
        {
            [new("missing.txt", "data")], [new("source.txt", "data")],
            [new("Source.txt", "same")], [new("Source.txt", "longer")],
            [new("Source.txt", "data"), new("Source.txt", "data")]
        }) Assert.Throws<InvalidDataException>(() => Observe([file], texts: supplied));
        Assert.Throws<InvalidDataException>(() => Observe([File("nul.txt", "a\0b")], texts: [new("nul.txt", "a\0b")]));
        Assert.Throws<InvalidDataException>(() => Observe([file], texts: [new("Source.txt", "\ud800")]));
    }

    [Fact]
    public void Requested_paths_are_copied_bounded_unique_and_case_sensitive()
    {
        string[] paths = ["Source.txt", "source.txt"];
        var copy = DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(paths);
        paths[0] = "changed.txt";
        Assert.Equal(new[] { "Source.txt", "source.txt" }, copy);
        Assert.Throws<ArgumentException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(["source.txt", "source.txt"]));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(
            Enumerable.Range(0, DeveloperProjectViewSourceObservation.MaximumRequestedTextFiles + 1).Select(index => $"file-{index}.txt")));
        Assert.Throws<ArgumentException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths([new string('x', 256)]));
        Assert.Throws<ArgumentException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(
            [string.Join('/', Enumerable.Repeat(new string('x', 250), 9))]));
    }

    [Fact]
    public void Cancellation_during_enumeration_returns_neither_partial_manifest_nor_request_subset()
    {
        using var cancellation = new CancellationTokenSource();
        IEnumerable<DeveloperProjectCapturedSourceFile> Files()
        {
            yield return File("first.txt", "first", "source:first");
            cancellation.Cancel();
            yield return File("second.txt", "second", "source:second");
        }
        Assert.Throws<OperationCanceledException>(() => DeveloperProjectViewSourceObservation.Create(Project,
            "capture:original", new string('a', 64), [], Files(), token: cancellation.Token));
        using var requestsCancellation = new CancellationTokenSource();
        IEnumerable<string> Paths()
        {
            yield return "first.txt"; requestsCancellation.Cancel(); yield return "second.txt";
        }
        Assert.Throws<OperationCanceledException>(() => DeveloperProjectViewSourceObservation.CopyRequestedTextPaths(Paths(), requestsCancellation.Token));
        Assert.Throws<OperationCanceledException>(() => DeveloperProjectViewSourceObservation.Create(Project,
            "capture:original", new string('a', 64), [], [], token: cancellation.Token));
    }

    private static DeveloperProjectCapturedSourceFile File(string path, string text, string sourceReference = "source:original")
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new(path, bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), sourceReference);
    }

    private static DeveloperProjectViewSourceObservation Observe(IEnumerable<DeveloperProjectCapturedSourceFile> files,
        IEnumerable<string>? folders = null, IEnumerable<KeyValuePair<string, string>>? texts = null,
        DeveloperProjectReference? project = null, string captureReference = "capture:original", string? captureDigest = null)
        => DeveloperProjectViewSourceObservation.Create(project ?? Project, captureReference, captureDigest ?? new string('a', 64),
            folders ?? [], files, texts);
}
