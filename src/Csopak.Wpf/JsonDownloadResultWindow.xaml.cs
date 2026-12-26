using System.Windows;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

public partial class JsonDownloadResultWindow : Window
{
    public JsonDownloadResultWindow(string message, string detail = "", bool isError = false)
    {
        InitializeComponent();
        if (isError) Title = HeadingText.Text = "JSON catalog download failed";
        MessageText.Text = message;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Close();
}
