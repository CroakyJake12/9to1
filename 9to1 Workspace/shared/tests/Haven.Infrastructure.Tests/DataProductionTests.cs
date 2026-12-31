using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Haven.Application;
using Haven.Core;
using Haven.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Haven.Infrastructure.Tests;

public sealed class DataProductionTests : IDisposable
{
    private readonly DataTestPaths _paths = new();

    [Fact]
    public void Infrastructure_registers_data_repository_format_and_query_services()
    {
        var services = new ServiceCollection();
        services.AddHavenInfrastructure();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<DataWorkbookRepository>(provider.GetRequiredService<IDataWorkbookRepository>());
        Assert.IsType<DataXlsxFormatService>(provider.GetRequiredService<IDataWorkbookFormatService>());
        Assert.IsType<DataWorkbookQueryService>(provider.GetRequiredService<IDataWorkbookQueryService>());
    }

    [Fact]
    public async Task Repository_round_trip_preserves_sparse_cells_queries_schema_and_metadata()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Results data");
        workbook.Sheets[0].Name = "People";
        workbook.Sheets[0].SetCell(0, 0, "Name");
        workbook.Sheets[0].SetCell(0, 1, "Score");
        workbook.Sheets[0].SetCell(1, 0, "Ada");
        workbook.Sheets[0].SetCell(1, 1, "42", kind: DataCellKind.Number);
        workbook.Sheets[0].SetCell(7, 4, "84", "=B2*2", DataCellKind.Formula);
        workbook.Queries[0].Name = "Top scores";
        workbook.Queries[0].Visual.Source = "People";
        workbook.Queries[0].Visual.Columns = "A, B";
        workbook.Queries[0].Visual.Filter = "B >= 40";
        workbook.Queries[0].Visual.OrderBy = "B DESC";
        workbook.Queries[0].Visual.Limit = 25;
        workbook.Queries[0].Sql = workbook.Queries[0].Visual.BuildSql();
        workbook.Schema.Tables.Add(new DataSchemaTable
        {
            Name = "People",
            Columns = [new DataSchemaColumn { Name = "Name", DataType = "TEXT" }, new DataSchemaColumn { Name = "Score", DataType = "NUMBER" }]
        });
        workbook.Metadata["havenBinding"] = "results-day";

        var saved = await repository.SaveAsync(workbook, "Initial workbook", CancellationToken.None);
        var loaded = await repository.LoadAsync(workbook.Id, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.Equal(1, saved.Version);
        Assert.Equal("Results data", loaded!.Title);
        Assert.Equal("Ada", loaded.Sheets[0].GetCell(1, 0)?.Value);
        Assert.Equal(DataCellKind.Number, loaded.Sheets[0].GetCell(1, 1)?.Kind);
        Assert.Equal("=B2*2", loaded.Sheets[0].GetCell(7, 4)?.Formula);
        Assert.Equal("Top scores", loaded.Queries[0].Name);
        Assert.Equal(25, loaded.Queries[0].Visual.Limit);
        Assert.Equal("results-day", loaded.Metadata["havenBinding"]);
        Assert.Equal(2, loaded.Schema.Tables[0].Columns.Count);
        Assert.True(File.Exists(saved.CurrentPath));
    }

    [Fact]
    public async Task Cancellation_or_refusal_before_first_publication_preserves_the_draft_and_empty_store()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Draft");
        workbook.Sheets.Single().SetCell(0, 0, "Keep");
        var original = JsonSerializer.Serialize(workbook);
        using var cancelled = new CancellationTokenSource();
        var cancel = new PublicationCheck(() => { cancelled.Cancel(); return true; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            repository.SaveAsync(workbook, "Cancelled first save", cancel, cancelled.Token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            repository.SaveAsync(workbook, "Refused first save", new PublicationCheck(() => false), default));
        Assert.Equal(original, JsonSerializer.Serialize(workbook));
        Assert.Null(await repository.LoadAsync(workbook.Id, default));
        Assert.True((await repository.ReadStoreEvidenceAsync(default))!.IsEmpty);
        Assert.Empty(Directory.EnumerateFiles(_paths.DataDirectory, "*.tmp", SearchOption.AllDirectories));
        var saved = await repository.SaveAsync(workbook, "Save", default);
        Assert.Equal(1, saved.Version);
        Assert.Equal("Keep", (await repository.LoadAsync(workbook.Id, default))!.Sheets.Single().GetCell(0, 0)?.Value);
    }

    [Fact]
    public async Task Recovery_refuses_publication_if_its_source_changes_during_save()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("First");
        await repository.SaveAsync(workbook, "First", default);
        workbook.Title = "Second";
        var saved = await repository.SaveAsync(workbook, "Second", default);
        File.Delete(saved.CurrentPath);
        var recovered = Assert.IsType<DataWorkbook>(await repository.LoadAsync(workbook.Id, default));
        Assert.True(recovered.Recovery.RecoveredFromBackup);
        recovered.Title = "My draft";
        var draft = JsonSerializer.Serialize(recovered);
        var other = (await File.ReadAllTextAsync(saved.BackupPath)).Replace("First", "Other edit", StringComparison.Ordinal);
        var admission = new PublicationCheck(() => { File.WriteAllText(saved.BackupPath, other); return true; });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            repository.SaveAsync(recovered, "Recover", admission, default));
        Assert.Equal(draft, JsonSerializer.Serialize(recovered));
        Assert.False(File.Exists(saved.CurrentPath));
        Assert.Equal(other, await File.ReadAllTextAsync(saved.BackupPath));
        Assert.Equal("Other edit", (await repository.LoadAsync(workbook.Id, default))!.Title);
    }

    private sealed class PublicationCheck(Func<bool> publish) : IDataWorkbookCommitAdmission
    {
        public ValueTask<bool> CheckAsync(DataWorkbookCommitContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(context.Phase != DataWorkbookCommitPhase.Publication || publish());
    }

    [Fact]
    public async Task Repository_recovers_previous_valid_workbook_and_preserves_backup_when_recommitted()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Version one");
        workbook.Sheets[0].SetCell(0, 0, "one");
        _ = await repository.SaveAsync(workbook, "First", CancellationToken.None);
        workbook.Title = "Version two";
        workbook.Sheets[0].SetCell(0, 0, "two");
        var second = await repository.SaveAsync(workbook, "Second", CancellationToken.None);
        var backupBefore = await File.ReadAllTextAsync(second.BackupPath, CancellationToken.None);

        await File.WriteAllTextAsync(second.CurrentPath, "{ unreadable json", CancellationToken.None);
        var recovered = await repository.LoadAsync(workbook.Id, CancellationToken.None);

        Assert.NotNull(recovered);
        Assert.True(recovered!.Recovery.RecoveredFromBackup);
        Assert.Equal("Version one", recovered.Title);
        Assert.Equal("one", recovered.Sheets[0].GetCell(0, 0)?.Value);

        recovered.Title = "Recovered edit";
        var saved = await repository.SaveAsync(recovered, "Recovery confirmed", CancellationToken.None);
        Assert.Equal(backupBefore, await File.ReadAllTextAsync(saved.BackupPath, CancellationToken.None));
        Assert.Contains(Directory.EnumerateFiles(Path.GetDirectoryName(saved.CurrentPath)!, "unreadable-current-*.json"), File.Exists);
        var reopened = await repository.LoadAsync(workbook.Id, CancellationToken.None);
        Assert.NotNull(reopened);
        Assert.Equal("Recovered edit", reopened!.Title);
        Assert.False(reopened.Recovery.RecoveredFromBackup);
    }

    [Fact]
    public async Task Xlsx_export_writes_real_package_and_import_round_trips_values_and_formulas()
    {
        var workbook = DataWorkbook.Create("Export workbook");
        workbook.Sheets[0].Name = "Results & Notes";
        workbook.Sheets[0].SetCell(0, 0, "Student");
        workbook.Sheets[0].SetCell(0, 1, "Score");
        workbook.Sheets[0].SetCell(1, 0, "Ada & Bob");
        workbook.Sheets[0].SetCell(1, 1, "42.5", kind: DataCellKind.Number);
        workbook.Sheets[0].SetCell(1, 2, "85", "=B2*2", DataCellKind.Formula);
        var service = new DataXlsxFormatService();
        var destination = Path.Combine(_paths.DataDirectory, "workbook.xlsx");

        var exported = await service.ExportAsync(workbook, destination, CancellationToken.None);

        Assert.Equal(destination, exported, ignoreCase: true);
        await using (var file = File.OpenRead(exported))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false))
        {
            foreach (var part in new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/worksheets/sheet1.xml" })
                Assert.NotNull(archive.GetEntry(part));
            foreach (var entry in archive.Entries.Where(entry => entry.FullName.EndsWith(".xml", StringComparison.Ordinal) || entry.FullName.EndsWith(".rels", StringComparison.Ordinal)))
            {
                using var stream = entry.Open();
                _ = XDocument.Load(stream);
            }
        }

        var imported = await service.ImportAsync(exported, CancellationToken.None);
        Assert.Equal("Results & Notes", imported.Sheets[0].Name);
        Assert.Equal("Results & Notes", imported.Queries[0].Visual.Source);
        Assert.Equal("SELECT * FROM \"Results & Notes\";", imported.Queries[0].Sql);
        Assert.Equal("Ada & Bob", imported.Sheets[0].GetCell(1, 0)?.Value);
        Assert.Equal("42.5", imported.Sheets[0].GetCell(1, 1)?.Value);
        Assert.Equal("=B2*2", imported.Sheets[0].GetCell(1, 2)?.Formula);
        Assert.Contains("Formatting, charts, drawings, macros and external links are not imported", imported.Metadata["compatibilityNote"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A1", true, 0, 0)]
    [InlineData("XFD1048576", true, 1048575, 16383)]
    [InlineData("XFE1", false, 0, 0)]
    [InlineData("A1048577", false, 0, 0)]
    [InlineData("A+1", false, 0, 0)]
    [InlineData("A01", false, 0, 0)]
    [InlineData("Å1", false, 0, 0)]
    [InlineData("ZZZZZZZZZZ1", false, 0, 0)]
    public void Xlsx_cell_references_are_bounded_and_ascii(string reference, bool valid, int row, int column)
    {
        Assert.Equal(valid, DataXlsxFormatService.TryParseCellReference(reference, out var actualRow, out var actualColumn));
        Assert.Equal(row, actualRow);
        Assert.Equal(column, actualColumn);
    }

    [Fact]
    public async Task Xlsx_import_retains_explicit_text_and_formula_cache_through_native_save_and_reopen()
    {
        var service = new DataXlsxFormatService();
        var source = DataWorkbook.Create("Typed");
        source.Sheets[0].SetCell(0, 0, "00123", kind: DataCellKind.Text);
        source.Sheets[0].SetCell(0, 1, "hello", "=A1", DataCellKind.Formula);
        var path = Path.Combine(_paths.DataDirectory, "typed.xlsx");
        await service.ExportAsync(source, path, CancellationToken.None);
        RewritePart(path, "xl/worksheets/sheet1.xml", xml =>
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var cell = xml.Descendants(ns + "c").First();
            cell.SetAttributeValue("t", "str");
            cell.Elements().Remove();
            cell.Add(new XElement(ns + "v", "00123"));
        });
        var imported = await service.ImportAsync(path, CancellationToken.None);
        Assert.Equal(DataCellKind.Text, imported.Sheets[0].GetCell(0, 0)!.Kind);
        Assert.Equal("00123", imported.Sheets[0].GetCell(0, 0)!.Value);
        Assert.Equal("hello", imported.Sheets[0].GetCell(0, 1)!.Metadata["xlsxCachedValue"]);
        var repository = new DataWorkbookRepository(_paths);
        await repository.SaveAsync(imported, "Import", CancellationToken.None);
        var reopened = await new DataWorkbookRepository(_paths).LoadAsync(imported.Id, CancellationToken.None);
        Assert.Equal("00123", reopened!.Sheets[0].GetCell(0, 0)!.Value);
        Assert.Equal(DataCellKind.Text, reopened.Sheets[0].GetCell(0, 0)!.Kind);
        Assert.Equal("=A1", reopened.Sheets[0].GetCell(0, 1)!.Formula);
    }

    [Theory]
    [InlineData("missing-sheet")]
    [InlineData("invalid-reference")]
    [InlineData("duplicate-reference")]
    [InlineData("invalid-shared-string")]
    public async Task Xlsx_import_rejects_partial_or_ambiguous_data(string fault)
    {
        var service = new DataXlsxFormatService();
        var source = DataWorkbook.Create("Malformed");
        source.Sheets[0].SetCell(0, 0, "original", kind: DataCellKind.Text);
        var path = Path.Combine(_paths.DataDirectory, "malformed.xlsx");
        await service.ExportAsync(source, path, CancellationToken.None);
        if (fault == "missing-sheet")
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
            archive.GetEntry("xl/worksheets/sheet1.xml")!.Delete();
        }
        else
        {
            RewritePart(path, "xl/worksheets/sheet1.xml", xml =>
            {
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var cell = xml.Descendants(ns + "c").Single();
                if (fault == "invalid-reference") cell.SetAttributeValue("r", "XFE1");
                else if (fault == "duplicate-reference") cell.AddAfterSelf(new XElement(cell));
                else
                {
                    cell.SetAttributeValue("t", "s");
                    cell.Elements().Remove();
                    cell.Add(new XElement(ns + "v", "99"));
                }
            });
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportAsync(path, CancellationToken.None));
        Assert.Empty(await new DataWorkbookRepository(_paths).ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Repository_read_refuses_oversized_current_without_overwriting_or_hiding_it()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Oversized");
        var saved = await repository.SaveAsync(workbook, "First", CancellationToken.None);
        using (var file = File.OpenWrite(saved.CurrentPath)) file.SetLength(64L * 1024 * 1024 + 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => repository.LoadAsync(workbook.Id, CancellationToken.None));
        Assert.Equal(64L * 1024 * 1024 + 1, new FileInfo(saved.CurrentPath).Length);
    }

    [Fact]
    public async Task Repository_edit_after_reopen_preserves_revision_and_rejects_stale_edits()
    {
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Editable");
        workbook.Sheets[0].SetCell(0, 0, "00123", kind: DataCellKind.Text);
        await repository.SaveAsync(workbook, "Create", CancellationToken.None);
        var active = (await repository.LoadAsync(workbook.Id, CancellationToken.None))!;
        var stale = (await repository.LoadAsync(workbook.Id, CancellationToken.None))!;
        active.Sheets[0].SetCell(0, 1, "7", kind: DataCellKind.Number);
        active.Sheets[0].SetCell(0, 2, "14", "=B1*2", DataCellKind.Formula);
        var saved = await repository.SaveAsync(active, "Edit", CancellationToken.None);
        stale.Sheets[0].SetCell(0, 0, "changed", kind: DataCellKind.Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveAsync(stale, "Stale edit", CancellationToken.None));
        var reopened = (await new DataWorkbookRepository(_paths).LoadAsync(workbook.Id, CancellationToken.None))!;
        Assert.Equal(2, saved.Version);
        Assert.Equal(active.RevisionId, reopened.RevisionId);
        Assert.Equal("00123", reopened.Sheets[0].GetCell(0, 0)!.Value);
        Assert.Equal("7", reopened.Sheets[0].GetCell(0, 1)!.Value);
        Assert.Equal("=B1*2", reopened.Sheets[0].GetCell(0, 2)!.Formula);
    }

    [Fact]
    public async Task Repository_read_refuses_linked_workbook_current()
    {
        if (!OperatingSystem.IsLinux()) return; // Link creation privilege differs on other hosts.
        var repository = new DataWorkbookRepository(_paths);
        var workbook = DataWorkbook.Create("Linked");
        var saved = await repository.SaveAsync(workbook, "Create", CancellationToken.None);
        var outside = Path.Combine(_paths.DataDirectory, "outside.json");
        File.Move(saved.CurrentPath, outside);
        File.CreateSymbolicLink(saved.CurrentPath, outside);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.LoadAsync(workbook.Id, CancellationToken.None));
        Assert.True(File.Exists(outside));
        Assert.NotNull(new FileInfo(saved.CurrentPath).LinkTarget);
    }

    private static void RewritePart(string path, string part, Action<XDocument> edit)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = archive.GetEntry(part)!;
        XDocument xml;
        using (var stream = entry.Open()) xml = XDocument.Load(stream);
        edit(xml);
        entry.Delete();
        using var output = archive.CreateEntry(part).Open();
        xml.Save(output);
    }

    [Fact]
    public void Sql_safety_is_conservative_for_mutation_multiple_statements_and_with()
    {
        Assert.True(DataSqlSafety.Analyze("-- comment\nSELECT * FROM \"Sheet 1\";").IsReadOnly);
        Assert.Equal(DataSqlRisk.Destructive, DataSqlSafety.Analyze("DROP TABLE users").Risk);
        Assert.Equal(DataSqlRisk.Destructive, DataSqlSafety.Analyze("DELETE FROM users").Risk);
        Assert.Equal(DataSqlRisk.Mutating, DataSqlSafety.Analyze("UPDATE users SET name='x'").Risk);
        Assert.Equal(DataSqlRisk.MultipleStatements, DataSqlSafety.Analyze("SELECT 1; SELECT 2;").Risk);
        Assert.Equal(DataSqlRisk.Unknown, DataSqlSafety.Analyze("WITH x AS (SELECT 1) SELECT * FROM x").Risk);
    }

    [Fact]
    public async Task Query_service_runs_real_read_only_select_over_workbook_and_refuses_delete()
    {
        var workbook = DataWorkbook.Create("Query workbook");
        workbook.Sheets[0].Name = "People";
        workbook.Sheets[0].SetCell(0, 0, "Ada");
        workbook.Sheets[0].SetCell(0, 1, "42", kind: DataCellKind.Number);
        workbook.Sheets[0].SetCell(1, 0, "Bob");
        workbook.Sheets[0].SetCell(1, 1, "7", kind: DataCellKind.Number);
        var service = new DataWorkbookQueryService();

        var result = await service.ExecuteReadOnlyAsync(workbook, "SELECT A, B FROM \"People\" WHERE B > 10 ORDER BY _row", 20, CancellationToken.None);

        Assert.Equal(["A", "B"], result.Columns);
        var row = Assert.Single(result.Rows);
        Assert.Equal(["Ada", "42"], row);
        Assert.False(result.Truncated);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteReadOnlyAsync(workbook, "DELETE FROM \"People\"", 20, CancellationToken.None));
    }

    [Fact]
    public async Task Named_table_queries_follow_field_ids_and_saved_record_rows_after_sorting()
    {
        var workbook = DataWorkbook.Create("Orders");
        var sheet = workbook.Sheets.Single();
        sheet.SetCell(0, 1, "Outside");
        sheet.SetCell(2, 1, "Old header");
        sheet.SetCell(2, 2, "Old quantity");
        sheet.SetCell(3, 1, "00041", kind: DataCellKind.Text);
        sheet.SetCell(3, 2, "19");
        sheet.SetCell(4, 1, "00042", kind: DataCellKind.Text);
        sheet.SetCell(4, 2, "7");
        sheet.SetCell(5, 1, "Outside");
        var table = new DataTableDefinition
        {
            Name = "Open \"orders\"", SheetId = sheet.Id, HasHeaders = true,
            Range = new() { StartRow = 2, EndRow = 4, StartColumn = 1, EndColumn = 2 }
        };
        DataTableIdentity.Initialize(workbook, table);
        workbook.Tables.Add(table);
        var firstRecord = table.Records[0].RecordID;
        var code = table.Fields[0].FieldID;
        var units = table.Fields[1].FieldID;
        var designed = DataTableDesign.SetSchema(workbook, table.Id, workbook.Version, workbook.RevisionId, null,
            [new(units, "Units", DataFieldType.Integer, false), new(code, "Code", DataFieldType.Text, false)],
            [new(Guid.NewGuid(), "Order number", DataKeyKind.Primary, [code])]);
        Assert.True(designed.Success);
        workbook = designed.Workbook!;
        sheet = workbook.Sheets.Single();
        table = workbook.Tables.Single();
        var descriptor = Assert.Single(DataTableQueryProjection.Describe(workbook));
        Assert.Equal(table.Id, descriptor.TableId);
        Assert.Equal([code, units], descriptor.Columns.Select(column => column.FieldId!.Value));
        Assert.Equal(["Code", "Units"], descriptor.Columns.Select(column => column.Name));
        Assert.NotNull(DataSpreadsheetOperations.TableCreationError(workbook, sheet.Id, new() { EndRow = 2, EndColumn = 1 }));
        Assert.NotNull(DataSpreadsheetOperations.TableRemovalError(workbook, sheet.Id, table));
        Assert.Null(DataSpreadsheetOperations.TableCreationError(workbook, sheet.Id, new() { EndRow = 1, EndColumn = 1 }));

        var original = JsonSerializer.Serialize(workbook);
        Assert.Throws<InvalidOperationException>(() => DataSpreadsheetOperations.SortRange(sheet,
            new DataCellRange { StartRow = 2, EndRow = 4, StartColumn = 2, EndColumn = 2 }, 2));
        Assert.Throws<InvalidOperationException>(() => DataRecordEdits.UpdateRecord(workbook, table.Id, firstRecord,
            new Dictionary<Guid, DataScalarRecordValue>
            {
                [units] = new(DataCellKind.Number, JsonSerializer.SerializeToElement(88)),
                [code] = new(DataCellKind.Text, JsonSerializer.SerializeToElement("00042"))
            }));
        Assert.Equal(original, JsonSerializer.Serialize(workbook));

        DataSpreadsheetOperations.SortRange(sheet, table.Range, 2);
        Assert.Equal(4, table.Records.Single(row => row.RecordID == firstRecord).SheetRow);
        var query = workbook.Queries.Single();
        query.Visual = new() { Source = descriptor.Name, Columns = "_row, Code, Units", OrderBy = "_row" };
        query.Sql = query.Visual.BuildSql();
        var repository = new DataWorkbookRepository(_paths);
        await repository.SaveAsync(workbook, "Save sorted records", default);
        var reopened = Assert.IsType<DataWorkbook>(await new DataWorkbookRepository(_paths).LoadAsync(workbook.Id, default));
        var before = JsonSerializer.Serialize(reopened);
        var service = new DataWorkbookQueryService();
        var result = await service.ExecuteReadOnlyAsync(reopened, reopened.Queries.Single().Sql, 10, default);
        Assert.Equal(["4", "00042", "7"], result.Rows[0]);
        Assert.Equal(["5", "00041", "19"], result.Rows[1]);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("00041", DataTableIdentity.ReadCell(reopened, table.Id, firstRecord, code)?.Value);
        Assert.Equal(before, JsonSerializer.Serialize(reopened));
        DataRecordEdits.UpdateRecord(reopened, table.Id, firstRecord, new Dictionary<Guid, DataScalarRecordValue>
            { [units] = new(DataCellKind.Number, JsonSerializer.SerializeToElement(27)) });
        var refreshed = await service.ExecuteReadOnlyAsync(reopened, query.Sql, 10, default);
        Assert.Equal("27", refreshed.Rows[1][2]);
        Assert.Equal("19", result.Rows[1][2]);
    }

    [Fact]
    public void Sparse_sort_preserves_stable_ties_blank_record_ids_and_cells_outside_the_body()
    {
        var workbook = DataWorkbook.Create();
        var sheet = workbook.Sheets.Single();
        sheet.SetCell(2, 2, "Key");
        sheet.SetCell(3, 2, "2");
        sheet.SetCell(4, 3, "Blank key");
        sheet.SetCell(5, 2, "2");
        sheet.SetCell(7, 2, "1");
        sheet.SetCell(7, 3, "1", "=C8");
        sheet.GetCell(7, 3)!.Metadata["note"] = "Keep";
        sheet.SetCell(7, 4, "Outside");
        var table = new DataTableDefinition
        {
            SheetId = sheet.Id, Range = new() { StartRow = 2, EndRow = 7, StartColumn = 2, EndColumn = 3 }
        };
        DataTableIdentity.Initialize(workbook, table);
        workbook.Tables.Add(table);
        var id = table.Records.Select(record => record.RecordID).ToArray();
        DataSpreadsheetOperations.SortRange(sheet, table.Range, 2, descending: true);
        Assert.Equal([id[0], id[2], id[4], id[1], id[3]], table.Records.Select(record => record.RecordID));
        Assert.Equal("Blank key", sheet.GetCell(6, 3)?.Value);
        Assert.Equal("=C8", sheet.GetCell(5, 3)?.Formula);
        var body = table.Range.Clone();
        body.StartRow++;
        DataSpreadsheetOperations.SortRange(sheet, body, 2, hasHeader: false);
        Assert.Equal([id[1], id[3], id[4], id[0], id[2]], table.Records.Select(record => record.RecordID));
        Assert.Equal("Key", sheet.GetCell(2, 2)?.Value);
        Assert.Equal("Blank key", sheet.GetCell(3, 3)?.Value);
        Assert.Null(sheet.GetCell(4, 3));
        Assert.Equal("Keep", sheet.GetCell(5, 3)?.Metadata["note"]);
        Assert.Equal("Outside", sheet.GetCell(7, 4)?.Value);

        var sparse = DataSheet.Create(0);
        sparse.SetCell(0, 0, "2");
        sparse.SetCell(10, 255, "No key");
        sparse.SetCell(49_999, 0, "1");
        DataSpreadsheetOperations.SortRange(sparse, new() { EndRow = 49_999, EndColumn = 255 }, 0, hasHeader: false);
        Assert.Equal("No key", sparse.GetCell(9, 255)?.Value);
        Assert.Equal("1", sparse.GetCell(49_998, 0)?.Value);
        Assert.Equal("2", sparse.GetCell(49_999, 0)?.Value);
        Assert.Equal(3, sparse.Cells.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_edits_rebind_filters_sort_and_sql_to_the_same_field(bool useRecordIds)
    {
        var workbook = DataWorkbook.Create();
        var sheet = workbook.Sheets.Single();
        sheet.SetCell(0, 1, "Code");
        sheet.SetCell(0, 2, "Value");
        sheet.SetCell(1, 1, "Pending");
        sheet.SetCell(1, 2, "10");
        sheet.SetCell(2, 1, "Complete");
        sheet.SetCell(2, 2, "2");
        var table = new DataTableDefinition
        {
            SheetId = sheet.Id, Name = "Items", Range = new() { StartColumn = 1, EndRow = 2, EndColumn = 2 },
            SortColumn = 2, Filters = [new() { Column = 2, Operator = DataFilterOperator.GreaterThan, Value = "5" }]
        };
        if (useRecordIds) DataTableIdentity.Initialize(workbook, table);
        workbook.Tables.Add(table);
        DataSpreadsheetOperations.InsertColumns(sheet, 2);
        Assert.Equal(3, table.SortColumn);
        Assert.Equal(3, Assert.Single(table.Filters).Column);
        DataSpreadsheetOperations.DeleteColumns(sheet, 0);
        Assert.Equal(2, table.SortColumn);
        Assert.Equal(2, Assert.Single(table.Filters).Column);
        Assert.Equal([1], DataSpreadsheetOperations.FilterRows(sheet, table.Range, table.Filters));
        var result = await new DataWorkbookQueryService().ExecuteReadOnlyAsync(workbook,
            "SELECT Code FROM Items WHERE Value > 5", 20, default);
        Assert.Equal("Pending", Assert.Single(Assert.Single(result.Rows)));
        DataSpreadsheetOperations.DeleteColumns(sheet, 2);
        Assert.Empty(table.Filters);
        Assert.Null(table.SortColumn);
        Assert.Equal("Pending", sheet.GetCell(1, 0)?.Value);
        Assert.Equal("Complete", sheet.GetCell(2, 0)?.Value);
    }

    [Fact]
    public async Task Query_aliases_are_explicit_and_sparse_ranges_keep_blank_rows_without_copying_previous_values()
    {
        var workbook = DataWorkbook.Create("Entries");
        var sheet = workbook.Sheets.Single();
        sheet.Name = "Entries";
        sheet.SetCell(0, 0, "Label");
        sheet.SetCell(0, 1, "Label");
        sheet.SetCell(0, 3, "_row");
        sheet.SetCell(1, 0, "001", kind: DataCellKind.Text);
        sheet.SetCell(1, 1, "9007199254740993", kind: DataCellKind.Number);
        sheet.SetCell(1, 2, "True", kind: DataCellKind.Boolean);
        sheet.SetCell(2, 3, "end");
        var table = new DataTableDefinition
        {
            SheetId = sheet.Id, Name = sheet.Name, Range = new() { EndRow = 3, EndColumn = 3 }
        };
        workbook.Tables.Add(table);
        workbook.Schema.Tables.Add(new() { Name = "External" });
        var description = Assert.Single(DataTableQueryProjection.Describe(workbook));
        Assert.Equal("Entries_2", description.Name);
        Assert.Equal(["Label", "Label_2", "C", "_row_2"], description.Columns.Select(column => column.Name));
        sheet.SetCell(0, 2, "Label_2");
        var renamed = Assert.Single(DataTableQueryProjection.Describe(workbook));
        Assert.Equal(["Label", "Label_3", "Label_2", "_row_2"], renamed.Columns.Select(column => column.Name));
        Assert.Null(DataSpreadsheetOperations.TableRemovalError(workbook, sheet.Id, table));
        Assert.NotNull(DataSpreadsheetOperations.TableRemovalError(workbook, Guid.NewGuid(), table));
        var service = new DataWorkbookQueryService();
        const string sql = "SELECT * FROM Entries_2 ORDER BY _row";
        var result = await service.ExecuteReadOnlyAsync(workbook, sql, 3, default);
        Assert.Equal(["2", "001", "9007199254740993", "1", ""], result.Rows[0]);
        Assert.Equal(["3", "", "", "", "end"], result.Rows[1]);
        Assert.Equal(["4", "", "", "", ""], result.Rows[2]);
        Assert.False(result.Truncated);
        var limited = await service.ExecuteReadOnlyAsync(workbook, sql, 2, default);
        Assert.True(limited.Truncated);
        Assert.Equal(2, limited.Rows.Count);
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            service.ExecuteReadOnlyAsync(workbook, "SELECT * FROM External", 3, default));
    }

    [Fact]
    public async Task Query_refuses_partial_sources_and_cancelled_previews_without_normalizing_the_workbook()
    {
        var workbook = DataWorkbook.Create();
        workbook.Title = "  Keep this spelling  ";
        var service = new DataWorkbookQueryService();
        foreach (var (row, column) in new[] { (100_000, 0), (0, 256) })
        {
            workbook.Sheets[0].SetCell(row, column, "outside");
            var original = JsonSerializer.Serialize(workbook);
            await Assert.ThrowsAsync<InvalidDataException>(() => service.ExecuteReadOnlyAsync(workbook, "SELECT 1", 20, default));
            Assert.Equal(original, JsonSerializer.Serialize(workbook));
            workbook.Sheets[0].SetCell(row, column, "");
        }
        var before = JsonSerializer.Serialize(workbook);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExecuteReadOnlyAsync(workbook, "SELECT 1", 20, cancelled.Token));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            service.ExecuteReadOnlyAsync(workbook, "SELECT * FROM missing", 20, default));
        Assert.Equal(before, JsonSerializer.Serialize(workbook));
    }

    [Fact]
    public async Task Read_only_preview_distinguishes_quoted_content_and_actual_statement_boundaries()
    {
        var workbook = DataWorkbook.Create();
        var service = new DataWorkbookQueryService();
        const string text = "/* summary ; */ SELECT 'it''s ; -- /*' AS \"label;\"; -- trailing comment";
        var result = await service.ExecuteReadOnlyAsync(workbook, text, 1, default);
        Assert.Equal("label;", Assert.Single(result.Columns));
        Assert.Equal("it's ; -- /*", Assert.Single(Assert.Single(result.Rows)));
        Assert.True(DataSqlSafety.Analyze("EXPLAIN QUERY PLAN SELECT 1").IsReadOnly);
        foreach (var sql in new[] { ";", "SELECT '--'; SELECT 2", "SELECT '/*'; SELECT 2", "EXPLAIN DELETE FROM rows",
                     "SELECT 'unclosed", "SELECT 1 /* missing end" })
        {
            Assert.False(DataSqlSafety.Analyze(sql).IsReadOnly);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteReadOnlyAsync(workbook, sql, 20, default));
        }
    }

    [Fact]
    public async Task Clearing_an_interior_selection_keeps_every_unselected_validation_after_reopen()
    {
        var workbook = DataWorkbook.Create();
        var sheet = workbook.Sheets.Single();
        var other = DataSheet.Create(1, "Other");
        workbook.Sheets.Add(other);
        var rule = new DataValidationRule
        {
            SheetId = sheet.Id, Range = new() { EndRow = 4, EndColumn = 4 }, Kind = DataValidationKind.List,
            AllowBlank = false, AllowedValues = ["A", "B"], ErrorMessage = "Choose A or B.", InputMessage = "Choice"
        };
        var otherRule = new DataValidationRule { SheetId = other.Id, Range = rule.Range.Clone(), Kind = DataValidationKind.WholeNumber };
        var covered = new DataValidationRule { SheetId = sheet.Id, Range = new() { StartRow = 2, EndRow = 2, StartColumn = 2, EndColumn = 2 } };
        workbook.Validations.AddRange([rule, covered, otherRule]);
        var selection = new DataCellRange { StartRow = 1, EndRow = 3, StartColumn = 1, EndColumn = 3 };
        Assert.Equal(2, DataSpreadsheetOperations.ClearValidationRange(workbook, sheet.Id, selection));
        Assert.Equal(0, DataSpreadsheetOperations.ClearValidationRange(workbook, sheet.Id, selection));
        Assert.Same(otherRule, workbook.Validations.Last());
        Assert.Equal(5, workbook.Validations.Select(value => value.Id).Distinct().Count());
        Assert.Contains(workbook.Validations, value => value.Id == rule.Id);
        Assert.DoesNotContain(workbook.Validations, value => value.Id == covered.Id);
        Assert.NotSame(workbook.Validations[0].AllowedValues, workbook.Validations[1].AllowedValues);
        var repository = new DataWorkbookRepository(_paths);
        await repository.SaveAsync(workbook, "Clear selected validation", default);
        var reopened = Assert.IsType<DataWorkbook>(await repository.LoadAsync(workbook.Id, default));
        for (var row = 0; row <= 4; row++)
            for (var column = 0; column <= 4; column++)
            {
                var inside = selection.Contains(row, column);
                var check = DataSpreadsheetOperations.ValidateValue(reopened.Validations, sheet.Id, row, column, "C");
                Assert.Equal(inside, check.IsValid);
                if (!inside) Assert.Equal(rule.ErrorMessage, check.Message);
                Assert.False(DataSpreadsheetOperations.ValidateValue(reopened.Validations, other.Id, row, column, "C").IsValid);
                Assert.Equal(inside ? 0 : 1, reopened.Validations.Count(v => v.SheetId == sheet.Id && v.Range.Contains(row, column)));
            }
        Assert.Equal(4, DataSpreadsheetOperations.ClearValidationRange(reopened, sheet.Id, rule.Range));
        Assert.Equal(otherRule.Id, Assert.Single(reopened.Validations).Id);
    }

    [Fact]
    public void Clearing_a_shared_rule_edge_preserves_both_independent_validation_constraints()
    {
        var workbook = DataWorkbook.Create();
        var sheet = workbook.Sheets.Single();
        var lower = new DataValidationRule { SheetId = sheet.Id, Range = new() { EndRow = 3, EndColumn = 2 },
            Kind = DataValidationKind.WholeNumber, Minimum = "2" };
        var upper = new DataValidationRule { SheetId = sheet.Id, Range = new() { StartRow = 1, EndRow = 4, EndColumn = 2 },
            Kind = DataValidationKind.WholeNumber, Maximum = "5" };
        workbook.Validations.AddRange([lower, upper]);
        Assert.Equal(2, DataSpreadsheetOperations.ClearValidationRange(workbook, sheet.Id,
            new() { StartRow = 2, EndRow = 2, StartColumn = 1, EndColumn = int.MaxValue }));
        Assert.True(DataSpreadsheetOperations.ValidateValue(workbook.Validations, sheet.Id, 2, 1, "invalid").IsValid);
        foreach (var (row, column) in new[] { (2, 0), (1, 2), (3, 2) })
        {
            Assert.False(DataSpreadsheetOperations.ValidateValue(workbook.Validations, sheet.Id, row, column, "1").IsValid);
            Assert.False(DataSpreadsheetOperations.ValidateValue(workbook.Validations, sheet.Id, row, column, "6").IsValid);
            Assert.True(DataSpreadsheetOperations.ValidateValue(workbook.Validations, sheet.Id, row, column, "4").IsValid);
        }
        var before = JsonSerializer.Serialize(workbook);
        Assert.Throws<ArgumentOutOfRangeException>(() => DataSpreadsheetOperations.ClearValidationRange(
            workbook, sheet.Id, new() { StartRow = -1 }));
        Assert.Equal(before, JsonSerializer.Serialize(workbook));
    }

    [Fact]
    public void Validation_checks_reject_invalid_bounds_nonfinite_numbers_and_rounded_integers_without_mutation()
    {
        var rule = new DataValidationRule { Kind = DataValidationKind.WholeNumber, Maximum = "9007199254740992" };
        Assert.True(DataSpreadsheetOperations.IsValid(rule, rule.Maximum));
        Assert.False(DataSpreadsheetOperations.IsValid(rule, "9007199254740993"));
        var sheet = DataSheet.Create(0);
        sheet.SetCell(0, 0, "9007199254740993");
        sheet.SetCell(1, 0, rule.Maximum);
        var range = new DataCellRange { EndRow = 1 };
        DataSpreadsheetOperations.SortRange(sheet, range, 0, hasHeader: false);
        Assert.Equal(rule.Maximum, sheet.GetCell(0, 0)?.Value);
        Assert.Equal([1], DataSpreadsheetOperations.FilterRows(sheet, range,
            [new() { Column = 0, Operator = DataFilterOperator.GreaterThan, Value = rule.Maximum }], hasHeader: false));
        rule.Kind = DataValidationKind.Decimal;
        foreach (var invalid in new[] { "NaN", "Infinity", "1e999" })
            Assert.False(DataSpreadsheetOperations.IsValid(rule, invalid));
        rule.Maximum = "invalid";
        Assert.False(DataSpreadsheetOperations.IsValid(rule, "2"));
        rule.Kind = DataValidationKind.Date;
        Assert.False(DataSpreadsheetOperations.IsValid(rule, "2026-11-21"));
        rule.Kind = DataValidationKind.List;
        rule.AllowedValues = [" Open ", "open", "Closed"];
        var original = JsonSerializer.Serialize(rule);
        Assert.True(DataSpreadsheetOperations.IsValid(rule, "Open"));
        Assert.False(DataSpreadsheetOperations.IsValid(rule, "Unavailable"));
        Assert.Equal(original, JsonSerializer.Serialize(rule));
    }

    public void Dispose() => _paths.Dispose();

    private sealed class DataTestPaths : IAppPaths, IDisposable
    {
        public DataTestPaths()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "haven-data-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DataDirectory);
        }

        public string DataDirectory { get; }
        public string DatabasePath => Path.Combine(DataDirectory, "haven.db");
        public string BrowserProfileDirectory => Path.Combine(DataDirectory, "BrowserProfile");
        public string AttachmentsDirectory => Path.Combine(DataDirectory, "Attachments");
        public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
        public string LegacyStatePath => Path.Combine(DataDirectory, "legacy.json");

        public void Dispose()
        {
            try { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
