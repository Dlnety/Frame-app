using Foundation;
using Kadr.Core;
using PhotosUI;
using UIKit;

namespace Kadr.Mobile;

internal static class MobilePhotoPicker
{
    internal static async Task<(IScanDocument Document, Uri? SourceUri)?> Pick()
    {
        var presenter = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>()
            .SelectMany(scene => scene.Windows).FirstOrDefault(window => window.IsKeyWindow)?.RootViewController
            ?? throw new InvalidOperationException("Галерея недоступна.");
        while (presenter.PresentedViewController is { } next)
            presenter = next;

        using var options = new PHPickerConfiguration
        {
            Filter = PHPickerFilter.ImagesFilter,
            SelectionLimit = 1,
            PreferredAssetRepresentationMode = PHPickerConfigurationAssetRepresentationMode.Compatible
        };
        using var picker = new PHPickerViewController(options) { ModalInPresentation = true };
        using var receiver = new PhotoReceiver();
        picker.Delegate = receiver;
        presenter.PresentViewController(picker, true, null);
        var document = await receiver.Selection.Task;
        return document is null ? null : (document, null);
    }

    private sealed class PhotoReceiver : PHPickerViewControllerDelegate
    {
        internal TaskCompletionSource<IScanDocument?> Selection { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void DidFinishPicking(PHPickerViewController picker, PHPickerResult[] results)
        {
            picker.DismissViewController(true, null);
            if (results.FirstOrDefault()?.ItemProvider is not { } photo)
            {
                Selection.TrySetResult(null);
                return;
            }

            var supported = new[] { "public.jpeg", "public.png", "public.tiff",
                "com.compuserve.gif", "com.microsoft.bmp", "org.webmproject.webp", "public.heic", "public.heif" };
            string type = supported.FirstOrDefault(photo.RegisteredTypeIdentifiers.Contains) ?? "public.jpeg";
            string preferredName = photo.SuggestedName ?? "";
            photo.LoadFileRepresentation(type, (url, error) =>
            {
                try
                {
                    if (url?.Path is not { } path)
                        throw new IOException(error?.LocalizedDescription ?? "Не удалось прочитать фото.");
                    string name = string.IsNullOrWhiteSpace(preferredName)
                        ? Path.GetFileName(path)
                        : Path.HasExtension(preferredName) ? preferredName : preferredName + Path.GetExtension(path);
                    if (type is "public.heic" or "public.heif")
                    {
                        using var image = UIImage.FromFile(path);
                        using var png = image?.AsPNG() ?? throw new IOException("Не удалось прочитать фото.");
                        using var converted = png.AsStream();
                        Selection.TrySetResult(ScanDocument.Open(converted, name));
                    }
                    else
                    {
                        using var stream = File.OpenRead(path);
                        Selection.TrySetResult(ScanDocument.Open(stream, name));
                    }
                }
                catch (Exception exception) { Selection.TrySetException(exception); }
            });
        }
    }
}
