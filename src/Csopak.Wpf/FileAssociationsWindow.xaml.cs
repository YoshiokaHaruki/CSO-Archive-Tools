using System.Windows;
using Csopak.Wpf.Services;

namespace Csopak.Wpf;

internal enum FileAssociationAction
{
    None,
    Register,
    Unregister
}

public partial class FileAssociationsWindow : Window
{
    internal FileAssociationAction Action { get; private set; }

    public FileAssociationsWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowTitleBarTheme.Apply(this, ThemeService.CurrentDark);
    }

    private void Register_Click(object sender, RoutedEventArgs e)
    {
        Action = FileAssociationAction.Register;
        DialogResult = true;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        Action = FileAssociationAction.Unregister;
        DialogResult = true;
    }
}
