using System.Globalization;
using System.Text;
using System.Xml;
using DataProcessor.Storage;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using Color = DocumentFormat.OpenXml.Spreadsheet.Color;
using Font = DocumentFormat.OpenXml.Spreadsheet.Font;
using Text = DocumentFormat.OpenXml.Spreadsheet.Text;
using Border = DocumentFormat.OpenXml.Spreadsheet.Border;
using Borders = DocumentFormat.OpenXml.Spreadsheet.Borders;

namespace DataProcessor.Jobs;

public sealed class JobReportWriter(LocalStore store)
{
    private static readonly string[] DetailHeaders = ["Worksheet", "Cell", "Original", "Proposed", "Approved value", "Status", "Confidence", "Dictionary word", "Reason"];
    private static readonly object PdfLock = new();
    private static bool pdfConfigured;

    public void Write(Guid jobId, string path)
    {
        var report = store.LoadReport(jobId);
        path = Path.GetFullPath(path);
        var format = Path.GetExtension(path).ToLowerInvariant();
        if (format is not (".xlsx" or ".csv" or ".pdf"))
            throw new NotSupportedException("Choose CSV, Excel, or PDF for a job report.");
        if (File.Exists(path))
            throw new IOException("A report already exists at this location.");

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.data-processor-report.tmp");
        var owned = false;
        try
        {
            using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                owned = true;
                switch (format)
                {
                    case ".csv": Csv(stream, report.Summary, report.Changes); break;
                    case ".xlsx": Excel(stream, report.Summary, report.Changes); break;
                    case ".pdf": Pdf(stream, report.Summary, report.Changes); break;
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
            owned = false;
        }
        finally
        {
            if (owned)
                File.Delete(temporary);
        }
    }

    private static IEnumerable<(string Field, string Value)> Overview(JobSummary summary)
    {
        var job = summary.Job;
        yield return ("Report", "Data Processor job report");
        yield return ("Job ID", job.Id.ToString("D"));
        yield return ("Saved revision", job.Revision.ToString(CultureInfo.InvariantCulture));
        yield return ("Source workbook", job.FileName);
        yield return ("Worksheet", job.Worksheet);
        yield return ("Created (UTC)", job.Created.UtcDateTime.ToString("u", CultureInfo.InvariantCulture));
        yield return ("Processing duration", $"{job.DurationMilliseconds:N0} ms");
        yield return ("Selected targets", job.Targets);
        yield return ("Dictionary", job.Dictionary ?? "None");
        yield return ("Job state", job.RolledBack ? "Rolled back" : "Active");
        yield return ("Text cells inspected", summary.Job.Inspected.ToString(CultureInfo.InvariantCulture));
        yield return ("Unchanged", summary.Unchanged.ToString(CultureInfo.InvariantCulture));
        yield return ("Automatic", summary.Automatic.ToString(CultureInfo.InvariantCulture));
        yield return ("Accepted", summary.Accepted.ToString(CultureInfo.InvariantCulture));
        yield return ("Pending verification", summary.Pending.ToString(CultureInfo.InvariantCulture));
        yield return ("Rejected", summary.Rejected.ToString(CultureInfo.InvariantCulture));
        yield return ("Ignored or restored", summary.Ignored.ToString(CultureInfo.InvariantCulture));
        yield return ("Changes eligible for workbook export", (job.RolledBack ? 0 : summary.Automatic + summary.Accepted).ToString(CultureInfo.InvariantCulture));
        yield return ("Cleaning options", job.Options);
    }

    private static string[] Detail(ProcessingJob job, JobCorrection change) =>
        [job.Worksheet, change.Address, change.Original, change.Suggested, change.FinalText ?? "", change.Status.ToString(),
         change.Confidence?.ToString("P1", CultureInfo.InvariantCulture) ?? "", change.DictionaryWord ?? "", change.Reason];

    private static void Csv(Stream stream, JobSummary summary, IReadOnlyList<JobCorrection> changes)
    {
        using var writer = new StreamWriter(stream, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" };
        WriteCsvRow(writer, ["Field", "Value"]);
        foreach (var (field, value) in Overview(summary))
            WriteCsvRow(writer, [field, value]);
        writer.WriteLine();
        WriteCsvRow(writer, DetailHeaders);
        foreach (var change in changes.OrderBy(change => change.Status))
            WriteCsvRow(writer, Detail(summary.Job, change));
    }

    internal static void WriteCsvRow(TextWriter writer, IEnumerable<string> fields)
    {
        var first = true;
        foreach (var value in fields)
        {
            if (!first)
                writer.Write(',');
            first = false;
            var trimmed = value.Normalize(NormalizationForm.FormKC).TrimStart();
            while (trimmed.Length > 0 && trimmed[0] is '\uFEFF' or '\u200B' or '\u2060' or '\u00AD')
                trimmed = trimmed[1..].TrimStart();
            writer.Write('"');
            if (value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n') ||
                (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@'))
                writer.Write('\'');
            writer.Write(value.Replace("\"", "\"\"", StringComparison.Ordinal));
            writer.Write('"');
        }
        writer.WriteLine();
    }

    private static void Excel(Stream stream, JobSummary summary, IReadOnlyList<JobCorrection> changes)
    {
        using var file = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook);
        var book = file.AddWorkbookPart();
        var sheets = new Sheets();
        book.Workbook = new Workbook(sheets);
        var styling = book.AddNewPart<WorkbookStylesPart>();
        styling.Stylesheet = new Stylesheet(
            new Fonts(new Font(new FontName { Val = "Calibri" }),
                new Font(new Bold(), new Color { Rgb = "FFC8F37C" }, new FontName { Val = "Calibri" })),
            new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }), new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                new Fill(new PatternFill(new ForegroundColor { Rgb = "FF1C2123" }, new BackgroundColor { Indexed = 64 }) { PatternType = PatternValues.Solid })),
            new Borders(new Border()),
            new CellStyleFormats(new CellFormat()),
            new CellFormats(new CellFormat(), new CellFormat { FontId = 1, FillId = 2, ApplyFont = true, ApplyFill = true },
                new CellFormat(new Alignment { WrapText = true, Vertical = VerticalAlignmentValues.Top }) { ApplyAlignment = true }));
        styling.Stylesheet.Save();
        uint sheetId = 0;
        AddSheet("Summary", ["Field", "Value"], Overview(summary).Select(item => new[] { item.Field, item.Value }), [35, 90]);
        foreach (var status in Enum.GetValues<ReviewStatus>())
            AddSheet(status == ReviewStatus.Pending ? "Pending verification" : status.ToString(), DetailHeaders,
                changes.Where(item => item.Status == status).Select(item => Detail(summary.Job, item)), [22, 12, 38, 38, 38, 18, 15, 24, 55]);
        book.Workbook.Save();

        void AddSheet(string name, string[] headings, IEnumerable<string[]> rows, double[] widths)
        {
            var part = book.AddNewPart<WorksheetPart>();
            sheets.Append(new Sheet { Id = book.GetIdOfPart(part), SheetId = ++sheetId, Name = name });
            using var writer = OpenXmlWriter.Create(part);
            writer.WriteStartElement(new Worksheet());
            writer.WriteElement(new SheetViews(new SheetView(new Pane { VerticalSplit = 1, TopLeftCell = "A2", State = PaneStateValues.Frozen }) { WorkbookViewId = 0 }));
            writer.WriteElement(new Columns(widths.Select((width, index) => new Column { Min = (uint)index + 1, Max = (uint)index + 1, Width = width, CustomWidth = true })));
            writer.WriteStartElement(new SheetData());
            writer.WriteElement(new Row(headings.Select(value => TextCell(value, 1))));
            var rowsWritten = 1;
            foreach (var row in rows)
            {
                if (++rowsWritten > CellAddressLimit)
                    throw new InvalidOperationException("The report exceeds Excel's row limit. Export a CSV report instead.");
                writer.WriteElement(new Row(row.Select(value => TextCell(value, 2))));
            }
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
    }

    private const int CellAddressLimit = 1_048_576;

    private static Cell TextCell(string value, uint style)
    {
        var valid = new string(value.Where(c => XmlConvert.IsXmlChar(c) || char.IsSurrogate(c)).ToArray());
        if (valid.Length > 32_767)
            valid = valid[..(char.IsHighSurrogate(valid[32_766]) ? 32_766 : 32_767)];
        return new Cell { DataType = CellValues.InlineString, StyleIndex = style, InlineString = new InlineString(new Text(valid) { Space = SpaceProcessingModeValues.Preserve }) };
    }

    private static void Pdf(Stream stream, JobSummary summary, IReadOnlyList<JobCorrection> changes)
    {
        lock (PdfLock)
        {
            if (!pdfConfigured)
            {
                if (OperatingSystem.IsWindows())
                    GlobalFontSettings.UseWindowsFontsUnderWindows = true;
                pdfConfigured = true;
            }
            var document = new Document();
            document.Info.Title = "Data Processor · Job report";
            document.Info.Author = "Ahmed Solah · Data Processor";
            var normal = document.Styles[StyleNames.Normal]!;
            normal.Font.Name = "Arial";
            normal.Font.Size = 9;
            normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(5);
            var section = document.AddSection();
            section.PageSetup.PageFormat = PageFormat.A4;
            section.PageSetup.TopMargin = Unit.FromCentimeter(1.9);
            section.PageSetup.BottomMargin = Unit.FromCentimeter(1.75);
            var header = section.Headers.Primary.AddParagraph("DATA PROCESSOR   /   JOB AUDIT");
            header.Format.Font.Bold = true;
            header.Format.Font.Color = MigraDoc.DocumentObjectModel.Color.FromRgb(43, 105, 54);
            var footer = section.Footers.Primary.AddParagraph("Data Processor   ·   Page ");
            footer.AddPageField();
            footer.Format.Alignment = ParagraphAlignment.Right;
            section.AddParagraph("Cleaning job report", StyleNames.Heading1);

            foreach (var (field, value) in Overview(summary))
            {
                var paragraph = section.AddParagraph();
                paragraph.AddFormattedText(field + "  ", TextFormat.Bold);
                AppendText(paragraph, value);
            }

            foreach (var group in changes.OrderBy(change => change.Status).GroupBy(change => change.Status))
            {
                section.AddParagraph(group.Key == ReviewStatus.Pending ? "Pending verification" : group.Key.ToString(), StyleNames.Heading2);
                foreach (var item in group)
                {
                    var heading = section.AddParagraph();
                    heading.AddFormattedText($"{summary.Job.Worksheet}  {item.Address}  {item.ConfidenceLabel}", TextFormat.Bold);
                    heading.Format.KeepWithNext = true;
                    var detail = section.AddParagraph();
                    AppendText(detail, $"Original  {item.Original}\nProposed  {item.Suggested}\n" +
                        (item.FinalText is { } approved ? $"Approved  {approved}\n" : "") +
                        (item.DictionaryWord is { } word ? $"Dictionary word  {word}\n" : "") + item.Reason);
                }
            }

            var renderer = new PdfDocumentRenderer { Document = document };
            renderer.RenderDocument();
            renderer.PdfDocument.Save(stream, closeStream: false);
        }
    }

    private static void AppendText(Paragraph paragraph, string value)
    {
        var lines = value.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            if (index != 0)
                paragraph.AddLineBreak();
            paragraph.AddText(lines[index].Replace('\t', ' '));
        }
    }
}
