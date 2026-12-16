using Avalonia.Controls;
using Avalonia.Input;

namespace Kadr;

public sealed partial class MainWindow : Window
{
    private HelpWindow? helpWindow;

    public MainWindow() : this(null, false) { }

    public MainWindow(string? initialPath, bool showHelp)
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(initialPath))
                await Workspace.OpenPath(initialPath);
            if (showHelp)
                await ShowHelp();
        };
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
            return;
        if (e.Key == Key.F1)
        {
            e.Handled = true;
            await ShowHelp();
            return;
        }
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!e.KeyModifiers.HasFlag(primary))
            return;

        switch (e.Key)
        {
            case Key.O:
                e.Handled = true;
                await Workspace.PickScan();
                break;
            case Key.E:
                e.Handled = true;
                await Workspace.Export();
                break;
            case Key.C when FocusManager?.GetFocusedElement() is not TextBox:
                e.Handled = true;
                await Workspace.Copy();
                break;
        }
    }

    private async Task ShowHelp()
    {
        if (helpWindow is not null)
            return;
        helpWindow = new HelpWindow();
        try { await helpWindow.ShowDialog(this); }
        finally { helpWindow = null; }
    }
}
