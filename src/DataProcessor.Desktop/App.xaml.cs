using DataProcessor.Storage;
using DataProcessor.Workbooks;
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
        var dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Data Processor");
        services = new ServiceCollection()
            .AddSingleton(new LocalStore(Path.Combine(dataFolder, "studio.db")))
            .AddSingleton(new Diagnostics(Path.Combine(dataFolder, "diagnostics.log")))
            .AddSingleton<ShellViewModel>()
            .AddSingleton<WorkbookReader>()
            .AddSingleton<WorkbookExplorerService>()
            .AddTransient<WorkbookImportViewModel>()
            .AddSingleton<MainWindow>()
            .BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = services.GetRequiredService<MainWindow>();
        window.Activate();
    }
}
