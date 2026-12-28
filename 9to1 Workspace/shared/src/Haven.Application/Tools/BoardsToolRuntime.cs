using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Haven.Core;

namespace Haven.Application;

/// <summary>Native 9to1 Boards tool runtime backed directly by <see cref="IBoardsWorkspaceService"/>.</summary>
public sealed class BoardsToolRuntime(IBoardsWorkspaceService boards)
{
    public const string ListNotebooksTool = "boards_list_notebooks";
    public const string ReadNotebookTool = "boards_read_notebook";
    public const string CreateNotebookTool = "boards_create_notebook";
    public const string AddPageTool = "boards_add_page";
    public const string AddBlockTool = "boards_add_block";

    private const int MaxOutputCharacters = 24000;

    public static IReadOnlyList<OllamaToolDefinition> Definitions { get; } =
    [
        Definition(ListNotebooksTool, "List notebooks in 9to1 Boards with their IDs, titles, section counts, and word counts.", new()),
        Definition(ReadNotebookTool, "Read a 9to1 Boards notebook's sections, pages, and text blocks by notebook_id or title.",
            new()
            {
                ["notebook_id"] = StringProperty("Optional notebook GUID from boards_list_notebooks."),
                ["title"] = StringProperty("Optional notebook title if notebook_id is omitted.")
            }),
        Definition(CreateNotebookTool, "Create a new notebook in 9to1 Boards and optionally add an initial text block.",
            new()
            {
                ["title"] = StringProperty("Title for the new Boards notebook."),
                ["initial_text"] = StringProperty("Optional initial paragraph text to place on the first page.")
            }, "title"),
        Definition(AddPageTool, "Add a new page to an existing 9to1 Boards notebook (and optionally add initial text) and save it.",
            new()
            {
                ["notebook_id"] = StringProperty("Notebook GUID from boards_list_notebooks."),
                ["title"] = StringProperty("Title for the new page."),
                ["section_id"] = StringProperty("Optional section GUID; defaults to the first section."),
                ["initial_text"] = StringProperty("Optional initial paragraph text for the page.")
            }, "notebook_id", "title"),
        Definition(AddBlockTool, "Append a text, heading, quote, code, or list block to a page in a 9to1 Boards notebook and save it.",
            new()
            {
                ["notebook_id"] = StringProperty("Notebook GUID from boards_list_notebooks."),
                ["page_id"] = StringProperty("Optional page GUID; defaults to the first page of the notebook."),
                ["kind"] = StringProperty("Block kind: paragraph, heading, quote, code, or list. Defaults to paragraph."),
                ["text"] = StringProperty("Text content for the block.")
            }, "notebook_id", "text")
    ];

    public static bool IsReadOnly(string toolName) =>
        toolName is ListNotebooksTool or ReadNotebookTool;

    public async Task<WorkspaceToolResult> ExecuteAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        try
        {
            var output = call.Name switch
            {
                ListNotebooksTool => await ListNotebooksAsync(cancellationToken).ConfigureAwait(false),
                ReadNotebookTool => await ReadNotebookAsync(call, cancellationToken).ConfigureAwait(false),
                CreateNotebookTool => await CreateNotebookAsync(call, cancellationToken).ConfigureAwait(false),
                AddPageTool => await AddPageAsync(call, cancellationToken).ConfigureAwait(false),
                AddBlockTool => await AddBlockAsync(call, cancellationToken).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unknown Boards tool '{call.Name}'.")
            };
            started.Stop();
            output = Truncate(output, MaxOutputCharacters);
            var summary = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Boards action completed.";
            return new WorkspaceToolResult(
                new ToolActivity(Guid.NewGuid(), call.Name.Replace('_', ' '), summary, true, started.Elapsed, DateTimeOffset.UtcNow),
                output);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            started.Stop();
            return new WorkspaceToolResult(
                new ToolActivity(Guid.NewGuid(), call.Name.Replace('_', ' '), ex.Message, false, started.Elapsed, DateTimeOffset.UtcNow),
                "Boards tool error: " + ex.Message);
        }
    }

    private async Task<string> ListNotebooksAsync(CancellationToken cancellationToken)
    {
        var items = await boards.ListNotebooksAsync(cancellationToken).ConfigureAwait(false);
        if (items.Count == 0) return "No Boards notebooks found.";
        var sb = new StringBuilder();
        sb.AppendLine($"Found {items.Count} Boards notebook(s):");
        foreach (var item in items)
            sb.AppendLine($"- {item.Title} (id: {item.Id}, sections: {item.SectionCount}, blocks: {item.BlockCount}, words: {item.WordCount}, updated: {item.UpdatedAt:u})");
        return sb.ToString().TrimEnd();
    }

    private async Task<string> ReadNotebookAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var notebook = await ResolveNotebookAsync(call, cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine($"Notebook: {notebook.Title} (id: {notebook.Id})");
        foreach (var section in notebook.Sections)
        {
            sb.AppendLine($"## Section: {section.Title} (id: {section.Id})");
            foreach (var page in section.Pages)
            {
                sb.AppendLine($"### Page: {page.Title} (id: {page.Id})");
                foreach (var block in page.Blocks)
                {
                    if (!string.IsNullOrWhiteSpace(block.PlainText))
                        sb.AppendLine($"[{block.Kind}] {block.PlainText}");
                }
            }
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<string> CreateNotebookAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var title = RequiredText(call, "title");
        var initialText = Text(call, "initial_text");
        var notebook = await boards.CreateNotebookAsync(title, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            var firstPage = notebook.Sections.FirstOrDefault()?.Pages.FirstOrDefault();
            if (firstPage is not null)
            {
                boards.AddBlock(notebook, firstPage.Id, NotesBlockKind.Paragraph, initialText);
                await boards.SaveAsync(notebook, "Added initial block via Boards tool", cancellationToken).ConfigureAwait(false);
            }
        }
        return $"Created Boards notebook '{notebook.Title}' (id: {notebook.Id}).";
    }

    private async Task<string> AddPageAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var notebook = await ResolveNotebookAsync(call, cancellationToken).ConfigureAwait(false);
        var title = RequiredText(call, "title");
        var sectionIdText = Text(call, "section_id");
        Guid sectionId;
        if (!string.IsNullOrWhiteSpace(sectionIdText) && Guid.TryParse(sectionIdText, out var parsedSection))
            sectionId = parsedSection;
        else
            sectionId = (notebook.Sections.FirstOrDefault() ?? boards.AddSection(notebook)).Id;

        var page = boards.AddPage(notebook, sectionId, title);
        var initialText = Text(call, "initial_text");
        if (!string.IsNullOrWhiteSpace(initialText))
            boards.AddBlock(notebook, page.Id, NotesBlockKind.Paragraph, initialText);
        await boards.SaveAsync(notebook, $"Added page '{page.Title}' via Boards tool", cancellationToken).ConfigureAwait(false);
        return $"Added page '{page.Title}' (id: {page.Id}) to notebook '{notebook.Title}' (id: {notebook.Id}).";
    }

    private async Task<string> AddBlockAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var notebook = await ResolveNotebookAsync(call, cancellationToken).ConfigureAwait(false);
        var text = RequiredText(call, "text");
        var pageIdText = Text(call, "page_id");
        Guid pageId;
        if (!string.IsNullOrWhiteSpace(pageIdText) && Guid.TryParse(pageIdText, out var parsedPage))
            pageId = parsedPage;
        else
        {
            var firstPage = notebook.Sections.SelectMany(s => s.Pages).FirstOrDefault()
                ?? throw new InvalidOperationException("Notebook has no pages to append to.");
            pageId = firstPage.Id;
        }
        var kind = ParseBlockKind(Text(call, "kind"));
        var block = boards.AddBlock(notebook, pageId, kind, text);
        await boards.SaveAsync(notebook, $"Added {kind} block via Boards tool", cancellationToken).ConfigureAwait(false);
        return $"Added {kind} block (id: {block.Id}) to page {pageId} in notebook '{notebook.Title}'.";
    }

    private async Task<NotesDocument> ResolveNotebookAsync(OllamaToolCall call, CancellationToken cancellationToken)
    {
        var idText = Text(call, "notebook_id");
        if (!string.IsNullOrWhiteSpace(idText))
        {
            if (!Guid.TryParse(idText, out var id))
                throw new ArgumentException($"Invalid notebook_id '{idText}'.");
            return await boards.OpenNotebookAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Boards notebook '{id}' was not found.");
        }
        var title = Text(call, "title");
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Either notebook_id or title is required.");
        var items = await boards.ListNotebooksAsync(cancellationToken).ConfigureAwait(false);
        var match = items.FirstOrDefault(item => string.Equals(item.Title, title, StringComparison.OrdinalIgnoreCase))
            ?? items.FirstOrDefault(item => item.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No Boards notebook matched '{title}'.");
        return await boards.OpenNotebookAsync(match.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Boards notebook '{match.Id}' could not be opened.");
    }

    private static NotesBlockKind ParseBlockKind(string? kind) =>
        (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "heading" => NotesBlockKind.Heading,
            "quote" => NotesBlockKind.Quote,
            "code" => NotesBlockKind.Code,
            "list" => NotesBlockKind.List,
            _ => NotesBlockKind.Paragraph
        };

    private static OllamaToolDefinition Definition(string name, string description, Dictionary<string, object> properties, params string[] required) =>
        new(name, description, properties, required);

    private static Dictionary<string, object> StringProperty(string description) =>
        new() { ["type"] = "string", ["description"] = description };

    private static string RequiredText(OllamaToolCall call, string key)
    {
        var value = Text(call, key);
        return string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{key} is required.") : value;
    }

    private static string? Text(OllamaToolCall call, string key)
    {
        if (!call.Arguments.TryGetValue(key, out var element)) return null;
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "\n... [truncated]";
}
