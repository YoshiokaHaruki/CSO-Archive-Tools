using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

public partial class ProjectInfoWindow : Window
{
    public ProjectInfoWindow(string section)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
        InfoTabs.SelectedIndex = section switch
        {
            "authors" => 0,
            "changelog" => 1,
            "used" => 2,
            _ => 0
        };
        WindowHeading.Text = section switch
        {
            "authors" => "Author(s)",
            "changelog" => "Changelog",
            "used" => "Used projects",
            _ => "Project information"
        };
        Title = WindowHeading.Text;
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, $"Could not open the link: {ex.Message}",
                "Could not open link", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        }
    }
}
