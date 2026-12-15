using System.Globalization;
using System.IO.Compression;
using System.Text;
using CsvHelper;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DataProcessor.Workbooks;

public sealed record Worksheet(string RelationshipId, string Name, bool Hidden)
{
    public string DisplayName => Hidden ? $"{Name} (hidden)" : Name;
}

public sealed record WorkbookInfo(string Path, long Size, bool HasMacros, IReadOnlyList<Worksheet> Worksheets)
{
    public string FileName => System.IO.Path.GetFileName(Path);
}

public sealed record PreviewCell(CellAddress Address, string Text, bool IsFormula);
public sealed record WorkbookTextCell(CellAddress Address, string Text);

public sealed class WorkbookReader
{
    public const int PreviewRows = 12;
    public const int PreviewColumns = 8;

    public WorkbookInfo Inspect(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (IsCsv(path))
            return new WorkbookInfo(path, file.Length, false, [new Worksheet("csv", "CSV data", false)]);

        using var document = OpenSpreadsheet(file, path);
        var book = GetWorkbook(document);
        var worksheets = book.Workbook?.Sheets?.Elements<Sheet>()
            .Where(sheet => sheet.Id?.Value is { } id && book.TryGetPartById(id, out var part) && part is WorksheetPart)
            .Select(sheet => new Worksheet(sheet.Id!.Value!, sheet.Name?.Value ?? "Worksheet",
                sheet.State?.Value is { } state && state != SheetStateValues.Visible))
            .ToArray() ?? [];

        if (worksheets.Length == 0)
            throw new InvalidDataException("The workbook does not contain any readable worksheets.");

        return new WorkbookInfo(path, file.Length, document.DocumentType == SpreadsheetDocumentType.MacroEnabledWorkbook, worksheets);
    }

    public IReadOnlyList<PreviewCell> ReadPreview(WorkbookInfo workbook, Worksheet worksheet, CancellationToken cancellationToken)
    {
        if (!workbook.Worksheets.Contains(worksheet))
            throw new ArgumentException("Choose a worksheet from the imported workbook.", nameof(worksheet));

        using var file = File.Open(workbook.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (IsCsv(workbook.Path))
            return ReadCsvPreview(file, cancellationToken);

        using var document = OpenSpreadsheet(file, workbook.Path);
        var book = GetWorkbook(document);
        if (!book.TryGetPartById(worksheet.RelationshipId, out var part) || part is not WorksheetPart sheet)
            throw new InvalidDataException("The selected worksheet is missing. Import the workbook again.");

        var cells = new List<PreviewCell>();
        var references = new Dictionary<int, List<int>>();
        using var reader = OpenXmlReader.Create(sheet);
        var row = 0;
        var column = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsStartElement)
                continue;

            if (reader.ElementType == typeof(Row))
            {
                var rowIndex = Attribute(reader, "r");
                row = CellAddress.TryParseRow(rowIndex, out var parsed) ? parsed : row + 1;
                column = 0;
                if (row > PreviewRows)
                    break;
            }

            if (row == 0 || reader.ElementType != typeof(Cell))
                continue;

            var address = CellAddress.TryParse(Attribute(reader, "r"), out var explicitAddress)
                ? explicitAddress : new CellAddress(row, column + 1);
            column = address.Column;
            if (column > PreviewColumns || address.Row > PreviewRows)
                continue;

            if (reader.LoadCurrentElement() is not Cell cell)
                continue;

            var value = cell.CellValue?.InnerText ?? "";
            var formula = cell.CellFormula;
            if (formula is not null)
                value = formula.Text.Length > 0 ? "=" + formula.Text : "Formula";
            else if (cell.DataType?.Value == CellValues.InlineString)
                value = ReadRichString(cell.InlineString);
            else if (cell.DataType?.Value == CellValues.Boolean)
                value = value == "1" ? "TRUE" : "FALSE";
            else if (cell.DataType?.Value == CellValues.SharedString)
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    throw new InvalidDataException("A text cell points to an invalid shared string.");
                if (!references.TryGetValue(index, out var locations))
                    references.Add(index, locations = []);
                locations.Add(cells.Count);
            }

            cells.Add(new PreviewCell(address, value, formula is not null));
        }

        ResolveSharedStrings(book.SharedStringTablePart, cells, references, cancellationToken);
        return cells;
    }

    private static IReadOnlyList<PreviewCell> ReadCsvPreview(Stream file, CancellationToken cancellationToken)
    {
        using var text = new StreamReader(file, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        using var csv = CreateCsvReader(text);
        var cells = new List<PreviewCell>();
        for (var row = 1; row <= PreviewRows && csv.Read(); row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var column = 1; column <= Math.Min(PreviewColumns, csv.FieldCount); column++)
                cells.Add(new PreviewCell(new CellAddress(row, column), csv.GetString(column - 1) ?? "", false));
        }

        return cells;
    }

    public IEnumerable<WorkbookTextCell> ReadSelectedText(WorkbookInfo workbook, Worksheet worksheet,
        WorkbookTargets targets, bool includeHidden, CancellationToken cancellationToken)
    {
        if (!workbook.Worksheets.Contains(worksheet))
            throw new ArgumentException("Choose a worksheet from the imported workbook.", nameof(worksheet));

        using var file = File.Open(workbook.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (IsCsv(workbook.Path))
        {
            using var text = new StreamReader(file, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            using var csv = CreateCsvReader(text);
            for (var row = 1; row <= CellAddress.LastRow && csv.Read(); row++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (var col = 1; col <= Math.Min(csv.FieldCount, CellAddress.LastColumn); col++)
                {
                    var address = new CellAddress(row, col);
                    if (targets.Contains(address) && csv.GetString(col - 1) is { Length: > 0 } value)
                        yield return new WorkbookTextCell(address, value);
                }
            }

            yield break;
        }

        using var document = OpenSpreadsheet(file, workbook.Path);
        var book = GetWorkbook(document);
        if (!book.TryGetPartById(worksheet.RelationshipId, out var part) || part is not WorksheetPart sheet)
            throw new InvalidDataException("The selected worksheet is missing. Import the workbook again.");

        using var strings = book.SharedStringTablePart is { } table ? OpenXmlReader.Create(table) : null;
        var cachedStrings = new List<string?>();
        using var reader = OpenXmlReader.Create(sheet);
        var hiddenColumns = new bool[CellAddress.LastColumn + 1];
        var currentRow = 0;
        var currentColumn = 0;
        var rowHidden = false;
        long stringCharacters = 0;

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsStartElement)
                continue;

            if (!includeHidden && reader.ElementType == typeof(Column) && IsTrue(Attribute(reader, "hidden")) &&
                int.TryParse(Attribute(reader, "min"), out var first) && int.TryParse(Attribute(reader, "max"), out var last))
            {
                first = Math.Clamp(first, 1, CellAddress.LastColumn);
                last = Math.Clamp(last, first, CellAddress.LastColumn);
                Array.Fill(hiddenColumns, true, first, last - first + 1);
            }

            if (reader.ElementType == typeof(Row))
            {
                currentRow = CellAddress.TryParseRow(Attribute(reader, "r"), out var parsed) ? parsed : currentRow + 1;
                currentColumn = 0;
                rowHidden = !includeHidden && IsTrue(Attribute(reader, "hidden"));
            }

            if (currentRow == 0 || reader.ElementType != typeof(Cell))
                continue;

            var address = CellAddress.TryParse(Attribute(reader, "r"), out var explicitAddress)
                ? explicitAddress : new CellAddress(currentRow, currentColumn + 1);
            currentColumn = address.Column;
            if (rowHidden || currentColumn > CellAddress.LastColumn || hiddenColumns[currentColumn] || !targets.Contains(address))
                continue;

            if (reader.LoadCurrentElement() is not Cell { CellFormula: null } cell)
                continue;

            string? textValue = null;
            var type = cell.DataType?.Value;
            if (type == CellValues.InlineString && cell.InlineString?.Text is { } inline)
                textValue = inline.Text;
            else if (type == CellValues.String)
                textValue = cell.CellValue?.Text;
            else if (type == CellValues.SharedString)
            {
                if (!int.TryParse(cell.CellValue?.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || strings is null)
                    throw new InvalidDataException("The workbook contains an invalid shared string reference.");
                while (cachedStrings.Count <= index)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!strings.Read())
                        throw new InvalidDataException("The workbook references a missing shared string.");
                    if (!strings.IsStartElement || strings.ElementType != typeof(SharedStringItem))
                        continue;
                    var value = (strings.LoadCurrentElement() as SharedStringItem)?.Text?.Text;
                    stringCharacters += value?.Length ?? 0;
                    if (stringCharacters > 64_000_000 || cachedStrings.Count >= 2_000_000)
                        throw new InvalidDataException("The workbook's shared text exceeds the analysis memory limit.");
                    cachedStrings.Add(value);
                }

                textValue = cachedStrings[index];
            }

            if (textValue is { Length: > 0 })
                yield return new WorkbookTextCell(address, textValue);
        }
    }

    internal static CsvReader CreateCsvReader(TextReader text) => CsvReader.Create(text, new CsvReaderOptions
    {
        Separator = ',', HasHeader = false, SkipEmptyLines = false, IncludeValuesInExceptions = false,
        MalformedData = CsvMalformedDataHandling.Throw, MaxRecordSize = 1_048_576
    });

    private static bool IsTrue(string? value) => value is "1" or "true";

    private static void ResolveSharedStrings(SharedStringTablePart? part, List<PreviewCell> cells,
        Dictionary<int, List<int>> references, CancellationToken cancellationToken)
    {
        if (references.Count == 0)
            return;
        if (part is null)
            throw new InvalidDataException("The workbook is missing its shared text table.");

        using var reader = OpenXmlReader.Create(part);
        var index = -1;
        while (references.Count > 0 && reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsStartElement || reader.ElementType != typeof(SharedStringItem) ||
                !references.Remove(++index, out var locations))
                continue;

            var value = ReadRichString(reader.LoadCurrentElement());
            foreach (var location in locations)
                cells[location] = cells[location] with { Text = value };
        }

        if (references.Count > 0)
            throw new InvalidDataException("A text cell points to a missing shared string.");
    }

    private static string ReadRichString(OpenXmlElement? element) => element is null ? "" :
        string.Concat(element.ChildElements.Select(child => child switch
        {
            Text text => text.Text,
            Run run => run.Text?.Text,
            _ => null
        }));

    private static string? Attribute(OpenXmlReader reader, string name) =>
        reader.Attributes.FirstOrDefault(attribute => attribute.LocalName == name).Value;

    private static bool IsCsv(string path) => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    private static WorkbookPart GetWorkbook(SpreadsheetDocument document) =>
        document.WorkbookPart ?? throw new InvalidDataException("The file does not contain a workbook part.");

    private static SpreadsheetDocument OpenSpreadsheet(FileStream file, string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".xlsx" or ".xlsm"))
            throw new NotSupportedException("Choose an XLSX, XLSM or CSV file.");

        using (var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true))
        {
            if (archive.Entries.Count > 20_000 || archive.Entries.Any(entry => entry.Length > 512L * 1024 * 1024))
                throw new InvalidDataException("The workbook exceeds the limits for a local preview.");
        }

        file.Position = 0;
        var document = SpreadsheetDocument.Open(file, isEditable: false, new OpenSettings { MaxCharactersInPart = 512L * 1024 * 1024 });
        var expected = extension == ".xlsm" ? SpreadsheetDocumentType.MacroEnabledWorkbook : SpreadsheetDocumentType.Workbook;
        if (document.DocumentType == expected)
            return document;

        document.Dispose();
        throw new InvalidDataException("The file extension does not match the Excel workbook format.");
    }
}
