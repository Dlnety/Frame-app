using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Kadr.Core;
using Vector2 = System.Numerics.Vector2;

namespace Kadr;

public sealed class PreviewSurface : Control
{
    private const double MaxZoom = 8;
    private static readonly IBrush GridDot = new SolidColorBrush(Color.FromArgb(65, 50, 18, 122));
    private static readonly IBrush OriginalBackground = new SolidColorBrush(Color.Parse("#C5C5E3"));
    private static readonly IBrush ResultBackground = new SolidColorBrush(Color.Parse("#B2AAE3"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#32127A"));
    private static readonly Pen Outline = new(Accent, 1.5);
    private static readonly Pen OtherOutline = new(new SolidColorBrush(Color.FromArgb(150, 50, 18, 122)), 1.2);
    private static readonly Typeface Inter = new("avares://Avalonia.Fonts.Inter/Assets#Inter, Segoe UI, sans-serif");
    private static readonly Cursor SelectCursor = new(StandardCursorType.Hand);
    private Bitmap? bitmap;
    private IReadOnlyList<DetectedContour> objects = [];
    private CropOutline? cropOutline;
    private int selected;
    private Size original;
    private string? hint;
    private double liveTilt;
    private double zoom = 1;
    private Vector pan;
    private IPointer? panPointer;
    private Point panStart;
    private Vector panOrigin;
    private bool dragged;
    public string Variant { get; set; } = "Original";
    internal double Zoom => zoom;
    internal bool HasFrame => bitmap is not null;
    internal Point ImageCenter => ImageRect().Center;
    internal bool CanZoomIn => bitmap is not null && zoom < MaxZoom;
    internal bool CanZoomOut => bitmap is not null && zoom > 1;
    internal event Action<int>? ObjectPicked;
    internal event Action? ImageDoubleTapped;
    internal event Action? ZoomChanged;

    internal void SetFrame(Bitmap? next)
    {
        if (next != bitmap)
        {
            bitmap?.Dispose();
            bitmap = next;
            if (next is null)
                ResetZoom();
            ZoomChanged?.Invoke();
        }
        InvalidateVisual();
    }

    internal void StepZoom(int direction) => ChangeZoom(direction, new Point(Bounds.Width / 2, Bounds.Height / 2));

    internal void ResetZoom()
    {
        zoom = 1;
        pan = default;
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    private void ChangeZoom(int direction, Point anchor)
    {
        if (bitmap is null)
            return;
        double next = Math.Clamp(zoom * Math.Pow(1.25, direction), 1, MaxZoom);
        if (Math.Abs(next - zoom) < .0001)
            return;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        pan += (anchor - center - pan) * (1 - next / zoom);
        zoom = next;
        pan = ConstrainPan(pan);
        InvalidateVisual();
        ZoomChanged?.Invoke();
    }

    internal void SetLiveTilt(double degrees)
    {
        liveTilt = degrees;
        InvalidateVisual();
    }

    internal void SetObjects(IReadOnlyList<DetectedContour> found, int objectNumber, Size sourceSize,
        CropOutline? selectedOutline)
    {
        objects = found;
        cropOutline = selectedOutline;
        selected = objectNumber;
        original = sourceSize;
        Cursor = found.Count > 1 ? SelectCursor : null;
        InvalidateVisual();
    }

    internal void SetHint(string? text)
    {
        hint = text;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var surface = new Rect(Bounds.Size);
        bool isResult = Variant == "Result";
        context.FillRectangle(isResult ? ResultBackground : OriginalBackground, surface);
        for (double y = 10; y < surface.Height; y += 16)
        for (double x = 10; x < surface.Width; x += 16)
            context.DrawEllipse(GridDot, null, new Point(x, y), .8, .8);

        if (bitmap is null)
        {
            if (hint is not null)
            {
                var formatted = new FormattedText(hint, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Inter, 12, Brushes.Black)
                {
                    MaxTextWidth = Math.Max(1, surface.Width - 24), TextAlignment = TextAlignment.Center
                };
                context.DrawText(formatted, new Point((surface.Width - formatted.MaxTextWidth) / 2,
                    (surface.Height - formatted.Height) / 2));
            }
            return;
        }

        var rect = ImageRect();
        if (rect.Width == 0)
            return;
        using var viewport = context.PushClip(surface);
        if (isResult && Math.Abs(liveTilt) > .001)
        {
            double radians = liveTilt * Math.PI / 180;
            double cosine = Math.Abs(Math.Cos(radians)), sine = Math.Abs(Math.Sin(radians));
            double scale = zoom > 1 ? 1 : Math.Min(1, Math.Min(
                surface.Width / (rect.Width * cosine + rect.Height * sine),
                surface.Height / (rect.Width * sine + rect.Height * cosine)));
            Point center = rect.Center;
            var transform = Matrix.CreateTranslation(-center.X, -center.Y) *
                Matrix.CreateScale(scale, scale) * Matrix.CreateRotation(radians) *
                Matrix.CreateTranslation(center.X, center.Y);
            using var rotation = context.PushTransform(transform);
            DrawTransparencyGrid(context, rect, surface.TransformToAABB(transform.Invert()));
            context.DrawImage(bitmap, rect);
        }
        else
        {
            if (isResult)
                DrawTransparencyGrid(context, rect, surface);
            context.DrawImage(bitmap, rect);
        }

        if (objects.Count == 0 || original.Width <= 0 || original.Height <= 0)
            return;

        for (int i = 1; i <= objects.Count; i++)
            if (i != selected)
                DrawObject(objects[i - 1], i, false);
        if (selected >= 1 && selected <= objects.Count)
            DrawObject(objects[selected - 1], selected, true);

        void DrawObject(DetectedContour contour, int number, bool active)
        {
            var crop = active ? cropOutline : null;
            var circle = crop is null ? contour.Circle : crop.Circle;
            var corners = crop?.Corners ?? contour.Corners;
            var pen = active ? Outline : OtherOutline;
            Point center;
            double labelY;
            if (circle is not null)
            {
                center = At(circle.Center);
                double radiusX = circle.Radius * rect.Width / original.Width;
                double radiusY = circle.Radius * rect.Height / original.Height;
                context.DrawEllipse(null, pen, center, radiusX, radiusY);
                labelY = center.Y - radiusY;
            }
            else
            {
                context.DrawGeometry(null, pen, Geometry(corners));
                center = At((corners[0] + corners[2]) / 2);
                labelY = rect.Y + corners.Min(point => point.Y) * rect.Height / original.Height;
            }
            if (active)
            {
                context.DrawLine(Outline, center + new Vector(-5, 0), center + new Vector(5, 0));
                context.DrawLine(Outline, center + new Vector(0, -5), center + new Vector(0, 5));
            }
            if (objects.Count > 1)
            {
                var label = new FormattedText(number.ToString(), System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Inter,
                    10, Brushes.White);
                double labelWidth = Math.Max(16, label.Width + 7);
                context.FillRectangle(Accent, new Rect(center.X - labelWidth / 2, labelY - 5, labelWidth, 16), 7);
                context.DrawText(label, new Point(center.X - label.Width / 2, labelY - 5 + (16 - label.Height) / 2));
            }
        }

        Point At(Vector2 point) =>
            new(rect.X + point.X * rect.Width / original.Width, rect.Y + point.Y * rect.Height / original.Height);

        StreamGeometry Geometry(IReadOnlyList<Vector2> points)
        {
            var outline = new StreamGeometry();
            using var path = outline.Open();
            path.BeginFigure(At(points[0]), false);
            for (int i = 1; i < points.Count; i++)
                path.LineTo(At(points[i]));
            path.EndFigure(true);
            return outline;
        }
    }

    private static void DrawTransparencyGrid(DrawingContext context, Rect rect, Rect surface)
    {
        const double tile = 12;
        // At high zoom, draw just the tiles near the viewport, including during rotation.
        var near = rect.Intersect(surface);
        if (near.Width <= 0 || near.Height <= 0)
            return;
        int firstX = Math.Max(0, (int)Math.Floor((near.X - rect.X) / tile));
        int firstY = Math.Max(0, (int)Math.Floor((near.Y - rect.Y) / tile));
        using var clip = context.PushClip(rect);
        context.FillRectangle(Brushes.White, rect);
        for (int y = firstY; rect.Y + y * tile < near.Bottom; y++)
        for (int x = firstX; rect.X + x * tile < near.Right; x++)
            if ((x + y) % 2 == 0)
                context.FillRectangle(OriginalBackground, new Rect(rect.X + x * tile, rect.Y + y * tile, tile, tile));
    }

    protected override void OnTapped(TappedEventArgs e)
    {
        base.OnTapped(e);
        if (dragged || bitmap is null || !ImageRect().Contains(e.GetPosition(this)))
            return;
        PickObject(e.GetPosition(this));
    }

    protected override void OnDoubleTapped(TappedEventArgs e)
    {
        base.OnDoubleTapped(e);
        if (!dragged && ImageRect().Contains(e.GetPosition(this)) && bitmap is not null)
            ImageDoubleTapped?.Invoke();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (bitmap is null || e.Delta.Y == 0)
            return;
        ChangeZoom(Math.Sign(e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (panPointer is not null || (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed))
            return;
        dragged = false;
        if (!CanZoomOut)
            return;
        panStart = e.GetPosition(this);
        panOrigin = pan;
        panPointer = e.Pointer;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer != panPointer)
            return;
        Vector delta = e.GetPosition(this) - panStart;
        if (!dragged && delta.Length < 5)
            return;
        dragged = true;
        pan = ConstrainPan(panOrigin + delta);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != panPointer)
            return;
        e.Pointer.Capture(null);
        e.Handled = dragged;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == panPointer)
            panPointer = null;
    }

    private void PickObject(Point mouse)
    {
        if (objects.Count < 2)
            return;
        Rect rect = ImageRect();
        var point = new Vector2((float)((mouse.X - rect.X) / rect.Width * original.Width),
            (float)((mouse.Y - rect.Y) / rect.Height * original.Height));
        for (int i = 0; i < objects.Count; i++)
        {
            var contour = objects[i];
            bool inside = contour.Circle is { } circle
                ? Vector2.DistanceSquared(point, circle.Center) <= circle.Radius * circle.Radius
                : Contains(contour.Corners, point);
            if (!inside)
                continue;
            ObjectPicked?.Invoke(i + 1);
            return;
        }
    }

    private Rect ImageRect()
    {
        var size = FittedSize();
        if (size.Width <= 0)
            return default;
        double width = size.Width * zoom, height = size.Height * zoom;
        var offset = ConstrainPan(pan);
        return new Rect((Bounds.Width - width) / 2 + offset.X, (Bounds.Height - height) / 2 + offset.Y, width, height);
    }

    private Vector ConstrainPan(Vector offset)
    {
        var size = FittedSize();
        if (zoom <= 1 || size.Width <= 0)
            return default;
        double maxX = Math.Max(0, (size.Width * zoom - Bounds.Width) / 2 + 12);
        // Leave room to pan the top and bottom edges clear of the controls over the board.
        double edgeSpace = Math.Clamp(Bounds.Height * .28, 12, 64);
        double maxY = Math.Max(0, (size.Height * zoom - Bounds.Height) / 2 + edgeSpace);
        return new Vector(Math.Clamp(offset.X, -maxX, maxX), Math.Clamp(offset.Y, -maxY, maxY));
    }

    private Size FittedSize()
    {
        if (bitmap is null)
            return default;
        double padding = Math.Clamp(Bounds.Width * .08, 13, 28);
        double scale = Math.Min((Bounds.Width - padding * 2) / bitmap.PixelSize.Width,
            (Bounds.Height - padding * 2) / bitmap.PixelSize.Height);
        if (scale <= 0)
            return default;
        return new Size(bitmap.PixelSize.Width * scale, bitmap.PixelSize.Height * scale);
    }

    private static bool Contains(IReadOnlyList<Vector2> polygon, Vector2 point)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            Vector2 a = polygon[i], b = polygon[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) &&
                point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }
}
