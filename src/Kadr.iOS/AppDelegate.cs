using Avalonia;
using Avalonia.iOS;
using Foundation;
using UIKit;

namespace Kadr.Mobile;

[Register("AppDelegate")]
public sealed partial class AppDelegate : AvaloniaAppDelegate<MobileApp>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        base.CustomizeAppBuilder(builder).WithInterFont();

    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}
