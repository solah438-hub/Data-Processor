using System.Security.Cryptography;
using DataProcessor.Workbooks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataProcessor.Workbooks.Tests;

[TestClass]
public sealed class WorkbookTests
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"DataProcessor.Workbooks.Tests-{Guid.NewGuid():N}");

    [TestInitialize]
    public void SetUp() => Directory.CreateDirectory(directory);

    [TestCleanup]
    public void CleanUp() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    [DataRow(".xlsx", false)]
    [DataRow(".xlsm", true)]
    public void ExcelPreviewIsSparseAndDoesNotModifySource(string extension, bool macroEnabled)
    {
        var file = Path.Combine(directory, "input" + extension);
        MakeExcelFixture(file, macroEnabled);
        var originalHash = SHA256.HashData(File.ReadAllBytes(file));

        var reader = new WorkbookReader();
        var info = reader.Inspect(file);
        Assert.AreEqual(macroEnabled, info.HasMacros);
        Assert.AreEqual(2, info.Worksheets.Count);
        Assert.AreEqual("Products", info.Worksheets[0].Name);
        Assert.IsTrue(info.Worksheets[1].Hidden);

        var preview = reader.ReadPreview(info, info.Worksheets[0], CancellationToken.None);
        Assert.AreEqual("Coffee", preview.Single(cell => cell.Address == new CellAddress(1, 1)).Text);
        Assert.AreEqual("=3+4", preview.Single(cell => cell.IsFormula).Text);
        Assert.AreEqual("Tea", preview.Single(cell => cell.Address == new CellAddress(3, 2)).Text);
        Assert.IsFalse(preview.Any(cell => cell.Address == new CellAddress(2, 1)));
        Assert.IsFalse(preview.Any(cell => cell.Address.Row > WorkbookReader.PreviewRows));
        CollectionAssert.AreEqual(originalHash, SHA256.HashData(File.ReadAllBytes(file)));
    }

    [TestMethod]
    public void CsvPreviewPreservesBlankRowsAndQuotedFields()
    {
        var file = Path.Combine(directory, "input.csv");
        File.WriteAllText(file, "Name,Notes\r\n\r\n\"Coffee, ground\",\"A\r\nB\"\r\n,\"Says \"\"hello\"\"\"\r\n");

        var reader = new WorkbookReader();
        var info = reader.Inspect(file);
        var preview = reader.ReadPreview(info, info.Worksheets[0], CancellationToken.None);

        Assert.AreEqual("Coffee, ground", preview.Single(cell => cell.Address == new CellAddress(3, 1)).Text);
        Assert.AreEqual("A\r\nB", preview.Single(cell => cell.Address == new CellAddress(3, 2)).Text);
        Assert.AreEqual("Says \"hello\"", preview.Single(cell => cell.Address == new CellAddress(4, 2)).Text);
    }

    [TestMethod]
    public void TargetsSupportMixedScopesAndExcludedHeaders()
    {
        var targets = WorkbookTargets.Parse("B, 15, E10:C5, XFD1048576, G:H", excludeHeader: true);
        Assert.IsFalse(targets.Contains(new CellAddress(1, 2)));
        Assert.IsTrue(targets.Contains(new CellAddress(125, 2)));
        Assert.IsTrue(targets.Contains(new CellAddress(15, 100)));
        Assert.IsTrue(targets.Contains(new CellAddress(8, 4)));
        Assert.IsTrue(targets.Contains(new CellAddress(1_048_576, 16_384)));
        Assert.IsTrue(targets.Contains(new CellAddress(2, 8)));
        Assert.IsFalse(targets.Contains(new CellAddress(11, 4)));
        Assert.ThrowsExactly<FormatException>(() => WorkbookTargets.Parse("XFE1", excludeHeader: false));
        Assert.ThrowsExactly<FormatException>(() => WorkbookTargets.Parse("A1:B", excludeHeader: false));
    }

    [TestMethod]
    public void RejectsLegacyAndCorruptFiles()
    {
        var old = Path.Combine(directory, "input.xls");
        var damaged = Path.Combine(directory, "damaged.xlsx");
        File.WriteAllText(old, "legacy fixture");
        File.WriteAllText(damaged, "not a spreadsheet");
        var reader = new WorkbookReader();

        Assert.ThrowsExactly<NotSupportedException>(() => reader.Inspect(old));
        Assert.ThrowsExactly<InvalidDataException>(() => reader.Inspect(damaged));
    }

    private static void MakeExcelFixture(string path, bool macroEnabled)
    {
        using var document = SpreadsheetDocument.Create(path, macroEnabled
            ? SpreadsheetDocumentType.MacroEnabledWorkbook : SpreadsheetDocumentType.Workbook);
        var book = document.AddWorkbookPart();
        var strings = book.AddNewPart<SharedStringTablePart>();
        strings.SharedStringTable = new SharedStringTable(new SharedStringItem(new Text("Coffee")));
        var primary = book.AddNewPart<WorksheetPart>();
        primary.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(new SheetData(
            new Row(
                new Cell { CellReference = "A1", DataType = CellValues.SharedString, CellValue = new CellValue("0") },
                new Cell { CellReference = "C1", CellFormula = new CellFormula("3+4"), CellValue = new CellValue("7") }) { RowIndex = 1 },
            new Row(new Cell { CellReference = "B3", DataType = CellValues.InlineString,
                InlineString = new InlineString(new Run(new Text("Te")), new Run(new Text("a"))) }) { RowIndex = 3 },
            new Row(new Cell { CellReference = "A78", CellValue = new CellValue("99") }) { RowIndex = 78 }));
        var secondary = book.AddNewPart<WorksheetPart>();
        secondary.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(new SheetData());
        book.Workbook = new Workbook(new Sheets(
            new Sheet { Name = "Products", SheetId = 1, Id = book.GetIdOfPart(primary) },
            new Sheet { Name = "Archive", SheetId = 2, Id = book.GetIdOfPart(secondary), State = SheetStateValues.Hidden }));
    }
}
