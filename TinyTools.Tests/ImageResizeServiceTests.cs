using ImageMagick;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;
using Xunit;

namespace TinyTools.Tests;

/// <summary>
/// Covers the /resize core: dimension/percent modes (aspect lock semantics,
/// enlargement budget guard, ICO cap), format selection, and the bounded
/// target-file-size search.
/// </summary>
public class ImageResizeServiceTests
{
    private static ImageResizeService CreateService(long imageMaxPixels = 50_000_000) =>
        new(new ConverterSettings { ImageMaxPixels = imageMaxPixels });

    private static MagickImageInfo ResultInfo(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return new MagickImageInfo(copy.ToArray());
    }

    private static byte[] BuildNoisePng(uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.Gray, width, height);
        image.AddNoise(NoiseType.Random);
        using var ms = new MemoryStream();
        image.Write(ms, MagickFormat.Png);
        return ms.ToArray();
    }

    private static byte[] BuildAnimatedGif(uint width, uint height)
    {
        using var collection = new MagickImageCollection();
        using var first = new MagickImage(MagickColors.Red, width, height);
        using var second = new MagickImage(MagickColors.Blue, width, height);
        collection.Add(first);
        collection.Add(second);
        using var ms = new MemoryStream();
        collection.Write(ms, MagickFormat.Gif);
        return ms.ToArray();
    }

    private static async Task<ResizeResult> ResizeAsync(
        ImageResizeService service, byte[] input, ImageResizeRequest request)
    {
        using var stream = new MemoryStream(input);
        return await service.ResizeAsync(stream, request);
    }

    [Fact]
    public async Task PercentShrinksEverySide()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(ResizeMode.Percent, Percent: 50));

        Assert.Equal(50, result.Width);
        Assert.Equal(40, result.Height);
        Assert.Equal(Formats.Png.Id, result.Format.Id);
        Assert.Equal(50, (int)ResultInfo(result.Stream).Width);
    }

    [Fact]
    public async Task PercentEnlarges()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(ResizeMode.Percent, Percent: 200));

        Assert.Equal(200, result.Width);
        Assert.Equal(160, result.Height);
    }

    [Fact]
    public async Task EnlargementPastPixelBudgetIsRejected()
    {
        var service = CreateService(imageMaxPixels: 10_000);
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var ex = await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, input.ToArray(), new ImageResizeRequest(ResizeMode.Percent, Percent: 200)));
        Assert.Contains("megapixel resize limit", ex.Message);
    }

    [Fact]
    public async Task NonPositivePercentIsRejected()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 10, 10));

        await Assert.ThrowsAsync<ConversionException>(() =>
            service.ResizeAsync(input, new ImageResizeRequest(ResizeMode.Percent, Percent: 0)));
    }

    [Fact]
    public async Task DimensionsLockedWithSingleSideScalesProportionally()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Dimensions, Width: 50, LockAspectRatio: true));

        Assert.Equal(50, result.Width);
        Assert.Equal(40, result.Height);
    }

    [Fact]
    public async Task DimensionsLockedWithBothSidesFitsInsideTheBox()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Dimensions, 40, 40, LockAspectRatio: true));

        Assert.Equal(40, result.Width);
        Assert.Equal(32, result.Height);
    }

    [Fact]
    public async Task DimensionsUnlockedStretchesExactly()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 100, 80));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Dimensions, 40, 30, LockAspectRatio: false));

        Assert.Equal(40, result.Width);
        Assert.Equal(30, result.Height);
        Assert.Equal(40, (int)ResultInfo(result.Stream).Width);
    }

    [Fact]
    public async Task DimensionsUnlockedRequiresBothSides()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 10, 10));

        await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, input.ToArray(),
            new ImageResizeRequest(ResizeMode.Dimensions, Width: 5, LockAspectRatio: false)));
    }

    [Fact]
    public async Task DimensionsWithoutAnySideIsRejected()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 10, 10));

        await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, input.ToArray(), new ImageResizeRequest(ResizeMode.Dimensions)));
    }

    [Fact]
    public async Task OutputFormatSwitchEncodesTheRequestedFormat()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 60, 40));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Percent, Percent: 50, OutputFormat: Formats.Jpeg));

        Assert.Equal(Formats.Jpeg.Id, result.Format.Id);
        Assert.Equal(MagickFormat.Jpeg, ResultInfo(result.Stream).Format);
    }

    [Fact]
    public async Task SameAsSourceKeepsTheUploadFormat()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("webp", 60, 40));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(ResizeMode.Percent, Percent: 50));

        Assert.Equal(Formats.Webp.Id, result.Format.Id);
        Assert.Null(result.Note);
    }

    [Fact]
    public async Task UnwritableSourceFormatFallsBackToPngWithNote()
    {
        using var source = new MagickImage(MagickColors.Red, 60, 40);
        using var ms = new MemoryStream();
        source.Write(ms, MagickFormat.Pgm);

        var service = CreateService();
        var result = await service.ResizeAsync(
            new MemoryStream(ms.ToArray()), new ImageResizeRequest(ResizeMode.Percent, Percent: 50));

        Assert.Equal(Formats.Png.Id, result.Format.Id);
        Assert.Contains("PNG", result.Note);
    }

    [Fact]
    public async Task VectorInputIsRejectedWithGuidance()
    {
        var svg = System.Text.Encoding.UTF8.GetBytes(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\">" +
            "<rect width=\"100\" height=\"100\" fill=\"black\"/></svg>");
        var service = CreateService();

        var ex = await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, svg, new ImageResizeRequest(ResizeMode.Percent, Percent: 50)));
        Assert.Contains("raster", ex.Message);
    }

    [Fact]
    public async Task GarbageInputIsRejected()
    {
        var service = CreateService();
        var garbage = new byte[512];
        new Random(42).NextBytes(garbage);

        await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, garbage, new ImageResizeRequest(ResizeMode.Percent, Percent: 50)));
    }

    [Fact]
    public async Task FileSizeModeShrinksUntilUnderTarget()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildNoisePng(400, 300));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 20_000, OutputFormat: Formats.Jpeg));

        Assert.True(result.Bytes <= 20_000, $"{result.Bytes} bytes should fit in 20 KB");
        Assert.Equal(MagickFormat.Jpeg, ResultInfo(result.Stream).Format);
    }

    [Fact]
    public async Task FileSizeModeScalesDownWhenQualityAloneIsNotEnough()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildNoisePng(400, 300));

        // ICO is lossless here: only the scale search can reach this target.
        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 1_500, OutputFormat: Formats.Ico));

        Assert.True(result.Bytes <= 1_500, $"{result.Bytes} bytes should fit in 1500 B");
        Assert.True(result.Width < 400 && result.Height < 300,
            $"{result.Width}x{result.Height} should be scaled down from 400x300");
    }

    [Fact]
    public async Task FileSizeModeKeepsDimensionsWhenQualitySuffices()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildNoisePng(300, 200));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 25_000, OutputFormat: Formats.Jpeg));

        Assert.True(result.Bytes <= 25_000, $"{result.Bytes} bytes should fit in 25 KB");
        Assert.Equal(300, result.Width);
        Assert.Equal(200, result.Height);
    }

    [Fact]
    public async Task FileSizeModeLeavesAlreadyFittingUploadsUnscaled()
    {
        var service = CreateService();
        var png = TestFiles.BuildRasterImage("png", 40, 40);
        using var input = new MemoryStream(png);

        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 100_000));

        Assert.Equal(40, result.Width);
        Assert.Equal(40, result.Height);
        Assert.Contains("already within the maximum size", result.Note);

        // True no-op: byte-identical passthrough, not a re-encode.
        using var copy = new MemoryStream();
        result.Stream.CopyTo(copy);
        Assert.Equal(png, copy.ToArray());
    }

    [Fact]
    public async Task FileSizeModeConvertsEvenFittingUploadsWhenFormatChanges()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 40, 40));

        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 100_000, OutputFormat: Formats.Jpeg));

        Assert.Equal(MagickFormat.Jpeg, ResultInfo(result.Stream).Format);
    }

    [Fact]
    public async Task FileSizeModeSuggestsLossyFormatsWhenUnreachable()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildNoisePng(300, 300));

        var ex = await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, input.ToArray(),
            new ImageResizeRequest(ResizeMode.FileSize, TargetBytes: 300, OutputFormat: Formats.Png)));
        Assert.Contains("JPEG or WebP", ex.Message);
    }

    [Fact]
    public async Task IcoOutputBeyond256PixelsIsRejected()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 400, 300));

        var ex = await Assert.ThrowsAsync<ConversionException>(() => ResizeAsync(
            service, input.ToArray(),
            new ImageResizeRequest(ResizeMode.Percent, Percent: 100, OutputFormat: Formats.Ico)));
        Assert.Contains("256", ex.Message);
    }

    [Fact]
    public async Task IcoOutputWithinLimitsIsWritten()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 200, 150));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Percent, Percent: 100, OutputFormat: Formats.Ico));

        Assert.Equal(Formats.Ico.Id, result.Format.Id);
        Assert.Equal(200, result.Width);
    }

    [Fact]
    public async Task AnimatedGifResizesAndStaysAnimated()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildAnimatedGif(100, 100));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Percent, Percent: 50, OutputFormat: Formats.Gif));

        using var decoded = new MagickImageCollection();
        using var copy = new MemoryStream();
        result.Stream.CopyTo(copy);
        decoded.Read(copy.ToArray());
        Assert.Equal(2, decoded.Count);
        Assert.Equal(50, (int)decoded[0].Width);
        Assert.Equal(50, (int)decoded[0].Height);
    }

    [Fact]
    public async Task FileSizeLossySearchScalesThenRecoversQuality()
    {
        var service = CreateService();
        using var input = new MemoryStream(BuildNoisePng(400, 300));

        // A full-size q1 JPEG of noise is well above 1500 B, so this target
        // forces the scale search followed by quality recovery.
        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 1_500, OutputFormat: Formats.Jpeg));

        Assert.True(result.Bytes <= 1_500, $"{result.Bytes} bytes should fit in 1500 B");
        Assert.True(result.Width is >= 16 and < 400,
            $"{result.Width}x{result.Height} should be scaled down but not below the floor");
    }

    [Fact]
    public async Task FileSizeModeStripsMetadata()
    {
        using var source = new MagickImage(MagickColors.Teal, 60, 40);
        var profile = new ExifProfile();
        profile.SetValue(ExifTag.Make, "TinyTools");
        source.SetProfile(profile);
        using var ms = new MemoryStream();
        source.Write(ms, MagickFormat.Png);
        using (var probe = new MagickImage(ms.ToArray()))
        {
            Assert.Equal("TinyTools", probe.GetExifProfile()?.GetValue(ExifTag.Make)?.Value);
        }

        var service = CreateService();
        using var input = new MemoryStream(ms.ToArray());
        var result = await service.ResizeAsync(input, new ImageResizeRequest(
            ResizeMode.FileSize, TargetBytes: 20_000, OutputFormat: Formats.Jpeg));

        using var copy = new MemoryStream();
        result.Stream.CopyTo(copy);
        using var decoded = new MagickImage(copy.ToArray());
        Assert.Null(decoded.GetExifProfile()?.GetValue(ExifTag.Make));
    }

    [Fact]
    public async Task NonFinitePercentIsRejected()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 10, 8));

        var ex = await Assert.ThrowsAsync<ConversionException>(() => service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Percent, Percent: double.NaN)));
        Assert.Contains("percentage", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FractionalPercentRoundsUpToExactPixels()
    {
        var service = CreateService();
        using var input = new MemoryStream(TestFiles.BuildRasterImage("png", 193, 100));

        var result = await service.ResizeAsync(input,
            new ImageResizeRequest(ResizeMode.Percent, Percent: 50.7));

        // 193 x 0.507 = 97.851 -> 98; 100 x 0.507 = 50.7 -> 51 (ceil, not IM rounding).
        Assert.Equal(98, result.Width);
        Assert.Equal(51, result.Height);
    }
}
