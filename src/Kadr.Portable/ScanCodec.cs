using System.Numerics;
using System.Runtime.InteropServices;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdCodecs.Jpeg;
using Sdcb.SimdCodecs.Png;
using Sdcb.SimdCodecs.Tiff;

namespace Kadr.Core;

internal static class ScanCodec
{
    public static ScanImage Open(Stream input)
    {
        var file = Read(input);
        if (!ImageCodecs.TryReadInfo(file.Span, out var info) ||
            info.Format is not (ImageFormat.Jpeg or ImageFormat.Png or ImageFormat.Tiff or ImageFormat.Webp or ImageFormat.Bmp or ImageFormat.Gif))
            throw new InvalidDataException("Поддерживаются читаемые JPEG, PNG, TIFF, WebP, BMP и GIF.");

        var fullOptions = new DecodeOptions { ApplyOrientation = true };
        var (width, height) = fullOptions.GetOutputSize(info);
        bool highDepth = info.BitDepth > 8;
        ImageCodecs.TryReadMetadata(file.Span, out var sourceMetadata);
        // The working raster is RGB, so a profile for a CMYK or gray source cannot label it.
        var icc = sourceMetadata?.Icc ?? ReadOnlyMemory<byte>.Empty;
        if (icc.Length < 20 || !icc.Span.Slice(16, 4).SequenceEqual("RGB "u8))
            icc = default;
        byte[]? pngProfile = icc.IsEmpty ? null : icc.ToArray();
        double dpiX = info.Resolution?.DpiX ?? 0, dpiY = info.Resolution?.DpiY ?? 0;
        if (info.Orientation is ImageOrientation.Rotate90 or ImageOrientation.Rotate270 or ImageOrientation.Transpose or ImageOrientation.Transverse)
            (dpiX, dpiY) = (dpiY, dpiX);

        int maxSide = Math.Max(width, height), scale = 1;
        while (maxSide / scale > 2880)
            scale *= 2;
        var thumbnail = Decode(file.Span, info, fullOptions with { ScaleDenominator = scale });
        var preview = Reduce(thumbnail, ScanImage.PreviewLimit);
        var proxy = Reduce(thumbnail, 1440);
        var analysis = Reduce(proxy, 820);
        using var output = new MemoryStream();
        Encode(preview, output, ScanFormat.Png, true, false);
        string format = info.Format == ImageFormat.Webp ? "WebP" : info.Format.ToString().ToUpperInvariant();
        return new ScanImage(width, height, format, proxy, analysis, preview, output.ToArray(),
            () => scale == 1 && maxSide <= ScanImage.PreviewLimit ? preview : Decode(file.Span, info, fullOptions), Encode);

        void Encode(Raster raster, Stream destination, ScanFormat target, bool preview, bool swapAxes)
        {
            if (target == ScanFormat.Jpeg)
            {
                WriteJpeg(raster, destination, icc);
                return;
            }

            double x = preview ? 0 : swapAxes ? dpiY : dpiX;
            double y = preview ? 0 : swapAxes ? dpiX : dpiY;
            bool deep = highDepth && !preview && target is ScanFormat.Png or ScanFormat.Tiff;
            var format = target switch
            {
                ScanFormat.Tiff => ImageFormat.Tiff, ScanFormat.Bmp => ImageFormat.Bmp,
                ScanFormat.WebP => ImageFormat.Webp, ScanFormat.Gif => ImageFormat.Gif, _ => ImageFormat.Png
            };
            EncodeOptions? options = target switch
            {
                ScanFormat.Tiff => new TiffEncodeOptions { Page = new TiffPageOptions
                    { Compression = TiffCompression.Deflate, DpiX = x, DpiY = y, IccProfile = icc } },
                ScanFormat.Png => new PngWriteOptions { IccProfile = pngProfile, PhysicalDimensions = x > 0 && y > 0
                    ? new PngPhysicalDimensions((uint)Math.Round(x / .0254), (uint)Math.Round(y / .0254), true)
                    : null },
                _ => null
            };
            if (deep)
            {
                ImageCodecs.Encode(MemoryMarshal.AsBytes(raster.Values.AsSpan()), raster.Width, raster.Height,
                    PixelFormat.Rgba64, format, destination, options: options);
                return;
            }

            var bytes = GC.AllocateUninitializedArray<byte>(raster.Values.Length);
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)((raster.Values[i] + 128) / 257);
            ImageCodecs.Encode(bytes, raster.Width, raster.Height, PixelFormat.Rgba32, format, destination, options: options);
        }
    }

    private static void WriteJpeg(Raster raster, Stream destination, ReadOnlyMemory<byte> icc)
    {
        var rgb = GC.AllocateUninitializedArray<byte>(checked(raster.Width * raster.Height * 3));
        Parallel.For(0, raster.Height, y =>
        {
            var source = raster.Row(y);
            int offset = y * raster.Width * 3;
            foreach (var pixel in source)
            {
                rgb[offset++] = OnWhite(pixel.Red, pixel.Alpha);
                rgb[offset++] = OnWhite(pixel.Green, pixel.Alpha);
                rgb[offset++] = OnWhite(pixel.Blue, pixel.Alpha);
            }
        });
        ImageCodecs.Encode(rgb, raster.Width, raster.Height, PixelFormat.Rgb24, ImageFormat.Jpeg, destination,
            options: new JpegEncodeOptions { Quality = 95, Subsampling = JpegSubsampling.Chroma444,
                IccProfile = icc.IsEmpty ? null : icc });

        static byte OnWhite(ushort channel, ushort alpha) =>
            (byte)((65535 - ((65535u - channel) * alpha + 32767) / 65535 + 128) / 257);
    }

    private static ReadOnlyMemory<byte> Read(Stream input)
    {
        if (input.CanSeek)
        {
            var data = GC.AllocateUninitializedArray<byte>(checked((int)(input.Length - input.Position)));
            input.ReadExactly(data);
            return data;
        }

        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.TryGetBuffer(out var bytes) ? bytes.AsMemory() : buffer.ToArray();
    }

    private static Raster Decode(ReadOnlySpan<byte> file, ImageInfo info, DecodeOptions options)
    {
        var (width, height) = options.GetOutputSize(info);
        var raster = new Raster(width, height);
        if (!ImageCodecs.TryDecodeInto(file, MemoryMarshal.AsBytes(raster.Values.AsSpan()), checked(width * 8),
            PixelFormat.Rgba64, options))
            throw new InvalidDataException("Не удалось прочитать пиксели изображения.");
        return raster;
    }

    private static Raster Reduce(Raster input, int limit)
    {
        if (Math.Max(input.Width, input.Height) <= limit)
            return input;

        var (width, height) = Raster.FitSize(input.Width, input.Height, limit);
        var reduced = new Raster(width, height);
        Parallel.For(0, height, y =>
        {
            var row = reduced.Row(y);
            int top = y * input.Height / height, bottom = (y + 1) * input.Height / height;
            for (int x = 0; x < width; x++)
            {
                int left = x * input.Width / width, right = (x + 1) * input.Width / width;
                Vector4 sum = Vector4.Zero;
                for (int yy = top; yy < bottom; yy++)
                {
                    var source = input.Row(yy);
                    for (int xx = left; xx < right; xx++)
                        sum += source[xx].Premultiply();
                }
                row[x] = Pixel.FromPremultiplied(sum / ((bottom - top) * (right - left)));
            }
        });
        return reduced;
    }
}
