using DataProcessor.Storage;
using DataProcessor.Workbooks;
using DataProcessor.Jobs;
using DataProcessor.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace DataProcessor.Desktop;

public partial class App : Application
{
    private readonly ServiceProvider services;
    private MainWindow? window;

    public App()
    {
        InitializeComponent();
        var overrideFolder = Environment.GetEnvironmentVariable("DATA_PROCESSOR_APP_DATA");
        var dataFolder = string.IsNullOrWhiteSpace(overrideFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Data Processor")
            : Path.GetFullPath(overrideFolder);
        services = new ServiceCollection()
            .AddSingleton(new LocalStore(Path.Combine(dataFolder, "studio.db")))
            .AddSingleton(new Diagnostics(Path.Combine(dataFolder, "diagnostics.log")))
            .AddSingleton<ShellViewModel>()
            .AddSingleton<WorkbookReader>()
            .AddSingleton<WorkbookExporter>()
            .AddSingleton<JobProcessor>()
            .AddSingleton<JobExportService>()
            .AddSingleton<JobReportWriter>()
            .AddSingleton<ProcessingProfiles>()
            .AddSingleton<BatchProcessor>()
            .AddSingleton<DuplicateAnalyzer>()
            .AddSingleton<StudioSettings>()
            .AddSingleton(new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            .AddSingleton<GitHubReleaseUpdater>()
            .AddTransient<JobWorkspaceViewModel>()
            .AddSingleton<WorkbookExplorerService>()
            .AddTransient<WorkbookImportViewModel>()
            .AddSingleton<MainWindow>()
            .BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var diagnostics = services.GetRequiredService<Diagnostics>();
        try
        {
            window = services.GetRequiredService<MainWindow>();
            window.Activate();
        }
        catch (Exception error)
        {
            diagnostics.Error("Launch desktop workspace", error);
            throw;
        }
    }
}
