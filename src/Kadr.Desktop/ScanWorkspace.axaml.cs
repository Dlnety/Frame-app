using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Kadr.Core;
using Button = Avalonia.Controls.Button;

namespace Kadr;

public sealed partial class ScanWorkspace : UserControl
{
    private static readonly FilePickerFileType ScanFiles = new("Изображения")
    {
        Patterns = ["*.jpg", "*.jpeg", "*.jfif", "*.png", "*.tif", "*.tiff", "*.bmp", "*.webp", "*.gif"],
        MimeTypes = ["image/jpeg", "image/png", "image/tiff", "image/bmp", "image/webp", "image/gif"],
        AppleUniformTypeIdentifiers = ["public.jpeg", "public.png", "public.tiff", "com.microsoft.bmp",
            "org.webmproject.webp", "com.compuserve.gif"]
    };
    private static readonly (ScanFormat Format, FilePickerFileType FileType)[] ExportFormats =
    [
        (ScanFormat.Png, OutputType("PNG", "image/png", "public.png", "*.png")),
        (ScanFormat.Jpeg, OutputType("JPEG", "image/jpeg", "public.jpeg", "*.jpg", "*.jpeg", "*.jfif")),
        (ScanFormat.Tiff, OutputType("TIFF", "image/tiff", "public.tiff", "*.tiff", "*.tif")),
        (ScanFormat.Bmp, OutputType("BMP", "image/bmp", "com.microsoft.bmp", "*.bmp")),
        (ScanFormat.WebP, OutputType("WebP", "image/webp", "org.webmproject.webp", "*.webp")),
        (ScanFormat.Gif, OutputType("GIF", "image/gif", "com.compuserve.gif", "*.gif"))
    ];

    private static FilePickerFileType OutputType(string name, string mime, string uti, params string[] patterns) =>
        new(name) { Patterns = patterns, MimeTypes = [mime], AppleUniformTypeIdentifiers = [uti] };

    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly SemaphoreSlim renderGate = new(1);
    private IScanDocument? document;
    private Uri? sourceUri;
    private IReadOnlyList<DetectedContour> objects = [];
    private CropOutline? outline;
    private Bitmap? clipboardBitmap;
    private int selected = 1;
    private int quarterTurns;
    private int revision;
    private int renderedRevision;
    private bool transparent;
    private bool currentResult;
    private bool hasPreview;
    private bool refreshing;
    private bool busy;
    private bool updating;
    private bool attached;
    private bool stackedBoards;
    private float renderedTilt;
    private IPointer? rotationPointer;
    private Point rotationStart;
    private bool rotationDragged;
    private double pointerAngle;
    private double dragTilt;

    private static bool IsPhone => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
    private bool CanToggleBackground => hasPreview && outline?.Circle is not null;
    internal Func<byte[], Task>? CopyImageOnPhone { get; set; }
    internal Func<Task<(IScanDocument Document, Uri? SourceUri)?>>? PickPhotoOnPhone { get; set; }
    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;
    private string BackgroundHint => transparent
        ? "Нажмите дважды, чтобы вернуть исходный фон"
        : "Нажмите дважды, чтобы убрать фон";

    public ScanWorkspace()
    {
        InitializeComponent();
        WireZoom(OriginalPreview, SourceZoom, SourceZoomOut, SourceZoomReset, SourceZoomIn);
        WireZoom(ResultPreview, ResultZoom, ResultZoomOut, ResultZoomReset, ResultZoomIn);
        RotateHandle.AddHandler(PointerPressedEvent, RotationPressed, RoutingStrategies.Tunnel);
        RotateHandle.AddHandler(PointerMovedEvent, RotationMoved, RoutingStrategies.Tunnel);
        RotateHandle.AddHandler(PointerReleasedEvent, RotationReleased, RoutingStrategies.Tunnel);
        FormatPicker.ItemsSource = ExportFormats.Select(format => format.FileType.Name).ToArray();
        FormatPicker.SelectedIndex = 0;
        if (IsPhone)
            OpenPrompt.Text = "Добавьте файл";

        OriginalPreview.ObjectPicked += SelectObject;
        ResultPreview.ImageDoubleTapped += () =>
        {
            if (CanToggleBackground && !busy)
                ToggleBackground();
        };
        ResultPreview.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && CanToggleBackground && !busy)
            {
                ToggleBackground();
                e.Handled = true;
            }
        };
        previewTimer.Tick += async (_, _) =>
        {
            previewTimer.Stop();
            await RefreshPreview();
        };
        SourceBoard.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        SourceBoard.AddHandler(DragDrop.DropEvent, OnDrop);
        SizeChanged += (_, e) => ArrangeBoards(e.NewSize);
        AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            if (document is not null && !hasPreview)
            {
                OriginalPreview.SetFrame(ToBitmap(document.SourcePreview.ToArray()));
                QueuePreview();
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            revision++;
            previewTimer.Stop();
            GestureHint.IsVisible = RotateHandle.IsVisible = false;
            OriginalPreview.SetFrame(null);
            ResultPreview.SetFrame(null);
            hasPreview = currentResult = false;
            clipboardBitmap?.Dispose();
            clipboardBitmap = null;
        };
        UpdateControls();
    }

    private static void WireZoom(PreviewSurface surface, Panel buttons, Button zoomOut, Button reset, Button zoomIn)
    {
        zoomOut.Click += (_, _) => surface.StepZoom(-1);
        reset.Click += (_, _) => surface.ResetZoom();
        zoomIn.Click += (_, _) => surface.StepZoom(1);
        surface.ZoomChanged += Update;
        Update();

        void Update()
        {
            buttons.IsVisible = surface.HasFrame;
            zoomOut.IsEnabled = reset.IsEnabled = surface.CanZoomOut;
            zoomIn.IsEnabled = surface.CanZoomIn;
            reset.Content = $"{surface.Zoom * 100:0}%";
        }
    }

    private void ArrangeBoards(Size window)
    {
        bool stacked = window.Width < (window.Height < 540 ? 650 : 790);
        Page.Margin = stacked ? new Thickness(12) : new Thickness(28, 16);
        Page.RowSpacing = stacked ? 8 : 16;
        Boards.RowSpacing = stacked ? 6 : 10;
        if (stacked == stackedBoards)
            return;

        stackedBoards = stacked;
        Boards.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Boards.RowDefinitions = new RowDefinitions(stacked ? "*,Auto,*,Auto" : "*,Auto");
        Boards.ColumnSpacing = stacked ? 0 : 20;
        Grid.SetRow(ResultBoard, stacked ? 2 : 0);
        Grid.SetRow(ResultDetails, stacked ? 3 : 1);
        Grid.SetColumn(ResultBoard, stacked ? 0 : 1);
        Grid.SetColumn(ResultDetails, stacked ? 0 : 1);
    }

    private async void OpenClicked(object? sender, RoutedEventArgs e)
    {
        if (PickPhotoOnPhone is { } pick)
        {
            await Run(OpenStatus, "Открываю фото…", "Не удалось открыть фото", async () =>
            {
                if (await pick() is { } photo)
                    SetDocument(photo.Document, photo.SourceUri);
            });
        }
        else
            await PickScan();
    }

    private async void OpenFilesClicked(object? sender, RoutedEventArgs e) => await PickScan();

    internal async Task PickScan()
    {
        if (busy || Storage is not { } storage)
            return;
        await Run(OpenStatus, "Открываю файл…", "Не удалось открыть изображение", async () =>
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Добавить файл",
                FileTypeFilter = [ScanFiles, FilePickerFileTypes.All]
            });
            if (files.Count > 0)
            {
                using var file = files[0];
                await LoadFile(file);
            }
        });
    }

    internal Task OpenPath(string path) => Run(OpenStatus, "Открываю файл…", "Не удалось открыть изображение", async () =>
    {
        SetDocument(await Task.Run(() => ScanDocument.Open(path, loadSavedSettings: false)), null);
    });

    private async Task LoadFile(IStorageFile file)
    {
        var path = file.TryGetLocalPath();
        if (path is not null)
        {
            SetDocument(await Task.Run(() => ScanDocument.Open(path, loadSavedSettings: false)), file.Path);
            return;
        }
        await using var stream = await file.OpenReadAsync();
        SetDocument(await Task.Run(() => ScanDocument.Open(stream, file.Name)), file.Path);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = !busy && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (busy || e.DataTransfer.TryGetFiles()?.OfType<IStorageFile>().FirstOrDefault() is not { } file)
            return;
        using (file)
            await Run(OpenStatus, "Открываю файл…", "Не удалось открыть изображение", () => LoadFile(file));
    }

    private void SetDocument(IScanDocument scan, Uri? uri)
    {
        if (!attached)
            return;

        var bitmap = ToBitmap(scan.SourcePreview.ToArray());
        updating = true;
        document = scan;
        sourceUri = uri;
        transparent = false;
        quarterTurns = 0;
        CropValue.Value = 0;
        renderedTilt = 0;
        TiltSlider.Value = 0;
        ResultPreview.SetLiveTilt(0);
        int sourceFormat = Array.FindIndex(ExportFormats, format => HasSelectedExtension(scan.Name, format.FileType));
        if (sourceFormat < 0)
            sourceFormat = Array.FindIndex(ExportFormats, format =>
                string.Equals(scan.Format, format.FileType.Name, StringComparison.OrdinalIgnoreCase));
        FormatPicker.SelectedIndex = Math.Max(0, sourceFormat);
        SourceName.Text = scan.Name;
        ToolTip.SetTip(SourceName, scan.Name);
        SetObjects([], 1, null);
        OutputName.Text = SuggestedName();
        OriginalPreview.ResetZoom();
        OriginalPreview.SetFrame(bitmap);
        ResultPreview.SetFrame(null);
        ResultPreview.SetHint("Обработка…");
        hasPreview = false;
        UpdateResultHint();
        SetStatus(ResultStatus, null);
        updating = false;
        QueuePreview();
    }

    private ScanSettings Settings() => new(CropPixels: (int)(CropValue.Value ?? 0), QuarterTurns: quarterTurns,
        ObjectNumber: selected, CropShape: CropShape.Auto, KeepBackground: !transparent,
        TiltDegrees: (float)TiltSlider.Value, AlignText: true);

    private void CropChanged(object? sender, NumericUpDownValueChangedEventArgs e) => QueuePreview();
    private void RotateLeftClicked(object? sender, RoutedEventArgs e) => Rotate(3);
    private void RotateRightClicked(object? sender, RoutedEventArgs e) => Rotate(1);

    private void Rotate(int amount)
    {
        quarterTurns = (quarterTurns + amount) % 4;
        QueuePreview();
    }

    private void TiltChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (TiltValue is null)
            return;
        TiltValue.Text = $"{e.NewValue:0.#}°";
        ResultPreview.SetLiveTilt(Math.IEEERemainder(e.NewValue - renderedTilt, 360));
        QueuePreview();
    }

    private void ResetTilt(object? sender, RoutedEventArgs e) => TiltSlider.Value = 0;

    private void RotationPressed(object? sender, PointerPressedEventArgs e)
    {
        if (busy || !hasPreview || rotationPointer is not null || (e.Pointer.Type != PointerType.Touch &&
            !e.GetCurrentPoint(RotateHandle).Properties.IsLeftButtonPressed))
            return;
        rotationStart = e.GetPosition(ResultPreview);
        rotationDragged = false;
        pointerAngle = ReadAngle(e);
        dragTilt = TiltSlider.Value;
        rotationPointer = e.Pointer;
        e.Pointer.Capture(RotateHandle);
        e.Handled = true;
    }

    private void RotationMoved(object? sender, PointerEventArgs e)
    {
        if (rotationPointer != e.Pointer)
            return;
        Vector movement = e.GetPosition(ResultPreview) - rotationStart;
        if (!rotationDragged && movement.Length < 6)
            return;
        rotationDragged = true;
        var angle = ReadAngle(e);
        dragTilt = Math.IEEERemainder(dragTilt + Math.IEEERemainder(angle - pointerAngle, 360), 360);
        TiltSlider.Value = Math.Round(dragTilt * 2) / 2;
        pointerAngle = angle;
        e.Handled = true;
    }

    private void RotationReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (rotationPointer != e.Pointer)
            return;
        bool clicked = !rotationDragged && new Rect(RotateHandle.Bounds.Size).Contains(e.GetPosition(RotateHandle));
        e.Pointer.Capture(null);
        if (clicked && !busy)
            Rotate(1);
        e.Handled = true;
    }

    private void RotationCaptureLost(object? sender, PointerCaptureLostEventArgs e) => rotationPointer = null;

    private double ReadAngle(PointerEventArgs e)
    {
        var offset = e.GetPosition(ResultPreview) - ResultPreview.ImageCenter;
        return Math.Atan2(offset.Y, offset.X) * 180 / Math.PI;
    }

    private void ToggleBackground()
    {
        transparent = !transparent;
        UpdateResultHint();
        QueuePreview();
    }

    private void UpdateResultHint()
    {
        ToolTip.SetTip(ResultPreview, CanToggleBackground && !IsPhone ? BackgroundHint : null);
        AutomationProperties.SetName(ResultPreview, CanToggleBackground ? BackgroundHint : "Предпросмотр");
        ResultPreview.Focusable = CanToggleBackground;
        GestureText.Text = BackgroundHint;
        GestureHint.IsVisible = CanToggleBackground;
        RotateHandle.IsVisible = hasPreview;
        TiltControls.IsVisible = hasPreview;
    }

    private void ObjectChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!updating && ObjectPicker.SelectedIndex >= 0)
            SelectObject(ObjectPicker.SelectedIndex + 1);
    }

    private void SelectObject(int number)
    {
        if (busy || number == selected || number > objects.Count)
            return;

        bool autoName = OutputName.Text == SuggestedName();
        selected = number;
        ObjectPicker.SelectedIndex = number - 1;
        if (autoName)
            OutputName.Text = SuggestedName();
        outline = null;
        transparent = false;
        ResultPreview.ResetZoom();
        UpdateResultHint();
        DrawOutline();
        QueuePreview();
    }

    private void SetObjects(IReadOnlyList<DetectedContour> found, int number, CropOutline? cropOutline)
    {
        bool autoName = OutputName.Text == SuggestedName();
        bool wasUpdating = updating;
        updating = true;
        if (found.Count != objects.Count)
            ObjectPicker.ItemsSource = Enumerable.Range(1, found.Count).Select(i => $"Объект {i}").ToArray();
        objects = found;
        selected = number;
        outline = cropOutline;
        ObjectPicker.IsVisible = found.Count > 1;
        ObjectPicker.SelectedIndex = found.Count > 0 ? number - 1 : -1;
        if (autoName)
            OutputName.Text = SuggestedName();
        updating = wasUpdating;
        DrawOutline();
    }

    private void DrawOutline()
    {
        if (document is { } scan)
            OriginalPreview.SetObjects(objects, selected, new Size(scan.Width, scan.Height), outline);
    }

    private string SuggestedName() => Path.GetFileNameWithoutExtension(document?.Name ?? "") +
        (objects.Count > 1 ? $" — {selected:D2}" : " — кадр");

    private void QueuePreview()
    {
        if (updating || document is null || !attached)
            return;
        revision++;
        currentResult = false;
        UpdateControls();
        SchedulePreview();
    }

    private void SchedulePreview()
    {
        previewTimer.Stop();
        previewTimer.Start();
    }

    private async Task RefreshPreview()
    {
        if (refreshing || busy || !attached || document is not { } scan)
            return;

        refreshing = true;
        int version = revision;
        var settings = Settings();
        await renderGate.WaitAsync();
        try
        {
            if (!attached || busy || version != revision)
                return;

            var (found, number, preview) = await Task.Run(() =>
            {
                var all = scan.FindObjects(settings.Sensitivity);
                int number = Math.Clamp(settings.ObjectNumber, 1, Math.Max(all.Count, 1));
                return (all, number, all.Count == 0 ? null : scan.Preview(settings with { ObjectNumber = number }));
            });
            if (!attached || version != revision)
                return;

            SetObjects(found, number, preview?.Outline);
            renderedRevision = version;
            ResultPreview.SetHint(preview is null ? "Круг, квадрат или прямоугольник не найден" : null);
            ResultPreview.SetFrame(preview is null ? null : ToBitmap(preview.Png));
            renderedTilt = settings.TiltDegrees;
            ResultPreview.SetLiveTilt(0);
            hasPreview = currentResult = preview is not null;
            UpdateResultHint();

            SetStatus(ResultStatus, preview is not null && preview.AppliedCrop != settings.CropPixels
                ? $"Обрезка ограничена значением {preview.AppliedCrop} px" : null);
        }
        catch (Exception error)
        {
            if (attached && version == revision)
            {
                renderedRevision = version;
                hasPreview = false;
                ResultPreview.SetFrame(null);
                ResultPreview.SetHint(null);
                UpdateResultHint();
                SetStatus(ResultStatus, $"Предпросмотр недоступен. {error.Message}");
            }
        }
        finally
        {
            renderGate.Release();
            refreshing = false;
            if (attached)
            {
                if (version != revision)
                    SchedulePreview();
                UpdateControls();
            }
        }
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e) => await Export();

    internal async Task Export()
    {
        if (!ExportButton.IsEnabled || document is not { } scan || Storage is not { } storage)
            return;

        var (format, fileType) = ExportFormats[Math.Max(0, FormatPicker.SelectedIndex)];
        string extension = HasSelectedExtension(scan.Name, fileType)
            ? Path.GetExtension(scan.Name)[1..] : fileType.Patterns![0][2..];
        var settings = Settings();
        string name = (OutputName.Text ?? "").Trim();
        if (HasSelectedExtension(name, fileType))
            name = name[..^Path.GetExtension(name).Length].TrimEnd();
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith('.') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
        {
            SetStatus(ResultStatus, "Введите допустимое имя файла.");
            OutputName.Focus();
            return;
        }

        await Run(ResultStatus, "Сохраняю изображение…", "Не удалось сохранить результат", async () =>
        {
            using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить результат", SuggestedFileName = name, DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(fileType.Name)
                {
                    Patterns = fileType.Patterns!.OrderByDescending(pattern =>
                        pattern.Equals("*." + extension, StringComparison.OrdinalIgnoreCase)).ToArray(),
                    MimeTypes = fileType.MimeTypes,
                    AppleUniformTypeIdentifiers = fileType.AppleUniformTypeIdentifiers
                }]
            });
            if (file is null)
                return;
            if (sourceUri is not null && sourceUri == file.Path)
                throw new IOException("Выберите отдельный файл для результата.");

            if (!HasSelectedExtension(file.Name, fileType))
                throw new IOException($"Выбранному формату соответствует расширение .{extension}.");

            if (file.TryGetLocalPath() is { } path)
                await Task.Run(() => scan.Export(path, settings));
            else
                await SaveToStorageFile(file, scan, format, settings);
            string background = format == ScanFormat.Jpeg && !settings.KeepBackground ? " · прозрачные участки заполнены белым" : "";
            SetStatus(ResultStatus, $"Сохранено · {file.Name}{background}");
        });
    }

    private static bool HasSelectedExtension(string name, FilePickerFileType type) =>
        type.Patterns!.Contains("*" + Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static async Task SaveToStorageFile(IStorageFile file, IScanDocument scan, ScanFormat format, ScanSettings settings)
    {
        var temporary = Path.GetTempFileName();
        try
        {
            await Task.Run(() =>
            {
                using var stream = File.OpenWrite(temporary);
                scan.Export(stream, format, settings);
            });
            await using var source = File.OpenRead(temporary);
            await using var output = await file.OpenWriteAsync();
            if (output.CanSeek)
                output.SetLength(0);
            await source.CopyToAsync(output);
        }
        finally { File.Delete(temporary); }
    }

    private async void CopyClicked(object? sender, RoutedEventArgs e) => await Copy();

    internal async Task Copy()
    {
        if (!CopyButton.IsEnabled || document is not { } scan)
            return;
        var settings = Settings();
        await Run(ResultStatus, "Копирую изображение…", "Не удалось скопировать результат", async () =>
        {
            var bytes = await Task.Run(() =>
            {
                using var stream = new MemoryStream();
                scan.Export(stream, ScanFormat.Png, settings);
                return stream.ToArray();
            });
            if (CopyImageOnPhone is { } copy)
                await copy(bytes);
            else
                await CopyWithAvalonia(bytes);
            SetStatus(ResultStatus, "Изображение скопировано");
        });
    }

    private async Task CopyWithAvalonia(byte[] bytes)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("Буфер обмена недоступен.");
        var bitmap = ToBitmap(bytes);
        try
        {
            var data = new DataTransfer();
            var item = new DataTransferItem();
            item.SetBitmap(bitmap);
            string pngFormat = OperatingSystem.IsWindows() ? "PNG" : OperatingSystem.IsMacOS() ? "public.png" : "image/png";
            item.Set(DataFormat.CreateBytesPlatformFormat(pngFormat), bytes);
            data.Add(item);
            await clipboard.SetDataAsync(data);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        clipboardBitmap?.Dispose();
        clipboardBitmap = bitmap;
        if (OperatingSystem.IsWindows())
            await clipboard.FlushAsync();
    }

    private static Bitmap ToBitmap(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        return new Bitmap(stream);
    }

    private async Task Run(TextBlock status, string message, string failure, Func<Task> action)
    {
        if (busy || !attached)
            return;
        busy = true;
        UpdateControls();
        SetStatus(status, message);
        await renderGate.WaitAsync();
        try
        {
            if (attached)
                await action();
            if (status.Text == message)
                SetStatus(status, null);
        }
        catch (Exception error) { SetStatus(status, $"{failure}. {error.Message}"); }
        finally
        {
            renderGate.Release();
            busy = false;
            if (attached)
            {
                UpdateControls();
                if (document is not null && revision != renderedRevision)
                    SchedulePreview();
            }
        }
    }

    private void UpdateControls()
    {
        bool loaded = document is not null;
        OpenTarget.IsVisible = !loaded;
        ReplaceTarget.IsVisible = SourceFooter.IsVisible = OutputRow.IsVisible = Adjustments.IsVisible = loaded;
        PhoneFilesButton.IsVisible = IsPhone;
        PhoneFilesButton.HorizontalAlignment = loaded ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Center;
        PhoneFilesButton.VerticalAlignment = loaded ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Bottom;
        PhoneFilesButton.Margin = loaded ? new Thickness(12, 12, 62, 12) : new Thickness(12);
        OpenTarget.IsEnabled = ReplaceTarget.IsEnabled = PhoneFilesButton.IsEnabled = ObjectPicker.IsEnabled = !busy;
        OutputRow.IsEnabled = !busy;
        RotateHandle.IsEnabled = !busy;
        Adjustments.IsEnabled = !busy && objects.Count > 0;
        ExportButton.IsEnabled = CopyButton.IsEnabled = !busy && currentResult;
    }

    private static void SetStatus(TextBlock status, string? value)
    {
        status.Text = value;
        status.IsVisible = value is not null;
    }
}
