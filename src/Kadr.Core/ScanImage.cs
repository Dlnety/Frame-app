namespace Kadr.Core;

internal delegate void EncodeScan(Raster raster, Stream destination, ScanFormat format, bool preview, bool swapAxes);

internal sealed record ScanImage(
    int Width, int Height, string Format, Raster Proxy, Raster Analysis, Raster PreviewPixels,
    byte[] SourcePreview, Func<Raster> ReadSource, EncodeScan Encode)
{
    internal const int PreviewLimit = 2048;
}
