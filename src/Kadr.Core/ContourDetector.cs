using System.Numerics;

namespace Kadr.Core;

internal static class ContourDetector
{
    internal const float SquareAspectLimit = 1.065f;
    public static IReadOnlyList<DetectedContour> Find(Raster image, int sensitivity)
    {
        int width = image.Width, height = image.Height;
        if (width < 12 || height < 12)
            return [];

        var edge = SampleEdges(image);
        bool transparent = edge.Count(sample => sample.Pixel.Alpha < 48 * 257) > edge.Count / 2;
        int baseThreshold = (int)(43 - .35f * sensitivity);
        var raw = new bool[width * height];
        if (transparent)
        {
            int alphaThreshold = Math.Clamp(baseThreshold, 7, 58) * 257;
            for (int y = 0; y < height; y++)
            {
                var row = image.Row(y);
                for (int x = 0; x < width; x++)
                    raw[y * width + x] = row[x].Alpha > alphaThreshold;
            }
            return InReadingOrder(FindShapes(Smooth(raw, width, height), width, height));
        }

        var (background, deviations) = EstimateBackdrop(image, edge);
        int edgeNoise = deviations[deviations.Length * 65 / 100];
        int threshold = Math.Clamp(baseThreshold + Math.Min(15, edgeNoise * 2), 7, 58);

        // A scanner shadow or a light paper edge can be much fainter than the artwork inside it.
        int weakContrast = Math.Max(4, deviations[deviations.Length * 85 / 100] + Math.Max(3, baseThreshold / 7));
        var edgeColors = edge.Select(sample => Difference(sample.Pixel, background.At(sample.X, sample.Y)).Color).Order().ToArray();
        int weakColor = Math.Max(5, edgeColors[edgeColors.Length * 3 / 4] + Math.Max(3, baseThreshold / 6));
        var faint = new bool[raw.Length];
        for (int y = 0; y < height; y++)
        {
            var row = image.Row(y);
            for (int x = 0; x < width; x++)
            {
                var (contrast, color) = Difference(row[x], background.At(x, y));
                raw[y * width + x] = contrast > threshold;
                faint[y * width + x] = contrast > weakContrast || color > weakColor;
            }
        }

        var contours = FindShapes(Smooth(raw, width, height), width, height);
        AddOuterShapes(contours, FindShapes(Smooth(faint, width, height), width, height));
        FindEdgePixels(image, raw, Math.Max(7, edgeNoise + Math.Max(5, baseThreshold / 6)));
        AddOuterShapes(contours, FindShapes(Smooth(raw, width, height), width, height));
        return InReadingOrder(contours);
    }

    private static void FindEdgePixels(Raster image, bool[] mask, int threshold)
    {
        Array.Clear(mask);
        for (int y = 2; y < image.Height - 2; y++)
        {
            var row = image.Row(y);
            var above = image.Row(y - 2);
            var below = image.Row(y + 2);
            for (int x = 2; x < row.Length - 2; x++)
                mask[y * row.Length + x] = EdgeContrast(row[x - 2], row[x + 2]) > threshold ||
                    EdgeContrast(above[x], below[x]) > threshold;
        }

        static int EdgeContrast(Pixel a, Pixel b) => Math.Max(Math.Abs(a.Red - b.Red),
            Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue))) / 257;
    }

    private static void AddOuterShapes(List<Component> contours, List<Component> faint)
    {
        foreach (var candidate in faint.OrderByDescending(item => item.Area))
        {
            if (contours.Any(existing => IsSameCircle(existing, candidate) || IsSameRectangle(existing, candidate) ||
                (existing.Area >= candidate.Area / 1.10f && Contains(existing, candidate))))
                continue;

            contours.RemoveAll(existing => Contains(candidate, existing));
            contours.Add(candidate);
        }
    }

    private static bool IsSameCircle(Component existing, Component candidate) =>
        existing.Contour.Circle is { } first && candidate.Contour.Circle is { } second &&
        MathF.Min(first.Radius, second.Radius) >= MathF.Max(first.Radius, second.Radius) * .75f &&
        Vector2.Distance(first.Center, second.Center) <= MathF.Min(first.Radius, second.Radius) * .20f;

    private static bool IsSameRectangle(Component existing, Component candidate)
    {
        if (existing.Contour.Circle is not null || candidate.Contour.Circle is not null)
            return false;

        // Keep the high-contrast fit when the weaker passes only pick up the shadow around it.
        var known = existing.Contour.Corners;
        var alternate = candidate.Contour.Corners;
        var edgeX = known[1] - known[0];
        var edgeY = known[3] - known[0];
        float width = edgeX.Length(), height = edgeY.Length();
        float tolerance = 2 + Math.Min(width, height) * .055f;
        return HasMatchingSides(edgeX / width, width) && HasMatchingSides(edgeY / height, height);

        bool HasMatchingSides(Vector2 axis, float span)
        {
            float first = float.PositiveInfinity, last = float.NegativeInfinity;
            foreach (var point in alternate)
            {
                float position = Vector2.Dot(point - known[0], axis);
                first = Math.Min(first, position);
                last = Math.Max(last, position);
            }
            return MathF.Abs(first) <= tolerance && MathF.Abs(last - span) <= tolerance;
        }
    }

    private static bool Contains(Component outer, Component inner)
    {
        var corners = outer.Contour.Corners;
        Vector2 x = corners[1] - corners[0], y = corners[3] - corners[0];
        float margin = 1.5f + .035f * Math.Min(x.Length(), y.Length());
        float xMargin = margin * x.Length(), yMargin = margin * y.Length();
        return inner.Contour.Hull.All(point =>
        {
            var relative = point - corners[0];
            float alongX = Vector2.Dot(relative, x), alongY = Vector2.Dot(relative, y);
            return alongX >= -xMargin && alongX <= x.LengthSquared() + xMargin &&
                alongY >= -yMargin && alongY <= y.LengthSquared() + yMargin;
        });
    }

    private static List<EdgeSample> SampleEdges(Raster image)
    {
        var edge = new List<EdgeSample>();
        for (int y = 0; y < image.Height; y += 2)
        {
            var row = image.Row(y);
            bool borderRow = y < Math.Max(2, image.Height / 40) || y >= image.Height - Math.Max(2, image.Height / 40);
            int border = Math.Max(2, image.Width / 40);
            for (int x = 0; x < image.Width; x += 2)
                if (borderRow || x < border || x >= image.Width - border)
                    edge.Add(new EdgeSample(x, y, row[x]));
        }
        return edge;
    }

    private static (Backdrop Model, int[] Deviations) EstimateBackdrop(Raster image, List<EdgeSample> samples)
    {
        var center = MedianColor(samples.Select(sample => Color(sample.Pixel)).ToArray());
        float centerX = (image.Width - 1) / 2f, centerY = (image.Height - 1) / 2f;
        var uniform = new Backdrop(center, Vector3.Zero, Vector3.Zero, centerX, centerY);
        var uniformNoise = Noise(uniform);
        var horizontal = new Vector3[image.Height];
        for (int y = 0; y < horizontal.Length; y++)
        {
            var row = image.Row(y);
            horizontal[y] = Color(row[^1]) - Color(row[0]);
        }
        var vertical = new Vector3[image.Width];
        for (int x = 0; x < vertical.Length; x++)
            vertical[x] = Color(image.Row(image.Height - 1)[x]) - Color(image.Row(0)[x]);

        // Opposite borders estimate slow changes in illumination. Medians discard isolated specks and shadows.
        var gradient = uniform with { Horizontal = MedianColor(horizontal) / (image.Width - 1),
            Vertical = MedianColor(vertical) / (image.Height - 1) };
        var gradientNoise = Noise(gradient);
        int quantile = uniformNoise.Length * 3 / 4;
        return gradientNoise[quantile] + 1 < uniformNoise[quantile] ? (gradient, gradientNoise) : (uniform, uniformNoise);

        int[] Noise(Backdrop model) => samples.Select(sample => Difference(sample.Pixel, model.At(sample.X, sample.Y)).Contrast)
            .Order().ToArray();
    }

    private static Vector3 Color(Pixel pixel) => new(pixel.Red, pixel.Green, pixel.Blue);

    private static Vector3 MedianColor(Vector3[] values) => new(
        values.Select(p => p.X).Order().ElementAt(values.Length / 2),
        values.Select(p => p.Y).Order().ElementAt(values.Length / 2),
        values.Select(p => p.Z).Order().ElementAt(values.Length / 2));

    private static (int Contrast, int Color) Difference(Pixel pixel, Vector3 background)
    {
        var delta = (Color(pixel) - background) / 257;
        int red = (int)delta.X, green = (int)delta.Y, blue = (int)delta.Z;
        int brightness = Math.Abs((red * 3 + green * 6 + blue) / 10);
        int chroma = Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
        return (Math.Max(brightness, chroma * 2 / 3) * pixel.Alpha / 65535, chroma * pixel.Alpha / 65535);
    }

    // A 3×3 vote connects small breaks and removes isolated scanner specks.
    private static bool[] Smooth(bool[] source, int width, int height)
    {
        var mask = (bool[])source.Clone();
        for (int y = 1; y < height - 1; y++)
        for (int x = 1; x < width - 1; x++)
        {
            int votes = 0;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (source[(y + dy) * width + x + dx])
                    votes++;
            mask[y * width + x] = votes >= (source[y * width + x] ? 3 : 5);
        }
        return mask;
    }

    private static List<Component> FindShapes(bool[] mask, int width, int height)
    {
        var queue = new int[mask.Length];
        var candidates = new List<Component>();
        for (int start = 0; start < mask.Length; start++)
        {
            if (!mask[start])
                continue;

            int head = 0, count = 1;
            int left = width, top = height, right = 0, bottom = 0, edgeCount = 0;
            queue[0] = start;
            mask[start] = false;

            while (head < count)
            {
                int index = queue[head++];
                int y = Math.DivRem(index, width, out int x);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                if (x == 0 || x == width - 1 || y == 0 || y == height - 1)
                    edgeCount++;

                if (x > 0) Enqueue(index - 1);
                if (x + 1 < width) Enqueue(index + 1);
                if (y > 0) Enqueue(index - width);
                if (y + 1 < height) Enqueue(index + width);
                if (y > 0 && x > 0) Enqueue(index - width - 1);
                if (y > 0 && x + 1 < width) Enqueue(index - width + 1);
                if (y + 1 < height && x > 0) Enqueue(index + width - 1);
                if (y + 1 < height && x + 1 < width) Enqueue(index + width + 1);
            }

            int boxWidth = right - left + 1, boxHeight = bottom - top + 1;
            if (count < Math.Max(30, Math.Min(mask.Length / 1600, boxWidth + boxHeight)) || boxWidth < 9 || boxHeight < 9)
                continue;
            if (count > mask.Length * .95 || edgeCount > (width + height) * 1.75)
                continue;
            var min = Enumerable.Repeat(width, boxHeight).ToArray();
            var max = new int[boxHeight];
            for (int i = 0; i < count; i++)
            {
                int y = Math.DivRem(queue[i], width, out int x) - top;
                min[y] = Math.Min(min[y], x);
                max[y] = Math.Max(max[y], x);
            }

            var points = new List<Vector2>();
            for (int y = 0; y < boxHeight; y++)
            {
                if (min[y] == width)
                    continue;
                points.Add(new Vector2(min[y] + .5f, top + y + .5f));
                points.Add(new Vector2(max[y] + .5f, top + y + .5f));
            }
            var hull = ConvexHull(points);
            var contour = hull.Length >= 3 ? FitShape(hull, queue.AsSpan(0, count), width) : null;
            if (contour is not null)
            {
                float area = MeasureHull(hull).Area;
                if (area >= mask.Length * .0007f)
                    candidates.Add(new Component(contour, area, (left + right) / 2f, (top + bottom) / 2f, boxHeight));
            }

            void Enqueue(int index)
            {
                if (!mask[index])
                    return;
                mask[index] = false;
                queue[count++] = index;
            }
        }

        return candidates;
    }

    private static IReadOnlyList<DetectedContour> InReadingOrder(List<Component> candidates)
    {
        if (candidates.Count == 0)
            return [];

        var rows = new List<List<Component>>();
        foreach (var candidate in candidates.OrderBy(candidate => candidate.Y))
        {
            var row = rows.Find(items => candidate.Y - items[0].Y <= .45f * Math.Min(candidate.Height, items[0].Height));
            if (row is null)
                rows.Add([candidate]);
            else
                row.Add(candidate);
        }
        return rows.SelectMany(row => row.OrderBy(candidate => candidate.X))
            .Select(candidate => candidate.Contour).ToArray();
    }

    private static Vector2[] ConvexHull(IEnumerable<Vector2> points)
    {
        var sorted = points.Distinct().OrderBy(point => point.X).ThenBy(point => point.Y).ToArray();
        var lower = Half(sorted);
        var upper = Half(sorted.Reverse());
        return lower.SkipLast(1).Concat(upper.SkipLast(1)).ToArray();

        static List<Vector2> Half(IEnumerable<Vector2> sequence)
        {
            var half = new List<Vector2>();
            foreach (var point in sequence)
            {
                while (half.Count >= 2 && Cross(half[^1] - half[^2], point - half[^1]) <= 0)
                    half.RemoveAt(half.Count - 1);
                half.Add(point);
            }
            return half;
        }

        static float Cross(Vector2 first, Vector2 second) => first.X * second.Y - first.Y * second.X;
    }

    private static DetectedContour? FitShape(Vector2[] hull, ReadOnlySpan<int> pixels, int stride)
    {
        float bestArea = float.PositiveInfinity;
        float aspect = 1;
        Vector2 bestEdge = Vector2.UnitX;
        Vector2[] corners = [];
        for (int i = 0; i < hull.Length; i++)
        {
            Vector2 u = Vector2.Normalize(hull[(i + 1) % hull.Length] - hull[i]);
            Vector2 v = new(-u.Y, u.X);
            float left = float.PositiveInfinity, right = float.NegativeInfinity;
            float top = float.PositiveInfinity, bottom = float.NegativeInfinity;
            foreach (Vector2 point in hull)
            {
                float x = Vector2.Dot(point, u), y = Vector2.Dot(point, v);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }

            float w = right - left + 1, h = bottom - top + 1;
            if (w * h >= bestArea)
                continue;

            bestArea = w * h;
            aspect = Math.Max(w, h) / Math.Min(w, h);
            corners =
            [
                u * (left - .5f) + v * (top - .5f),
                u * (right + .5f) + v * (top - .5f),
                u * (right + .5f) + v * (bottom + .5f),
                u * (left - .5f) + v * (bottom + .5f)
            ];
            bestEdge = w >= h ? u : v;
        }
        var (area, perimeter) = MeasureHull(hull);
        if (aspect <= 1.11f && area / bestArea is >= .70f and <= .85f && 4 * MathF.PI * area / (perimeter * perimeter) > .88f)
        {
            var circle = FitCircle(hull);
            if (HasRoundBoundary(hull, circle, pixels, stride))
            {
                float left = hull.Min(point => point.X) - .5f, right = hull.Max(point => point.X) + .5f;
                float top = hull.Min(point => point.Y) - .5f, bottom = hull.Max(point => point.Y) + .5f;
                corners = [new(left, top), new(right, top), new(right, bottom), new(left, bottom)];
                return new DetectedContour(Array.AsReadOnly(hull), Array.AsReadOnly(corners), 0,
                    CanAlign: false, Shape: DetectedShape.Circle, Circle: circle);
            }
        }

        if (area / bestArea < .86f || !HasFourSides(corners, pixels, stride))
            return null;

        corners = TightenRectangle(corners, pixels, stride);
        float sideX = Vector2.Distance(corners[0], corners[1]), sideY = Vector2.Distance(corners[0], corners[3]);
        DetectedShape shape = Math.Max(sideX, sideY) / Math.Min(sideX, sideY) <= SquareAspectLimit
            ? DetectedShape.Square : DetectedShape.Rectangle;
        // Align the side closest to horizontal to keep the object's orientation in the source.
        if (MathF.Abs(bestEdge.Y) > MathF.Abs(bestEdge.X))
            bestEdge = new Vector2(-bestEdge.Y, bestEdge.X);
        return new DetectedContour(Array.AsReadOnly(hull), Array.AsReadOnly(corners), EdgeAngle(bestEdge), Shape: shape);
    }

    private static Vector2[] TightenRectangle(Vector2[] corners, ReadOnlySpan<int> pixels, int stride)
    {
        Vector2 axisX = corners[1] - corners[0], axisY = corners[3] - corners[0];
        float width = axisX.Length(), height = axisY.Length();
        axisX /= width;
        axisY /= height;
        const int slices = 17;
        var left = new float[slices];
        var right = new float[slices];
        var top = new float[slices];
        var bottom = new float[slices];
        Array.Fill(left, float.PositiveInfinity);
        Array.Fill(right, float.NegativeInfinity);
        Array.Fill(top, float.PositiveInfinity);
        Array.Fill(bottom, float.NegativeInfinity);
        foreach (int index in pixels)
        {
            int y = Math.DivRem(index, stride, out int x);
            var point = new Vector2(x + .5f, y + .5f) - corners[0];
            float alongX = Vector2.Dot(point, axisX), alongY = Vector2.Dot(point, axisY);
            if (Slice(alongY / height) is int row)
            {
                left[row] = Math.Min(left[row], alongX);
                right[row] = Math.Max(right[row], alongX);
            }
            if (Slice(alongX / width) is int column)
            {
                top[column] = Math.Min(top[column], alongY);
                bottom[column] = Math.Max(bottom[column], alongY);
            }
        }

        // Central sections avoid rounded corners and isolated extrema from dust and scanner shadows.
        float paddingX = (MathF.Abs(axisX.X) + MathF.Abs(axisX.Y)) / 2;
        float paddingY = (MathF.Abs(axisY.X) + MathF.Abs(axisY.Y)) / 2;
        float minX = Math.Max(0, Median(left, paddingX) - paddingX);
        float maxX = Math.Min(width, Median(right, width - paddingX) + paddingX);
        float minY = Math.Max(0, Median(top, paddingY) - paddingY);
        float maxY = Math.Min(height, Median(bottom, height - paddingY) + paddingY);
        return [At(minX, minY), At(maxX, minY), At(maxX, maxY), At(minX, maxY)];

        Vector2 At(float x, float y) => corners[0] + axisX * x + axisY * y;

        static int? Slice(float position) => position is >= .16f and < .84f
            ? Math.Min(slices - 1, (int)((position - .16f) / .68f * slices)) : null;

        static float Median(float[] bounds, float fallback)
        {
            var supported = bounds.Where(float.IsFinite).Order().ToArray();
            return supported.Length >= slices / 2 ? supported[supported.Length / 2] : fallback;
        }
    }

    private static bool HasFourSides(Vector2[] corners, ReadOnlySpan<int> pixels, int stride)
    {
        Vector2 axisX = corners[1] - corners[0], axisY = corners[3] - corners[0];
        float width = axisX.Length(), height = axisY.Length();
        axisX /= width;
        axisY /= height;
        float tolerance = 1.25f + Math.Min(width, height) * .03f;
        const int bins = 16;
        uint top = 0, bottom = 0, left = 0, right = 0;
        foreach (int index in pixels)
        {
            int y = Math.DivRem(index, stride, out int x);
            var point = new Vector2(x + .5f, y + .5f) - corners[0];
            float alongX = Vector2.Dot(point, axisX), alongY = Vector2.Dot(point, axisY);
            if (alongY <= tolerance) top |= Bin(alongX / width);
            if (alongY >= height - tolerance) bottom |= Bin(alongX / width);
            if (alongX <= tolerance) left |= Bin(alongY / height);
            if (alongX >= width - tolerance) right |= Bin(alongY / height);
        }

        int topCount = BitOperations.PopCount(top), bottomCount = BitOperations.PopCount(bottom);
        int leftCount = BitOperations.PopCount(left), rightCount = BitOperations.PopCount(right);
        return Math.Min(Math.Min(topCount, bottomCount), Math.Min(leftCount, rightCount)) >= 12 &&
            topCount + bottomCount + leftCount + rightCount >= 53 &&
            HasContinuousMiddle(top) && HasContinuousMiddle(bottom) && HasContinuousMiddle(left) && HasContinuousMiddle(right);

        static bool HasContinuousMiddle(uint side)
        {
            const uint interiorStarts = 0x1ff8; // Possible starts of a three-bin gap away from the corners.
            uint missing = ~side;
            return (missing & (missing >> 1) & (missing >> 2) & interiorStarts) == 0;
        }

        // The middle of each side is decisive. Small corner rounding is common on cards.
        static uint Bin(float position) => position is >= .045f and <= .955f
            ? 1u << Math.Min(bins - 1, (int)((position - .045f) / .91f * bins)) : 0;
    }

    private static bool HasRoundBoundary(Vector2[] hull, DetectedCircle circle, ReadOnlySpan<int> pixels, int stride)
    {
        float tolerance = 1.4f + circle.Radius * .065f;
        if (hull.Any(point => MathF.Abs(Vector2.Distance(point, circle.Center) - circle.Radius) > tolerance))
            return false;

        float allowedStraightEdge = 1.25f + circle.Radius * .045f;
        for (int i = 0; i < hull.Length; i++)
        {
            var start = hull[i];
            var edge = hull[(i + 1) % hull.Length] - start;
            float position = Math.Clamp(Vector2.Dot(circle.Center - start, edge) / edge.LengthSquared(), 0, 1);
            if (circle.Radius - Vector2.Distance(circle.Center, start + edge * position) > allowedStraightEdge)
                return false;
        }

        float min = MathF.Max(0, circle.Radius - tolerance), max = circle.Radius + tolerance;
        const int bins = 32;
        uint arcs = 0;
        foreach (int index in pixels)
        {
            int y = Math.DivRem(index, stride, out int x);
            var point = new Vector2(x + .5f, y + .5f) - circle.Center;
            float distance = point.LengthSquared();
            if (distance < min * min || distance > max * max)
                continue;
            int arc = (int)((MathF.Atan2(point.Y, point.X) + MathF.PI) * (bins / MathF.Tau));
            arcs |= 1u << (arc % bins);
        }
        return BitOperations.PopCount(arcs) >= 30;
    }

    internal static float EdgeAngle(Vector2 edge)
    {
        float angle = MathF.Atan2(edge.Y, edge.X) * 180 / MathF.PI;
        if (angle >= 90) return angle - 180;
        if (angle < -90) return angle + 180;
        return angle;
    }

    private static (float Area, float Perimeter) MeasureHull(IReadOnlyList<Vector2> hull)
    {
        Vector2 origin = hull[0];
        float doubleArea = 0, perimeter = 0;
        for (int i = 0; i < hull.Count; i++)
        {
            Vector2 a = hull[i] - origin, b = hull[(i + 1) % hull.Count] - origin;
            doubleArea += a.X * b.Y - a.Y * b.X;
            perimeter += Vector2.Distance(a, b);
        }
        return (MathF.Abs(doubleArea) / 2, perimeter);
    }

    private static DetectedCircle FitCircle(Vector2[] hull)
    {
        var origin = new Vector2(hull.Average(point => point.X), hull.Average(point => point.Y));
        double xx = 0, xy = 0, yy = 0, xq = 0, yq = 0;
        foreach (var point in hull)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double q = x * x + y * y;
            xx += x * x;
            xy += x * y;
            yy += y * y;
            xq += x * q;
            yq += y * q;
        }

        double determinant = xx * yy - xy * xy;
        var center = determinant <= 0 ? origin : origin + new Vector2(
            (float)((yy * xq - xy * yq) / (2 * determinant)),
            (float)((xx * yq - xy * xq) / (2 * determinant)));
        float radius = hull.Select(point => Vector2.Distance(point, center)).Order().ElementAt(hull.Length / 2);
        return new DetectedCircle(center, radius + .5f);
    }

    private sealed record Component(DetectedContour Contour, float Area, float X, float Y, int Height);
    private readonly record struct EdgeSample(int X, int Y, Pixel Pixel);
    private readonly record struct Backdrop(Vector3 Center, Vector3 Horizontal, Vector3 Vertical, float CenterX, float CenterY)
    {
        public Vector3 At(int x, int y) => Center + Horizontal * (x - CenterX) + Vertical * (y - CenterY);
    }
}
