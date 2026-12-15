using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DataProcessor.Workbooks;

public sealed record WorkbookEdit(CellAddress Address, string Original, string Replacement);

public sealed partial class WorkbookExporter
{
    private const long MaxXmlCharacters = 128L * 1024 * 1024;

    public static string HashFile(string path, CancellationToken token = default)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return HashStream(stream, token);
    }

    public static string HashStream(Stream stream, CancellationToken token = default)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                digest.AppendData(buffer, 0, read);
            }
            token.ThrowIfCancellationRequested();
            return Convert.ToHexString(digest.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    public string Stage(string source, string expectedHash, string worksheetId, string stagePath,
        IReadOnlyList<WorkbookEdit> edits, CancellationToken token = default)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".xlsx" or ".xlsm" or ".csv") || !extension.Equals(Path.GetExtension(stagePath), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The export must use the original XLSX, XLSM or CSV extension.");

        using var input = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!HashStream(input, token).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The source workbook changed after analysis. Create a new job from the current workbook.");
        input.Position = 0;
        var changes = edits.ToDictionary(edit => edit.Address);
        foreach (var edit in changes.Values)
            ValidateEdit(edit, extension == ".csv");

        var owned = false;
        try
        {
            PackageVerification? packageVerification = null;
            using (var output = File.Open(stagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                if (changes.Count == 0)
                    Copy(input, output, token);
                else if (extension == ".csv")
                    TransformCsv(input, output, changes, token);
                else
                    packageVerification = TransformPackage(source, input, output, worksheetId, changes, token);
                output.Flush(flushToDisk: true);
            }

            using var staged = File.Open(stagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            input.Position = 0;
            if (changes.Count > 0 && extension == ".csv")
                VerifyCsv(input, staged, changes, token);
            if (packageVerification is not null)
                VerifyPackage(input, staged, packageVerification, token);
            staged.Position = 0;
            var hash = HashStream(staged, token);
            if (changes.Count == 0 && !hash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The restored file does not match the original source bytes.");
            return hash;
        }
        catch
        {
            if (owned)
                File.Delete(stagePath);
            throw;
        }
    }

    private static void ValidateEdit(WorkbookEdit edit, bool csv)
    {
        if (edit.Address.Row is < 1 or > CellAddress.LastRow || edit.Address.Column is < 1 or > CellAddress.LastColumn)
            throw new ArgumentException("The export includes a cell address outside Excel's supported dimensions.");
        if (edit.Replacement.Length > 32767)
            throw new ArgumentException("Excel cells support up to 32,767 text characters.");

        if (!csv)
        {
            XmlConvert.VerifyXmlChars(edit.Replacement);
            if (ExcelEscapePattern().IsMatch(edit.Original) || ExcelEscapePattern().IsMatch(edit.Replacement))
                throw new NotSupportedException("A changed cell contains encoded Excel escape text. Restore that correction before exporting.");
            return;
        }

        var trimmed = edit.Replacement.Normalize(NormalizationForm.FormKC).AsSpan().TrimStart();
        while (!trimmed.IsEmpty && trimmed[0] is '\uFEFF' or '\u200B' or '\u2060' or '\u00AD')
            trimmed = trimmed[1..].TrimStart();
        if (edit.Replacement.StartsWith('\t') || edit.Replacement.StartsWith('\r') || edit.Replacement.StartsWith('\n') ||
            (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@'))
            throw new InvalidDataException("A replacement could be interpreted as a CSV formula. Edit or restore that correction before exporting.");
    }

    private static PackageVerification TransformPackage(string source, Stream input, Stream output, string worksheetId,
        Dictionary<CellAddress, WorkbookEdit> changes, CancellationToken token)
    {
        string sheetName;
        string? stringsName;
        using (var document = SpreadsheetDocument.Open(source, false, new OpenSettings { MaxCharactersInPart = MaxXmlCharacters }))
        {
            var book = document.WorkbookPart ?? throw new InvalidDataException("The workbook is missing its workbook part.");
            if (book.Workbook?.WorkbookProtection is not null)
                throw new NotSupportedException("This workbook is protected. Restore the original values or use an unprotected copy.");
            if (!book.TryGetPartById(worksheetId, out var part) || part is not WorksheetPart sheet)
                throw new InvalidDataException("The job's worksheet is missing.");
            sheetName = PartName(sheet.Uri);
            stringsName = book.SharedStringTablePart is { } strings ? PartName(strings.Uri) : null;
        }

        using var package = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (package.Entries.Count > 20_000 || package.Entries.Any(entry => entry.Length > 512L * 1024 * 1024) ||
            package.Entries.Select(entry => entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != package.Entries.Count)
            throw new InvalidDataException("The workbook package is too large or contains duplicate entries.");
        if (package.Entries.Any(entry => entry.FullName.Contains("_xmlsignatures/", StringComparison.OrdinalIgnoreCase)) ||
            LoadXml(RequireEntry(package, "[Content_Types].xml")).Descendants().Any(element =>
                element.Attributes().Any(attribute => attribute.Name.LocalName == "ContentType" && attribute.Value.Contains("digital-signature", StringComparison.OrdinalIgnoreCase))))
            throw new NotSupportedException("This workbook has a package-level digital signature. Restore the original values or use an unsigned copy.");

        var sheetXml = LoadXml(RequireEntry(package, sheetName));
        var root = sheetXml.Root ?? throw new InvalidDataException("The worksheet XML is empty.");
        var ns = root.Name.Namespace;
        if (root.Element(ns + "sheetProtection") is not null)
            throw new NotSupportedException("The selected worksheet is protected. Restore the original values or use an unprotected copy.");

        var stringsXml = new Lazy<XElement[]>(() =>
        {
            var strings = LoadXml(RequireEntry(package, stringsName ?? throw new InvalidDataException("The workbook has no shared strings."))).Root!;
            return strings.Elements(strings.Name.Namespace + "si").ToArray();
        });
        var pending = new HashSet<CellAddress>(changes.Keys);
        var implicitRow = 0;
        foreach (var row in root.Element(ns + "sheetData")?.Elements(ns + "row") ?? [])
        {
            token.ThrowIfCancellationRequested();
            implicitRow = CellAddress.TryParseRow((string?)row.Attribute("r"), out var parsed) ? parsed : implicitRow + 1;
            var lastColumn = 0;
            foreach (var cell in row.Elements(ns + "c"))
            {
                var address = CellAddress.TryParse((string?)cell.Attribute("r"), out var explicitAddress)
                    ? explicitAddress : new CellAddress(implicitRow, lastColumn + 1);
                lastColumn = address.Column;
                if (!changes.TryGetValue(address, out var edit))
                    continue;

                if (!pending.Remove(address) || cell.Element(ns + "f") is not null ||
                    cell.Attribute("cm") is not null || cell.Attribute("vm") is not null || ReadPlain(cell, ns, stringsXml) != edit.Original)
                    throw new InvalidDataException("A correction points to a changed or unsupported cell. The export was stopped.");

                cell.SetAttributeValue("t", "inlineStr");
                var inline = new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), edit.Replacement));
                if ((cell.Element(ns + "v") ?? cell.Element(ns + "is")) is { } oldValue)
                    oldValue.ReplaceWith(inline);
                else
                    cell.AddFirst(inline);
            }
        }

        if (pending.Count != 0)
            throw new InvalidDataException("A correction points to a missing cell.");

        using (var result = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in package.Entries)
            {
                token.ThrowIfCancellationRequested();
                var next = result.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                next.LastWriteTime = entry.LastWriteTime;
                next.ExternalAttributes = entry.ExternalAttributes;
                using var destination = next.Open();
                if (entry.FullName == sheetName)
                {
                    using var writer = XmlWriter.Create(destination, new XmlWriterSettings { NewLineHandling = NewLineHandling.Entitize });
                    sheetXml.Save(writer);
                }
                else
                {
                    using var contents = entry.Open();
                    Copy(contents, destination, token);
                }
            }
        }

        return new PackageVerification(sheetName, sheetXml);
    }

    private sealed record PackageVerification(string SheetName, XDocument Sheet);

    private static void VerifyPackage(Stream input, Stream staged, PackageVerification expected, CancellationToken token)
    {
        using var source = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        using var output = new ZipArchive(staged, ZipArchiveMode.Read, leaveOpen: true);
        if (source.Entries.Count != output.Entries.Count)
            throw new InvalidDataException("Export verification found a different number of workbook parts.");
        foreach (var entry in source.Entries)
        {
            token.ThrowIfCancellationRequested();
            var result = RequireEntry(output, entry.FullName);
            if (entry.FullName == expected.SheetName)
            {
                if (!XNode.DeepEquals(expected.Sheet.Root, LoadXml(result).Root))
                    throw new InvalidDataException("Export verification found unexpected worksheet XML.");
            }
            else
            {
                using var before = entry.Open();
                using var after = result.Open();
                if (entry.Length != result.Length || HashStream(before, token) != HashStream(after, token))
                    throw new InvalidDataException("Export verification found a modified workbook part outside the selected worksheet.");
            }
        }
    }

    private static string PartName(Uri uri) => Uri.UnescapeDataString(uri.OriginalString.TrimStart('/'));

    private static string? ReadPlain(XElement cell, XNamespace ns, Lazy<XElement[]> strings) => (string?)cell.Attribute("t") switch
    {
        "inlineStr" => PlainText(cell.Element(ns + "is")),
        "str" => cell.Element(ns + "v")?.Value,
        "s" when int.TryParse(cell.Element(ns + "v")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < strings.Value.Length => PlainText(strings.Value[index]),
        _ => null
    };

    private static string? PlainText(XElement? element) => element?.Elements().SingleOrDefaultSafe(element.Name.Namespace + "t")?.Value;

    private static ZipArchiveEntry RequireEntry(ZipArchive archive, string name) =>
        archive.GetEntry(name) ?? throw new InvalidDataException("The workbook package is missing a required part.");

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxXmlCharacters });
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    private static void TransformCsv(Stream input, Stream output, Dictionary<CellAddress, WorkbookEdit> changes, CancellationToken token)
    {
        using var text = new StreamReader(input, new UTF8Encoding(false, true), true, leaveOpen: true);
        text.Peek();
        using var writer = new StreamWriter(output, text.CurrentEncoding, leaveOpen: true) { NewLine = "\r\n" };
        using var csv = WorkbookReader.CreateCsvReader(text);
        var pending = new HashSet<CellAddress>(changes.Keys);
        var row = 0;
        while (csv.Read())
        {
            token.ThrowIfCancellationRequested();
            row++;
            for (var column = 1; column <= csv.FieldCount; column++)
            {
                if (column > 1)
                    writer.Write(',');
                var textValue = csv.GetString(column - 1) ?? "";
                var address = new CellAddress(row, column);
                if (changes.TryGetValue(address, out var edit))
                {
                    if (textValue != edit.Original || !pending.Remove(address))
                        throw new InvalidDataException("A CSV cell differs from its original value in the job.");
                    textValue = edit.Replacement;
                }
                writer.Write('"');
                writer.Write(textValue.Replace("\"", "\"\"", StringComparison.Ordinal));
                writer.Write('"');
            }
            writer.WriteLine();
        }
        if (pending.Count != 0)
            throw new InvalidDataException("A correction points to a missing CSV field.");
    }

    private static void VerifyCsv(Stream before, Stream after, Dictionary<CellAddress, WorkbookEdit> changes, CancellationToken token)
    {
        using var sourceText = new StreamReader(before, new UTF8Encoding(false, true), true, leaveOpen: true);
        using var outputText = new StreamReader(after, new UTF8Encoding(false, true), true, leaveOpen: true);
        using var source = WorkbookReader.CreateCsvReader(sourceText);
        using var output = WorkbookReader.CreateCsvReader(outputText);
        var row = 0;
        while (source.Read())
        {
            token.ThrowIfCancellationRequested();
            row++;
            if (!output.Read() || output.FieldCount != source.FieldCount)
                throw new InvalidDataException("Export verification found a different CSV shape.");
            for (var col = 1; col <= source.FieldCount; col++)
            {
                var expected = changes.TryGetValue(new CellAddress(row, col), out var edit) ? edit.Replacement : source.GetString(col - 1) ?? "";
                if ((output.GetString(col - 1) ?? "") != expected)
                    throw new InvalidDataException("Export verification found unexpected CSV data.");
            }
        }
        if (output.Read())
            throw new InvalidDataException("Export verification found unexpected CSV records.");
    }

    private static void Copy(Stream source, Stream destination, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    [GeneratedRegex("_x[0-9a-fA-F]{4}_", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExcelEscapePattern();
}

internal static class ExportXmlElements
{
    internal static XElement? SingleOrDefaultSafe(this IEnumerable<XElement> elements, XName expected)
    {
        using var iterator = elements.GetEnumerator();
        if (!iterator.MoveNext() || iterator.Current.Name != expected)
            return null;
        var first = iterator.Current;
        return iterator.MoveNext() ? null : first;
    }
}
