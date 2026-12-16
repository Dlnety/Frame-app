using Android.App;
using Android.Content;
using AndroidX.Core.Content;

namespace Kadr.Mobile;

[ContentProvider([ClipboardImageProvider.Authority], Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/clipboard_paths")]
public sealed class ClipboardImageProvider : FileProvider
{
    internal const string Authority = "app.kadr.scanstudio.clipboard";
}

internal static class MobileClipboard
{
    internal static async Task Copy(byte[] png)
    {
        var context = Application.Context;
        var clipboard = (ClipboardManager?)context.GetSystemService(Context.ClipboardService)
            ?? throw new InvalidOperationException("Буфер обмена недоступен.");
        var resolver = context.ContentResolver ?? throw new InvalidOperationException("Буфер обмена недоступен.");
        var directory = Directory.CreateDirectory(Path.Combine(context.CacheDir!.AbsolutePath, "copied-image"));
        var result = Path.Combine(directory.FullName, "Кадр.png");
        var temporary = Path.Combine(directory.FullName, "image.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, png);
            File.Move(temporary, result, overwrite: true);
        }
        finally { File.Delete(temporary); }

        using var sharedFile = new Java.IO.File(result);
        using var uri = FileProvider.GetUriForFile(context, ClipboardImageProvider.Authority, sharedFile);
        using var clip = ClipData.NewUri(resolver, "Кадр", uri);
        clipboard.PrimaryClip = clip;
    }
}
