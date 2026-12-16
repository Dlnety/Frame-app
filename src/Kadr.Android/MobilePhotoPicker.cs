using Android.Provider;
using Kadr.Core;

namespace Kadr.Mobile;

internal static class MobilePhotoPicker
{
    internal static async Task<(IScanDocument Document, Uri? SourceUri)?> Pick()
    {
        var activity = MainActivity.Current ?? throw new InvalidOperationException("Галерея недоступна.");
        using var uri = await activity.PickPhoto();
        if (uri is null)
            return null;

        var resolver = activity.ContentResolver ?? throw new InvalidOperationException("Галерея недоступна.");
        var document = await Task.Run(() =>
        {
            string name = "Фото";
            using (var row = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null))
                if (row?.MoveToFirst() == true && row.GetString(0) is { Length: > 0 } displayName)
                    name = displayName;
            using var stream = resolver.OpenInputStream(uri) ?? throw new IOException("Не удалось прочитать фото.");
            return ScanDocument.Open(stream, name);
        });
        return (document, Uri.TryCreate(uri.ToString(), UriKind.Absolute, out var source) ? source : null);
    }
}
