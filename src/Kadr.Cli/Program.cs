using System.Globalization;
using System.Text;
using System.Text.Json;
using Kadr.Core;

namespace Kadr.Cli;

internal static class Program
{
    private const string Help = """
        Кадр — обработка сканов из командной строки

        kadr-cli [--input] ФАЙЛ [--output РЕЗУЛЬТАТ.png] [параметры]
        kadr-cli --help

          -i, --input ФАЙЛ       JPEG, PNG, TIFF, BMP, WebP или GIF.
          -o, --output ФАЙЛ      Формат результата определяется расширением файла.
          --object N            Выбрать объект по номеру. По умолчанию первый.
          --all ПАПКА            Экспортировать каждый объект в отдельный файл.
          --format ФОРМАТ        Для --all: png, tiff, jpeg, bmp, webp или gif. По умолчанию PNG.
          --inspect              Вывести JSON с размерами, углом и результатом поиска.
          --preset auto|manual   Автовыравнивание, центровка и обрезка по умолчанию
                                или ручной режим с выключенными преобразованиями.
          --settings ФАЙЛ        Применить указанный JSON.
          --no-sidecar           Игнорировать JSON рядом с исходником.
          --save-settings        Сохранить итоговые настройки рядом с исходником.
          --align | --no-align   Включить или выключить выравнивание.
          --center | --no-center Включить или выключить центровку.
          --crop N | --no-crop   Обрезать N пикселей с каждой стороны.
                                Отрицательное N добавляет поля.
          --crop-shape rectangle|auto|circle
                                Обрезать прямоугольником, по распознанной форме или кругом.
                                Для круга PNG и TIFF сохраняют прозрачность. JPEG заполняет её белым.
          --rotate ГРАДУСЫ       Поворот по часовой стрелке на 0, 90, 180 или 270°.
          --tilt ГРАДУСЫ         Точный наклон готового кадра от -180 до 180°.
          --align-text           Включить автоматическое выравнивание по тёмным строкам.
          --contour | --no-contour  Настройка подсветки для графического приложения.

        По умолчанию загружается ФАЙЛ.json. Явный режим или --no-sidecar отключает
        его загрузку. --settings применяет отдельный JSON, а отдельные флаги
        переопределяют его значения.

        Примеры
          kadr-cli "билет.tif" -o "результат.png" --crop 8 --save-settings
          kadr-cli "билет.tif" --inspect
          kadr-cli "билет.tif" -o "результат.tiff" --preset manual --rotate 90
          kadr-cli "монеты.tif" -o "монета.png" --object 3
          kadr-cli "монеты.tif" --all "результаты" --format tiff
          kadr-cli "монеты.tif" -o "монета.png" --object 1 --crop-shape circle
        """;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Help);
            return 0;
        }

        Options options;
        try { options = Parse(args); }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine($"{error.Message} Используйте --help.");
            return 2;
        }

        try
        {
            IScanDocument document = ScanDocument.Open(options.Input!);
            var settings = ResolveSettings(document, options);
            if (options.ObjectNumber is { } number && number > document.FindObjects(settings.Sensitivity).Count)
                throw new ArgumentException("Объект с таким номером не найден. Номера доступны через --inspect.");
            if (options.BatchDirectory is not null)
                settings = settings with { ObjectNumber = 1, Crop = true, CropPixels = settings.Crop ? settings.CropPixels : 0 };
            if (options.Inspect || options.SaveSettings)
                _ = document.Analyze(settings);
            BatchExportResult? batch = null;
            if (options.Output is { } output)
                document.Export(output, settings);
            if (options.BatchDirectory is { } directory)
                batch = document.ExportObjects(directory, options.BatchFormat ?? ScanFormat.Png, settings);
            if (options.SaveSettings)
                settings.Save(ScanSettings.Sidecar(document.Path!));
            if (options.Inspect)
                PrintAnalysis(document, settings, batch);
            else if (batch is not null)
                Console.WriteLine($"Сохранено файлов: {batch.Count} · {batch.Directory}");
            else if (options.Output is { } saved)
                Console.WriteLine($"Сохранено · {Path.GetFullPath(saved)}");
            else
                Console.WriteLine($"Настройки сохранены · {ScanSettings.Sidecar(document.Path!)}");
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                      or JsonException or OverflowException
#if !PORTABLE_CODEC
                                      or ImageMagick.MagickException
#endif
                                      )
        {
            Console.Error.WriteLine($"Не удалось обработать скан. {error.Message}");
            return 1;
        }
    }

    private static Options Parse(string[] args)
    {
        var options = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string argument = args[i];
            switch (argument)
            {
                case "--input" or "-i": options.Input = ReadInput(Next()); break;
                case "--output" or "-o": options.Output = Next(); break;
                case "--object": options.ObjectNumber = Number(1, int.MaxValue); break;
                case "--all": options.BatchDirectory = Next(); break;
                case "--format":
                    options.BatchFormat = Next() switch
                    {
                        "png" => ScanFormat.Png,
                        "tif" or "tiff" => ScanFormat.Tiff,
                        "jpg" or "jpeg" => ScanFormat.Jpeg,
                        "bmp" => ScanFormat.Bmp,
                        "webp" => ScanFormat.WebP,
                        "gif" => ScanFormat.Gif,
                        _ => throw new ArgumentException("--format принимает png, tiff, jpeg, bmp, webp или gif.")
                    };
                    break;
                case "--settings": options.SettingsPath = Next(); break;
                case "--inspect": options.Inspect = true; break;
                case "--no-sidecar": options.IgnoreSidecar = true; break;
                case "--save-settings": options.SaveSettings = true; break;
                case "--preset":
                    options.Preset = Next() switch
                    {
                        "auto" => ScanPreset.Automatic,
                        "manual" => ScanPreset.Manual,
                        _ => throw new ArgumentException("--preset принимает auto или manual.")
                    };
                    break;
                case "--sensitivity": _ = Number(0, 100); break; // Read legacy commands using the automatic threshold.
                case "--align": options.Align = true; break;
                case "--no-align": options.Align = false; break;
                case "--center": options.Center = true; break;
                case "--no-center": options.Center = false; break;
                case "--contour": options.Contour = true; break;
                case "--no-contour": options.Contour = false; break;
                case "--crop": options.CropPixels = Number(-100_000, 100_000); options.Crop = true; break;
                case "--crop-shape":
                    options.CropShape = Next() switch
                    {
                        "rectangle" => CropShape.Rectangle,
                        "auto" => CropShape.Auto,
                        "circle" => CropShape.Circle,
                        _ => throw new ArgumentException("--crop-shape принимает rectangle, auto или circle.")
                    };
                    options.Crop = true;
                    break;
                case "--no-crop": options.Crop = false; break;
                case "--rotate":
                    int degrees = Number(0, 270);
                    if (degrees % 90 != 0)
                        throw new ArgumentException("--rotate принимает 0, 90, 180 или 270.");
                    options.QuarterTurns = degrees / 90;
                    break;
                case "--tilt":
                    if (!float.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out float tilt) ||
                        !float.IsFinite(tilt) || tilt is < -180 or > 180)
                        throw new ArgumentException("--tilt принимает число от -180 до 180.");
                    options.TiltDegrees = tilt;
                    break;
                case "--align-text": options.AlignText = true; break;
                default:
                    if (argument.StartsWith('-'))
                        throw new ArgumentException($"Неизвестный параметр {argument}.");
                    options.Input = ReadInput(argument);
                    break;
            }

            string Next()
            {
                if (++i < args.Length && !string.IsNullOrWhiteSpace(args[i]) && !args[i].StartsWith("--"))
                    return args[i];
                throw new ArgumentException($"Укажите значение для {argument}.");
            }

            int Number(int min, int max)
            {
                if (int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) &&
                    value >= min && value <= max)
                    return value;
                throw new ArgumentException($"{argument} принимает целое число от {min} до {max}.");
            }

            string ReadInput(string value) => options.Input is null ? value :
                throw new ArgumentException("Укажите один исходный файл.");
        }

        if (options.Input is null)
            throw new ArgumentException("Укажите исходный файл.");
        if (options.Output is null && options.BatchDirectory is null && !options.Inspect && !options.SaveSettings)
            throw new ArgumentException("Укажите --output, --all, --inspect или --save-settings.");
        if (options.BatchDirectory is not null && (options.Output is not null || options.ObjectNumber is not null))
            throw new ArgumentException("--all используется отдельно от --output и --object.");
        if (options.BatchDirectory is null && options.BatchFormat is not null)
            throw new ArgumentException("--format используется вместе с --all.");
        if (options.Preset.HasValue && options.SettingsPath is not null)
            throw new ArgumentException("Выберите --preset или --settings.");

        return options;
    }

    private static ScanSettings ResolveSettings(IScanDocument document, Options options)
    {
        var settings = ScanSettings.ForPreset(options.Preset ?? ScanPreset.Automatic);
        if (options.SettingsPath is { } file)
            settings = ScanSettings.Load(file);
        else if (options.Preset is null && !options.IgnoreSidecar)
        {
            settings = document.SavedSettings ?? settings;
            if (document.SettingsError is { } warning)
                Console.Error.WriteLine(warning);
        }

        return settings with
        {
            Align = options.Align ?? settings.Align,
            Center = options.Center ?? settings.Center,
            Crop = options.Crop ?? settings.Crop,
            CropPixels = options.CropPixels ?? settings.CropPixels,
            QuarterTurns = options.QuarterTurns ?? settings.QuarterTurns,
            Sensitivity = ScanSettings.DefaultSensitivity,
            ShowContour = options.Contour ?? settings.ShowContour,
            ObjectNumber = options.ObjectNumber ?? settings.ObjectNumber,
            CropShape = options.CropShape ?? settings.CropShape,
            TiltDegrees = options.TiltDegrees ?? settings.TiltDegrees,
            AlignText = options.AlignText ?? settings.AlignText
        };
    }

    private static void PrintAnalysis(IScanDocument document, ScanSettings settings, BatchExportResult? batch)
    {
        var objects = document.FindObjects(settings.Sensitivity);
        var result = document.Analyze(settings);
        var info = new
        {
            input = document.Name,
            format = document.Format,
            sourceWidth = document.Width,
            sourceHeight = document.Height,
            outputWidth = result.Width,
            outputHeight = result.Height,
            contourFound = result.Contour is not null,
            angle = result.Contour is { CanAlign: true } contour ? (float?)contour.Angle : null,
            shape = result.Contour?.Shape.ToString().ToLowerInvariant(),
            circleMask = result.CircleMask,
            cropPerSide = result.AppliedCrop,
            objectCount = objects.Count,
            objectNumber = result.Contour is null ? (int?)null : settings.ObjectNumber,
            objects = objects.Select((item, index) => new
            {
                number = index + 1,
                shape = item.Shape.ToString().ToLowerInvariant(),
                angle = item.CanAlign ? (float?)item.Angle : null
            }),
            batchDirectory = batch?.Directory
        };
        Console.WriteLine(JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class Options
    {
        public string? Input { get; set; }
        public string? Output { get; set; }
        public int? ObjectNumber { get; set; }
        public string? BatchDirectory { get; set; }
        public ScanFormat? BatchFormat { get; set; }
        public bool Inspect { get; set; }
        public bool SaveSettings { get; set; }
        public bool IgnoreSidecar { get; set; }
        public string? SettingsPath { get; set; }
        public ScanPreset? Preset { get; set; }
        public bool? Align { get; set; }
        public bool? Center { get; set; }
        public bool? Crop { get; set; }
        public bool? Contour { get; set; }
        public int? CropPixels { get; set; }
        public CropShape? CropShape { get; set; }
        public int? QuarterTurns { get; set; }
        public float? TiltDegrees { get; set; }
        public bool? AlignText { get; set; }
    }
}
