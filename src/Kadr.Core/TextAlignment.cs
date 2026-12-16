namespace Kadr.Core;

internal static class TextAlignment
{
    public static float Estimate(int width, int height, float radius, Func<float, float, Pixel> sample)
    {
        float step = Math.Max(1, Math.Max(width, height) / 176f);
        int columns = (int)(width / step), rows = (int)(height / step);
        if (columns < 24 || rows < 24)
            return 0;

        var light = new float[columns * rows];
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            var pixel = sample((x + .5f - columns / 2f) * step, (y + .5f - rows / 2f) * step);
            float alpha = pixel.Alpha / 65535f;
            light[y * columns + x] = 1 - alpha +
                alpha * (pixel.Red * .21f + pixel.Green * .72f + pixel.Blue * .07f) / 65535;
        }

        const int distance = 3;
        var ink = new List<(float X, float Y, float Weight)>();
        int marginX = Math.Max(distance, columns / 9), marginY = Math.Max(distance, rows / 9);
        float innerRadius = radius * .79f / step;
        for (int y = marginY; y < rows - marginY; y++)
        for (int x = marginX; x < columns - marginX; x++)
        {
            float dx = x + .5f - columns / 2f, dy = y + .5f - rows / 2f;
            if (radius > 0 && dx * dx + dy * dy > innerRadius * innerRadius)
                continue;
            int index = y * columns + x;
            float neighboringLight = (light[index - distance] + light[index + distance] +
                light[index - distance * columns] + light[index + distance * columns]) / 4;
            float contrast = neighboringLight - light[index];
            if (contrast > .05f)
                ink.Add((dx, dy, Math.Min(contrast, .22f)));
        }

        // Require a line with enough span, then compare its projection with competing directions.
        if (ink.Count < 30 || ink.Count > rows * columns / 4 ||
            Math.Max(ink.Max(p => p.X) - ink.Min(p => p.X), ink.Max(p => p.Y) - ink.Min(p => p.Y)) < 18)
            return 0;

        var histogram = new float[2 * Math.Max(columns, rows) + 4];
        var coarse = new List<(float Angle, float Score)>();
        for (int angle = -90; angle < 90; angle += 2)
            if (AllowedAngle(angle))
                coarse.Add((angle, Score(angle)));
        var best = coarse.MaxBy(candidate => candidate.Score);
        float separate = coarse.Where(candidate =>
            Math.Min(Math.Abs(candidate.Angle - best.Angle), 180 - Math.Abs(candidate.Angle - best.Angle)) >= 7)
            .Max(candidate => candidate.Score);
        if (best.Score < separate * 1.13f)
            return 0;

        float start = best.Angle - 2, end = best.Angle + 2;
        for (float angle = start; angle <= end; angle += .5f)
        {
            if (Math.Abs(angle) > 90 || !AllowedAngle(angle))
                continue;
            float score = Score(angle);
            if (score > best.Score)
                best = (angle, score);
        }
        return Math.Abs(best.Angle) >= .5f && best.Score >= Score(0) * 1.08f ? best.Angle : 0;

        bool AllowedAngle(float angle) => radius > 0 || Math.Abs(Math.IEEERemainder(angle, 90)) <= 12;

        float Score(float degrees)
        {
            Array.Clear(histogram);
            float angle = degrees * MathF.PI / 180;
            float sin = MathF.Sin(angle), cos = MathF.Cos(angle);
            foreach (var point in ink)
            {
                float axis = point.Y * cos - point.X * sin + histogram.Length / 2f;
                int slot = (int)axis;
                float remainder = axis - slot;
                histogram[slot] += point.Weight * (1 - remainder);
                histogram[slot + 1] += point.Weight * remainder;
            }
            float energy = 0;
            for (int i = 1; i < histogram.Length; i++)
            {
                float adjacent = histogram[i] + histogram[i - 1];
                energy += adjacent * adjacent;
            }
            return energy;
        }
    }
}
