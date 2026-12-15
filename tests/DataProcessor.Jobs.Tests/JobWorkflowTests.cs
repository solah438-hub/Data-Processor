using System.IO.Compression;
using DataProcessor.Cleaning;
using DataProcessor.Jobs;
using DataProcessor.Storage;
using DataProcessor.Workbooks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PdfSharp.Pdf.IO;

namespace DataProcessor.Jobs.Tests;

[TestClass]
public sealed class JobWorkflowTests
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"DataProcessor-JobTests-{Guid.NewGuid():N}");
    private LocalStore store = null!;
    private readonly WorkbookReader reader = new();
    private readonly WorkbookExporter exporter = new();

    [TestInitialize]
    public void Setup()
    {
        Directory.CreateDirectory(folder);
        store = new LocalStore(Path.Combine(folder, "studio.db"));
        store.Initialize();
    }

    [TestCleanup]
    public void TearDown()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(folder, true);
    }

    [TestMethod]
    public void PreviewDoesNotPersistAndReviewResumesFromSQLite()
    {
        var path = MakeCsv();
        var source = reader.Inspect(path);
        var processor = new JobProcessor(reader, store);
        var preview = processor.Analyze(source, source.Worksheets[0], Recipe(), save: false);
        Assert.IsNull(preview.Job);
        Assert.IsEmpty(store.ListJobs());

        var saved = processor.Analyze(source, source.Worksheets[0], Recipe(), save: true).Job!;
        var reopened = new LocalStore(Path.Combine(folder, "studio.db"));
        Assert.AreEqual(2, reopened.GetSummary(saved.Id).Pending);
        Assert.AreEqual(2, reopened.Review(saved.Id, "A3", ReviewAction.Accept, "House Coffee", identical: true));
        Assert.AreEqual(2, store.GetSummary(saved.Id).Accepted);
        Assert.AreEqual("House Coffee", store.ReadCorrections(saved.Id, ReviewStatus.Accepted).Last().FinalText);
        Assert.IsTrue(reopened.UndoReview(saved.Id));
        Assert.AreEqual(2, store.GetSummary(saved.Id).Pending);
        Assert.AreEqual(1, store.Review(saved.Id, "A3", ReviewAction.Reject));
        Assert.AreEqual(1, store.Review(saved.Id, "A4", ReviewAction.Ignore));
        Assert.AreEqual(0, store.AcceptHighConfidence(saved.Id));
        Assert.IsTrue(store.ReadAudit(saved.Id).Any(entry => entry.Action.Contains("undone", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void CsvExportKeepsPendingOriginalAndRollbackRestoresExactSource()
    {
        var source = MakeCsv();
        var job = Run(source);
        var digest = WorkbookExporter.HashFile(source);
        var service = new JobExportService(store, exporter);
        var output = Path.Combine(folder, "corrected.csv");
        var record = service.Export(job.Id, output);
        Assert.AreEqual(ExportState.Published, record.State);
        Assert.AreEqual(1, record.Applied);
        var exported = reader.Inspect(output);
        var cells = reader.ReadPreview(exported, exported.Worksheets[0], CancellationToken.None).ToDictionary(cell => cell.Address.ToString());
        Assert.AreEqual("Coffee", cells["A2"].Text);
        Assert.AreEqual("Caffee", cells["A3"].Text);
        Assert.AreEqual("A,B", cells["B2"].Text);
        Assert.AreEqual(digest, WorkbookExporter.HashFile(source));
        Assert.ThrowsExactly<IOException>(() => service.Export(job.Id, output));
        store.SetRolledBack(job.Id, true);
        var rolledBack = service.Export(job.Id, Path.Combine(folder, "restored.csv"));
        Assert.AreEqual(0, rolledBack.Applied);
        Assert.AreEqual(digest, WorkbookExporter.HashFile(rolledBack.Destination));
        Assert.AreEqual(record.Sha256, WorkbookExporter.HashFile(output));
    }

    [TestMethod]
    public void RecoveryPublishesOnlyVerifiedBytesAndRefusesChangedSource()
    {
        var source = MakeCsv();
        var job = Run(source);
        var service = new JobExportService(store, exporter);
        var journal = store.BeginExport(job.Id, job.Revision, Path.Combine(folder, "recovery.csv"), 1);
        var hash = exporter.Stage(source, job.SourceHash, job.WorksheetId, journal.StagePath,
            [new WorkbookEdit(new CellAddress(2, 1), "Cofee", "Coffee")]);
        store.UpdateExport(journal.Id, ExportState.Writing, ExportState.Verified, hash);
        File.Move(journal.StagePath, journal.Destination);  // Simulate termination after the atomic rename.
        Assert.AreEqual(ExportState.Published, service.Recover(job.Id, journal.Id).State);
        Assert.AreEqual(hash, WorkbookExporter.HashFile(journal.Destination));
        File.AppendAllText(source, "\r\nChanged");
        var newOutput = Path.Combine(folder, "invalid.csv");
        Assert.ThrowsExactly<InvalidOperationException>(() => service.Export(job.Id, newOutput));
        Assert.IsFalse(File.Exists(newOutput));
        Assert.IsFalse(File.Exists(store.ReadExports(job.Id).First().StagePath));
    }

    [TestMethod]
    public void CancelledAnalysisDoesNotLeaveAJobAndFormulaLikeCsvEditIsBlocked()
    {
        var source = MakeCsv();
        using var token = new CancellationTokenSource();
        token.Cancel();
        var workbook = reader.Inspect(source);
        Assert.Throws<OperationCanceledException>(() => new JobProcessor(reader, store).Analyze(workbook, workbook.Worksheets[0], Recipe(), true, token.Token));
        Assert.IsEmpty(store.ListJobs());
        var job = Run(source);
        store.Review(job.Id, "A3", ReviewAction.Accept, "=1+2");
        var output = Path.Combine(folder, "blocked.csv");
        Assert.ThrowsExactly<InvalidDataException>(() => new JobExportService(store, exporter).Export(job.Id, output));
        Assert.IsFalse(File.Exists(output));
    }

    [DataRow(false)]
    [DataRow(true)]
    [TestMethod]
    public void ExcelExportChangesOnlyTargetedWorksheetAndRetainsMacroPart(bool macro)
    {
        var extension = macro ? ".xlsm" : ".xlsx";
        var path = Path.Combine(folder, "source" + extension);
        using (var spreadsheet = SpreadsheetDocument.Create(path, macro ? SpreadsheetDocumentType.MacroEnabledWorkbook : SpreadsheetDocumentType.Workbook))
        {
            var book = spreadsheet.AddWorkbookPart();
            var primary = book.AddNewPart<WorksheetPart>();
            var other = book.AddNewPart<WorksheetPart>();
            var shared = book.AddNewPart<SharedStringTablePart>();
            shared.SharedStringTable = new SharedStringTable(new SharedStringItem(new Text("Cofee")));
            primary.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(new SheetData(new Row(
                new Cell { CellReference = "A2", DataType = CellValues.SharedString, CellValue = new CellValue("0") },
                new Cell { CellReference = "B2", CellFormula = new CellFormula("1+2"), CellValue = new CellValue("3") },
                PlainCell("C2", " Outside scope ")) { RowIndex = 2 }));
            other.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(new SheetData(new Row(PlainCell("A1", "Keep this sheet")) { RowIndex = 1 }));
            book.Workbook = new Workbook(new Sheets(
                new Sheet { Name = "Products", SheetId = 1, Id = book.GetIdOfPart(primary) },
                new Sheet { Name = "Archive", SheetId = 2, Id = book.GetIdOfPart(other), State = SheetStateValues.Hidden }));
            if (macro)
            {
                var vba = book.AddNewPart<VbaProjectPart>();
                using var fixture = new MemoryStream([1, 2, 3, 4]);
                vba.FeedData(fixture);
            }
        }

        var job = Run(path);
        var destination = Path.Combine(folder, "output" + extension);
        var record = new JobExportService(store, exporter).Export(job.Id, destination);
        Assert.AreEqual(1, record.Applied);
        Assert.AreEqual(job.SourceHash, WorkbookExporter.HashFile(path));
        using var original = ZipFile.OpenRead(path);
        using var updated = ZipFile.OpenRead(destination);
        var workbook = reader.Inspect(destination);
        Assert.AreEqual(macro, workbook.HasMacros);
        var changed = original.Entries.Where(entry =>
        {
            using var before = entry.Open();
            using var after = updated.GetEntry(entry.FullName)!.Open();
            return WorkbookExporter.HashStream(before) != WorkbookExporter.HashStream(after);
        }).Single();
        StringAssert.Contains(changed.FullName, "worksheets/");
        var preview = reader.ReadPreview(workbook, workbook.Worksheets[0], CancellationToken.None);
        Assert.AreEqual("Coffee", preview.Single(cell => cell.Address.ToString() == "A2").Text);
        Assert.AreEqual("=1+2", preview.Single(cell => cell.IsFormula).Text);
        Assert.AreEqual(" Outside scope ", preview.Single(cell => cell.Address.ToString() == "C2").Text);
    }

    [TestMethod]
    public void ReportsAreReadableInCsvExcelAndPdfAndCsvNeutralizesFormulaText()
    {
        var job = Run(MakeCsv());
        store.Review(job.Id, "A3", ReviewAction.Accept, "=1+2");
        var writer = new JobReportWriter(store);
        var csv = Path.Combine(folder, "report.csv");
        writer.Write(job.Id, csv);
        StringAssert.Contains(File.ReadAllText(csv), "\"'=1+2\"");
        var excel = Path.Combine(folder, "report.xlsx");
        writer.Write(job.Id, excel);
        using (var doc = SpreadsheetDocument.Open(excel, false))
        {
            Assert.AreEqual(6, doc.WorkbookPart!.Workbook!.Sheets!.Elements<Sheet>().Count());
            Assert.IsFalse(doc.WorkbookPart.WorksheetParts.SelectMany(part => part.Worksheet!.Descendants<CellFormula>()).Any());
        }
        if (OperatingSystem.IsWindows())
        {
            var pdf = Path.Combine(folder, "report.pdf");
            writer.Write(job.Id, pdf);
            using var report = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
            Assert.IsGreaterThan(0, report.PageCount);
        }
    }

    [TestMethod]
    public void ProfilesBatchAndBackupRunWithTheSameSelectedScope()
    {
        var first = MakeCsv();
        var second = Path.Combine(folder, "second.csv");
        File.Copy(first, second);
        var profiles = new ProcessingProfiles(store);
        profiles.Save(new ProcessingProfile("Products", "A", true, false, new CleaningOptions(), null));
        var profile = profiles.Read().Single(item => item.Name == "Products");
        var recipe = new JobRecipe(profile.Targets, profile.ExcludeHeader, profile.IncludeHidden, profile.Options, Recipe().Collection);
        var result = new BatchProcessor(reader, new JobProcessor(reader, store)).Process([first, second], "CSV data", recipe, 2);
        Assert.AreEqual(2, result.Saved);
        Assert.AreEqual(4, result.Items[0].Inspected);
        Assert.IsTrue(store.CheckIntegrity());
        var saved = Path.Combine(folder, "backup.db");
        store.Backup(saved);
        Assert.AreEqual(2, store.ClearHistory());
        Assert.IsEmpty(store.ListJobs());
        Assert.IsTrue(File.Exists(store.RestoreBackup(saved)));
        Assert.AreEqual(2, store.ListJobs().Count);
        Assert.AreEqual(4, profiles.Read().Count);
    }

    [TestMethod]
    public void DuplicateScanFindsExactNormalizedAndNearValues()
    {
        var path = Path.Combine(folder, "duplicates.csv");
        File.WriteAllText(path, "Name\r\nCoffee\r\nCoffee\r\nCOFFEE\r\n  Coffee\r\nCoffe\r\nTea\r\nTea\r\nCHOCOLATE\r\nChocolate\r\n");
        var workbook = reader.Inspect(path);
        var scan = new DuplicateAnalyzer(reader).Read(workbook, workbook.Worksheets[0], Recipe(), CancellationToken.None);
        Assert.IsTrue(scan.Findings.Any(item => item.Kind == "Whitespace or Unicode normalized" && item.Count == 4));
        Assert.IsTrue(scan.Findings.Any(item => item.Kind == "Near duplicate"));
        Assert.IsTrue(scan.Findings.Any(item => item.Kind == "Exact duplicate" && item.Count == 2));
        Assert.IsTrue(scan.Findings.Any(item => item.Kind == "Case-insensitive duplicate"));
    }

    private string MakeCsv()
    {
        var path = Path.Combine(folder, "input.csv");
        File.WriteAllText(path, "Product,Notes\r\nCofee,\"A,B\"\r\nCaffee,\"A\r\nB\"\r\nCaffee,Other\r\nTea,Leave\r\n");
        return path;
    }

    private ProcessingJob Run(string path)
    {
        var info = reader.Inspect(path);
        return new JobProcessor(reader, store).Analyze(info, info.Worksheets[0], Recipe(), true).Job!;
    }

    private static JobRecipe Recipe() => new("A", true, false, new CleaningOptions(), new CorrectionCollection("Products", ["Coffee"], []));
    private static Cell PlainCell(string address, string text) => new()
    {
        CellReference = address, DataType = CellValues.InlineString, InlineString = new InlineString(new Text(text) { Space = SpaceProcessingModeValues.Preserve })
    };
}
