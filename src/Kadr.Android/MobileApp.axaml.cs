using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Kadr.Mobile;

public sealed partial class MobileApp : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IActivityApplicationLifetime android)
            android.MainViewFactory = CreateWorkspace;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime mobile)
            mobile.MainView = CreateWorkspace();
        base.OnFrameworkInitializationCompleted();
    }

    private static ScanWorkspace CreateWorkspace() => new()
    {
        CopyImageOnPhone = MobileClipboard.Copy,
        PickPhotoOnPhone = MobilePhotoPicker.Pick
    };
}
