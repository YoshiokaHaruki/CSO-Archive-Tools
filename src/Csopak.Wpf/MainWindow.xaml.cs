using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Csopak.Wpf.Models;
using Csopak.Wpf.Pak;
using Csopak.Wpf.Nar;
using Csopak.Wpf.Services;
using Microsoft.Win32;

namespace Csopak.Wpf;

public partial class MainWindow : Window
{
    private readonly List<ArchiveInfo> allArchives = [];
    private readonly ObservableCollection<ArchiveInfo> shownArchives = [];
    private readonly ObservableCollection<ResourceRow> shownResources = [];
    private readonly ObservableCollection<BreadcrumbPart> breadcrumbs = [];
    private readonly ResourceNavigator navigator = new();
    private readonly string settingsDirectory;
    private string currentDirectory = AppContext.BaseDirectory;
    private string? lastOpenedSourcePath;
    private string searchQuery = "";
    private string[] searchTerms = [];
    private string sortField = "";
    private int sortOrder;
    private int themeMode;
    private bool initialized;
    private bool resourceColumnsResized;
    private bool horizontalScrollUpdatePending;
    private bool rightGutterUpdatePending;
    private DependencyPropertyDescriptor? columnWidthDescriptor;
    private CancellationTokenSource? indexCancellation;

    public MainWindow() : this(AppContext.BaseDirectory) { }

    // A separate state directory also allows session restoration checks without changing user settings.
    public MainWindow(string settingsDirectory)
    {
        this.settingsDirectory = Path.GetFullPath(settingsDirectory);
        ThemeService.Apply(0);
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        TryLoadWindowIcon();
        ArchiveList.ItemsSource = shownArchives;
        ResourceGrid.ItemsSource = shownResources;
        BreadcrumbList.ItemsSource = breadcrumbs;
        ContentRendered += MainWindow_ContentRendered;
        ResourceGrid.SizeChanged += (_, _) =>
        {
            ScheduleHorizontalScrollUpdate();
            ScheduleRightGutterUpdate();
        };
        Closed += (_, _) =>
        {
            indexCancellation?.Cancel();
            UntrackColumnWidths();
        };
        initialized = true;
        if (Environment.GetCommandLineArgs().Contains("--startup-smoke"))
            Loaded += (_, _) => Application.Current.Shutdown(Icon is null ? 2 : 0);
        string? argument = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault();
        if (argument is not null && File.Exists(argument) &&
            IsArchivePath(argument))
            OpenSource(Path.GetDirectoryName(Path.GetFullPath(argument))!, Path.GetFullPath(argument), Path.GetFullPath(argument));
        else if (argument is not null && Directory.Exists(argument))
            OpenSource(argument, null, argument);
        else
        {
            string? savedSource = AppSettings.LoadLastOpenedSourcePath(settingsDirectory);
            string? savedArchive = AppSettings.LoadLastSelectedArchivePath(settingsDirectory);
            if (savedSource is not null && File.Exists(savedSource) && IsArchivePath(savedSource))
                OpenSource(Path.GetDirectoryName(savedSource)!, savedArchive ?? savedSource, savedSource);
            else if (savedSource is not null && Directory.Exists(savedSource))
                OpenSource(savedSource, savedArchive, savedSource);
            else
                OpenSource(AppSettings.LoadLastArchiveDirectory(settingsDirectory) ?? currentDirectory, savedArchive);
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("Csopak.Wpf.WindowIcon");
            if (stream is not null)
                Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        catch (Exception)
        {
            // A damaged icon must never prevent the archive browser from starting.
        }
    }

    private void OpenSource(string directory, string? preferredArchive, string? openedSourcePath = null)
    {
        indexCancellation?.Cancel();
        indexCancellation = new CancellationTokenSource();
        currentDirectory = Path.GetFullPath(directory);
        lastOpenedSourcePath = openedSourcePath is null ? currentDirectory : Path.GetFullPath(openedSourcePath);
        allArchives.Clear();
        shownArchives.Clear();
        shownResources.Clear();
        navigator.Reset();
        searchQuery = "";
        searchTerms = [];
        SearchBox.Text = "";
        sortField = "";
        sortOrder = 0;
        try
        {
            var paths = Directory.EnumerateFiles(currentDirectory, "*", SearchOption.TopDirectoryOnly)
                .Where(IsArchivePath).ToList();
            if (paths.Any(p => Path.GetExtension(p).Equals(".nar", StringComparison.OrdinalIgnoreCase)) &&
                Path.GetFileName(currentDirectory).Equals("Data", StringComparison.OrdinalIgnoreCase))
            {
                string packer = Path.Combine(currentDirectory, "Packer");
                if (Directory.Exists(packer))
                    paths.AddRange(Directory.EnumerateFiles(packer, "*.pak", SearchOption.TopDirectoryOnly));
            }
            if (paths.Count > 0)
            {
                try { AppSettings.SaveLastArchiveDirectory(settingsDirectory, currentDirectory); }
                catch (Exception settingsError) when (settingsError is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                try { AppSettings.SaveLastOpenedSourcePath(settingsDirectory, lastOpenedSourcePath); }
                catch (Exception settingsError) when (settingsError is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            }
            foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                allArchives.Add(new ArchiveInfo { Path = path, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc,
                    Kind = Path.GetExtension(path).Equals(".nar", StringComparison.OrdinalIgnoreCase) ? ArchiveKind.Nar : ArchiveKind.Pak });
            }
            bool pakCacheComplete = IndexReader.Load(settingsDirectory, allArchives);
            if (!pakCacheComplete)
                foreach (var group in allArchives.Where(a => a.Kind == ArchiveKind.Pak)
                             .GroupBy(a => Path.GetDirectoryName(Path.GetFullPath(a.Path))!, StringComparer.OrdinalIgnoreCase))
                    IndexReader.LoadLegacy(group.Key, group.ToList());
            bool narCacheComplete = NarIndexCache.Load(settingsDirectory, allArchives);
            foreach (var archive in allArchives.Where(a => a.Kind == ArchiveKind.Pak && a.IsIndexed))
                for (int i = 0; i < archive.Resources.Count; i++)
                    archive.Resources[i] = archive.Resources[i] with { ModifiedUtc = archive.ModifiedUtc, HasEntryTimestamp = false };
            int? savedTheme = AppSettings.LoadThemeMode(settingsDirectory);
            int? legacyTheme = savedTheme is null ? IndexReader.ReadLegacyTheme(settingsDirectory) : null;
            themeMode = savedTheme ?? legacyTheme ?? 0;
            if (savedTheme is null && legacyTheme is not null)
            {
                try { AppSettings.SaveThemeMode(settingsDirectory, themeMode); }
                catch (Exception settingsError) when (settingsError is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            }
            ThemeService.Apply(themeMode);
            ApplyTitleBarTheme();

            RefreshArchiveList(preferredArchive);
            int indexed = allArchives.Count(a => a.IsIndexed);
            StatusText.Text = allArchives.Count == 0
                ? "No PAK or NAR archives in this folder. Choose another folder or archive file."
                : $"{allArchives.Count} archives; {indexed} have a valid cached index.";
            UpdateArchiveLabels();
            _ = IndexMissingArchivesAsync(allArchives.ToList(), indexCancellation.Token, !pakCacheComplete || !narCacheComplete);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not open archive folder: {ex.Message}";
        }
    }

    private async Task IndexMissingArchivesAsync(List<ArchiveInfo> archives, CancellationToken cancellation, bool persistCaches)
    {
        var missing = archives.Where(a => !a.IsIndexed).ToList();
        if (missing.Count == 0 && !persistCaches) return;
        int failed = 0;
        for (int i = 0; i < missing.Count; i++)
        {
            if (cancellation.IsCancellationRequested) return;
            var archive = missing[i];
            StatusText.Text = $"Indexing {archive.FormatName} {i + 1}/{missing.Count}: {archive.Name}";
            try
            {
                var resources = await Task.Run(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (archive.Kind == ArchiveKind.Nar)
                        return NarArchive.ReadIndex(archive.Path);
                    var pak = new PakFile(File.ReadAllBytes(archive.Path), archive.Name);
                    pak.Parse();
                    var previous = archive.PreviousResources
                        .GroupBy(resource => resource.Path, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
                    bool hasHistory = previous.Count > 0;
                    bool comparableHistory = previous.Values.Any(resource => resource.ContentHash is { Length: 32 });
                    DateTime now = DateTime.UtcNow;
                    var result = new List<ResourceInfo>(pak.Entries.Count);
                    foreach (var entry in pak.Entries)
                    {
                        byte[]? hash = null;
                        try { hash = pak.ContentHash(entry); }
                        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or OverflowException) { }
                        previous.TryGetValue(entry.Path, out var old);
                        ResourceChangeKind change = ResourceChangeKind.None;
                        DateTime indexed = old?.IndexedUtc ?? archive.ModifiedUtc;
                        if (!hasHistory)
                        {
                            // Initial indexing establishes the baseline; it is not a change event.
                            indexed = archive.ModifiedUtc;
                        }
                        else if (comparableHistory && old is null)
                        {
                            change = ResourceChangeKind.New;
                            indexed = now;
                        }
                        else if (comparableHistory && old?.ContentHash is { Length: 32 } oldHash &&
                                 hash is { Length: 32 } && !oldHash.AsSpan().SequenceEqual(hash))
                        {
                            change = ResourceChangeKind.Edited;
                            indexed = now;
                        }
                        result.Add(entry.ToResourceInfo() with
                        {
                            ModifiedUtc = archive.ModifiedUtc,
                            IndexedUtc = indexed,
                            ChangeKind = change,
                            ContentHash = hash
                        });
                    }
                    return result;
                }, cancellation);
                if (cancellation.IsCancellationRequested) return;
                archive.Resources.AddRange(resources);
                archive.IsIndexed = true;
                if (ArchiveList.SelectedItem == archive || searchQuery.Length > 0) RefreshArchiveList();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { failed++; }
        }
        if (cancellation.IsCancellationRequested) return;
        try
        {
            await Task.Run(() =>
            {
                IndexReader.Save(settingsDirectory, archives);
                if (archives.Any(a => a.Kind == ArchiveKind.Nar && a.IsIndexed))
                    NarIndexCache.Save(settingsDirectory, archives);
            }, cancellation);
            if (!cancellation.IsCancellationRequested)
                StatusText.Text = $"{archives.Count(a => a.IsIndexed)}/{archives.Count} archives indexed; {failed} failed.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
                StatusText.Text = $"Index ready in memory, but an archive index cache could not be saved: {ex.Message}";
        }
    }

    private void RefreshArchiveList(string? preferredArchive = null)
    {
        string? previous = preferredArchive ?? (ArchiveList.SelectedItem as ArchiveInfo)?.Path;
        shownArchives.Clear();
        foreach (var archive in allArchives)
        {
            archive.MatchCount = searchTerms.Length == 0 ? 0 : archive.Resources.Count(MatchesSearch);
            if (searchQuery.Length == 0 || archive.MatchCount > 0) shownArchives.Add(archive);
        }
        ArchiveList.SelectedItem = shownArchives.FirstOrDefault(a =>
            Path.GetFullPath(a.Path).Equals(previous, StringComparison.OrdinalIgnoreCase)) ??
            shownArchives.FirstOrDefault(a => a.Name.Equals(Path.GetFileName(previous), StringComparison.OrdinalIgnoreCase)) ??
            shownArchives.FirstOrDefault();
        RefreshResources();
    }

    private void RefreshResources()
    {
        shownResources.Clear();
        var archive = ArchiveList.SelectedItem as ArchiveInfo;
        if (archive is not null && searchQuery.Length == 0) navigator.EnsureRoot(archive.Resources);
        UpdateBreadcrumbs(archive);
        if (archive is null)
        {
            ArchiveDetails.Text = "";
            ScheduleRightGutterUpdate();
            return;
        }
        ArchiveDetails.Text = $"{archive.Name}\nSize: {ByteSize.Format((ulong)archive.Size)}\nModified: {archive.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
        IReadOnlyList<ResourceRow> rows = searchQuery.Length > 0
            ? archive.Resources.Where(MatchesSearch)
                .Select(r => new ResourceRow { Name = ResourceNavigator.Normalize(r.Path), Kind = ResourceNavigator.KindOf(r.Path), Resource = r })
                .ToList()
            : navigator.Browse(archive.Resources);
        foreach (var row in SortRows(rows)) shownResources.Add(row);
        UpdateArchiveLabels();
        ScheduleRightGutterUpdate();
    }

    private void UpdateBreadcrumbs(ArchiveInfo? archive)
    {
        breadcrumbs.Clear();
        if (archive is null)
        {
            breadcrumbs.Add(new BreadcrumbPart("Resources", "", ""));
            return;
        }
        if (searchQuery.Length > 0)
        {
            breadcrumbs.Add(new BreadcrumbPart($"Search results for {searchQuery}", "", ""));
            return;
        }
        string[] parts = navigator.CurrentPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
            breadcrumbs.Add(new BreadcrumbPart(parts[i], string.Join('/', parts.Take(i + 1)), i == 0 ? "" : " › "));
    }

    private IEnumerable<ResourceRow> SortRows(IReadOnlyList<ResourceRow> rows)
    {
        if (sortOrder == 0) return rows;
        IEnumerable<ResourceRow> fixedRows = rows.Where(r => r.Kind == ResourceKind.Back);
        IEnumerable<ResourceRow> sorted = rows.Where(r => r.Kind != ResourceKind.Back);
        Func<ResourceRow, object> key = sortField switch
        {
            "Size" => r => r.Resource?.Size ?? 0,
            "Storage" => r => r.StorageText,
            "Modified" => r => r.ModifiedUtc?.Ticks ?? 0,
            "Indexed" => r => r.IndexedUtc?.Ticks ?? 0,
            "Change" => r => r.ChangeKind,
            _ => r => r.Name
        };
        sorted = sortOrder == 1 ? sorted.OrderBy(key) : sorted.OrderByDescending(key);
        return fixedRows.Concat(sorted);
    }

    private void Search_Click(object sender, RoutedEventArgs e) => RunSearch();
    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RunSearch(); e.Handled = true; }
    }
    private void RunSearch()
    {
        searchQuery = SearchBox.Text.Trim();
        searchTerms = searchQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        navigator.Reset();
        RefreshArchiveList();
        StatusText.Text = searchQuery.Length == 0 ? "Folder view." : $"{shownArchives.Count} archives match {searchQuery}.";
    }

    private bool MatchesSearch(ResourceInfo resource) => searchTerms.All(term =>
        term.Length > 1 && term[0] == '.'
            ? Path.GetExtension(resource.Path).Equals(term, StringComparison.OrdinalIgnoreCase)
            : resource.Path.Contains(term, StringComparison.OrdinalIgnoreCase));

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Open archive folder", InitialDirectory = currentDirectory };
        if (dialog.ShowDialog(this) == true) OpenSource(dialog.FolderName, null, dialog.FolderName);
    }
    private void OpenPak_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open archive", Filter = "CSO archives (*.pak;*.nar)|*.pak;*.nar|PAK archives (*.pak)|*.pak|NAR archives (*.nar)|*.nar", InitialDirectory = currentDirectory };
        if (dialog.ShowDialog(this) == true)
        {
            string path = Path.GetFullPath(dialog.FileName);
            OpenSource(Path.GetDirectoryName(path)!, path, path);
        }
    }

    private void FileAssociations_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new FileAssociationsWindow { Owner = sender as Window ?? this };
        if (dialog.ShowDialog() != true) return;

        try
        {
            if (dialog.Action == FileAssociationAction.Register)
            {
                FileAssociationService.Register();
                StatusText.Text = "CSO Archive Tools was added to Windows Open With for .pak and .nar files.";
            }
            else if (dialog.Action == FileAssociationAction.Unregister)
            {
                FileAssociationService.Unregister();
                StatusText.Text = "CSO Archive Tools file type registrations were removed.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            StatusText.Text = $"Could not update Windows file associations: {ex.Message}";
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => OpenSource(currentDirectory, (ArchiveList.SelectedItem as ArchiveInfo)?.Path, lastOpenedSourcePath);
    private void ArchiveList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        navigator.Reset();
        RefreshResources();
        UpdateArchiveLabels();
        if (ArchiveList.SelectedItem is ArchiveInfo selected)
        {
            // In file mode the selected archive becomes the new source. In folder mode
            // retain the folder so the complete archive set is restored next time.
            if (lastOpenedSourcePath is not null && File.Exists(lastOpenedSourcePath))
                lastOpenedSourcePath = selected.Path;
            try { AppSettings.SaveArchiveSession(settingsDirectory, lastOpenedSourcePath ?? currentDirectory, selected.Path); }
            catch (Exception settingsError) when (settingsError is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { StatusText.Text = $"Could not save the selected archive: {settingsError.Message}"; }
        }
    }
    private void ResourceGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResourceGrid.SelectedItem is not ResourceRow row || searchQuery.Length > 0) return;
        if (row.Kind == ResourceKind.Back && navigator.CanGoBack) navigator.Back();
        else if (row.Kind == ResourceKind.Folder && row.FolderPath is not null) navigator.Open(row.FolderPath);
        else return;
        RefreshResources();
    }
    private void ResourceGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ResourceGrid.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Back && searchQuery.Length == 0 && navigator.CanGoBack)
        {
            navigator.Back();
            RefreshResources();
            e.Handled = true;
        }
    }
    private void Breadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (searchQuery.Length > 0 || sender is not Button { Tag: string path } || path.Length == 0) return;
        navigator.NavigateTo(path);
        RefreshResources();
    }
    private void ResourceGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        string clicked = e.Column.SortMemberPath;
        if (clicked == sortField) sortOrder = (sortOrder + 1) % 3;
        else { sortField = clicked; sortOrder = 1; }
        foreach (var column in ResourceGrid.Columns) column.SortDirection = null;
        e.Column.SortDirection = sortOrder switch { 1 => ListSortDirection.Ascending, 2 => ListSortDirection.Descending, _ => null };
        RefreshResources();
    }
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(settingsDirectory, themeMode) { Owner = this };
        dialog.FileAssociationsRequested += (_, _) => FileAssociations_Click(dialog, new RoutedEventArgs());
        if (dialog.ShowDialog() != true) return;
        themeMode = dialog.SelectedTheme;
        ThemeService.Apply(themeMode);
        ApplyTitleBarTheme();
    }

    internal void ApplyThemeMode(int mode)
    {
        themeMode = mode;
        ThemeService.Apply(mode);
        ApplyTitleBarTheme();
    }

    private void ApplyTitleBarTheme() => WindowTitleBarTheme.Apply(this, ThemeService.IsDark(themeMode));

    private void MainWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= MainWindow_ContentRendered;
        ApplyScrollbarStyle();
        var resourceViewer = FindDescendant<ScrollViewer>(ResourceGrid);
        if (resourceViewer is not null)
            resourceViewer.ScrollChanged += (_, _) => ScheduleRightGutterUpdate();
        ScheduleRightGutterUpdate();
        // Register after initial layout so automatic star-column sizing is not mistaken for a user resize.
        columnWidthDescriptor = DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn));
        if (columnWidthDescriptor is null) return;
        foreach (var column in ResourceGrid.Columns)
            columnWidthDescriptor.AddValueChanged(column, ResourceColumnWidthChanged);
        if (Environment.GetCommandLineArgs().Contains("--scrollbar-smoke"))
            _ = VerifyHorizontalScrollBarAsync();
        if (Environment.GetCommandLineArgs().Contains("--layout-smoke"))
            _ = VerifyLayoutAsync();
    }

    private async Task VerifyLayoutAsync()
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var viewer = FindDescendant<ScrollViewer>(ResourceGrid);
        bool resourceScrollVisible = viewer?.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        var archiveBar = FindDescendants<ScrollBar>(ArchiveList).FirstOrDefault(b => b.Orientation == Orientation.Vertical);
        int result = 0;
        if (Math.Abs(ResourceGrid.Margin.Right - (resourceScrollVisible ? 0 : 8)) > 0.1) result |= 1;
        if (archiveBar is { Visibility: Visibility.Visible } && Math.Abs(archiveBar.ActualWidth - 8) > 0.1) result |= 2;
        Application.Current.Shutdown(result);
    }

    private void ApplyScrollbarStyle()
    {
        var style = (Style)FindResource("SlimScrollBar");
        foreach (var bar in FindDescendants<ScrollBar>(ArchiveList).Concat(FindDescendants<ScrollBar>(ResourceGrid)))
        {
            bar.Style = style;
            // WPF's default ScrollViewer also gives bars a 17 px minimum size.
            if (bar.Orientation == Orientation.Vertical)
            {
                bar.MinWidth = 0;
                bar.Width = 8;
            }
            else
            {
                bar.MinHeight = 0;
                bar.Height = 8;
            }
        }
    }

    private void ScheduleRightGutterUpdate()
    {
        if (rightGutterUpdatePending) return;
        rightGutterUpdatePending = true;
        Dispatcher.BeginInvoke(() =>
        {
            rightGutterUpdatePending = false;
            var viewer = FindDescendant<ScrollViewer>(ResourceGrid);
            double right = viewer?.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 0 : 8;
            if (Math.Abs(ResourceGrid.Margin.Right - right) > 0.1)
                ResourceGrid.Margin = new Thickness(0, 0, right, 0);
        }, DispatcherPriority.Loaded);
    }

    private async Task VerifyHorizontalScrollBarAsync()
    {
        try
        {
            var viewer = FindDescendant<ScrollViewer>(ResourceGrid);
            if (viewer is null) { Application.Current.Shutdown(3); return; }
            bool initialHidden = viewer.ComputedHorizontalScrollBarVisibility != Visibility.Visible;
            var column = ResourceGrid.Columns[0];
            var originalWidth = column.Width;
            column.Width = new DataGridLength(2000);
            ResourceGrid.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool shownAfterResize = viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible;
            int diagnostics = (resourceColumnsResized ? 0 : 8)
                | (ScrollViewer.GetHorizontalScrollBarVisibility(ResourceGrid) == ScrollBarVisibility.Auto ? 0 : 16)
                | (ResourceGrid.Columns.Sum(c => c.ActualWidth) > viewer.ViewportWidth + 2 ? 0 : 32)
                | (viewer.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto ? 0 : 64)
                | (viewer.ScrollableWidth > 0 ? 0 : 128);
            var bars = FindDescendants<ScrollBar>(ArchiveList).Concat(FindDescendants<ScrollBar>(ResourceGrid)).ToList();
            if (bars.Count == 0 || bars.Any(b => !ReferenceEquals(b.Style, FindResource("SlimScrollBar"))))
                diagnostics |= 256;
            column.Width = originalWidth;
            ResourceGrid.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            bool hiddenAfterReset = viewer.ComputedHorizontalScrollBarVisibility != Visibility.Visible;
            Application.Current.Shutdown((initialHidden ? 0 : 1) | (shownAfterResize ? 0 : 2) | (hiddenAfterReset ? 0 : 4) | diagnostics);
        }
        catch { Application.Current.Shutdown(5); }
    }

    private void UntrackColumnWidths()
    {
        if (columnWidthDescriptor is null) return;
        foreach (var column in ResourceGrid.Columns)
            columnWidthDescriptor.RemoveValueChanged(column, ResourceColumnWidthChanged);
    }

    private void ResourceColumnWidthChanged(object? sender, EventArgs e)
    {
        resourceColumnsResized = true;
        ScheduleHorizontalScrollUpdate();
    }

    private void ScheduleHorizontalScrollUpdate()
    {
        if (horizontalScrollUpdatePending || !resourceColumnsResized) return;
        horizontalScrollUpdatePending = true;
        Dispatcher.BeginInvoke(() =>
        {
            horizontalScrollUpdatePending = false;
            var viewer = FindDescendant<ScrollViewer>(ResourceGrid);
            double viewport = viewer?.ViewportWidth ?? ResourceGrid.ActualWidth;
            double columns = ResourceGrid.Columns.Where(c => c.Visibility == Visibility.Visible).Sum(c => c.ActualWidth);
            var visibility = columns > viewport + 2 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            if (ScrollViewer.GetHorizontalScrollBarVisibility(ResourceGrid) != visibility)
                ScrollViewer.SetHorizontalScrollBarVisibility(ResourceGrid, visibility);
        }, DispatcherPriority.Loaded);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
        => FindDescendants<T>(root).FirstOrDefault();

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    private void ExtractSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ArchiveList.SelectedItem is not ArchiveInfo archive || !archive.IsIndexed) return;
        var selected = new HashSet<int>();
        foreach (ResourceRow row in ResourceGrid.SelectedItems.OfType<ResourceRow>())
        {
            if (row.Resource is not null) selected.Add(row.Resource.Index);
            if (row.Kind == ResourceKind.Folder && row.FolderPath is not null)
            {
                string prefix = row.FolderPath.TrimEnd('/') + "/";
                foreach (var resource in archive.Resources.Where(r => ResourceNavigator.Normalize(r.Path)
                             .StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    selected.Add(resource.Index);
            }
        }
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Select one or more files or folders in Resources first.", "Nothing selected",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        StartExtraction([ToExtractionTarget(archive, selected)]);
    }

    private void ExtractCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (ArchiveList.SelectedItem is not ArchiveInfo archive || !archive.IsIndexed) return;
        StartExtraction([ToExtractionTarget(archive)]);
    }

    private void ExtractAll_Click(object sender, RoutedEventArgs e)
    {
        if (allArchives.Count == 0) return;
        if (allArchives.Any(a => !a.IsIndexed))
        {
            MessageBox.Show(this, "Please wait for indexing to finish before extracting all archives.",
                "Indexing in progress", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        StartExtraction(allArchives.Select(a => ToExtractionTarget(a)).ToList());
    }

    private static ExtractionTarget ToExtractionTarget(ArchiveInfo archive, IReadOnlySet<int>? selected = null) =>
        new(archive.Path, archive.Size, archive.ModifiedUtc, archive.Resources.Count, archive.Kind, selected);

    private void StartExtraction(IReadOnlyList<ExtractionTarget> targets)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose folder for extracted resources",
            InitialDirectory = AppContext.BaseDirectory
        };
        if (dialog.ShowDialog(this) != true) return;
        var textureArchives = allArchives.Select(a => new TextureArchive(a.Path, a.Size, a.ModifiedUtc, a.Kind,
            a.Resources.ToArray())).ToArray();
        var window = new ExtractionWindow(targets, dialog.FolderName, textureArchives, settingsDirectory) { Owner = this };
        window.ShowDialog();
        StatusText.Text = $"Extraction output: {dialog.FolderName}";
    }

    private static bool IsArchivePath(string path) =>
        Path.GetExtension(path).Equals(".pak", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".nar", StringComparison.OrdinalIgnoreCase);

    private void UpdateArchiveLabels()
    {
        if (!initialized || ArchiveHeading is null) return;
        bool hasPak = allArchives.Any(a => a.Kind == ArchiveKind.Pak);
        bool hasNar = allArchives.Any(a => a.Kind == ArchiveKind.Nar);
        ArchiveHeading.Text = hasPak && hasNar ? "ARCHIVES" : hasNar ? "NAR ARCHIVES" : "PAK ARCHIVES";
        ExtractAllLabel.Text = hasPak && hasNar ? "Extract all archives" : hasNar ? "Extract all NARs" : "Extract all PAKs";
        var selected = ArchiveList.SelectedItem as ArchiveInfo;
        ExtractCurrentLabel.Text = $"Extract current {selected?.FormatName ?? (hasNar && !hasPak ? "NAR" : "PAK")}";
    }
}

public sealed record BreadcrumbPart(string Label, string Path, string Prefix);
