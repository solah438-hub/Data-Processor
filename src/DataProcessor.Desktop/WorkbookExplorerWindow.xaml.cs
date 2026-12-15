using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Color = Windows.UI.Color;

namespace DataProcessor.Desktop;

public sealed record ExplorerLocation(string Name, string Path);
public sealed record ExplorerFileType(string Label, string? Extension);

public sealed record ExplorerEntry(string Name, string Path, bool IsFolder, string Extension, long Size, DateTime Modified)
{
    public string Glyph => IsFolder ? "\uE8B7" : Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) ? "\uE8A5" : "\uE9F9";
    public string SizeLabel => IsFolder ? "" : Size < 1024 ? $"{Size:N0} B" : Size < 1024 * 1024 ? $"{Size / 1024d:N0} KB" : $"{Size / (1024d * 1024):N1} MB";
    public string ModifiedLabel => Modified == DateTime.MinValue ? "" : Modified.ToString("g");
}

public sealed partial class WorkbookExplorerWindow : Window
{
    private readonly ExplorerRequest request;
    private readonly ExplorerPreferences preferences;
    private readonly Diagnostics diagnostics;
    private readonly bool showArtwork;
    private readonly nint ownerHandle;
    private readonly TaskCompletionSource<IReadOnlyList<string>> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> history = [];
    private IReadOnlyList<ExplorerEntry> entries = [];
    private IReadOnlyList<string> result = [];
    private CancellationTokenSource? navigation;
    private CancellationTokenSource? filtering;
    private string? directory;
    private int historyIndex = -1;
    private bool isLoading;
    private bool isClosed;
    private bool ownerWasEnabled;
    private bool folderReadable;
    private bool initialized;

    public WorkbookExplorerWindow(WindowId owner, ExplorerRequest request, ExplorerPreferences preferences, Diagnostics diagnostics, bool showArtwork)
    {
        this.request = request;
        this.preferences = preferences;
        this.diagnostics = diagnostics;
        this.showArtwork = showArtwork;
        ownerHandle = Win32Interop.GetWindowFromWindowId(owner);
        InitializeComponent();

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(ExplorerTitleBar);
            ExplorerTitleBar.Subtitle = request.Title;
            AppWindow.TitleBar.ButtonBackgroundColor = Color.FromArgb(0, 0, 0, 0);
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Color.FromArgb(0, 0, 0, 0);
            AppWindow.TitleBar.ButtonForegroundColor = Color.FromArgb(255, 234, 240, 241);
            AppWindow.TitleBar.ButtonInactiveForegroundColor = Color.FromArgb(255, 166, 177, 180);
        }
        else
            ExplorerTitleBar.Visibility = Visibility.Collapsed;

        AppWindow.Resize(new SizeInt32(1040, 690));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DataProcessor.ico"));
        if (ownerHandle != 0)
            SetWindowLongPtr(WinRT.Interop.WindowNative.GetWindowHandle(this), -8, ownerHandle);

        TypeFilter.ItemsSource = BuildFilters(request);
        TypeFilter.SelectedIndex = 0;
        TypeFilter.IsEnabled = !request.Folder;
        EntriesList.SelectionMode = EntriesGrid.SelectionMode = request.Multiple ? ListViewSelectionMode.Extended : ListViewSelectionMode.Single;
        ChooseButton.Content = request.Folder ? "Select folder" : "Open";
        ViewToggle.IsChecked = preferences.UseGrid;
        UpdateView();
        RefreshSidebar();
        AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Menu, () => _ = MoveHistoryAsync(-1));
        AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Menu, () => _ = MoveHistoryAsync(1));
        AddShortcut(VirtualKey.Up, VirtualKeyModifiers.Menu, () => _ = OpenParentAsync());
        AddShortcut(VirtualKey.D, VirtualKeyModifiers.Menu, () => { AddressBox.Focus(FocusState.Keyboard); AddressBox.SelectAll(); });
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard));
        AddShortcut(VirtualKey.F5, VirtualKeyModifiers.None, () => { if (directory is not null) _ = NavigateAsync(directory, addHistory: false); });
        AddShortcut(VirtualKey.Escape, VirtualKeyModifiers.None, Close);
        Closed += WindowClosed;
        initialized = true;
    }

    public Task<IReadOnlyList<string>> PickAsync()
    {
        ownerWasEnabled = ownerHandle != 0 && IsWindowEnabled(ownerHandle);
        if (ownerWasEnabled)
            EnableWindow(ownerHandle, false);

        try
        {
            Activate();
            var initial = request.InitialDirectory ?? preferences.Recent.FirstOrDefault() ??
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            _ = NavigateAsync(initial);
            return completion.Task;
        }
        catch
        {
            RestoreOwner();
            throw;
        }
    }

    private async Task NavigateAsync(string path, bool addHistory = true)
    {
        if (isClosed)
            return;

        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            StatusText.Text = "Enter a valid Windows folder path.";
            return;
        }

        navigation?.Cancel();
        filtering?.Cancel();
        using var operation = new CancellationTokenSource();
        navigation = operation;
        directory = path;
        if (addHistory && (historyIndex < 0 || !SamePath(history[historyIndex], path)))
        {
            history.RemoveRange(historyIndex + 1, history.Count - historyIndex - 1);
            history.Add(path);
            historyIndex = history.Count - 1;
        }

        BackButton.IsEnabled = historyIndex > 0;
        ForwardButton.IsEnabled = historyIndex >= 0 && historyIndex < history.Count - 1;
        UpButton.IsEnabled = Path.GetDirectoryName(path) is not null;
        AddressBox.Text = path;
        Breadcrumb.ItemsSource = Breadcrumbs(path);
        entries = [];
        SetEntries([]);
        EmptyArtwork.Visibility = Visibility.Collapsed;
        folderReadable = false;
        FavoriteButton.IsEnabled = false;
        isLoading = true;
        BusyRing.IsActive = true;
        BusyRing.Visibility = Visibility.Visible;
        StatusText.Text = "Loading folder…";
        UpdateChoose();

        try
        {
            var directoryEntries = await Task.Run(() => ReadDirectory(path, operation.Token), operation.Token);
            if (operation.IsCancellationRequested || isClosed)
                return;

            entries = directoryEntries;
            folderReadable = true;
            FavoriteButton.IsEnabled = true;
            UpdateFavorite();
            preferences.Recent.RemoveAll(recent => SamePath(recent, path));
            preferences.Recent.Insert(0, path);
            if (preferences.Recent.Count > 12)
                preferences.Recent.RemoveAt(12);
            RefreshSidebar();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!operation.IsCancellationRequested && !isClosed)
            {
                diagnostics.Error("Read explorer folder", error);
                StatusText.Text = error switch
                {
                    UnauthorizedAccessException or System.Security.SecurityException => "Windows denied access to this folder. Choose a different folder or use the Windows picker.",
                    DirectoryNotFoundException or DriveNotFoundException => "This folder or drive is unavailable.",
                    _ => "This folder could not be read. Check that the location is available."
                };
                EmptyArtwork.Visibility = showArtwork ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            if (ReferenceEquals(navigation, operation))
            {
                navigation = null;
                isLoading = false;
                BusyRing.IsActive = false;
                BusyRing.Visibility = Visibility.Collapsed;
                UpdateChoose();
                await ApplyFiltersAsync();
            }
        }
    }

    private IReadOnlyList<ExplorerEntry> ReadDirectory(string path, CancellationToken token)
    {
        var result = new List<ExplorerEntry>();
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            var folder = item is DirectoryInfo;
            if (!folder && (request.Folder || !request.Extensions.Contains(item.Extension, StringComparer.OrdinalIgnoreCase)))
                continue;

            try
            {
                result.Add(new ExplorerEntry(item.Name, item.FullName, folder, folder ? "" : item.Extension,
                    item is FileInfo file ? file.Length : 0, item.LastWriteTime));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException)
            {
                result.Add(new ExplorerEntry(item.Name, item.FullName, folder, folder ? "" : item.Extension, 0, DateTime.MinValue));
            }
        }

        return result;
    }

    private async Task ApplyFiltersAsync()
    {
        if (!initialized || isClosed || isLoading || !folderReadable)
            return;

        filtering?.Cancel();
        using var operation = new CancellationTokenSource();
        filtering = operation;
        var source = entries;
        var search = SearchBox.Text.Trim();
        var extension = (TypeFilter.SelectedItem as ExplorerFileType)?.Extension;
        var sort = SortBox.SelectedIndex;
        try
        {
            var visible = await Task.Run(() =>
            {
                var matching = source.Where(item => (item.IsFolder || extension is null || SamePath(item.Extension, extension)) &&
                    (search.Length == 0 || item.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)));
                var groups = matching.OrderByDescending(item => item.IsFolder);
                return (sort switch
                {
                    1 => groups.ThenByDescending(item => item.Modified),
                    2 => groups.ThenByDescending(item => item.Size),
                    3 => groups.ThenBy(item => item.Extension, StringComparer.CurrentCultureIgnoreCase),
                    _ => groups
                }).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }, operation.Token);

            if (operation.IsCancellationRequested || isClosed)
                return;
            SetEntries(visible);
            EmptyArtwork.Visibility = showArtwork && visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = visible.Length == 0 ? "No items match this folder and filter." : $"{visible.Length:N0} items";
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(filtering, operation))
                filtering = null;
        }
    }

    private void SetEntries(IReadOnlyList<ExplorerEntry> items)
    {
        EntriesList.ItemsSource = items;
        EntriesGrid.ItemsSource = items;
        UpdateChoose();
    }

    private ListViewBase ActiveView => preferences.UseGrid ? EntriesGrid : EntriesList;

    private void UpdateChoose()
    {
        if (ChooseButton is null || EntriesList is null || EntriesGrid is null)
            return;
        var selected = ActiveView.SelectedItems.OfType<ExplorerEntry>().ToArray();
        ChooseButton.IsEnabled = !isLoading && folderReadable && (request.Folder || selected.Any(entry => !entry.IsFolder) || selected.Length == 1);
    }

    private void UpdateView()
    {
        EntriesList.Visibility = preferences.UseGrid ? Visibility.Collapsed : Visibility.Visible;
        EntriesGrid.Visibility = preferences.UseGrid ? Visibility.Visible : Visibility.Collapsed;
        UpdateChoose();
    }

    private void ViewChanged(object sender, RoutedEventArgs args)
    {
        var selected = ActiveView.SelectedItems.ToArray();
        preferences.UseGrid = ViewToggle.IsChecked == true;
        var target = ActiveView;
        if (request.Multiple)
        {
            target.SelectedItems.Clear();
            foreach (var item in selected)
                target.SelectedItems.Add(item);
        }
        else
            target.SelectedItem = selected.FirstOrDefault();
        UpdateView();
    }

    private async Task ChooseAsync()
    {
        if (!ChooseButton.IsEnabled)
            return;

        var selected = ActiveView.SelectedItems.OfType<ExplorerEntry>().ToArray();
        if (request.Folder)
        {
            var path = selected.FirstOrDefault(item => item.IsFolder)?.Path ?? directory;
            if (path is not null && Directory.Exists(path))
                Finish([path]);
            else
                StatusText.Text = "That folder is no longer available.";
            return;
        }

        if (selected.Length == 1 && selected[0].IsFolder)
        {
            await NavigateAsync(selected[0].Path);
            return;
        }

        var files = selected.Where(item => !item.IsFolder).Select(item => item.Path).ToArray();
        if (files.Length > 0 && files.All(File.Exists))
            Finish(files);
        else
            StatusText.Text = "One or more selected files are no longer available.";
    }

    private async void NativeClicked(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            if (request.Folder)
            {
                if (await new FolderPicker(AppWindow.Id).PickSingleFolderAsync() is { } folder && !isClosed)
                    Finish([folder.Path]);
                return;
            }

            var picker = new FileOpenPicker(AppWindow.Id);
            foreach (var extension in request.Extensions)
                picker.FileTypeFilter.Add(extension);
            if (request.Multiple)
            {
                var files = await picker.PickMultipleFilesAsync();
                if (files is { Count: > 0 } && !isClosed)
                    Finish(files.Select(file => file.Path).ToArray());
            }
            else if (await picker.PickSingleFileAsync() is { } file && !isClosed)
                Finish([file.Path]);
        }
        catch (Exception error)
        {
            diagnostics.Error("Open Windows picker fallback", error);
            if (!isClosed)
                StatusText.Text = "The Windows picker could not be opened.";
        }
        finally
        {
            if (!isClosed)
                button.IsEnabled = true;
        }
    }

    private void DragFileOver(object sender, DragEventArgs args)
    {
        if (!request.Folder && args.DataView.Contains(StandardDataFormats.StorageItems))
            args.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void DropFiles(object sender, DragEventArgs args)
    {
        if (request.Folder || !args.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        var deferral = args.GetDeferral();
        try
        {
            var items = await args.DataView.GetStorageItemsAsync();
            var paths = items.OfType<StorageFile>().Where(file => request.Extensions.Contains(file.FileType, StringComparer.OrdinalIgnoreCase))
                .Select(file => file.Path).Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!isClosed && paths.Length > 0 && paths.Length == items.Count && (request.Multiple || paths.Length == 1))
                Finish(paths);
            else if (!isClosed)
                StatusText.Text = request.Multiple ? "Drop only files supported by this picker." : "Drop one supported file.";
        }
        catch (Exception error)
        {
            diagnostics.Error("Read dropped files", error);
            if (!isClosed)
                StatusText.Text = "The dropped files are unavailable.";
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void RefreshSidebar()
    {
        var places = new List<ExplorerLocation>();
        AddPlace(Environment.SpecialFolder.DesktopDirectory, "Desktop");
        AddPlace(Environment.SpecialFolder.MyDocuments, "Documents");
        foreach (var drive in DriveInfo.GetDrives())
            places.Add(new ExplorerLocation(drive.Name, drive.Name));
        PlacesList.ItemsSource = places;
        FavoritesList.ItemsSource = preferences.Favorites.Select(path => new ExplorerLocation(FolderName(path), path)).ToArray();
        RecentList.ItemsSource = preferences.Recent.Select(path => new ExplorerLocation(FolderName(path), path)).ToArray();

        void AddPlace(Environment.SpecialFolder folder, string label)
        {
            if (Environment.GetFolderPath(folder) is { Length: > 0 } path)
                places.Add(new ExplorerLocation(label, path));
        }
    }

    private void FavoriteClicked(object sender, RoutedEventArgs args)
    {
        if (directory is null || !folderReadable)
            return;
        if (preferences.Favorites.RemoveAll(path => SamePath(path, directory)) == 0)
            preferences.Favorites.Add(directory);
        RefreshSidebar();
        UpdateFavorite();
    }

    private void UpdateFavorite() => FavoriteButton.Content = preferences.Favorites.Any(path => SamePath(path, directory))
        ? "Remove favourite" : "Add favourite";

    private static IReadOnlyList<ExplorerLocation> Breadcrumbs(string path)
    {
        var result = new List<ExplorerLocation>();
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            result.Add(new ExplorerLocation(FolderName(current), current));
        result.Reverse();
        return result;
    }

    private static string FolderName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;
    private static bool SamePath(string? first, string? second) => StringComparer.OrdinalIgnoreCase.Equals(first, second);

    private Task MoveHistoryAsync(int offset)
    {
        var next = historyIndex + offset;
        if (next < 0 || next >= history.Count)
            return Task.CompletedTask;
        historyIndex = next;
        return NavigateAsync(history[next], addHistory: false);
    }

    private Task OpenParentAsync() => directory is not null && Path.GetDirectoryName(directory) is { } parent
        ? NavigateAsync(parent) : Task.CompletedTask;

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) => { args.Handled = true; action(); };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private async void BackClicked(object sender, RoutedEventArgs args) => await MoveHistoryAsync(-1);
    private async void ForwardClicked(object sender, RoutedEventArgs args) => await MoveHistoryAsync(1);
    private async void UpClicked(object sender, RoutedEventArgs args) => await OpenParentAsync();
    private async void GoClicked(object sender, RoutedEventArgs args) => await NavigateAsync(AddressBox.Text);
    private async void PlaceClicked(object sender, ItemClickEventArgs args) => await NavigateAsync(((ExplorerLocation)args.ClickedItem).Path);
    private async void BreadcrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args) => await NavigateAsync(((ExplorerLocation)args.Item).Path);
    private async void FilterChanged(object sender, RoutedEventArgs args) => await ApplyFiltersAsync();
    private async void ChooseClicked(object sender, RoutedEventArgs args) => await ChooseAsync();
    private void SelectedChanged(object sender, SelectionChangedEventArgs args) => UpdateChoose();
    private void CancelClicked(object sender, RoutedEventArgs args) => Close();

    private async void AddressKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await NavigateAsync(AddressBox.Text);
        }
    }

    private async void EntriesKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            if (ActiveView.SelectedItem is ExplorerEntry { IsFolder: true } folder)
                await NavigateAsync(folder.Path);
            else
                await ChooseAsync();
        }
    }

    private async void EntryDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        for (var element = args.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is not SelectorItem { Content: ExplorerEntry entry })
                continue;
            if (entry.IsFolder)
                await NavigateAsync(entry.Path);
            else if (request.Multiple)
                await ChooseAsync();
            else if (File.Exists(entry.Path))
                Finish([entry.Path]);
            break;
        }
    }

    private void Finish(IReadOnlyList<string> paths)
    {
        result = paths;
        Close();
    }

    private void WindowClosed(object sender, WindowEventArgs args)
    {
        isClosed = true;
        navigation?.Cancel();
        filtering?.Cancel();
        RestoreOwner();
        completion.TrySetResult(result);
    }

    private void RestoreOwner()
    {
        if (ownerWasEnabled)
        {
            EnableWindow(ownerHandle, true);
            SetForegroundWindow(ownerHandle);
            ownerWasEnabled = false;
        }
    }

    private static IReadOnlyList<ExplorerFileType> BuildFilters(ExplorerRequest request)
    {
        if (request.Folder)
            return [new ExplorerFileType("Folders", null)];

        return [new ExplorerFileType("All supported files", null), .. request.Extensions.Select(extension => new ExplorerFileType(extension.ToUpperInvariant(), extension))];
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll")]
    private static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
