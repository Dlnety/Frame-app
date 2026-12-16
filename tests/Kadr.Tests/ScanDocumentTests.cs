using System.Security.Cryptography;
using System.Numerics;
using ImageMagick;
using Kadr.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Kadr.Tests;

[TestClass]
public sealed class ScanDocumentTests
{
    [TestMethod]
    public void PreviewRetainsDetailBeyondTheDetectionRaster()
    {
        using var artwork = new MagickImage(new MagickColor("#F1EFED"), 1800, 240);
        using var source = new MemoryStream();
        artwork.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "wide-scan.png");

        var preview = scan.Preview(ScanSettings.ForPreset(ScanPreset.Manual));
        using var rendered = new MagickImage(preview.Png);
        Assert.AreEqual(1800u, rendered.Width);
        Assert.AreEqual(240u, rendered.Height);
    }

    [TestMethod]
    [DataRow(ScanFormat.Bmp, "BMP")]
    [DataRow(ScanFormat.WebP, "WebP")]
    [DataRow(ScanFormat.Gif, "GIF")]
    public void ExportSupportsTheOriginalRasterFormat(ScanFormat format, string expected)
    {
        using var source = CreateShapeSheet();
        using var result = new MemoryStream();
        var scan = ScanDocument.Open(source, "shapes.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic) with { ObjectNumber = 2 };
        var crop = scan.Analyze(settings);
        scan.Export(result, format, settings);
        result.Position = 0;
        var reopened = ScanDocument.Open(result, "result");
        Assert.AreEqual(expected, reopened.Format);
        Assert.AreEqual(crop.Width, reopened.Width);
        Assert.AreEqual(crop.Height, reopened.Height);
    }

    [TestMethod]
    public void TiltRotatesTheExistingCropWithoutChangingItsSourceOutline()
    {
        using var source = CreateShapeSheet();
        var scan = ScanDocument.Open(source, "shapes.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic) with { ObjectNumber = 3 };
        var initial = scan.Analyze(settings);
        var tilted = scan.Preview(settings with { TiltDegrees = 31 });
        Assert.IsTrue(tilted.Width > initial.Width && tilted.Height > initial.Height);
        CollectionAssert.AreEqual(initial.Outline!.Corners.ToArray(), tilted.Outline!.Corners.ToArray());
        using var result = new MemoryStream();
        scan.Export(result, ScanFormat.Png, settings with { TiltDegrees = 31 });
        result.Position = 0;
        var reopened = ScanDocument.Open(result, "tilt.png");
        Assert.AreEqual(tilted.Width, reopened.Width);
        Assert.AreEqual(tilted.Height, reopened.Height);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(90)]
    public void DarkLinesCanAlignTheResultIndependentlyOfTheCardEdges(int initialRotation)
    {
        using var image = new MagickImage(new MagickColor("#FFFFFF"), 390, 310);
        var draw = new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#E2D9C2")).Rectangle(38, 34, 351, 274)
            .StrokeColor(new MagickColor("#252322")).StrokeWidth(3);
        for (int i = 0; i < 4; i++)
            draw.Line(79 + i * 8, 85 + i * 35, 310 - i * 9, 113 + i * 32);
        draw.Draw(image);
        if (initialRotation != 0)
            image.Rotate(initialRotation);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "lines.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);
        var frame = scan.Analyze(settings);
        var aligned = scan.Analyze(settings with { AlignText = true });
        int originalTextHeight = initialRotation == 0 ? frame.Height : frame.Width;
        Assert.IsTrue(aligned.Height > originalTextHeight + 12, $"Frame {originalTextHeight}, aligned {aligned.Height}");
        Assert.IsTrue(aligned.Height < originalTextHeight + 52);
        Assert.IsTrue(aligned.Width > aligned.Height);
    }

    [TestMethod]
    public void AGrayShadowDoesNotSetTheRadiusOfACoin()
    {
        using var image = new MagickImage(new MagickColor("#EFEFEF"), 360, 330);
        new ImageMagick.Drawing.Drawables().FillColor(new MagickColor("#C8C8C8")).Circle(180, 164, 271, 164)
            .FillColor(new MagickColor("#60503F")).Circle(177, 162, 254, 162).Draw(image);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "coin.png");
        var circle = scan.Analyze(ScanSettings.ForPreset(ScanPreset.Automatic)).Outline?.Circle;
        Assert.IsNotNull(circle);
        Assert.IsTrue(Math.Abs(circle.Radius - 77.5f) < 2.5f, $"Radius {circle.Radius}");
        Assert.IsTrue(Vector2.Distance(circle.Center, new Vector2(177.5f, 162.5f)) < 2.5f, $"Center {circle.Center}");

        var turned = scan.Preview(ScanSettings.ForPreset(ScanPreset.Automatic) with
            { TiltDegrees = 45, KeepBackground = true });
        using var preview = new MagickImage(turned.Png);
        using var pixels = preview.GetPixels();
        Assert.AreEqual(new MagickColor("#C8C8C8"),
            pixels.GetPixel(turned.Width / 2 + 69, turned.Height / 2 - 49).ToColor());
    }

    [TestMethod]
    public void AReflectiveInnerRimDoesNotTrimTheOuterCoin()
    {
        using var image = new MagickImage(new MagickColor("#EFEFEF"), 360, 330);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#E1E1DF")).Circle(180, 165, 276, 165)
            .FillColor(new MagickColor("#CDCDC9")).Circle(180, 165, 272, 165)
            .FillColor(new MagickColor("#AFB0AC")).Circle(180, 165, 268, 165)
            .FillColor(new MagickColor("#444741")).Circle(180, 165, 262, 165)
            .FillColor(new MagickColor("#F5EEC9")).Circle(180, 165, 255, 165)
            .FillColor(new MagickColor("#625D51")).Circle(180, 165, 252, 165)
            .Draw(image);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "coin-with-reflection.png");
        var contour = scan.Analyze(ScanSettings.ForPreset(ScanPreset.Automatic)).Outline?.Circle;

        Assert.IsNotNull(contour);
        Assert.IsTrue(contour.Radius is >= 80.5f and <= 84f, $"Radius {contour.Radius}");
        Assert.IsTrue(Vector2.Distance(contour.Center, new Vector2(180.5f, 165.5f)) < 2, $"Center {contour.Center}");
    }

    [TestMethod]
    public void AStrongPrintedBorderDoesNotTrimLightPaper()
    {
        using var image = new MagickImage(new MagickColor("#F1F5F3"), 530, 380);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#EDEBE0")).Rectangle(60, 77, 466, 303)
            .FillColor(new MagickColor("#8A5D60")).Rectangle(94, 77, 463, 303)
            .FillColor(new MagickColor("#D2C2AD")).Rectangle(99, 86, 457, 294)
            .Draw(image);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "light-paper-with-print.png");
        var crop = scan.Analyze(ScanSettings.ForPreset(ScanPreset.Automatic));

        Assert.AreEqual(DetectedShape.Rectangle, crop.Contour?.Shape);
        Assert.IsTrue(crop.Width is >= 404 and <= 412, $"Crop width {crop.Width}");
        Assert.IsTrue(crop.Height is >= 224 and <= 231, $"Crop height {crop.Height}");
    }

    private string directory = null!;
    private static string Demo => Path.Combine(AppContext.BaseDirectory, "botanical-scan.png");

    [TestInitialize]
    public void CreateDirectory() => directory = Directory.CreateTempSubdirectory("kadr-tests-").FullName;

    [TestCleanup]
    public void RemoveDirectory() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    [DataRow("png", MagickFormat.Png)]
    [DataRow("jpg", MagickFormat.Jpeg)]
    [DataRow("tif", MagickFormat.Tiff)]
    public void OpensFormatsFindsContourAndExports(string extension, MagickFormat inputFormat)
    {
        string input = Path.Combine(directory, $"scan.{extension}");
        using (var picture = new MagickImage(Demo))
            picture.Write(input, inputFormat);
        byte[] original = SHA256.HashData(File.ReadAllBytes(input));
        IScanDocument scan = ScanDocument.Open(input);

        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);
        Assert.HasCount(1, scan.FindObjects(settings.Sensitivity));
        var result = scan.Analyze(settings);
        Assert.IsNotNull(result.Contour);
        Assert.HasCount(4, result.Contour.Corners);
        Assert.IsTrue(result.Contour.Angle is > 7 and < 12);
        Assert.IsTrue(result.Width < scan.Width);
        Assert.IsTrue(result.Height < scan.Height);

        string exported = Path.Combine(directory, "result.tiff");
        scan.Export(exported, settings);
        using var tiff = new MagickImage(exported);
        using var clipboardStream = new MemoryStream();
        scan.Export(clipboardStream, ScanFormat.Png, settings);
        using var png = new MagickImage(clipboardStream.ToArray());
        Assert.AreEqual((uint)result.Width, tiff.Width);
        Assert.AreEqual((uint)result.Height, tiff.Height);
        Assert.AreEqual(CompressionMethod.Zip, tiff.Compression);
        Assert.AreEqual(0d, tiff.Compare(png, ErrorMetric.Absolute));
        CollectionAssert.AreEqual(original, SHA256.HashData(File.ReadAllBytes(input)));
    }

    [TestMethod]
    public void CropUsesNativePixelsAndManualRotationSwapsAxes()
    {
        var scan = ScanDocument.Open(Demo);
        var automatic = ScanSettings.ForPreset(ScanPreset.Automatic);
        var baseline = scan.Analyze(automatic);
        var cropped = scan.Analyze(automatic with { CropPixels = 8 });
        var padded = scan.Analyze(automatic with { CropPixels = -8 });
        var manual = ScanSettings.ForPreset(ScanPreset.Manual);
        var unchanged = scan.Analyze(manual);
        var rotated = scan.Analyze(manual with { QuarterTurns = 1 });

        Assert.AreEqual(baseline.Width - 16, cropped.Width);
        Assert.AreEqual(baseline.Height - 16, cropped.Height);
        Assert.AreEqual(baseline.Width + 16, padded.Width);
        Assert.AreEqual(baseline.Height + 16, padded.Height);
        Assert.AreEqual(scan.Width, unchanged.Width);
        Assert.AreEqual(scan.Height, unchanged.Height);
        Assert.AreEqual(scan.Height, rotated.Width);
        Assert.AreEqual(scan.Width, rotated.Height);
    }

    [TestMethod]
    public void DeskewKeepsTiltedPortraitUprightAndAllowsManualRotation()
    {
        using var photo = new MagickImage(new MagickColor("#8A9A90"), 280, 340);
        new ImageMagick.Drawing.Drawables().FillColor(new MagickColor("#DBD9D5")).Polygon(
            new PointD(74, 54), new PointD(208, 75), new PointD(177, 270), new PointD(43, 249)).Draw(photo);
        using var stream = new MemoryStream();
        photo.Write(stream, MagickFormat.Png);
        stream.Position = 0;
        var scan = ScanDocument.Open(stream, "portrait.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);

        var portrait = scan.Analyze(settings);
        Assert.IsNotNull(portrait.Contour);
        Assert.IsTrue(portrait.Contour.Angle is > 7 and < 11);
        Assert.IsTrue(portrait.Height > portrait.Width);
        var sideways = scan.Analyze(settings with { QuarterTurns = 1 });
        Assert.AreEqual(portrait.Width, sideways.Height);
        Assert.AreEqual(portrait.Height, sideways.Width);
    }

    [TestMethod]
    public void CardCropSkipsTheFaintGrayShadowAroundTheStrongEdges()
    {
        using var image = new MagickImage(new MagickColor("#EFF1F0"), 440, 360);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#CCD3D2")).Rectangle(96, 92, 350, 268)
            .FillColor(new MagickColor("#A53547")).Rectangle(111, 107, 335, 253).Draw(image);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "card-with-shadow.png");
        var settings = new ScanSettings(CropShape: CropShape.Auto);

        Assert.HasCount(1, scan.FindObjects(settings.Sensitivity));
        var result = scan.Analyze(settings);
        Assert.AreEqual(DetectedShape.Rectangle, result.Contour?.Shape);
        Assert.IsTrue(result.Width is >= 224 and <= 228, $"Crop width: {result.Width}");
        Assert.IsTrue(result.Height is >= 146 and <= 150, $"Crop height: {result.Height}");
    }

    [TestMethod]
    public void ZeroCropPreservesTheOuterPartsOfSlightlySlantedEdges()
    {
        Vector2[] card = [new(76, 66), new(312, 43), new(331, 218), new(92, 247)];
        using var photograph = new MagickImage(new MagickColor("#EDF1F0"), 420, 350);
        new ImageMagick.Drawing.Drawables().FillColor(new MagickColor("#A64351"))
            .Polygon(card.Select(p => new PointD(p.X, p.Y)).ToArray()).Draw(photograph);
        using var input = new MemoryStream();
        photograph.Write(input, MagickFormat.Png);
        input.Position = 0;
        var scan = ScanDocument.Open(input, "tilted-card.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);

        var frame = scan.Analyze(settings);
        Assert.AreEqual(DetectedShape.Rectangle, frame.Contour?.Shape);
        Assert.IsNotNull(frame.Outline);
        var corners = frame.Outline.Corners;
        for (int side = 0; side < card.Length; side++)
        {
            var edge = Vector2.Normalize(corners[(side + 1) % 4] - corners[side]);
            var inward = new Vector2(-edge.Y, edge.X);
            foreach (float position in new[] { .12f, .5f, .88f })
            {
                var point = Vector2.Lerp(card[side], card[(side + 1) % card.Length], position) + new Vector2(.5f);
                float distance = Vector2.Dot(point - corners[side], inward);
                Assert.IsTrue(distance is >= -.25f and <= 2f, $"Edge {side}, {position}: distance {distance}");
            }
        }

        var preview = scan.Preview(settings);
        using var rectified = new MagickImage(preview.Png);
        using var pixels = rectified.GetPixels();
        var fill = new MagickColor("#A64351");
        foreach (int y in new[] { frame.Height / 8, frame.Height / 2, frame.Height * 7 / 8 })
        {
            Assert.AreEqual(fill, pixels.GetPixel(2, y).ToColor());
            Assert.AreEqual(fill, pixels.GetPixel(frame.Width - 3, y).ToColor());
        }

        var trimmed = scan.Analyze(settings with { CropPixels = 2 });
        Assert.AreEqual(frame.Width - 4, trimmed.Width);
        Assert.AreEqual(frame.Height - 4, trimmed.Height);
    }

    [TestMethod]
    public void OutlinesDescribeTheSameGeometryAsTheCrop()
    {
        var card = ScanDocument.Open(Demo);
        var settings = new ScanSettings(CropShape: CropShape.Auto, CropPixels: 7, QuarterTurns: 1);
        var preview = card.Preview(settings);
        Assert.IsNotNull(preview.Outline);
        Assert.IsNull(preview.Outline.Circle);
        var corners = preview.Outline.Corners;
        Assert.HasCount(4, corners);
        var x = corners[1] - corners[0];
        var y = corners[3] - corners[0];
        var atZero = card.Analyze(settings with { CropPixels = 0 });
        Assert.AreEqual(atZero.Width - 14, preview.Width);
        Assert.AreEqual(atZero.Height - 14, preview.Height);
        Assert.AreEqual(preview.Width, (x.Length() + Vector2.Distance(corners[2], corners[3])) / 2, 1f);
        Assert.AreEqual(preview.Height, (y.Length() + Vector2.Distance(corners[1], corners[2])) / 2, 1f);
        Assert.IsTrue(MathF.Abs(Vector2.Dot(Vector2.Normalize(x), Vector2.Normalize(y))) < .03f);
        Assert.IsNull(card.Analyze(settings with { Crop = false }).Outline);

        using var sheet = CreateShapeSheet();
        var shapes = ScanDocument.Open(sheet, "shapes.png");
        var square = shapes.Analyze(settings with { ObjectNumber = 2 });
        Assert.IsNotNull(square.Outline);
        Assert.AreEqual(square.Width, System.Numerics.Vector2.Distance(square.Outline.Corners[0], square.Outline.Corners[3]), .001f);

        var circle = shapes.Analyze(settings);
        Assert.IsNotNull(circle.Outline?.Circle);
        Assert.IsNotNull(circle.Contour?.Circle);
        Assert.AreEqual(circle.Contour.Circle.Center, circle.Outline.Circle.Center);
        Assert.AreEqual(circle.Contour.Circle.Radius - circle.AppliedCrop, circle.Outline.Circle.Radius, .001f);
        Assert.HasCount(0, circle.Outline.Corners);
    }

    [TestMethod]
    public void ColorRecoversShadowedPageCornerAndRightMarginInJpeg()
    {
        using var photo = new MagickImage(new MagickColor("#8A9A90"), 320, 410);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#A7A5AA")).Rectangle(65, 75, 254, 335)
            .FillColor(new MagickColor("#C3BEC0")).Polygon(new PointD(65, 75), new PointD(155, 75),
                new PointD(230, 160), new PointD(230, 335), new PointD(65, 335))
            .FillColor(new MagickColor("#504B56")).Rectangle(112, 218, 198, 222).Rectangle(110, 231, 173, 235)
            .Draw(photo);
        using var stream = new MemoryStream();
        photo.Write(stream, MagickFormat.Jpeg);
        stream.Position = 0;
        var scan = ScanDocument.Open(stream, "shadowed-page.jpg");
        var settings = new ScanSettings(CropShape: CropShape.Auto);

        var analysis = scan.Analyze(settings);
        Assert.HasCount(1, scan.FindObjects(settings.Sensitivity));
        Assert.IsNotNull(analysis.Contour);
        Assert.AreEqual(DetectedShape.Rectangle, analysis.Contour.Shape);
        Assert.IsTrue(analysis.Width is >= 185 and <= 195, $"Crop width: {analysis.Width}");
        Assert.IsTrue(analysis.Height is >= 256 and <= 266, $"Crop height: {analysis.Height}");
        Assert.IsTrue(analysis.Contour.Hull.Any(point => point.X >= 248 && point.Y <= 81));

        using var output = new MemoryStream();
        scan.Export(output, ScanFormat.Png, settings);
        using var result = new MagickImage(output.ToArray());
        using var pixels = result.GetPixels();
        var shadowedCorner = pixels.GetPixel((int)result.Width - 9, 9).ToColor()!;
        Assert.IsTrue(shadowedCorner.R > shadowedCorner.G);
    }

    [TestMethod]
    public void CenterMovesSubjectToTheCanvasCenterWithoutCropping()
    {
        using var background = new MagickImage(new MagickColor("#F1ECE7"), 200, 140);
        new ImageMagick.Drawing.Drawables().FillColor(new MagickColor("#A64351"))
            .Rectangle(22, 28, 109, 83).Draw(background);
        using var data = new MemoryStream();
        background.Write(data, MagickFormat.Png);
        data.Position = 0;
        var input = ScanDocument.Open(data, "off-center.png");
        var manual = ScanSettings.ForPreset(ScanPreset.Manual);
        var before = input.Analyze(manual).Contour;
        Assert.IsNotNull(before);
        Assert.IsLessThan(75f, (before.Corners[0].X + before.Corners[2].X) / 2);

        using var centered = new MemoryStream();
        input.Export(centered, ScanFormat.Png, manual with { Center = true });
        centered.Position = 0;
        var result = ScanDocument.Open(centered, "centered.png");
        var after = result.Analyze(manual).Contour;
        Assert.IsNotNull(after);
        Assert.AreEqual(input.Width, result.Width);
        Assert.AreEqual(input.Height, result.Height);
        Assert.AreEqual(100f, (after.Corners[0].X + after.Corners[2].X) / 2, 1f);
        Assert.AreEqual(70f, (after.Corners[0].Y + after.Corners[2].Y) / 2, 1f);
    }

    [TestMethod]
    public void SidecarRestoresSettingsAndReportsInvalidJson()
    {
        string input = Path.Combine(directory, "scan.png");
        File.Copy(Demo, input);
        string sidecar = ScanSettings.Sidecar(input);
        var expected = new ScanSettings(false, 83, false, true, true, 9, 2, 3, CropShape.Circle);

        Assert.IsNull(ScanDocument.Open(input).SavedSettings);
        expected.Save(sidecar);
        Assert.AreEqual(expected, ScanDocument.Open(input).SavedSettings);
        File.WriteAllText(sidecar, """{"Sensitivity":55,"CropPixels":8}""");
        Assert.AreEqual(1, ScanDocument.Open(input).SavedSettings?.ObjectNumber);
        Assert.AreEqual(CropShape.Rectangle, ScanDocument.Open(input).SavedSettings?.CropShape);
        File.WriteAllText(sidecar, "null");
        var document = ScanDocument.Open(input);
        Assert.IsNotNull(document.SettingsError);
        Assert.IsNull(document.SavedSettings);
    }

    [TestMethod]
    public void SelectsSeparatedObjectsInReadingOrderAndKeepsRoundOrientation()
    {
        using var sheet = CreateObjectSheet();
        var scan = ScanDocument.Open(sheet, "sheet.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);
        var objects = scan.FindObjects(settings.Sensitivity);

        Assert.HasCount(3, objects);
        Assert.IsFalse(objects[0].CanAlign);
        Assert.IsFalse(objects[1].CanAlign);
        Assert.IsTrue(objects[2].CanAlign);
        Assert.AreEqual(0f, objects[0].Angle);

        var second = settings with { ObjectNumber = 2 };
        var result = scan.Analyze(second);
        Assert.AreSame(objects[1], result.Contour);
        Assert.IsTrue(result.Width > scan.Analyze(settings).Width);
        using var png = new MemoryStream();
        scan.Export(png, ScanFormat.Png, second);
        using var chosen = new MagickImage(png.ToArray());
        using var pixels = chosen.GetPixels();
        var color = pixels.GetPixel((int)chosen.Width / 2, (int)chosen.Height / 2).ToColor();
        Assert.AreEqual(new MagickColor("#425D92"), color);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => scan.Analyze(settings with { ObjectNumber = 4 }));
    }

    [TestMethod]
    public void BatchExportCropsEveryObjectAndKeepsPreviousFiles()
    {
        using var sheet = CreateObjectSheet();
        var scan = ScanDocument.Open(sheet, "sheet.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Manual);
        var png = scan.ExportObjects(directory, ScanFormat.Png, settings);
        var tiff = scan.ExportObjects(directory, ScanFormat.Tiff, settings);

        Assert.AreEqual(3, png.Count);
        Assert.AreEqual(3, tiff.Count);
        Assert.AreNotEqual(png.Directory, tiff.Directory);
        CollectionAssert.AreEquivalent(new[] { "01.png", "02.png", "03.png" },
            Directory.GetFiles(png.Directory).Select(Path.GetFileName).ToArray());
        CollectionAssert.AreEquivalent(new[] { "01.tiff", "02.tiff", "03.tiff" },
            Directory.GetFiles(tiff.Directory).Select(Path.GetFileName).ToArray());
        using var result = new MagickImage(Path.Combine(tiff.Directory, "02.tiff"));
        Assert.AreEqual((uint)scan.Analyze(settings with { ObjectNumber = 2, Crop = true }).Width, result.Width);
    }

    [TestMethod]
    public void ReportsNoObjectsOnBlankPage()
    {
        using var blank = new MagickImage(MagickColors.White, 100, 100);
        using var stream = new MemoryStream();
        blank.Write(stream, MagickFormat.Png);
        stream.Position = 0;
        var scan = ScanDocument.Open(stream, "blank.png");
        Assert.HasCount(0, scan.FindObjects(62));
        Assert.IsNull(scan.Analyze(new ScanSettings()).Contour);
        Assert.ThrowsExactly<InvalidOperationException>(() => scan.ExportObjects(directory, ScanFormat.Png, new ScanSettings()));
        var settings = new ScanSettings(CropShape: CropShape.Circle);
        var fallback = scan.Analyze(settings);
        Assert.IsFalse(fallback.CircleMask);
        Assert.AreEqual(100, fallback.Width);
        using var output = new MemoryStream();
        Assert.ThrowsExactly<InvalidOperationException>(() => scan.Export(output, ScanFormat.Png, settings));
        Assert.AreEqual(0, output.Length);
        scan.Export(output, ScanFormat.Png, settings with { Crop = false });
        Assert.IsTrue(output.Length > 0);
    }

    [TestMethod]
    public void FaintGrayOutlineIncludesTheWholeCardAndSuppressesArtworkInside()
    {
        using var photo = new MagickImage(new MagickColor("#F2F2F2"), 410, 410);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#799F50")).Polygon(new PointD(170, 40), new PointD(330, 100),
                new PointD(265, 276), new PointD(105, 216))
            .FillColor(new MagickColor("#3E4642")).Circle(165, 280, 193, 280)
            .FillColor(MagickColors.None).StrokeColor(new MagickColor("#E8E8E8")).StrokeWidth(1.7)
            .Polygon(new PointD(170, 40), new PointD(330, 100), new PointD(230, 370), new PointD(70, 310))
            .Draw(photo);
        using var source = new MemoryStream();
        photo.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "gray-outline.png");
        var settings = new ScanSettings(CropShape: CropShape.Auto);

        Assert.HasCount(1, scan.FindObjects(settings.Sensitivity));
        var crop = scan.Analyze(settings);
        Assert.AreEqual(DetectedShape.Rectangle, crop.Contour?.Shape);
        Assert.IsTrue(crop.Width is >= 169 and <= 187, $"Crop width: {crop.Width}");
        Assert.IsTrue(crop.Height is >= 286 and <= 303, $"Crop height: {crop.Height}");
    }

    [TestMethod]
    public void FaintRectangleOnAnUnevenGrayScannerBackgroundUsesLocalContrast()
    {
        const uint width = 420, height = 320;
        var rgb = new ushort[width * height * 3];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int level = 244 - x * 49 / (int)width - y * 24 / (int)height;
            if (x is >= 145 and <= 316 && y is >= 79 and <= 251)
            {
                bool rim = x is <= 147 or >= 314 || y is <= 81 or >= 249;
                level += rim ? -9 : 2;
            }
            if ((x * 53 + y * 29) % 193 == 0)
                level -= 12;
            int index = (y * (int)width + x) * 3;
            rgb[index] = (ushort)((level + 2) * 257);
            rgb[index + 1] = (ushort)((level + 3) * 257);
            rgb[index + 2] = (ushort)((level - 1) * 257);
        }

        using var image = new MagickImage();
        image.ReadPixels(rgb, new PixelReadSettings(width, height, StorageType.Quantum, PixelMapping.RGB));
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "scanner-background.png");
        var settings = new ScanSettings();

        Assert.HasCount(1, scan.FindObjects(settings.Sensitivity));
        var crop = scan.Analyze(settings);
        Assert.AreEqual(DetectedShape.Square, crop.Contour?.Shape);
        Assert.IsTrue(crop.Width is >= 169 and <= 180, $"Crop width: {crop.Width}");
        Assert.IsTrue(crop.Height is >= 169 and <= 180, $"Crop height: {crop.Height}");
    }

    [TestMethod]
    public void RejectsSemicirclesEllipsesAndNotchedShapesBesideSupportedObjects()
    {
        using var image = new MagickImage(new MagickColor("#F3F2EF"), 500, 300);
        PointD[] semicircle = Enumerable.Range(0, 49).Select(index => Math.PI * index / 48)
            .Select(angle => new PointD(85 + 49 * Math.Cos(angle), 83 - 49 * Math.Sin(angle))).ToArray();
        PointD[] ellipse = Enumerable.Range(0, 96).Select(index => Math.Tau * index / 96)
            .Select(angle => new PointD(249 + 58 * Math.Cos(angle), 74 + 43 * Math.Sin(angle))).ToArray();
        new ImageMagick.Drawing.Drawables().FillColor(new MagickColor("#4C6979"))
            .Polygon(semicircle).Polygon(ellipse)
            .Polygon(new PointD(365, 27), new PointD(465, 27), new PointD(465, 55), new PointD(424, 72),
                new PointD(465, 90), new PointD(465, 121), new PointD(365, 121))
            .Circle(85, 218, 125, 218).Rectangle(211, 183, 281, 253).Rectangle(362, 191, 473, 245).Draw(image);
        using var source = new MemoryStream();
        image.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "forms.png");

        var contours = scan.FindObjects(62);
        CollectionAssert.AreEqual(new[] { DetectedShape.Circle, DetectedShape.Square, DetectedShape.Rectangle },
            contours.Select(contour => contour.Shape).ToArray(),
            string.Join(", ", contours.Select(contour => $"{contour.Shape} at {(contour.Corners[0] + contour.Corners[2]) / 2}")));
    }

    [TestMethod]
    public void DetectsCircleRotatedSquareAndRectangle()
    {
        using var sheet = CreateShapeSheet();
        var scan = ScanDocument.Open(sheet, "shapes.png");
        var settings = new ScanSettings(CropShape: CropShape.Auto);
        var contours = scan.FindObjects(settings.Sensitivity);
        CollectionAssert.AreEqual(new[] { DetectedShape.Circle, DetectedShape.Square, DetectedShape.Rectangle },
            contours.Select(item => item.Shape).ToArray());

        var circle = scan.Analyze(settings);
        Assert.IsTrue(circle.CircleMask);
        Assert.AreEqual(circle.Width, circle.Height);
        Assert.IsNotNull(circle.Contour?.Circle);

        var square = scan.Analyze(settings with { ObjectNumber = 2 });
        Assert.IsFalse(square.CircleMask);
        Assert.AreEqual(square.Width, square.Height);
        Assert.IsTrue(square.Contour?.Angle is > 24 and < 29);

        var rectangle = scan.Analyze(settings with { ObjectNumber = 3 });
        Assert.IsFalse(rectangle.CircleMask);
        Assert.IsTrue(rectangle.Width > rectangle.Height);
        Assert.IsFalse(scan.Analyze(settings with { Crop = false }).CircleMask);
    }

    [TestMethod]
    [DataRow(ScanFormat.Png)]
    [DataRow(ScanFormat.Tiff)]
    public void CircleExportKeepsOpaqueCenterAndTransparentAntialiasedEdges(ScanFormat format)
    {
        using var sheet = CreateShapeSheet();
        var scan = ScanDocument.Open(sheet, "shapes.png");
        var settings = new ScanSettings(CropShape: CropShape.Circle);
        using var stream = new MemoryStream();
        scan.Export(stream, format, settings);
        using var image = new MagickImage(stream.ToArray());
        using var pixels = image.GetPixels();
        Assert.IsTrue(image.HasAlpha);
        Assert.AreEqual(image.Width, image.Height);
        Assert.AreEqual((ushort)0, pixels.GetPixel(0, 0).ToColor()!.A);
        Assert.AreEqual((ushort)0, pixels.GetPixel((int)image.Width - 1, (int)image.Height - 1).ToColor()!.A);
        Assert.AreEqual(new MagickColor("#A64351"), pixels.GetPixel((int)image.Width / 2, (int)image.Height / 2).ToColor());
        Assert.IsTrue(pixels.ToShortArray(PixelMapping.RGBA)!.Where((_, index) => index % 4 == 3)
            .Any(alpha => alpha is > 0 and < ushort.MaxValue));

        using var opaque = new MemoryStream();
        scan.Export(opaque, format, settings with { KeepBackground = true });
        using var withBackground = new MagickImage(opaque.ToArray());
        using var originalColors = withBackground.GetPixels();
        Assert.AreEqual(image.Width, withBackground.Width);
        Assert.AreEqual(image.Height, withBackground.Height);
        Assert.AreEqual(new MagickColor("#F2ECE8"), originalColors.GetPixel(0, 0).ToColor());
    }

    [TestMethod]
    public void BatchOnlyMakesCircularPaddingTransparent()
    {
        using var sheet = CreateShapeSheet();
        var scan = ScanDocument.Open(sheet, "shapes.png");
        var settings = new ScanSettings(CropShape: CropShape.Auto);
        var circle = scan.Analyze(settings);
        Assert.AreEqual(circle.Width - 8, scan.Analyze(settings with { CropPixels = 4 }).Width);

        var batch = scan.ExportObjects(directory, ScanFormat.Png, settings with { CropPixels = -4 });
        using var round = new MagickImage(Path.Combine(batch.Directory, "01.png"));
        using var square = new MagickImage(Path.Combine(batch.Directory, "02.png"));
        using var roundPixels = round.GetPixels();
        using var squarePixels = square.GetPixels();
        Assert.AreEqual((uint)circle.Width + 8, round.Width);
        Assert.AreEqual(round.Width, round.Height);
        Assert.AreEqual((ushort)0, roundPixels.GetPixel(1, (int)round.Height / 2).ToColor()!.A);
        Assert.AreEqual(ushort.MaxValue, squarePixels.GetPixel(1, (int)square.Height / 2).ToColor()!.A);
        Assert.AreEqual(new MagickColor("#425D92"), squarePixels.GetPixel((int)square.Width / 2, (int)square.Height / 2).ToColor());
    }

    [TestMethod]
    [DataRow(ScanFormat.Png)]
    [DataRow(ScanFormat.Tiff)]
    public void RectangularCropKeepsTheOriginalPixelsInRoundedCorners(ScanFormat format)
    {
        using var img = new MagickImage(new MagickColor("#EDF1F0"), 320, 256);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#DAE0DF")).RoundRectangle(54, 53, 266, 201, 22, 22)
            .FillColor(new MagickColor("#A64351")).RoundRectangle(56, 55, 264, 199, 20, 20)
            .Draw(img);
        using var source = new MemoryStream();
        img.Write(source, MagickFormat.Png);
        source.Position = 0;
        var scan = ScanDocument.Open(source, "rounded-card.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);
        var preview = scan.Preview(settings);
        Assert.AreEqual(DetectedShape.Rectangle, preview.Contour?.Shape);
        Assert.IsNotNull(preview.Outline);
        Assert.HasCount(4, preview.Outline.Corners);
        Assert.IsTrue(preview.Width is >= 209 and <= 212, $"Crop width: {preview.Width}");
        Assert.IsTrue(preview.Height is >= 145 and <= 148, $"Crop height: {preview.Height}");
        using var output = new MemoryStream();
        scan.Export(output, format, settings);
        using var cropped = new MagickImage(output.ToArray());
        using var pixels = cropped.GetPixels();
        Assert.AreEqual((uint)preview.Width, cropped.Width);
        Assert.AreEqual((uint)preview.Height, cropped.Height);
        Assert.AreEqual(new MagickColor("#EDF1F0"), pixels.GetPixel(0, 0).ToColor());
        Assert.AreEqual(ushort.MaxValue, pixels.GetPixel(preview.Width - 1, preview.Height - 1).ToColor()!.A);
        Assert.AreEqual(new MagickColor("#A64351"), pixels.GetPixel(preview.Width / 2, 4).ToColor());
        Assert.AreEqual(new MagickColor("#A64351"), pixels.GetPixel(preview.Width / 2, preview.Height / 2).ToColor());

        var opaqueSettings = settings with { KeepBackground = true };
        var opaquePreview = scan.Preview(opaqueSettings);
        Assert.AreEqual(preview.Width, opaquePreview.Width);
        Assert.AreEqual(preview.Height, opaquePreview.Height);
        CollectionAssert.AreEqual(preview.Png, opaquePreview.Png);
    }

    [TestMethod]
    public void JpegExportsTheFullCropWithAWhiteBackground()
    {
        using var source = CreateShapeSheet();
        var scan = ScanDocument.Open(source, "shapes.png");
        var settings = ScanSettings.ForPreset(ScanPreset.Automatic);
        var preview = scan.Preview(settings);
        string path = Path.Combine(directory, "circle.jpeg");
        scan.Export(path, settings);
        using var jpeg = new MagickImage(path);
        Assert.AreEqual(MagickFormat.Jpeg, jpeg.Format);
        Assert.IsFalse(jpeg.HasAlpha);
        Assert.AreEqual((uint)preview.Width, jpeg.Width);
        Assert.AreEqual((uint)preview.Height, jpeg.Height);
        using var pixels = jpeg.GetPixels();
        var corner = pixels.GetPixel(0, 0).ToColor()!;
        Assert.IsTrue(corner.R > 64_000 && corner.G > 64_000 && corner.B > 64_000);
        Assert.IsLessThan(32_000, (int)pixels.GetPixel(preview.Width / 2, preview.Height / 2).ToColor()!.G);

        var batch = scan.ExportObjects(directory, ScanFormat.Jpeg, settings);
        Assert.IsTrue(File.Exists(Path.Combine(batch.Directory, "01.jpg")));
    }

    private static MemoryStream CreateShapeSheet()
    {
        using var paper = new MagickImage(new MagickColor("#F2ECE8"), 390, 180);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#A64351")).Circle(65, 87, 99, 87)
            .FillColor(new MagickColor("#425D92")).Polygon(
                new PointD(179, 44), new PointD(237, 73), new PointD(208, 131), new PointD(150, 102))
            .FillColor(new MagickColor("#386B53")).Rectangle(276, 64, 366, 111)
            .Draw(paper);
        var stream = new MemoryStream();
        paper.Write(stream, MagickFormat.Png);
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream CreateObjectSheet()
    {
        using var paper = new MagickImage(new MagickColor("#F2ECE8"), 350, 250);
        new ImageMagick.Drawing.Drawables()
            .FillColor(new MagickColor("#A64351")).Circle(67, 61, 98, 61)
            .FillColor(new MagickColor("#425D92")).Circle(239, 55, 282, 55)
            .FillColor(new MagickColor("#386B53")).Rectangle(111, 155, 181, 204)
            .Draw(paper);
        var stream = new MemoryStream();
        paper.Write(stream, MagickFormat.Png);
        stream.Position = 0;
        return stream;
    }

    [TestMethod]
    public void ExportValidatesFilenameAndProtectsSource()
    {
        string input = Path.Combine(directory, "scan.png");
        File.Copy(Demo, input);
        byte[] original = SHA256.HashData(File.ReadAllBytes(input));
        var scan = ScanDocument.Open(input);

        Assert.ThrowsExactly<IOException>(() => scan.Export(input, new ScanSettings()));
        Assert.ThrowsExactly<ArgumentException>(() => scan.Export(Path.Combine(directory, "result.pdf"), new ScanSettings()));
        CollectionAssert.AreEqual(original, SHA256.HashData(File.ReadAllBytes(input)));
    }

    [TestMethod]
    public void ManualExportPreservesSixteenBitPixelsAndDpi()
    {
        const uint width = 23, height = 19;
        ushort[] pixels = Enumerable.Range(0, (int)(width * height * 4))
            .Select(value => (ushort)(value * 37 % 65536)).ToArray();

        using var input = new MagickImage();
        input.ReadPixels(pixels, new PixelReadSettings(width, height, StorageType.Quantum, PixelMapping.RGBA));
        input.Depth = 16;
        input.Density = new Density(600, 400, DensityUnit.PixelsPerInch);
        using var source = new MemoryStream();
        input.Write(source, MagickFormat.Tiff);
        source.Position = 0;
        IScanDocument document = ScanDocument.Open(source, "gradient.tiff");

        foreach (var format in new[] { ScanFormat.Png, ScanFormat.Tiff })
        {
            using var encoded = new MemoryStream();
            document.Export(encoded, format, ScanSettings.ForPreset(ScanPreset.Manual));
            using var result = new MagickImage(encoded.ToArray());
            using var resultPixels = result.GetPixels();
            Assert.AreEqual(16u, result.Depth);
            CollectionAssert.AreEqual(pixels, resultPixels.ToShortArray(PixelMapping.RGBA));
            var density = result.Density.ChangeUnits(DensityUnit.PixelsPerInch);
            Assert.AreEqual(600, density.X, 1);
            Assert.AreEqual(400, density.Y, 1);
        }
    }
}
