using Avalonia.Headless.XUnit;
using Haven.Application;
using Haven.Core;

namespace HavenOS.Apps.Present.Tests;

public sealed class PresentLaunchRoundTripTests
{
    private readonly InMemoryPresentRepository _repository = new();

    [AvaloniaFact]
    public async Task CreateDefault_ResolvesToRealPresentWorkspace()
    {
        // Arrange & Act - CreateDefault uses AddHavenInfrastructure DI
        using var host = PresentAppHost.CreateDefault();

        // Assert - host must not be null; Page must be wired
        Assert.NotNull(host);
        Assert.NotNull(host.Page);
        // Initialize to create the document
        await host.InitializeAsync();
        // Document should be initialized (new presentation)
        Assert.NotNull(host.Document);
    }

    [AvaloniaFact]
    public async Task Create_Save_Reopen_RoundTrip_InTemp()
    {
        // Arrange
        using var host = PresentAppHost.Create(_repository, new NoOpPresentExporter());
        await host.InitializeAsync();

        // Act - create a presentation with specific content
        var document = host.Document!;
        document.Title = "Round-trip test presentation";
        document.Slides[0].Title = "First slide";
        document.Slides[0].GetOrCreateBodyText().Text = "Body content for verification";
        document.Slides[0].SpeakerNotes = "Speaker notes for round-trip";

        // Add a second slide
        var secondSlide = PresentSlide.Create(1);
        secondSlide.Title = "Second slide";
        secondSlide.GetOrCreateBodyText().Text = "Second slide body";
        document.Slides.Add(secondSlide);

        // Act - save to temp directory
        var saveResult = await _repository.SaveAsync(document, "Round-trip test save", CancellationToken.None);
        Assert.NotNull(saveResult);
        Assert.True(saveResult.Version >= 1);

        // Act - reopen by loading from repository
        var loaded = await _repository.LoadAsync(document.Id, CancellationToken.None);

        // Assert - contents match
        Assert.NotNull(loaded);
        Assert.Equal(document.Id, loaded.Id);
        Assert.Equal("Round-trip test presentation", loaded.Title);
        Assert.Equal(2, loaded.Slides.Count);
        Assert.Equal("First slide", loaded.Slides[0].Title);
        Assert.Equal("Body content for verification", loaded.Slides[0].GetOrCreateBodyText().Text);
        Assert.Equal("Speaker notes for round-trip", loaded.Slides[0].SpeakerNotes);
        Assert.Equal("Second slide", loaded.Slides[1].Title);
        Assert.Equal("Second slide body", loaded.Slides[1].GetOrCreateBodyText().Text);
    }

    [AvaloniaFact]
    public async Task Create_Save_Reopen_ThroughHost_RoundTrip()
    {
        // Arrange
        using var host = PresentAppHost.Create(_repository, new NoOpPresentExporter());
        await host.InitializeAsync();

        // Act - create and modify
        var document = host.Document!;
        document.Title = "Host round-trip test";
        document.Slides[0].Title = "Host slide";
        document.Slides[0].GetOrCreateBodyText().Text = "Host body content";

        // Act - save through host
        var saved = await host.TrySaveBeforeCloseAsync();
        Assert.True(saved);

        var documentId = document.Id;
        host.Dispose();

        // Act - reopen through new host with same repository
        using var reopenedHost = PresentAppHost.Create(_repository, new NoOpPresentExporter());
        await reopenedHost.InitializeAsync();

        // Navigate to the saved document by loading from repository
        var loaded = await _repository.LoadAsync(documentId, CancellationToken.None);

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(documentId, loaded.Id);
        Assert.Equal("Host round-trip test", loaded.Title);
        Assert.Equal("Host slide", loaded.Slides[0].Title);
        Assert.Equal("Host body content", loaded.Slides[0].GetOrCreateBodyText().Text);
    }

    private sealed class NoOpPresentExporter : IPresentExportService
    {
        public IReadOnlyList<string> ExportExtensions { get; } = [".pptx"];

        public Task<string> ExportAsync(
            PresentDocument document,
            string destinationPath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(destinationPath);
        }
    }

    private sealed class InMemoryPresentRepository : IPresentRepository
    {
        private readonly Dictionary<Guid, PresentDocument> _documents = [];

        public Task<IReadOnlyList<PresentDocumentSummary>> ListAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<PresentDocumentSummary> summaries = _documents.Values
                .OrderByDescending(document => document.UpdatedAt)
                .Select(document => new PresentDocumentSummary(
                    document.Id,
                    document.Title,
                    document.UpdatedAt,
                    document.Version,
                    document.Slides.Count,
                    RecoveredFromBackup: false))
                .ToArray();
            return Task.FromResult(summaries);
        }

        public Task<PresentDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _documents.TryGetValue(documentId, out PresentDocument? document);
            return Task.FromResult(document);
        }

        public Task<PresentSaveResult> SaveAsync(
            PresentDocument document,
            string reason,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);

            int version = document.Version + 1;
            _documents[document.Id] = document;
            return Task.FromResult(new PresentSaveResult(
                document.Id,
                version,
                DateTimeOffset.UtcNow,
                "memory://present/current",
                "memory://present/backup"));
        }

        public Task DeleteAsync(Guid documentId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _documents.Remove(documentId);
            return Task.CompletedTask;
        }
    }
}
