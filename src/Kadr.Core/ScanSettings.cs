using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kadr.Core;

public enum ScanPreset
{
    Automatic,
    Manual
}

public enum CropShape
{
    Rectangle,
    Auto,
    Circle
}

public sealed record ScanSettings(
    bool ShowContour = true, int Sensitivity = ScanSettings.DefaultSensitivity, bool Align = true,
    bool Center = true, bool Crop = true, int CropPixels = 0, int QuarterTurns = 0, int ObjectNumber = 1,
    CropShape CropShape = CropShape.Rectangle, bool KeepBackground = false,
    float TiltDegrees = 0, bool AlignText = false)
{
    public const int DefaultSensitivity = 62;

    public static ScanSettings ForPreset(ScanPreset preset) => preset switch
    {
        ScanPreset.Automatic => new ScanSettings(CropShape: CropShape.Auto),
        ScanPreset.Manual => new ScanSettings(Align: false, Center: false, Crop: false),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    public static string Sidecar(string sourcePath) => sourcePath + ".json";

    public static ScanSettings Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    public static ScanSettings Load(Stream stream)
    {
        var settings = JsonSerializer.Deserialize(stream, SettingsJson.Default.ScanSettings)
            ?? throw new InvalidDataException("В файле нет настроек.");
        return settings.Normalize();
    }

    public void Save(string path) => OutputFile.Write(path, Save);

    public void Save(Stream stream) => JsonSerializer.Serialize(stream, Normalize(), SettingsJson.Default.ScanSettings);

    internal ScanSettings Normalize() => this with
    {
        Sensitivity = Math.Clamp(Sensitivity, 0, 100),
        CropPixels = Math.Clamp(CropPixels, -100_000, 100_000),
        QuarterTurns = ((QuarterTurns % 4) + 4) % 4,
        ObjectNumber = Math.Max(1, ObjectNumber),
        TiltDegrees = float.IsFinite(TiltDegrees) ? Math.Clamp(TiltDegrees, -180, 180) : 0,
        CropShape = Enum.IsDefined(CropShape) ? CropShape : CropShape.Rectangle
    };
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ScanSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

internal static class OutputFile
{
    public static void Write(string path, Action<Stream> write)
    {
        string fullPath = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".kadr-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
