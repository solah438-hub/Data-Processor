using CommunityToolkit.Mvvm.ComponentModel;
using DataProcessor.Workbooks;

namespace DataProcessor.Desktop;

public sealed class WorkbookImportViewModel(WorkbookReader reader, Diagnostics diagnostics) : ObservableObject
{
    private bool busy;
    private string message = "";
    private WorkbookInfo? workbook;

    public bool CanInteract => !busy;
    public WorkbookInfo? Workbook => workbook;
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    public async Task<IReadOnlyList<PreviewCell>?> ImportAsync(string path)
    {
        if (busy)
            return null;

        SetBusy(true);
        try
        {
            var (imported, preview) = await Task.Run(() =>
            {
                var info = reader.Inspect(path);
                return (info, reader.ReadPreview(info, DefaultWorksheet(info), CancellationToken.None));
            });
            workbook = imported;
            return preview;
        }
        catch (Exception exception)
        {
            ShowFileError(exception);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    public async Task<IReadOnlyList<PreviewCell>?> ReadSheetAsync(Worksheet worksheet)
    {
        if (busy || workbook is not { } imported)
            return null;

        SetBusy(true);
        try
        {
            return await Task.Run(() => reader.ReadPreview(imported, worksheet, CancellationToken.None));
        }
        catch (Exception exception)
        {
            ShowFileError(exception);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    public static Worksheet DefaultWorksheet(WorkbookInfo imported) =>
        imported.Worksheets.FirstOrDefault(sheet => !sheet.Hidden) ?? imported.Worksheets[0];

    public void ShowFileError(Exception exception)
    {
        diagnostics.Error("Open workbook preview", exception);
        Message = exception switch
        {
            UnauthorizedAccessException => "Windows denied access to the file.",
            FileNotFoundException or DirectoryNotFoundException => "The workbook is no longer available at that location.",
            InvalidDataException => "The workbook is damaged, encrypted, or uses a format this preview cannot read.",
            IOException => "The workbook could not be read. Close it in other apps if it is locked and try again.",
            NotSupportedException => "Choose an XLSX, XLSM or CSV file.",
            _ => "Data Processor could not read the workbook. Check the file format or try a different file."
        };
    }

    private void SetBusy(bool value)
    {
        busy = value;
        if (value)
            Message = "";
        OnPropertyChanged(nameof(CanInteract));
    }
}
