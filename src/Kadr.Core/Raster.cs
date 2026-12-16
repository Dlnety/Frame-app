using System.Numerics;
using System.Runtime.InteropServices;

namespace Kadr.Core;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Pixel(ushort Red, ushort Green, ushort Blue, ushort Alpha)
{
    public Vector4 Premultiply()
    {
        float a = Alpha / 65535f;
        return new Vector4(Red / 65535f * a, Green / 65535f * a, Blue / 65535f * a, a);
    }

    public static Pixel FromPremultiplied(Vector4 p) => p.W <= 0 ? default :
        new Pixel(Channel(p.X / p.W), Channel(p.Y / p.W), Channel(p.Z / p.W), Channel(p.W));

    private static ushort Channel(float value) => (ushort)Math.Clamp(MathF.Round(value * 65535), 0, 65535);
}

internal sealed class Raster
{
    public int Width { get; }
    public int Height { get; }
    public ushort[] Values { get; }

    public Raster(int width, int height, ushort[]? values = null)
    {
        Width = width;
        Height = height;
        Values = values ?? GC.AllocateUninitializedArray<ushort>(checked(width * height * 4));
    }

    public Span<Pixel> Row(int y) => MemoryMarshal.Cast<ushort, Pixel>(Values.AsSpan(y * Width * 4, Width * 4));

    public static (int Width, int Height) FitSize(int width, int height, int maxSide)
    {
        double scale = (double)maxSide / Math.Max(width, height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }
}
