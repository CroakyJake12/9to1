using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Haven.Application;
using Haven.Core;

namespace Haven.Infrastructure;

public sealed class DataXlsxFormatService : IDataWorkbookFormatService
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    // Match the native workbook store's byte budget; never expand an unbounded ZIP into XML objects.
    private const long MaximumImportXmlBytes = 64L * 1024 * 1024;
    private const int MaximumExcelRows = 1_048_576;
    private const int MaximumExcelColumns = 16_384;
    public IReadOnlyList<string> ImportExtensions { get; } = [".xlsx"]; public IReadOnlyList<string> ExportExtensions { get; } = [".xlsx"];

    public async Task<DataWorkbook> ImportAsync(string sourcePath, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath); cancellationToken.ThrowIfCancellationRequested(); EnsureExtension(sourcePath, ImportExtensions);
        await using var stream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan); using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        long remainingXmlBytes = MaximumImportXmlBytes;
        var workbookXml = LoadImportPart(Required(archive, "xl/workbook.xml"), ref remainingXmlBytes);
        var relsXml = LoadImportPart(Required(archive, "xl/_rels/workbook.xml.rels"), ref remainingXmlBytes);
        if (workbookXml.Root?.Name != Main + "workbook" || relsXml.Root?.Name != PackageRel + "Relationships")
            throw new InvalidDataException("Unsupported or invalid XLSX workbook package.");
        var relationships = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var relationship in relsXml.Root.Elements(PackageRel + "Relationship"))
        {
            var id = (string?)relationship.Attribute("Id");
            if (string.IsNullOrWhiteSpace(id) || !relationships.TryAdd(id, relationship))
                throw new InvalidDataException("XLSX workbook relationship identity is invalid or duplicated.");
        }
        var sharedStrings = ReadSharedStrings(archive, ref remainingXmlBytes);
        var workbook = DataWorkbook.Create(Path.GetFileNameWithoutExtension(sourcePath));
        workbook.Sheets.Clear();
        workbook.Queries.Clear();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheetElement in workbookXml.Root.Element(Main + "sheets")?.Elements(Main + "sheet") ?? Enumerable.Empty<XElement>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = (string?)sheetElement.Attribute("name");
            var relationshipId = (string?)sheetElement.Attribute(Rel + "id");
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name.Trim()))
                throw new InvalidDataException("XLSX worksheet name is missing or duplicated.");
            if (string.IsNullOrWhiteSpace(relationshipId) || !relationships.TryGetValue(relationshipId, out var relationship))
                throw new InvalidDataException($"XLSX worksheet '{name}' has no valid relationship.");
            if ((string?)relationship.Attribute("Type") != Rel.NamespaceName + "/worksheet" ||
                string.Equals((string?)relationship.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"XLSX sheet '{name}' is not a supported local worksheet.");
            var target = (string?)relationship.Attribute("Target");
            if (string.IsNullOrWhiteSpace(target))
                throw new InvalidDataException($"XLSX worksheet '{name}' has no target.");
            var entry = Required(archive, NormalizeWorksheetTarget(target));
            var sheet = DataSheet.Create(workbook.Sheets.Count, name);
            ReadSheet(LoadImportPart(entry, ref remainingXmlBytes), sheet, sharedStrings, cancellationToken);
            workbook.Sheets.Add(sheet);
        }
        if (workbook.Sheets.Count == 0)
            throw new InvalidDataException("The XLSX workbook has no worksheets.");
        // Workbook-scoped defined names round-trip so formulas that use them keep
        // resolving after import. Sheet-local names have no 9to1 representation
        // yet and are skipped rather than mis-filed as workbook names.
        foreach (var defined in workbookXml.Root.Element(Main + "definedNames")?.Elements(Main + "definedName") ?? Enumerable.Empty<XElement>())
        {
            if (defined.Attribute("localSheetId") is not null) continue;
            var name = (string?)defined.Attribute("name");
            var refersTo = defined.Value?.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(refersTo)) continue;
            workbook.NamedRanges.Add(new DataNamedRange { Name = name.Trim(), RefersTo = refersTo });
        }
        var query = DataQuery.Create("Query 1");
        query.Visual.Source = workbook.Sheets[0].Name;
        query.Sql = query.Visual.BuildSql();
        workbook.Queries.Add(query);
        workbook.Metadata["sourceFormat"] = "xlsx";
        workbook.Metadata["compatibilityNote"] = "Imported sheet names, cell values and formulas. Formatting, charts, drawings, macros and external links are not imported by this Data slice.";
        workbook.Normalize();
        return workbook;
    }

    public async Task<string> ExportAsync(DataWorkbook workbook, string destinationPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workbook); ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath); cancellationToken.ThrowIfCancellationRequested(); EnsureExtension(destinationPath, ExportExtensions); workbook.Normalize();
        if (workbook.Sheets.Any(sheet => sheet.Drawings.Any(drawing => drawing.Kind == DataDrawingKind.SharedInk)))
            throw new NotSupportedException("XLSX export cannot preserve this workbook's shared drawing strokes yet. The complete drawing remains in the native Data workbook; no export was written.");
        var fullPath = Path.GetFullPath(destinationPath); var directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidOperationException("The export destination has no directory."); Directory.CreateDirectory(directory); var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try { await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough)) using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true)) { WriteXml(archive, "[Content_Types].xml", BuildContentTypes(workbook.Sheets.Count)); WriteXml(archive, "_rels/.rels", BuildRootRelationships()); WriteXml(archive, "xl/workbook.xml", BuildWorkbook(workbook)); WriteXml(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelationships(workbook.Sheets.Count)); for (var i = 0; i < workbook.Sheets.Count; i++) { cancellationToken.ThrowIfCancellationRequested(); WriteXml(archive, $"xl/worksheets/sheet{i + 1}.xml", BuildSheet(workbook.Sheets[i])); } } ValidatePackage(temporary, workbook.Sheets.Count); cancellationToken.ThrowIfCancellationRequested(); File.Move(temporary, fullPath, overwrite: true); return fullPath; } finally { TryDelete(temporary); }
    }

    private static void ReadSheet(XDocument xml, DataSheet sheet, IReadOnlyList<string> sharedStrings, CancellationToken token)
    {
        if (xml.Root?.Name != Main + "worksheet" || xml.Root.Element(Main + "sheetData") is not XElement sheetData)
            throw new InvalidDataException($"XLSX worksheet '{sheet.Name}' has no supported cell data.");
        var seen = new HashSet<(int Row, int Column)>();
        foreach (var cellElement in sheetData.Elements(Main + "row").Elements(Main + "c"))
        {
            token.ThrowIfCancellationRequested();
            var reference = (string?)cellElement.Attribute("r");
            if (!TryParseCellReference(reference, out var row, out var column) || !seen.Add((row, column)))
                throw new InvalidDataException($"Invalid or duplicate cell reference '{reference}' in worksheet '{sheet.Name}'.");
            var type = (string?)cellElement.Attribute("t") ?? "n";
            var formulaElement = cellElement.Element(Main + "f");
            var formulaText = formulaElement?.Value ?? string.Empty;
            // Shared/array/data-table formulas need expansion semantics, not an empty or independent cell formula.
            if (formulaElement is not null && (string.IsNullOrWhiteSpace(formulaText) ||
                ((string?)formulaElement.Attribute("t") is string formulaType && formulaType != "normal")))
                throw new NotSupportedException($"Unsupported XLSX formula representation at {sheet.Name}!{reference}.");
            var formula = formulaElement is null ? string.Empty : "=" + formulaText;
            var raw = cellElement.Element(Main + "v")?.Value ?? string.Empty;
            string value;
            DataCellKind kind;
            switch (type)
            {
                case "inlineStr":
                    value = ReadRichText(cellElement.Element(Main + "is"));
                    kind = DataCellKind.Text;
                    break;
                case "s":
                    if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 0 || index >= sharedStrings.Count)
                        throw new InvalidDataException($"Invalid shared string index at {sheet.Name}!{reference}.");
                    value = sharedStrings[index];
                    kind = DataCellKind.Text;
                    break;
                case "str":
                case "e":
                    value = raw;
                    kind = DataCellKind.Text;
                    break;
                case "b":
                    if (raw is not ("0" or "1"))
                        throw new InvalidDataException($"Invalid boolean at {sheet.Name}!{reference}.");
                    value = raw == "1" ? "true" : "false";
                    kind = DataCellKind.Boolean;
                    break;
                case "d":
                    value = raw;
                    kind = DataCellKind.Date;
                    break;
                case "n":
                    value = raw;
                    if (raw.Length != 0 && (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)))
                        throw new InvalidDataException($"Invalid number at {sheet.Name}!{reference}.");
                    kind = DataCellKind.Number;
                    break;
                default:
                    throw new NotSupportedException($"Unsupported XLSX cell type '{type}' at {sheet.Name}!{reference}.");
            }
            sheet.SetCell(row, column, value, formula, string.IsNullOrWhiteSpace(formula) ? kind : DataCellKind.Formula);
            if (formula.Length != 0 && value.Length != 0)
                sheet.GetOrCreateCell(row, column).Metadata["xlsxCachedValue"] = value;
        }
    }

    // Phonetic annotations are not part of the actual cell string.
    private static string ReadRichText(XElement? element) => element is null ? string.Empty :
        string.Concat(element.Elements().SelectMany(child =>
            child.Name == Main + "t" ? new[] { child } :
            child.Name == Main + "r" ? child.Elements(Main + "t") : Enumerable.Empty<XElement>()).Select(text => text.Value));

    private static IReadOnlyList<string> ReadSharedStrings(ZipArchive archive, ref long remainingXmlBytes)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null) return [];
        var xml = LoadImportPart(entry, ref remainingXmlBytes);
        if (xml.Root?.Name != Main + "sst") throw new InvalidDataException("Invalid XLSX shared strings part.");
        return xml.Root.Elements(Main + "si").Select(ReadRichText).ToArray();
    }

    private static XDocument BuildSheet(DataSheet sheet) { var rows = sheet.Cells.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column).GroupBy(cell => cell.Row).Select(group => new XElement(Main + "row", new XAttribute("r", group.Key + 1), group.Select(BuildCell))); return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(Main + "worksheet", new XElement(Main + "sheetData", rows))); }
    private static XElement BuildCell(DataCell cell)
    {
        var reference = CellReference(cell.Row, cell.Column); if (!string.IsNullOrWhiteSpace(cell.Formula)) { var formula = cell.Formula.StartsWith('=') ? cell.Formula[1..] : cell.Formula; var element = new XElement(Main + "c", new XAttribute("r", reference), new XElement(Main + "f", formula)); if (!string.IsNullOrWhiteSpace(cell.Value))
            {
                var cached = cell.Value;
                if (bool.TryParse(cached, out var result))
                {
                    element.SetAttributeValue("t", "b");
                    cached = result ? "1" : "0";
                }
                else if (!double.TryParse(cached, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) || !double.IsFinite(numeric))
                {
                    element.SetAttributeValue("t", "str");
                }
                element.Add(new XElement(Main + "v", cached));
            }
            return element; } if (cell.Kind == DataCellKind.Boolean && bool.TryParse(cell.Value, out var boolean)) return new XElement(Main + "c", new XAttribute("r", reference), new XAttribute("t", "b"), new XElement(Main + "v", boolean ? "1" : "0")); if (cell.Kind == DataCellKind.Number && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return new XElement(Main + "c", new XAttribute("r", reference), new XElement(Main + "v", number.ToString("R", CultureInfo.InvariantCulture))); return new XElement(Main + "c", new XAttribute("r", reference), new XAttribute("t", "inlineStr"), new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), cell.Value ?? string.Empty)));
    }

    private static XDocument BuildWorkbook(DataWorkbook workbook)
    {
        var sheets = workbook.Sheets.Select((sheet, index) => new XElement(Main + "sheet", new XAttribute("name", SafeSheetName(sheet.Name, index)), new XAttribute("sheetId", index + 1), new XAttribute(Rel + "id", $"rId{index + 1}")));
        var root = new XElement(Main + "workbook", new XAttribute(XNamespace.Xmlns + "r", Rel), new XElement(Main + "sheets", sheets));
        // Only names Excel accepts as defined names are written; other 9to1 names
        // remain available in the native store instead of producing an invalid package.
        var definedNames = workbook.NamedRanges
            .Where(named => IsPortableDefinedName(named.Name) && !string.IsNullOrWhiteSpace(named.RefersTo))
            .Select(named => new XElement(Main + "definedName", new XAttribute("name", named.Name.Trim()), named.RefersTo.Trim().TrimStart('=')))
            .ToArray();
        if (definedNames.Length > 0) root.Add(new XElement(Main + "definedNames", definedNames));
        root.Add(new XElement(Main + "calcPr", new XAttribute("fullCalcOnLoad", "1"), new XAttribute("forceFullCalc", "1")));
        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
    }

    private static bool IsPortableDefinedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var value = name.Trim();
        if (!(char.IsLetter(value[0]) || value[0] is '_' or '\\')) return false;
        if (value.Any(character => char.IsWhiteSpace(character) || "[]:*?/\\'\"".Contains(character))) return false;
        // Names that look like cell references (A1, R1C1-style rows) are not portable defined names.
        return !TryParseCellReference(value, out _, out _);
    }
    private static XDocument BuildWorkbookRelationships(int count) => new(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(PackageRel + "Relationships", Enumerable.Range(1, count).Select(i => new XElement(PackageRel + "Relationship", new XAttribute("Id", $"rId{i}"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"), new XAttribute("Target", $"worksheets/sheet{i}.xml")))));
    private static XDocument BuildRootRelationships() => new(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(PackageRel + "Relationships", new XElement(PackageRel + "Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), new XAttribute("Target", "xl/workbook.xml"))));
    private static XDocument BuildContentTypes(int count) { XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types"; return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(types + "Types", new XElement(types + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")), new XElement(types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")), new XElement(types + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")), Enumerable.Range(1, count).Select(i => new XElement(types + "Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))))); }
    private static void WriteXml(ZipArchive archive, string path, XDocument xml) { var entry = archive.CreateEntry(path, CompressionLevel.Optimal); using var stream = entry.Open(); xml.Save(stream); }
    private static XDocument LoadImportPart(ZipArchiveEntry entry, ref long remainingXmlBytes)
    {
        if (entry.Length < 0 || entry.Length > remainingXmlBytes)
            throw new InvalidDataException("XLSX XML parts exceed the 64 MiB import budget.");
        remainingXmlBytes -= entry.Length;
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumImportXmlBytes
        });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
    private static ZipArchiveEntry Required(ZipArchive archive, string path) => archive.GetEntry(path) ?? throw new InvalidDataException($"The workbook is missing required part '{path}'.");
    private static string NormalizeWorksheetTarget(string target) { var value = target.Replace('\\', '/').TrimStart('/'); while (value.StartsWith("../", StringComparison.Ordinal)) value = value[3..]; return value.StartsWith("xl/", StringComparison.OrdinalIgnoreCase) ? value : "xl/" + value; }
    private static void EnsureExtension(string path, IReadOnlyList<string> supported) { var extension = Path.GetExtension(path); if (!supported.Contains(extension, StringComparer.OrdinalIgnoreCase)) throw new NotSupportedException($"Unsupported workbook format '{extension}'. Supported: {string.Join(", ", supported)}."); }
    private static string SafeSheetName(string name, int index) { var value = string.IsNullOrWhiteSpace(name) ? $"Sheet {index + 1}" : name.Trim(); foreach (var c in new[] { '[', ']', ':', '*', '?', '/', '\\' }) value = value.Replace(c, '_'); if (value.Length > 31) value = value[..31]; return value.Length == 0 ? $"Sheet {index + 1}" : value; }
    private static string CellReference(int row, int column) { var n = column + 1; var letters = string.Empty; while (n > 0) { n--; letters = (char)('A' + n % 26) + letters; n /= 26; } return letters + (row + 1).ToString(CultureInfo.InvariantCulture); }
    public static bool TryParseCellReference(string? reference, out int row, out int column)
    {
        row = column = 0;
        if (string.IsNullOrEmpty(reference) || reference.Length > 10) return false;
        var i = 0;
        var col = 0;
        while (i < reference.Length && reference[i] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
        {
            col = col * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            if (col > MaximumExcelColumns) return false;
            i++;
        }
        if (i == 0 || i == reference.Length || reference[i] == '0' ||
            !int.TryParse(reference[i..], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRow) ||
            parsedRow < 1 || parsedRow > MaximumExcelRows) return false;
        row = parsedRow - 1;
        column = col - 1;
        return true;
    }
    private static void ValidatePackage(string path, int sheetCount) { using var archive = ZipFile.OpenRead(path); _ = Required(archive, "[Content_Types].xml"); _ = Required(archive, "xl/workbook.xml"); _ = Required(archive, "xl/_rels/workbook.xml.rels"); for (var i = 1; i <= sheetCount; i++) _ = Required(archive, $"xl/worksheets/sheet{i}.xml"); }
    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
