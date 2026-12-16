using ImageMagick;

namespace Kadr.Core;

internal static class ScanCodec
{
    static ScanCodec() => ResourceLimits.Disk = 0;

    public static ScanImage Open(Stream stream)
    {
        using var image = Read(stream);
        string format = image.Format switch
        {
            MagickFormat.Jpeg => "JPEG",
            MagickFormat.Tiff or MagickFormat.Tiff64 => "TIFF",
            MagickFormat.WebP => "WebP",
            _ => image.Format.ToString().ToUpperInvariant()
        };
        uint depth = image.Depth > 8 ? 16u : 8u;
        image.AutoOrient();
        if (image.ColorSpace is not (ColorSpace.sRGB or ColorSpace.RGB) && !image.TransformColorSpace(ColorProfiles.SRGB))
            image.ColorSpace = ColorSpace.sRGB;
        var density = image.Density;
        var profile = image.GetColorProfile();
        var source = FromImage(image);
        var proxy = Math.Max(source.Width, source.Height) > 1440 ? Resize(image, 1440) : source;
        using var preview = new MemoryStream();
        Write(image, preview, ScanFormat.Png, 8);
        var analysis = Math.Max(proxy.Width, proxy.Height) > 820 ? Resize(image, 820) : proxy;

        return new ScanImage(source.Width, source.Height, format, proxy, analysis, source, preview.ToArray(), () => source, Encode);

        void Encode(Raster raster, Stream output, ScanFormat target, bool isPreview, bool swapAxes)
        {
            var settings = new PixelReadSettings((uint)raster.Width, (uint)raster.Height, StorageType.Quantum, PixelMapping.RGBA);
            using var converted = new MagickImage();
            converted.ReadPixels(raster.Values, settings);
            if (!isPreview)
                converted.Density = swapAxes ? new Density(density.Y, density.X, density.Units) : density;
            if (profile is not null)
                converted.SetProfile(profile);
            Write(converted, output, target, isPreview ? 8u : depth);
        }
    }

    private static Raster Resize(MagickImage image, int maxSide)
    {
        var size = Raster.FitSize((int)image.Width, (int)image.Height, maxSide);
        image.Resize((uint)size.Width, (uint)size.Height);
        return FromImage(image);
    }

    private static Raster FromImage(MagickImage image)
    {
        using var pixels = image.GetPixels();
        var values = pixels.ToShortArray(PixelMapping.RGBA) ?? throw new InvalidDataException("Не удалось прочитать пиксели.");
        return new Raster((int)image.Width, (int)image.Height, values);
    }

    private static MagickImage Read(Stream stream)
    {
        if (stream.CanSeek)
            return ReadSeekable(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return ReadSeekable(buffer);
    }

    private static MagickImage ReadSeekable(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        long position = stream.Position;
        stream.ReadExactly(header);
        stream.Position = position;
        var format = Detect(header);
        return new MagickImage(stream, new MagickReadSettings { Format = format, FrameCount = 1 });
    }

    private static MagickFormat Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return MagickFormat.Jpeg;
        if (header.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return MagickFormat.Png;
        if (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8) ||
            header.StartsWith("II+\0"u8) || header.StartsWith("MM\0+"u8)) return MagickFormat.Tiff;
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return MagickFormat.Gif;
        if (header.StartsWith("BM"u8)) return MagickFormat.Bmp;
        if (header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8)) return MagickFormat.WebP;
        throw new InvalidDataException("Поддерживаются JPEG, PNG, TIFF, BMP, WebP и GIF.");
    }

    private static void Write(MagickImage image, Stream stream, ScanFormat format, uint depth)
    {
        if (format == ScanFormat.Jpeg)
        {
            image.Depth = 8;
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
            image.Quality = 95;
            image.Settings.SetDefine(MagickFormat.Jpeg, "sampling-factor", "4:4:4");
            image.Write(stream, MagickFormat.Jpeg);
            return;
        }

        if (format is ScanFormat.Bmp or ScanFormat.WebP or ScanFormat.Gif)
        {
            image.Depth = 8;
            image.Write(stream, format switch
            {
                ScanFormat.Bmp => MagickFormat.Bmp,
                ScanFormat.WebP => MagickFormat.WebP,
                _ => MagickFormat.Gif
            });
            return;
        }
        image.Depth = depth;
        if (format == ScanFormat.Tiff)
        {
            image.Settings.Compression = CompressionMethod.Zip;
            image.Write(stream, MagickFormat.Tiff);
            return;
        }

        image.Settings.SetDefine(MagickFormat.Png, "color-type", "6");
        image.Settings.SetDefine(MagickFormat.Png, "bit-depth", (int)depth);
        image.Write(stream, MagickFormat.Png);
    }
}
