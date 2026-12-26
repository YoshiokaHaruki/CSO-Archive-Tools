using System.Windows;
using System.Windows.Controls;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

/// <summary>One confirmation layout for every supported conversion.</summary>
public partial class ConversionPromptWindow : Window
{
    public ConversionPromptWindow(ConversionPresentation presentation, IReadOnlyList<string> paths)
    {
        InitializeComponent();
        Title = HeadingText.Text = presentation.Title;
        CountText.Text = string.Format(presentation.CountFormat, paths.Count);
        DescriptionText.Text = presentation.Description;
        ConvertButton.Content = presentation.Action;
        FileListText.Text = presentation.Operation + ":\n" + string.Join("\n", paths.Select(path => "  • " + path));
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
    }

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void List_Click(object sender, RoutedEventArgs e)
    {
        bool show = FileListText.Visibility != Visibility.Visible;
        DescriptionText.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        FileListText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ((Button)sender).Content = show ? "Hide list" : "Show list";
        Height = show ? 430 : 300;
    }
}
