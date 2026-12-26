using System.Windows;
using System.Windows.Controls;

namespace Csopak.Wpf.Controls;

/// <summary>Shared selectable text surface for logs and conversion resource lists.</summary>
public partial class OperationTextPanel : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(OperationTextPanel),
        new PropertyMetadata(string.Empty, (owner, args) =>
            ((OperationTextPanel)owner).Editor.Text = (string?)args.NewValue ?? string.Empty));

    public OperationTextPanel() => InitializeComponent();

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public void ScrollToEnd() => Editor.ScrollToEnd();
}
