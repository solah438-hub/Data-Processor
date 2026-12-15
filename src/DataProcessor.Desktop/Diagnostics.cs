namespace DataProcessor.Desktop;

public sealed class Diagnostics(string path)
{
    public void Error(string operation, Exception exception)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {operation} {exception.GetType().Name} 0x{exception.HResult:X8}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
