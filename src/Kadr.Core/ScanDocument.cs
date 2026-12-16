using System.Numerics;

namespace Kadr.Core;

public sealed class ScanDocument : IScanDocument
{
    private readonly ScanImage image;
    private readonly Pixel background;
    private readonly object contourLock = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(DetectedContour Contour, int CropPixels, CropShape Shape), float>
        textAngles = new();
    private int lastSensitivity = -1;
    private IReadOnlyList<DetectedContour> contours = [];

    public string? Path { get; }
    public string Name { get; }
    public string Format => image.Format;
    public int Width => image.Width;
    public int Height => image.Height;
    public ScanSettings? SavedSettings { get; }
    public string? SettingsError { get; }
    public ReadOnlyMemory<byte> SourcePreview => image.SourcePreview;

    private ScanDocument(ScanImage image, string? path, string name, bool loadSavedSettings)
    {
        this.image = image;
        Path = path;
        Name = name;
        background = EstimateBackdrop(image.Proxy);

        if (loadSavedSettings && path is not null && File.Exists(ScanSettings.Sidecar(path)))
        {
            try { SavedSettings = ScanSettings.Load(ScanSettings.Sidecar(path)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                SettingsError = "Настройки рядом со сканом прочитать не удалось.";
            }
        }
    }

    public static ScanDocument Open(string path) => Open(path, loadSavedSettings: true);

    public static ScanDocument Open(string path, bool loadSavedSettings)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        using var stream = File.OpenRead(fullPath);
        return new ScanDocument(ScanCodec.Open(stream), fullPath, System.IO.Path.GetFileName(fullPath), loadSavedSettings);
    }

    public static ScanDocument Open(Stream stream, string name) => new(ScanCodec.Open(stream), null, name, false);

    private static Pixel EstimateBackdrop(Raster image)
    {
        var points = new List<Pixel>();
        for (int i = 0; i < 64; i++)
        {
            int x = i * (image.Width - 1) / 63, y = i * (image.Height - 1) / 63;
            points.Add(image.Row(0)[x]);
            points.Add(image.Row(image.Height - 1)[x]);
            points.Add(image.Row(y)[0]);
            points.Add(image.Row(y)[image.Width - 1]);
        }
        if (points.Count(p => p.Alpha < 16384) > points.Count / 2)
            return default;
        return new Pixel(Channel(p => p.Red), Channel(p => p.Green), Channel(p => p.Blue), ushort.MaxValue);

        ushort Channel(Func<Pixel, ushort> get) =>
            points.Select(get).Order().ElementAt(points.Count / 2);
    }

    public IReadOnlyList<DetectedContour> FindObjects(int sensitivity)
    {
        sensitivity = Math.Clamp(sensitivity, 0, 100);
        lock (contourLock)
        {
            if (lastSensitivity == sensitivity)
                return contours;
            var analysis = image.Analysis;
            var factor = new Vector2((float)Width / analysis.Width, (float)Height / analysis.Height);
            textAngles.Clear();
            contours = Array.AsReadOnly(ContourDetector.Find(analysis, sensitivity)
                .Select(contour => ScaleContour(contour, factor)).ToArray());
            lastSensitivity = sensitivity;
            return contours;
        }
    }

    private DetectedContour ScaleContour(DetectedContour contour, Vector2 factor)
    {
        var corners = contour.Corners.Select(p => p * factor).ToArray();
        float angle = 0;
        if (contour.CanAlign)
        {
            float radians = contour.Angle * MathF.PI / 180;
            angle = ContourDetector.EdgeAngle(new Vector2(MathF.Cos(radians), MathF.Sin(radians)) * factor);
        }
        DetectedCircle? circle = contour.Circle is { } fit
            ? RefineCircle(new DetectedCircle(fit.Center * factor, fit.Radius * MathF.Sqrt(factor.X * factor.Y)))
            : null;
        var shape = contour.Shape;
        IReadOnlyList<Vector2>? measured = null;
        if (shape is DetectedShape.Square or DetectedShape.Rectangle)
        {
            (corners, measured) = FitRectangleEdges(corners);
            float width = Vector2.Distance(corners[0], corners[1]), height = Vector2.Distance(corners[0], corners[3]);
            shape = Math.Max(width, height) <= Math.Min(width, height) * ContourDetector.SquareAspectLimit
                ? DetectedShape.Square : DetectedShape.Rectangle;
        }
        return new DetectedContour(Array.AsReadOnly(contour.Hull.Select(p => p * factor).ToArray()),
            Array.AsReadOnly(corners), angle, contour.CanAlign, shape, circle) { MeasuredCorners = measured };
    }

    private DetectedContour? GetContour(ScanSettings settings)
    {
        var found = FindObjects(settings.Sensitivity);
        if (found.Count == 0 && settings.ObjectNumber == 1)
            return null;
        if (settings.ObjectNumber > found.Count)
            throw new ArgumentOutOfRangeException(nameof(settings), $"На скане найдено объектов: {found.Count}.");
        return found[settings.ObjectNumber - 1];
    }

    public ScanAnalysis Analyze(ScanSettings settings)
    {
        settings = settings.Normalize();
        var detected = GetContour(settings);
        var plan = Plan(settings, detected);
        return new ScanAnalysis(detected, plan.ResultWidth, plan.ResultHeight, plan.AppliedCrop, plan.CircleRadius > 0 && !settings.KeepBackground)
        {
            Outline = settings.Crop && detected is not null ? plan.SourceOutline() : null
        };
    }

    public ScanPreview Preview(ScanSettings settings)
    {
        settings = settings.Normalize();
        var detected = GetContour(settings);
        var plan = Plan(settings, detected);
        using var output = new MemoryStream();
        image.Encode(Render(image.PreviewPixels, plan, settings.KeepBackground, ScanImage.PreviewLimit),
            output, ScanFormat.Png, true, false);
        return new ScanPreview(output.ToArray(), detected, plan.ResultWidth, plan.ResultHeight, plan.AppliedCrop,
            plan.CircleRadius > 0 && !settings.KeepBackground)
        {
            Outline = settings.Crop && detected is not null ? plan.SourceOutline() : null
        };
    }

    public void Export(string path, ScanSettings settings)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        if (string.Equals(Path, fullPath, OperatingSystem.IsLinux()
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите для результата другое имя, чтобы сохранить исходник.");

        var format = System.IO.Path.GetExtension(fullPath).ToLowerInvariant() switch
        {
            ".tif" or ".tiff" => ScanFormat.Tiff,
            ".png" => ScanFormat.Png,
            ".jpg" or ".jpeg" or ".jfif" => ScanFormat.Jpeg,
            ".bmp" => ScanFormat.Bmp,
            ".webp" => ScanFormat.WebP,
            ".gif" => ScanFormat.Gif,
            _ => throw new ArgumentException("Для экспорта выберите PNG, TIFF, JPEG, BMP, WebP или GIF.", nameof(path))
        };
        OutputFile.Write(fullPath, stream => Export(stream, format, settings));
    }

    public void Export(Stream destination, ScanFormat format, ScanSettings settings)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ValidateFormat(format);
        settings = settings.Normalize();
        var contour = GetContour(settings);
        if (settings.Crop && contour is null)
            throw new InvalidOperationException("Не найден круг, квадрат или прямоугольник для обрезки.");
        WriteResult(destination, format, Plan(settings, contour), settings.KeepBackground);
    }

    public BatchExportResult ExportObjects(string directory, ScanFormat format, ScanSettings settings)
    {
        ValidateFormat(format);
        settings = settings.Normalize();
        var objects = FindObjects(settings.Sensitivity);
        if (objects.Count == 0)
            throw new InvalidOperationException("Контуры объектов не найдены.");

        string parent = System.IO.Path.GetFullPath(directory);
        Directory.CreateDirectory(parent);
        string staging = System.IO.Path.Combine(parent, $".kadr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        string name = System.IO.Path.GetFileNameWithoutExtension(Name).Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = "Скан";
        string extension = format switch
        {
            ScanFormat.Tiff => ".tiff", ScanFormat.Jpeg => ".jpg", ScanFormat.Bmp => ".bmp",
            ScanFormat.WebP => ".webp", ScanFormat.Gif => ".gif", _ => ".png"
        };
        var crop = settings with { Crop = true, CropPixels = settings.Crop ? settings.CropPixels : 0 };
        try
        {
            var source = image.ReadSource();
            for (int i = 0; i < objects.Count; i++)
            {
                string path = System.IO.Path.Combine(staging, $"{i + 1:D2}{extension}");
                var plan = Plan(crop, objects[i]);
                using var stream = File.Create(path);
                WriteResult(stream, format, plan, crop.KeepBackground, source);
            }

            for (int run = 1; ; run++)
            {
                string suffix = run == 1 ? "" : $" ({run})";
                string target = System.IO.Path.Combine(parent, $"{name} — объекты{suffix}");
                try
                {
                    Directory.Move(staging, target);
                    return new BatchExportResult(target, objects.Count);
                }
                catch (IOException) when (Directory.Exists(target) || File.Exists(target)) { }
            }
        }
        finally
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private static void ValidateFormat(ScanFormat format)
    {
        if (!Enum.IsDefined(format))
            throw new ArgumentOutOfRangeException(nameof(format));
    }

    private void WriteResult(Stream destination, ScanFormat format, RenderPlan plan, bool keepBackground, Raster? source = null)
    {
        var raster = Render(source ?? image.ReadSource(), plan, keepBackground);
        image.Encode(raster, destination, format, false,
            MathF.Abs(plan.Sin * plan.PostCos + plan.Cos * plan.PostSin) >
            MathF.Abs(plan.Cos * plan.PostCos - plan.Sin * plan.PostSin));
    }

    private RenderPlan Plan(ScanSettings settings, DetectedContour? detected)
    {
        bool useText = settings.Align && settings.AlignText && settings.Crop && detected is not null;
        bool rectify = settings.Align && settings.Crop && settings.CropShape != CropShape.Circle &&
            detected?.MeasuredCorners is not null;
        var plan = PlanCrop(useText || rectify ? settings with { QuarterTurns = 0 } : settings, detected);
        float tilt = settings.TiltDegrees;
        if (useText || rectify)
            tilt += 90 * settings.QuarterTurns;
        if (useText)
        {
            // A card already aligned along four measured edges keeps a tight crop. Text can still pick its orientation.
            var key = (detected!, plan.AppliedCrop, settings.CropShape);
            float textAngle = textAngles.GetOrAdd(key, _ =>
            {
                var textPlan = rectify ? PlanCrop(settings with { QuarterTurns = 0 }, detected, useMeasuredEdges: false) : plan;
                return TextAlignment.Estimate(textPlan.Width, textPlan.Height, textPlan.CircleRadius,
                    (x, y) => ReadCropPixel(image.Proxy, textPlan, x, y));
            });
            tilt -= rectify ? MathF.Round(textAngle / 90) * 90 : textAngle;
        }
        float radians = tilt * MathF.PI / 180;
        return plan with { PostCos = Snap(MathF.Cos(radians)), PostSin = Snap(MathF.Sin(radians)) };
    }

    private RenderPlan PlanCrop(ScanSettings settings, DetectedContour? detected, bool useMeasuredEdges = true)
    {
        float correction = settings.Align && detected is { CanAlign: true } && MathF.Abs(detected.Angle) >= .08f
            ? -detected.Angle : 0;
        float angle = (correction + settings.QuarterTurns * 90) * MathF.PI / 180;
        float cos = Snap(MathF.Cos(angle)), sin = Snap(MathF.Sin(angle));
        Vector2 sourceCenter = new(Width / 2f, Height / 2f);
        if (settings.Crop && detected is not null && (settings.CropShape == CropShape.Circle ||
            (settings.CropShape == CropShape.Auto && detected.Circle is not null)))
            return PlanCircle(settings.CropPixels, detected, cos, sin);

        if (useMeasuredEdges && settings.Align && settings.Crop && detected?.MeasuredCorners is { } measured)
        {
            Vector2 along = new(cos, -sin);
            int start = Enumerable.Range(0, 4).MaxBy(i =>
                Vector2.Dot(along, Vector2.Normalize(measured[(i + 1) % 4] - measured[i])));
            int contentWidth = SideLength(0, 1, 3, 2), contentHeight = SideLength(0, 3, 1, 2);
            if (settings.CropShape == CropShape.Auto && detected.Shape == DetectedShape.Square)
                contentWidth = contentHeight = Math.Max(contentWidth, contentHeight);
            int crop = Math.Clamp(settings.CropPixels, -Math.Max(Width, Height),
                (Math.Min(contentWidth, contentHeight) - 1) / 2);
            var quad = new CropQuad(Corner(0), Corner(1), Corner(2), Corner(3), contentWidth, contentHeight);
            return new RenderPlan(checked(contentWidth - 2 * crop), checked(contentHeight - 2 * crop),
                quad.Map(0, 0), cos, sin, crop, Quad: quad);

            int SideLength(int a, int b, int c, int d) => Math.Max(1, (int)MathF.Ceiling(
                (Vector2.Distance(Corner(a), Corner(b)) + Vector2.Distance(Corner(c), Corner(d))) / 2));
            Vector2 Corner(int i) => measured[(start + i) % 4];
        }

        Vector2 pivot = sourceCenter;
        float canvasWidth = MathF.Abs(cos) * Width + MathF.Abs(sin) * Height;
        float canvasHeight = MathF.Abs(sin) * Width + MathF.Abs(cos) * Height;
        int width = (int)MathF.Ceiling(canvasWidth), height = (int)MathF.Ceiling(canvasHeight);
        int appliedCrop = 0;

        if (detected is not null)
        {
            Vector2 center = (detected.Corners[0] + detected.Corners[2]) / 2;
            if (settings.Center || settings.Crop)
                pivot = center;
            if (settings.Crop)
            {
                var projected = detected.Corners.Select(Project).ToArray();
                float left = projected.Min(p => p.X), right = projected.Max(p => p.X);
                float top = projected.Min(p => p.Y), bottom = projected.Max(p => p.Y);
                int contentWidth = Math.Max(1, (int)MathF.Ceiling(right - left - .001f));
                int contentHeight = Math.Max(1, (int)MathF.Ceiling(bottom - top - .001f));
                if (settings.CropShape == CropShape.Auto && detected.Shape == DetectedShape.Square)
                    contentWidth = contentHeight = Math.Max(contentWidth, contentHeight);
                appliedCrop = Math.Clamp(settings.CropPixels, -Math.Max(Width, Height),
                    (Math.Min(contentWidth, contentHeight) - 1) / 2);
                width = checked(contentWidth - 2 * appliedCrop);
                height = checked(contentHeight - 2 * appliedCrop);
            }
        }
        return new RenderPlan(width, height, pivot, cos, sin, appliedCrop);

        Vector2 Project(Vector2 p) => new(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);

    }

    private static float Snap(float value) => MathF.Abs(value) < .000001f ? 0 :
        MathF.Abs(MathF.Abs(value) - 1) < .000001f ? MathF.Sign(value) : value;

    private (Vector2[] Regular, IReadOnlyList<Vector2>? Measured) FitRectangleEdges(Vector2[] corners)
    {
        var proxy = image.Proxy;
        var scale = new Vector2((float)proxy.Width / Width, (float)proxy.Height / Height);
        var x = Vector2.Normalize(corners[1] - corners[0]);
        var y = new Vector2(-x.Y, x.X);
        float left = corners.Min(p => Vector2.Dot(p, x)), right = corners.Max(p => Vector2.Dot(p, x));
        float top = corners.Min(p => Vector2.Dot(p, y)), bottom = corners.Max(p => Vector2.Dot(p, y));
        float shortSide = Math.Min((right - left) * (x * scale).Length(), (bottom - top) * (y * scale).Length());
        int reach = Math.Clamp((int)MathF.Round(shortSide * .095f), 3, 60);
        var topLeft = At(left, top);
        var topRight = At(right, top);
        var bottomRight = At(right, bottom);
        var bottomLeft = At(left, bottom);
        var west = FindEdge(topLeft, bottomLeft, x);
        var east = FindEdge(topRight, bottomRight, -x);
        var north = FindEdge(topLeft, topRight, y);
        var south = FindEdge(bottomLeft, bottomRight, -y);
        left += west.Inset;
        right -= east.Inset;
        top += north.Inset;
        bottom -= south.Inset;
        Vector2[] regular = [At(left, top), At(right, top), At(right, bottom), At(left, bottom)];
        if (west.Line is not { } leftLine || east.Line is not { } rightLine ||
            north.Line is not { } topLine || south.Line is not { } bottomLine)
            return (regular, null);

        Vector2[] measured =
        [
            Intersect(leftLine, topLine), Intersect(rightLine, topLine),
            Intersect(rightLine, bottomLine), Intersect(leftLine, bottomLine)
        ];
        // Use four independent lines only when all four edges are supported.
        float correction = 0;
        for (int i = 0; i < measured.Length; i++)
        {
            float difference = ((measured[i] - regular[i]) * scale).Length();
            if (!float.IsFinite(difference) || difference > reach)
                return (regular, null);
            correction = Math.Max(correction, difference);
            if (Cross(measured[(i + 1) % 4] - measured[i], measured[(i + 2) % 4] - measured[(i + 1) % 4]) <= 0)
                return (regular, null);
        }
        var topEdge = (measured[1] - measured[0]) * scale;
        var bottomEdge = (measured[2] - measured[3]) * scale;
        var side = (measured[3] - measured[0] + measured[2] - measured[1]) * scale;
        float skew = MathF.Abs(Vector2.Dot(Vector2.Normalize(topEdge + bottomEdge), Vector2.Normalize(side))) * shortSide;
        bool useful = correction > 2.5f || (topEdge - bottomEdge).Length() > 1.65f || skew > 1.65f;
        return (regular, useful ? Array.AsReadOnly(measured) : null);

        Vector2 At(float alongX, float alongY) => x * alongX + y * alongY;
        static float Cross(Vector2 first, Vector2 second) => first.X * second.Y - first.Y * second.X;
        static Vector2 Intersect((Vector2 From, Vector2 To) a, (Vector2 From, Vector2 To) b)
        {
            var direction = a.To - a.From;
            var other = b.To - b.From;
            return a.From + direction * (Cross(b.From - a.From, other) / Cross(direction, other));
        }

        (float Inset, (Vector2 From, Vector2 To)? Line) FindEdge(Vector2 from, Vector2 to, Vector2 inward)
        {
            const int strips = 33;
            const float halfStep = .85f;
            const float edgeThreshold = .023f;
            const float samplingMargin = .65f;
            const int nearbyOffsets = 6;
            var start = from * scale;
            var end = to * scale;
            var direction = inward * scale;
            float proxyPixelsPerPixel = direction.Length();
            direction /= proxyPixelsPerPixel;

            var contrast = new float[2 * reach + 1];
            var support = new int[contrast.Length];
            var profiles = new float[strips * contrast.Length];
            for (int strip = 0; strip < strips; strip++)
            {
                var point = Vector2.Lerp(start, end, .17f + .66f * strip / (strips - 1));
                for (int offset = -reach; offset <= reach; offset++)
                {
                    var outside = point + direction * (offset - halfStep);
                    var inside = point + direction * (offset + halfStep);
                    if (!OnImage(outside) || !OnImage(inside))
                        continue;
                    float difference = Vector4.Distance(ColorAt(outside), ColorAt(inside));
                    profiles[strip * contrast.Length + offset + reach] = difference;
                    contrast[offset + reach] += Math.Min(difference, .24f);
                    if (difference >= edgeThreshold)
                        support[offset + reach]++;
                }
            }

            // A true edge is visible on many strips. Isolated artwork and a soft shadow get less weight.
            int best = -1;
            float bestScore = .58f;
            for (int i = 1; i < contrast.Length - 1; i++)
            {
                float score = Score(i);
                if (support[i] >= strips / 3 && score > bestScore)
                {
                    best = i;
                    bestScore = score;
                }
            }
            if (best < 0)
                return (-samplingMargin / proxyPixelsPerPixel, null);

            // A thin gray rim has a transition on each side. Keep its outer edge when both have broad support.
            for (int i = Math.Max(1, best - 6); i <= best - 2; i++)
            {
                if (support[i] >= strips / 2 && Score(i) >= bestScore * .7f &&
                    contrast[i] >= contrast[i - 1] && contrast[i] >= contrast[i + 1])
                {
                    best = i;
                    break;
                }
            }

            float edge = PeakPosition(contrast, best);
            Span<float> stripEdges = stackalloc float[strips];
            var samples = new List<Vector2>(strips);
            int measured = 0;
            for (int strip = 0; strip < strips; strip++)
            {
                var profile = profiles.AsSpan(strip * contrast.Length, contrast.Length);
                int match = -1;
                float strength = edgeThreshold;
                for (int i = Math.Max(1, best - nearbyOffsets); i <= Math.Min(contrast.Length - 2, best + nearbyOffsets); i++)
                {
                    if (profile[i] < profile[i - 1] || profile[i] < profile[i + 1])
                        continue;
                    float weightedStrength = profile[i] / (1 + Math.Abs(i - best) * .22f);
                    if (weightedStrength > strength)
                    {
                        match = i;
                        strength = weightedStrength;
                    }
                }
                if (match >= 0)
                {
                    float position = PeakPosition(profile, match);
                    stripEdges[measured++] = position;
                    samples.Add(new Vector2(.17f + .66f * strip / (strips - 1), position - reach));
                }
            }

            // Cover the outer part of a slightly slanted edge without following single dust specks.
            if (measured >= strips / 2)
            {
                stripEdges[..measured].Sort();
                edge = Math.Min(edge, stripEdges[measured / 10]);
            }
            float inset = (edge - reach - samplingMargin) / proxyPixelsPerPixel;
            if (RecoverPaperEdge(inset * proxyPixelsPerPixel) is { } paper)
            {
                var recovered = LineAt(paper);
                float outerInset = Math.Min(Vector2.Dot(recovered.From - from, inward), Vector2.Dot(recovered.To - to, inward));
                return (outerInset, recovered);
            }
            if (FitEdgeLine(samples) is not { } line)
                return (inset, null);
            return (inset, LineAt(line));

            (Vector2 From, Vector2 To) LineAt(Vector2 model)
            {
                const float edgeAllowance = .75f;
                float beginning = (model.X - edgeAllowance) / proxyPixelsPerPixel;
                float endOffset = beginning + model.Y / proxyPixelsPerPixel;
                return (from + inward * beginning, to + inward * endOffset);
            }

            Vector2? RecoverPaperEdge(float current)
            {
                if (background.Alpha < ushort.MaxValue / 2)
                    return null;
                int outerLimit = Math.Min(88, reach * 2);
                var paperEdges = new List<Vector2>(strips);
                for (int strip = 0; strip < strips; strip++)
                {
                    float section = .17f + .66f * strip / (strips - 1);
                    var point = Vector2.Lerp(start, end, section);
                    if (!OnImage(point - direction * (outerLimit + 7)))
                        continue;
                    Vector4 scanner = Chroma(Read(-outerLimit - 7));
                    float bestBoundary = .020f;
                    int? match = null;
                    for (int offset = -outerLimit; offset < current - 5; offset++)
                    {
                        var outside = Chroma((Read(offset - 4) + Read(offset - 6)) / 2);
                        var paper = Chroma((Read(offset + 3) + Read(offset + 5) + Read(offset + 7)) / 3);
                        if (Vector4.Distance(outside, scanner) > .018f || Vector4.Distance(paper, outside) < .029f)
                            continue;
                        float boundary = Vector4.Distance(Read(offset - .85f), Read(offset + .85f));
                        if (boundary > bestBoundary)
                        {
                            bestBoundary = boundary;
                            match = offset;
                        }
                    }
                    if (match is { } measuredOffset)
                    {
                        float before = Vector4.Distance(Read(measuredOffset - 1.85f), Read(measuredOffset - .15f));
                        float after = Vector4.Distance(Read(measuredOffset + .15f), Read(measuredOffset + 1.85f));
                        float curvature = 2 * bestBoundary - before - after;
                        float correction = curvature > .001f ? Math.Clamp((after - before) / (2 * curvature), -.5f, .5f) : 0;
                        paperEdges.Add(new Vector2(section, measuredOffset + correction));
                    }

                    Vector4 Read(float offset) => ColorAt(point + direction * offset);
                }
                return FitEdgeLine(paperEdges);
            }

            float Score(int i) => (contrast[i] + .45f * (contrast[i - 1] + contrast[i + 1])) /
                (1 + Math.Abs(i - reach) * .014f);

            static float PeakPosition(ReadOnlySpan<float> profile, int peak)
            {
                float curvature = 2 * profile[peak] - profile[peak - 1] - profile[peak + 1];
                return curvature > .001f
                    ? peak + Math.Clamp((profile[peak + 1] - profile[peak - 1]) / (2 * curvature), -.5f, .5f)
                    : peak;
            }
        }

        bool OnImage(Vector2 p) => p.X >= .5f && p.X <= proxy.Width - .5f && p.Y >= .5f && p.Y <= proxy.Height - .5f;
        Vector4 ColorAt(Vector2 p) => Sample(proxy, p.X - .5f, p.Y - .5f).Premultiply();
        static Vector4 Chroma(Vector4 color)
        {
            float average = (color.X + color.Y + color.Z) / 3;
            return new Vector4(color.X - average, color.Y - average, color.Z - average, 0);
        }
    }

    private static Vector2? FitEdgeLine(List<Vector2> samples)
    {
        const float tolerance = .85f;
        const int minimumSupport = 18;
        if (samples.Count < minimumSupport)
            return null;

        Vector2 best = default;
        int support = 0;
        float bestError = float.PositiveInfinity;
        for (int i = 0; i < samples.Count; i++)
        for (int j = i + 1; j < samples.Count; j++)
        {
            var a = samples[i];
            var b = samples[j];
            if (b.X - a.X < .30f)
                continue;
            float slope = (b.Y - a.Y) / (b.X - a.X), offset = a.Y - slope * a.X;
            int count = 0;
            float error = 0;
            foreach (var point in samples)
            {
                float distance = MathF.Abs(point.Y - (offset + slope * point.X));
                if (distance <= tolerance)
                {
                    error += distance * distance;
                    count++;
                }
            }
            if (count > support || (count == support && error < bestError))
            {
                best = new Vector2(offset, slope);
                support = count;
                bestError = error;
            }
        }
        if (support < minimumSupport)
            return null;

        var inliers = samples.Where(p => MathF.Abs(p.Y - best.X - best.Y * p.X) <= tolerance).ToArray();
        if (inliers.Length < minimumSupport || inliers[0].X > .30f || inliers[^1].X < .70f)
            return null;
        float centerX = inliers.Average(p => p.X), centerY = inliers.Average(p => p.Y);
        float gradient = inliers.Sum(p => (p.X - centerX) * (p.Y - centerY)) /
            inliers.Sum(p => (p.X - centerX) * (p.X - centerX));
        return new Vector2(centerY - gradient * centerX, gradient);
    }

    private RenderPlan PlanCircle(int cropPixels, DetectedContour detected, float cos, float sin)
    {
        float radius;
        Vector2 center;
        if (detected.Circle is { } fit)
        {
            radius = fit.Radius;
            center = fit.Center;
        }
        else
        {
            var corners = detected.Corners;
            radius = Math.Min(Vector2.Distance(corners[0], corners[1]), Vector2.Distance(corners[0], corners[3])) / 2;
            center = (corners[0] + corners[2]) / 2;
        }

        int diameter = Math.Max(1, (int)MathF.Ceiling(radius * 2));
        int crop = Math.Clamp(cropPixels, -Math.Max(Width, Height), (diameter - 1) / 2);
        int size = checked(diameter - 2 * crop);
        return new RenderPlan(size, size, center, cos, sin, crop, radius - Math.Max(0, crop));
    }

    private DetectedCircle RefineCircle(DetectedCircle initial)
    {
        const int rays = 64;
        var proxy = image.Proxy;
        var scale = new Vector2((float)proxy.Width / Width, (float)proxy.Height / Height);
        float pixel = 1 / MathF.Sqrt(scale.X * scale.Y);
        int reach = Math.Clamp((int)(initial.Radius / pixel * .24f), 2, 42);
        var distances = new float[rays];
        var persistentDistances = new float[rays];
        var points = new Vector2[rays];
        for (int i = 0; i < rays; i++)
        {
            float radians = i * 2 * MathF.PI / rays;
            points[i] = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
        }

        var center = initial.Center;
        float radius = initial.Radius;
        float brightness = Light(background.Premultiply());
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int persistentCount = 0;
            for (int i = 0; i < rays; i++)
            {
                float best = .035f;
                float bestPersistent = .09f;
                distances[i] = float.NaN;
                persistentDistances[i] = float.NaN;
                for (int step = -reach; step <= reach; step++)
                {
                    float distance = radius + step * pixel;
                    if (distance <= pixel)
                        continue;
                    var inner = (center + points[i] * (distance - .85f * pixel)) * scale;
                    var outer = (center + points[i] * (distance + .85f * pixel)) * scale;
                    if (outer.X < .5f || outer.Y < .5f || outer.X > proxy.Width - .5f || outer.Y > proxy.Height - .5f)
                        continue;
                    var innerColor = Sample(proxy, inner.X - .5f, inner.Y - .5f).Premultiply();
                    var outerColor = Sample(proxy, outer.X - .5f, outer.Y - .5f).Premultiply();
                    float strength = Vector4.Distance(innerColor, outerColor) / (1 + .035f * Math.Abs(step));
                    if (strength > best)
                    {
                        best = strength;
                        distances[i] = distance;
                    }

                    // A specular rim is a narrow bright band. Outside the real edge, the light region persists.
                    if (brightness < .64f || distance < pixel * 6)
                        continue;
                    float outside = (At(2) + At(3.5f) + At(5)) / 3;
                    float inside = (At(-2) + At(-3.5f) + At(-5)) / 3;
                    float contrast = outside - inside;
                    float local = Light(outerColor) - Light(innerColor);
                    if (outside < brightness - .33f || contrast < .085f || local < -.04f)
                        continue;
                    float score = (contrast + .33f * Math.Max(0, local)) / (1 + .009f * Math.Abs(step));
                    if (score > bestPersistent)
                    {
                        bestPersistent = score;
                        persistentDistances[i] = distance;
                    }

                    float At(float offset)
                    {
                        var p = (center + points[i] * (distance + offset * pixel)) * scale;
                        return Light(Sample(proxy, p.X - .5f, p.Y - .5f).Premultiply());
                    }
                }
                if (float.IsFinite(persistentDistances[i]))
                    persistentCount++;
            }

            bool hasPersistentEdge = persistentCount >= rays * 3 / 4;
            var used = hasPersistentEdge ? persistentDistances : distances;
            var measured = used.Where(float.IsFinite).Order().ToArray();
            if (measured.Length < rays * 3 / 4)
                break;
            float typical = measured[measured.Length / 2];
            float tolerance = hasPersistentEdge
                ? Math.Max(3.25f * pixel, initial.Radius * .055f)
                : Math.Max(2.5f * pixel, initial.Radius * .045f);
            Vector2 shift = Vector2.Zero;
            int pairs = 0;
            for (int i = 0; i < rays / 2; i++)
            {
                float a = used[i], b = used[i + rays / 2];
                if (MathF.Abs(a - typical) <= tolerance && MathF.Abs(b - typical) <= tolerance)
                {
                    shift += (a - b) * points[i];
                    pairs++;
                }
            }
            if (pairs < rays / 4 && !hasPersistentEdge)
                break;
            if (pairs >= rays / 4)
                center += shift / pairs;
            radius = typical;
        }
        return new DetectedCircle(center, radius);

        static float Light(Vector4 p) => p.X * .21f + p.Y * .72f + p.Z * .07f;
    }

    private Raster Render(Raster input, RenderPlan plan, bool keepBackground, int maxSide = int.MaxValue)
    {
        bool maskCircle = plan.CircleRadius > 0 && !keepBackground;
        bool clipRotatedRectangle = plan.CircleRadius <= 0 && (plan.PostCos != 1 || plan.PostSin != 0);
        int width = plan.ResultWidth, height = plan.ResultHeight;
        var size = Math.Max(width, height) > maxSide ? Raster.FitSize(width, height, maxSide) : (Width: width, Height: height);
        if (!maskCircle && plan.Quad is null && plan.Cos == 1 && plan.Sin == 0 && plan.PostCos == 1 && plan.PostSin == 0 &&
            size.Width == input.Width && size.Height == input.Height && plan.Width == Width && plan.Height == Height &&
            plan.Pivot == new Vector2(Width / 2f, Height / 2f))
            return input;

        var output = new Raster(size.Width, size.Height);
        float viewX = (float)width / size.Width, viewY = (float)height / size.Height;
        float pixelSize = Math.Max(viewX, viewY);
        float inside = plan.CircleRadius - pixelSize / 2, outside = plan.CircleRadius + pixelSize / 2;
        float solidDistance = inside > 0 ? inside * inside : -1, clearDistance = outside * outside;
        Parallel.For(0, size.Height, y =>
        {
            var row = output.Row(y);
            float dy = (y + .5f) * viewY - height / 2f;
            for (int x = 0; x < row.Length; x++)
            {
                float dx = (x + .5f) * viewX - width / 2f;
                float coverage = 1;
                if (maskCircle)
                {
                    float distance = dx * dx + dy * dy;
                    if (distance >= clearDistance)
                    {
                        row[x] = default;
                        continue;
                    }
                    if (distance > solidDistance)
                        coverage = (outside - MathF.Sqrt(distance)) / pixelSize;
                }
                float frameX = plan.PostCos * dx + plan.PostSin * dy;
                float frameY = -plan.PostSin * dx + plan.PostCos * dy;
                var pixel = clipRotatedRectangle && (MathF.Abs(frameX) > plan.Width / 2f || MathF.Abs(frameY) > plan.Height / 2f)
                    ? background : ReadCropPixel(input, plan, frameX, frameY);
                row[x] = coverage < 1 ? pixel with { Alpha = (ushort)MathF.Round(pixel.Alpha * coverage) } : pixel;
            }
        });
        return output;
    }

    private Pixel ReadCropPixel(Raster input, RenderPlan plan, float x, float y)
    {
        var source = plan.Quad is { } quad ? quad.Map(x, y) :
            plan.Pivot + new Vector2(plan.Cos * x + plan.Sin * y, -plan.Sin * x + plan.Cos * y);
        float sx = source.X * input.Width / Width - .5f;
        float sy = source.Y * input.Height / Height - .5f;
        return Sample(input, sx, sy);
    }

    private Pixel Sample(Raster image, float x, float y)
    {
        if (x < -.5f || y < -.5f || x > image.Width - .5f || y > image.Height - .5f)
            return background;

        x = Math.Clamp(x, 0, image.Width - 1);
        y = Math.Clamp(y, 0, image.Height - 1);
        int left = (int)x, top = (int)y;
        float dx = x - left, dy = y - top;
        var topRow = image.Row(top);
        if (dx < .00001f && dy < .00001f)
            return topRow[left];

        int right = Math.Min(left + 1, image.Width - 1);
        var bottomRow = image.Row(Math.Min(top + 1, image.Height - 1));
        var p = Vector4.Lerp(
            Vector4.Lerp(topRow[left].Premultiply(), topRow[right].Premultiply(), dx),
            Vector4.Lerp(bottomRow[left].Premultiply(), bottomRow[right].Premultiply(), dx), dy);
        return Pixel.FromPremultiplied(p);
    }

    private sealed record RenderPlan(
        int Width, int Height, Vector2 Pivot, float Cos, float Sin, int AppliedCrop, float CircleRadius = 0,
        float PostCos = 1, float PostSin = 0, CropQuad? Quad = null)
    {
        public int ResultWidth => CircleRadius > 0 ? Width : Extent(Width, Height);
        public int ResultHeight => CircleRadius > 0 ? Height : Extent(Height, Width);

        private int Extent(int along, int across) =>
            Math.Max(1, (int)MathF.Ceiling(MathF.Abs(PostCos) * along + MathF.Abs(PostSin) * across));

        public CropOutline SourceOutline()
        {
            if (CircleRadius > 0)
                return new CropOutline([], new DetectedCircle(Pivot, CircleRadius));

            if (Quad is { } quad)
            {
                Vector2[] corners = [
                    quad.Map(-Width / 2f, -Height / 2f), quad.Map(Width / 2f, -Height / 2f),
                    quad.Map(Width / 2f, Height / 2f), quad.Map(-Width / 2f, Height / 2f)
                ];
                int start = (PostCos, PostSin) switch
                {
                    (0, 1) => 3,
                    (-1, 0) => 2,
                    (0, -1) => 1,
                    _ => 0
                };
                return new CropOutline(Array.AsReadOnly(Enumerable.Range(0, 4).Select(i => corners[(start + i) % 4]).ToArray()));
            }

            var x = new Vector2(Cos, -Sin) * (Width / 2f);
            var y = new Vector2(Sin, Cos) * (Height / 2f);
            return new CropOutline(Array.AsReadOnly(new[] { Pivot - x - y, Pivot + x - y, Pivot + x + y, Pivot - x + y }));
        }
    }

    private readonly record struct CropQuad(Vector2 TopLeft, Vector2 TopRight, Vector2 BottomRight, Vector2 BottomLeft,
        int Width, int Height)
    {
        public Vector2 Map(float x, float y)
        {
            float across = x / Width + .5f, down = y / Height + .5f;
            return Vector2.Lerp(Vector2.Lerp(TopLeft, TopRight, across),
                Vector2.Lerp(BottomLeft, BottomRight, across), down);
        }
    }
}

