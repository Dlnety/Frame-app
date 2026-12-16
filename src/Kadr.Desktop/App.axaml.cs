using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Kadr;

public sealed partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            bool showHelp = args is ["--help"] or ["-h"];
            string? path = args is ["--open", var selected] ? selected : showHelp ? null : args.FirstOrDefault();
            desktop.MainWindow = new MainWindow(path, showHelp);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
