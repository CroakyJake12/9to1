using System.Text.Json;
using Haven.Application;
using Haven.Core;
using NineToOne.V10.Contracts;
using NineToOne.V10.Product;

namespace Haven.Desktop.Services;

// The workbook owns all edits. Only the cells actually plotted by a saved chart
// cross this boundary. Never copy an entire workbook, a formula or a linked file.
internal sealed record WorkChartImage(Guid Workbook, int Version, DataSheet Sheet, DataChartDefinition Chart)
{
    internal static WorkChartImage From(DataWorkbook book, Guid chartId)
    {
        var chart = book.Charts.Single(c => c.Id == chartId);
        var sheet = book.Sheets.Single(s => s.Id == chart.SheetId);
        var range = chart.SourceRange;
        if (book.Version <= 0 || range.RowCount > 2000 || range.ColumnCount > 100 ||
            (long)range.RowCount * range.ColumnCount > 12000) throw new InvalidDataException();
        var projection = DataChartBindingRuntime.Resolve(sheet, chart);
        var columns = projection.Series.Select(s => s.Column).Append(chart.CategoryColumn).ToHashSet();
        var cells = sheet.Cells.Where(c => columns.Contains(c.Column) && range.Contains(c.Row, c.Column))
            .Select(c => new DataCell { Row = c.Row, Column = c.Column, Value = c.Value }).ToList();
        // This is an isolated repository read, never the instance in the editor.
        chart.Metadata.Clear();
        return new(book.Id, book.Version, new DataSheet { Id = sheet.Id, Cells = cells }, chart);
    }
}

internal sealed record ChartSource(Guid Workbook, Guid Chart, string? Revision = null);
internal sealed record ChartAppearance(ChartSource Source, string Link, string Placement);
internal sealed record ChartPanel(string Status, WorkChartImage? Image = null, string? Selected = null,
    bool Multiple = false, bool Disabled = false, bool CanPaste = false, bool CanCopy = false);

// The clipboard carries a scoped identity. A link is never authority to read a chart.
// Its appearance belongs to the current document, board page or slide in the Work drawer.
internal sealed class WorkChartReferences(V10FoundationService foundation, string profile,
    Func<Guid, CancellationToken, Task<DataWorkbook?>> read, Func<CancellationToken, Task> verify)
{
    private string? _copy;
    private sealed record HostIndex(ChartAppearance[] Items);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ResourceRef Ref(V10Runtime runtime, string key) =>
        new($"work:{profile}:{key}", runtime.Owner.PrincipalId, "document");

    private static async Task<ResourceRecord?> FindAsync(V10Runtime runtime, ResourceRef reference, CancellationToken ct)
    {
        var resolved = await runtime.Resources.ResolveAsync(reference, runtime.OwnerContext, ct);
        return resolved.Availability switch
        {
            ResourceAvailability.Missing => null,
            ResourceAvailability.Available when resolved.Resource != null => resolved.Resource,
            _ => throw new UnauthorizedAccessException()
        };
    }

    private static async Task<ResourceRecord> RegisterAsync(V10Runtime runtime, ResourceRef reference,
        string title, string content, CancellationToken ct)
    {
        var ctx = runtime.OwnerContext;
        var provenance = await runtime.Provenance.RecordAsync(
            new ProvenanceInput(reference, "created", null, ctx.Principal, "Haven.Work"), ctx, ct);
        return await runtime.Resources.RegisterAsync(new RegisterResourceRequest(reference, title, "document",
            "1.0.0", "document", Classification.Private, content, provenance.Record.RecordId), ctx, ct);
    }

    private async Task<(ResourceRecord Record, WorkChartImage Image)> SourceAsync(V10Runtime runtime, ChartSource source,
        bool publish, CancellationToken ct)
    {
        var id = Ref(runtime, $"data:{source.Workbook:N}:{source.Chart:N}");
        var current = await FindAsync(runtime, id, ct);
        if (current is { Lifecycle: not "active" } || current is null && !publish)
            throw new UnauthorizedAccessException();
        var book = await read(source.Workbook, ct);
        if (book == null || book.Id != source.Workbook) throw new UnauthorizedAccessException();
        var image = WorkChartImage.From(book, source.Chart);
        var json = JsonSerializer.Serialize(image);
        if (json.Length > 512_000) throw new InvalidDataException();
        await verify(ct);
        if (current == null) current = await RegisterAsync(runtime, id, "Data chart", json, ct);
        else if (current.Content != json)
        {
            var prior = JsonSerializer.Deserialize<WorkChartImage>(current.Content!);
            if (prior == null || prior.Version >= image.Version) throw new InvalidDataException();
            await runtime.Resources.CommitAsync(id, current.Ref.Revision, new ChangeSet("Refresh saved chart", json),
                runtime.OwnerContext, ct);
            current = await FindAsync(runtime, id, ct);
        }
        if (current?.Lifecycle != "active" || current.Content != json) throw new UnauthorizedAccessException();
        return (current, image);
    }

    internal async Task<ChartPanel> RunAsync(string host, ChartSource? original, string command, string? selection,
        Func<bool> current, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            async Task CheckAsync()
            {
                await verify(ct);
                ct.ThrowIfCancellationRequested();
                if (!current()) throw new OperationCanceledException();
            }
            await CheckAsync();
            var runtime = await foundation.GetRuntimeAsync(ct);
            var ctx = runtime.OwnerContext;
            if (original != null)
            {
                var sourceRef = Ref(runtime, $"data:{original.Workbook:N}:{original.Chart:N}");
                var existing = await FindAsync(runtime, sourceRef, ct);
                var disabled = existing?.Lifecycle == "archived";
                if (command is "disable" or "enable")
                {
                    if (existing == null || existing.Lifecycle != (command == "disable" ? "active" : "archived"))
                        throw new InvalidOperationException();
                    await CheckAsync();
                    await runtime.Resources.SetLifecycleAsync(sourceRef, disabled ? "active" : "archived",
                        existing.Ref.Revision, ctx, ct);
                    disabled = !disabled;
                    _copy = null;
                }
                if (disabled) return new("Links to this chart are off.", Disabled: true);
                if (command == "copy")
                {
                    var (record, image) = await SourceAsync(runtime, original, true, ct);
                    await CheckAsync();
                    var payload = await runtime.ClipboardPayloads.CopyAsync(new ClipboardCopyRequest(
                        Guid.NewGuid().ToString("N"), "data", JsonSerializer.Serialize(original with { Revision = record.Ref.Revision }), "Data chart reference",
                        ReferenceMetadata: [record.Ref], SourcesToFetch: [record.Ref]), ctx, ct);
                    if (payload.BlockedSources.Count > 0) throw new UnauthorizedAccessException();
                    _copy = payload.CopyId;
                    return new("Copied. Use Document links and review in Write, Boards or Present.", image, CanCopy: true);
                }
                return new(existing == null ? "Copy the saved chart for another Work document." : "Links are enabled.",
                    CanCopy: existing != null);
            }

            var target = Ref(runtime, "charts:" + host);
            var recordHost = await FindAsync(runtime, target, ct);
            if (recordHost != null && recordHost.Lifecycle != "active") throw new UnauthorizedAccessException();
            var items = recordHost == null ? new List<ChartAppearance>() :
                JsonSerializer.Deserialize<HostIndex>(recordHost.Content!)!.Items.ToList();
            var index = items.FindIndex(i => i.Placement == selection);
            if (index < 0 && command is "next" or "duplicate" or "remove") throw new InvalidOperationException();
            if (index < 0) index = 0;
            if (command == "next") index = (index + 1) % items.Count;
            if (command is "live" or "pinned" or "duplicate" or "remove")
            {
                await CheckAsync();
                if (recordHost == null)
                    recordHost = await RegisterAsync(runtime, target, "Document chart links",
                        JsonSerializer.Serialize(new HostIndex([])), ct);
                string? created = null;
                string? removed = null;
                if (command == "remove")
                {
                    removed = items[index].Placement;
                    items.RemoveAt(index);
                    index = 0;
                }
                else
                {
                    if (items.Count >= 32) throw new InvalidOperationException();
                    var pid = "work-" + Guid.NewGuid().ToString("N");
                    if (command == "duplicate")
                    {
                        var item = items[index];
                        await SourceAsync(runtime, item.Source, false, ct);
                        await CheckAsync();
                        await runtime.ReferencePlacements.DuplicateAsync(item.Placement, pid, pid, ctx, ct);
                        items.Add(item with { Placement = pid });
                    }
                    else
                    {
                        if (_copy == null) throw new InvalidOperationException();
                        var payload = await runtime.ClipboardPayloads.PasteAsync(_copy, target.ResourceId, "work-editor", ctx, ct);
                        var key = JsonSerializer.Deserialize<ChartSource>(payload.Content) ?? throw new InvalidDataException();
                        var (source, _) = await SourceAsync(runtime, key, false, ct);
                        if (payload.ReferenceMetadata.Single().WithoutRevision().IdentityKey != source.Ref.WithoutRevision().IdentityKey)
                            throw new UnauthorizedAccessException();
                        if (command == "pinned" && key.Revision != source.Ref.Revision)
                            return new("The chart changed. Copy the saved chart again before pinning.", CanPaste: true);
                        await CheckAsync();
                        var pin = command == "pinned" ? source.Ref.Revision : null;
                        var link = await runtime.LiveReferences.CreateAsync(new LiveReferenceRequest(target,
                            source.Ref, pin == null ? "follow-latest" : "snapshot", pin, Anchor: pid), ctx, ct);
                        await runtime.ReferencePlacements.CreateAsync(new ReferencePlacementRequest(pid, target,
                            pid, source.Ref, "chart", command, pin, CachedContent: source.Content, CachedRevision: source.Ref.Revision,
                            LastSuccessfulUpdate: DateTimeOffset.UtcNow, SourceApp: "Data"), ctx, ct);
                        items.Add(new(key, link.LinkId, pid));
                    }
                    created = pid;
                    index = items.Count - 1;
                }
                // Only the revision-checked host commit makes a new placement visible.
                try
                {
                    await CheckAsync();
                    await runtime.Resources.CommitAsync(target, recordHost.Ref.Revision, new ChangeSet("Edit chart links",
                        JsonSerializer.Serialize(new HostIndex(items.ToArray()))), ctx, ct);
                }
                catch
                {
                    // A failed acknowledgement does not prove the host commit failed.
                    var now = await FindAsync(runtime, target, CancellationToken.None);
                    if (created != null && now?.Ref.Revision == recordHost.Ref.Revision)
                        await runtime.ReferencePlacements.RemoveAppearanceAsync(created, ctx, CancellationToken.None);
                    throw;
                }
                if (removed != null)
                    await runtime.ReferencePlacements.RemoveAppearanceAsync(removed, ctx, CancellationToken.None);
            }

            if (items.Count == 0)
                return new(_copy == null ? "Copy a saved chart from Data’s Document links and review." :
                    "Live follows saved changes. Pinned keeps this revision.", CanPaste: _copy != null);
            var selected = items[index];
            var (saved, _) = await SourceAsync(runtime, selected.Source, false, ct);
            var placement = await runtime.ReferencePlacements.InspectAsync(selected.Placement, ctx, ct);
            if (placement.Host.IdentityKey != target.IdentityKey ||
                placement.Source.IdentityKey != saved.Ref.WithoutRevision().IdentityKey) throw new UnauthorizedAccessException();
            var live = await runtime.LiveReferences.ResolveAsync(selected.Link, ctx, ct);
            var view = await runtime.ReferencePlacements.ResolveAsync(selected.Placement, ctx, ct);
            if (!view.Available || !view.ContentVisible || !live.Available || view.Content == null ||
                live.Content != view.Content || live.Revision != view.Revision)
                throw new UnauthorizedAccessException();
            var result = JsonSerializer.Deserialize<WorkChartImage>(view.Content) ?? throw new InvalidDataException();
            if (result.Workbook != selected.Source.Workbook || result.Chart.Id != selected.Source.Chart)
                throw new UnauthorizedAccessException();
            await CheckAsync();
            var mode = live.SnapshotBound ? "Pinned" : "Live";
            return new($"{mode} · Data revision {result.Version}", result, selected.Placement, items.Count > 1,
                CanPaste: _copy != null);
        }
        finally { _gate.Release(); }
    }
}
