using Foundation;
using UIKit;

namespace Kadr.Mobile;

internal static class MobileClipboard
{
    internal static Task Copy(byte[] png)
    {
        using var data = NSData.FromArray(png);
        UIPasteboard.General.SetData(data, "public.png");
        return Task.CompletedTask;
    }
}
