using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

public partial class SettingsWindow : Window
{
    private readonly CancellationTokenSource catalogCancellation = new();
    private bool downloadingCatalog;
    private int catalogRequest;

    private readonly string settingsDirectory;
    private readonly int originalThemeMode;
    public event EventHandler? FileAssociationsRequested;
    public int SelectedTheme => ThemeChoice.SelectedIndex;

    public SettingsWindow(string directory, int themeMode)
    {
        settingsDirectory = directory;
        originalThemeMode = themeMode;
        InitializeComponent();
        var options = AppSettings.LoadModelProcessing(directory);
        var maps = AppSettings.LoadMapProcessing(directory);
        var skybox = AppSettings.LoadSkyboxResize(directory);
        SkyboxResizeChoice.IsChecked = skybox.Enabled;
        SkyboxWidth.Text = skybox.Width.ToString();
        SkyboxHeight.Text = skybox.Height.ToString();
        MapChoice.IsChecked = maps.Enabled;
        MapPackChoice.IsChecked = maps.CreatePack;
        MapPackDirectory.Text = maps.PackDirectory;
        MapExclusions.Text = maps.ExclusionList;
        MapErrors.SelectedIndex = Enum.IsDefined(maps.OnErrors) ? (int)maps.OnErrors : 1;
        MapResChoice.IsChecked = maps.GenerateRes;
        MapListChoice.IsChecked = maps.ShowResourceList;
        MapCheckChoice.IsChecked = maps.CheckFiles;
        ThemeChoice.SelectedIndex = themeMode;
        AdditiveChoice.IsChecked = options.AssignAdditiveFlags;
        SplitChoice.IsChecked = options.SplitOverLimitModels;
        ExportChoice.IsChecked = options.AutomaticallyExportTextures;
        CleanupChoice.SelectedIndex = (int)options.TemporaryTextureCleanup;
        DdsConversionChoice.IsChecked = options.DdsConversionEnabled;
        DdsFormatChoice.SelectedIndex = (int)options.DdsOutputFormat;
        KeepDdsChoice.IsChecked = options.KeepDdsOriginal;
        RestoreChoice.IsChecked = options.RestoreModelTextures;
        UpdateCatalogStatus();
        Loaded += async (_, _) => await CheckCatalogVersionAsync();
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
    }

    private void Restore_Changed(object sender, RoutedEventArgs e)
    {
        if (TextureOptions is not null)
            TextureOptions.Visibility = RestoreChoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Map_Changed(object sender, RoutedEventArgs e)
    {
        if (MapOptions is not null)
            MapOptions.Visibility = MapChoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SkyboxResize_Changed(object sender, RoutedEventArgs e)
    {
        if (SkyboxSizeOptions is not null)
            SkyboxSizeOptions.Visibility = SkyboxResizeChoice.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void MapExclusions_Click(object sender, RoutedEventArgs e)
    {
        MapExclusionsButton.IsEnabled = false;
        MapExclusionsStatus.Text = "Downloading…";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            using var response = await client.GetAsync(
                "https://raw.githubusercontent.com/atmega1337/BSPmanager/refs/heads/main/backlistres.txt",
                HttpCompletionOption.ResponseHeadersRead, catalogCancellation.Token);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(catalogCancellation.Token);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            int count;
            while ((count = await input.ReadAsync(buffer, catalogCancellation.Token)) > 0)
            {
                if (output.Length + count > 4 * 1024 * 1024) throw new InvalidDataException("Exclusion list is too large.");
                output.Write(buffer, 0, count);
            }
            string content = new System.Text.UTF8Encoding(false, true).GetString(output.ToArray()).TrimStart('\uFEFF');
            var lines = content.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("//")).ToArray();
            if (lines.Length == 0) throw new InvalidDataException("Exclusion list is empty.");
            foreach (string line in lines) ModelTextureCatalog.NormalizePath(line);
            string path = Path.Combine(settingsDirectory, "backlistres.txt");
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Exclusion list path is a symbolic link.");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, string.Join("\n", lines) + "\n", new System.Text.UTF8Encoding(false), catalogCancellation.Token);
                catalogCancellation.Token.ThrowIfCancellationRequested();
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            MapExclusions.Text = "backlistres.txt";
            MapExclusionsStatus.Text = $"Downloaded ({lines.Length} entries)";
        }
        catch (OperationCanceledException) when (catalogCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or OperationCanceledException)
        { MapExclusionsStatus.Text = "Download failed: " + ex.Message; }
        finally { MapExclusionsButton.IsEnabled = true; }
    }

    private void Associations_Click(object sender, RoutedEventArgs e) => FileAssociationsRequested?.Invoke(this, EventArgs.Empty);

    private void ThemeChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized) return;
        int mode = ThemeChoice.SelectedIndex;
        if (Owner is MainWindow mainWindow)
            mainWindow.ApplyThemeMode(mode);
        else
            ThemeService.Apply(mode);
        WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
    }

    private void UpdateCatalogStatus()
    {
        string path = Path.Combine(settingsDirectory, "model-textures.json");
        bool exists = File.Exists(path);
        bool valid = false;
        string status = "Missing";
        if (exists)
        {
            try
            {
                ModelTextureCatalog.Load(settingsDirectory);
                valid = true;
                status = "Valid catalog";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException) { status = "Invalid catalog"; }
        }
        JsonStatus.Text = status;
        JsonStatus.Foreground = new SolidColorBrush(valid ? Color.FromRgb(46, 160, 83) : Color.FromRgb(228, 91, 91));
        JsonStatus.ToolTip = path;
        CatalogButton.Content = exists ? "Update JSON" : "Download JSON";
    }

    private async Task CheckCatalogVersionAsync()
    {
        if (downloadingCatalog) return;
        int request = ++catalogRequest;
        try
        {
            var local = await Task.Run(() => ModelTextureCatalog.Load(settingsDirectory), catalogCancellation.Token);
            if (request != catalogRequest || catalogCancellation.IsCancellationRequested) return;
            JsonStatus.Text = "Checking for updates…";
            var (online, _) = await ModelTextureCatalog.FetchAsync(catalogCancellation.Token);
            if (request != catalogRequest || downloadingCatalog || catalogCancellation.IsCancellationRequested) return;
            bool current = local.GeneratedAt == online.GeneratedAt;
            JsonStatus.Text = current ? "Latest version" : "Update required";
            JsonStatus.Foreground = new SolidColorBrush(current ? Color.FromRgb(46, 160, 83) : Color.FromRgb(228, 150, 35));
            JsonStatus.ToolTip = $"Local: {local.GeneratedAt:O}\nOnline: {online.GeneratedAt:O}";
            CatalogButton.Content = "Update JSON";
        }
        catch (OperationCanceledException) when (catalogCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (request != catalogRequest || catalogCancellation.IsCancellationRequested || downloadingCatalog) return;
            JsonStatus.Text = !File.Exists(Path.Combine(settingsDirectory, ModelTextureCatalog.FileName)) ? "Missing" :
                ex is InvalidDataException or JsonException or InvalidOperationException ? "Invalid catalog" : "Unable to check updates";
            JsonStatus.Foreground = new SolidColorBrush(Color.FromRgb(228, 150, 35));
            JsonStatus.ToolTip = ex.Message;
        }
    }

    private async void CatalogButton_Click(object sender, RoutedEventArgs e)
    {
        if (downloadingCatalog) return;
        downloadingCatalog = true;
        catalogRequest++;
        CatalogButton.IsEnabled = false;
        try
        {
            string target = Path.Combine(settingsDirectory, "model-textures.json");
            await ModelTextureCatalog.DownloadAsync(settingsDirectory, catalogCancellation.Token);
            UpdateCatalogStatus();
            JsonStatus.Text = "Latest version";
            var result = new JsonDownloadResultWindow($"Catalog saved to:{Environment.NewLine}{target}");
            result.Owner = this;
            result.ShowDialog();
        }
        catch (OperationCanceledException) when (catalogCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            var error = new JsonDownloadResultWindow("Could not download the JSON catalog:" + Environment.NewLine + ex.Message, isError: true);
            error.Owner = this;
            error.ShowDialog();
        }
        finally
        {
            downloadingCatalog = false;
            CatalogButton.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var skybox = new SkyboxResizeSettings { Enabled = SkyboxResizeChoice.IsChecked == true };
            if (!int.TryParse(SkyboxWidth.Text, out int width) || !int.TryParse(SkyboxHeight.Text, out int height) ||
                width is < 1 or > 4096 || height is < 1 or > 4096)
            {
                SaveError.Text = "Skybox width and height must be whole numbers from 1 to 4096.";
                return;
            }
            skybox.Width = width;
            skybox.Height = height;
            var maps = new MapProcessingSettings
            {
                Enabled = MapChoice.IsChecked == true,
                CreatePack = MapPackChoice.IsChecked == true,
                PackDirectory = MapPackDirectory.Text.Trim(),
                ExclusionList = MapExclusions.Text.Trim(),
                OnErrors = (MapPackErrorMode)MapErrors.SelectedIndex,
                GenerateRes = MapResChoice.IsChecked == true,
                ShowResourceList = MapListChoice.IsChecked == true,
                CheckFiles = MapCheckChoice.IsChecked == true
            };
            if (maps.PackDirectory.Length == 0 || maps.PackDirectory is "." or ".." ||
                maps.PackDirectory.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                new[] { "maps", "models", "sprites", "sound", "gfx" }.Contains(maps.PackDirectory, StringComparer.OrdinalIgnoreCase))
            {
                SaveError.Text = "Choose a separate folder name for map packs (for example, maps_pack).";
                return;
            }
            AppSettings.SavePreferences(settingsDirectory, SelectedTheme, new ModelProcessingSettings
            {
                AssignAdditiveFlags = AdditiveChoice.IsChecked == true,
                SplitOverLimitModels = SplitChoice.IsChecked == true,
                RestoreModelTextures = RestoreChoice.IsChecked == true,
                AutomaticallyExportTextures = ExportChoice.IsChecked == true,
                TemporaryTextureCleanup = (TextureCleanupMode)CleanupChoice.SelectedIndex,
                DdsConversionEnabled = DdsConversionChoice.IsChecked == true,
                DdsOutputFormat = (DdsOutputFormat)Math.Clamp(DdsFormatChoice.SelectedIndex, 0, 2),
                KeepDdsOriginal = KeepDdsChoice.IsChecked == true
            }, maps, skybox);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { SaveError.Text = "Could not save settings: " + ex.Message; }
    }

    private void Window_Closed(object sender, EventArgs e)
    {
        catalogCancellation.Cancel();
        if (DialogResult != true)
        {
            if (Owner is MainWindow mainWindow)
                mainWindow.ApplyThemeMode(originalThemeMode);
            else
                ThemeService.Apply(originalThemeMode);
        }
    }

    private void Authors_Click(object sender, RoutedEventArgs e) => ShowProjectInfo("authors");

    private void Changelog_Click(object sender, RoutedEventArgs e) => ShowProjectInfo("changelog");

    private void UsedProjects_Click(object sender, RoutedEventArgs e) => ShowProjectInfo("used");

    private void ShowProjectInfo(string section)
    {
        new ProjectInfoWindow(section) { Owner = this }.ShowDialog();
    }
}
