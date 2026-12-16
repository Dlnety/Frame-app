using System.Numerics;

namespace Kadr.Core;

public interface IScanDocument
{
    string? Path { get; }
    string Name { get; }
    string Format { get; }
    int Width { get; }
    int Height { get; }
    ScanSettings? SavedSettings { get; }
    string? SettingsError { get; }
    ReadOnlyMemory<byte> SourcePreview { get; }

    IReadOnlyList<DetectedContour> FindObjects(int sensitivity);
    ScanAnalysis Analyze(ScanSettings settings);
    ScanPreview Preview(ScanSettings settings);
    void Export(string path, ScanSettings settings);
    void Export(Stream destination, ScanFormat format, ScanSettings settings);
    BatchExportResult ExportObjects(string directory, ScanFormat format, ScanSettings settings);
}

public enum ScanFormat
{
    Png,
    Tiff,
    Jpeg,
    Bmp,
    WebP,
    Gif
}

public enum DetectedShape
{
    Other,
    Square,
    Rectangle,
    Circle
}

public sealed record DetectedCircle(Vector2 Center, float Radius);

public sealed record DetectedContour(
    IReadOnlyList<Vector2> Hull,
    IReadOnlyList<Vector2> Corners,
    float Angle,
    bool CanAlign = true,
    DetectedShape Shape = DetectedShape.Other,
    DetectedCircle? Circle = null)
{
    internal IReadOnlyList<Vector2>? MeasuredCorners { get; init; }
}

public sealed record CropOutline(IReadOnlyList<Vector2> Corners, DetectedCircle? Circle = null);

public sealed record ScanAnalysis(
    DetectedContour? Contour, int Width, int Height, int AppliedCrop, bool CircleMask = false)
{
    public CropOutline? Outline { get; init; }
}

public sealed record ScanPreview(
    byte[] Png, DetectedContour? Contour, int Width, int Height, int AppliedCrop, bool CircleMask = false)
{
    public CropOutline? Outline { get; init; }
}

public sealed record BatchExportResult(string Directory, int Count);
