using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Kadr;

public sealed partial class HelpWindow : Window
{
    public HelpWindow() => InitializeComponent();

    private void CloseClicked(object? sender, RoutedEventArgs e) => Close();
}
