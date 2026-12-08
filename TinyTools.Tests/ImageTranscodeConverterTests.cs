using ImageMagick;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class ImageTranscodeConverterTests
{
    private static readonly ConverterSettings Settings = new();
    private static readonly ImageTranscodeConverter Converter = new(Settings);

    private static ConversionFormat Target(string id) =>
        Formats.RasterImages.Members.First(f => f.Id == id);

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public async Task PngTranscodesToEveryRasterTarget(string toId)
    {
        var png = TestFiles.BuildRasterImage("png");

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(png), new ConversionContext(Formats.Png, Target(toId)));

        using var decoded = new MagickImage(output);
        Assert.Equal(TestFiles.RasterFormat(toId), decoded.Format);
        Assert.Equal(10u, decoded.Width);
        Assert.Equal(8u, decoded.Height);
    }

    [Fact]
    public async Task TiffTranscodesToGif()
    {
        var tiff = TestFiles.BuildRasterImage("tiff");

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(tiff), new ConversionContext(Formats.Tiff, Formats.Gif));

        using var decoded = new MagickImage(output);
        Assert.Equal(MagickFormat.Gif, decoded.Format);
    }

    [Fact]
    public async Task AnimatedGifKeepsFramesForGifTargetButFlattensOtherwise()
    {
        using var collection = new MagickImageCollection();
        using var first = new MagickImage(MagickColors.Red, 8, 8);
        using var second = new MagickImage(MagickColors.Blue, 8, 8);
        first.AnimationDelay = 10;
        second.AnimationDelay = 10;
        collection.Add(first);
        collection.Add(second);
        var gif = collection.ToByteArray(MagickFormat.Gif);

        await using (var asGif = await Converter.ConvertAsync(
            new MemoryStream(gif), new ConversionContext(Formats.Gif, Formats.Gif)))
        {
            using var decoded = new MagickImageCollection();
            decoded.Read(asGif);
            Assert.Equal(2, decoded.Count);
        }

        await using (var asPng = await Converter.ConvertAsync(
            new MemoryStream(gif), new ConversionContext(Formats.Gif, Formats.Png)))
        {
            using var decoded = new MagickImage(asPng);
            Assert.Equal(MagickFormat.Png, decoded.Format);
        }
    }

    [Fact]
    public async Task TransparentSourceCompositesOntoWhiteForOpaqueTargets()
    {
        var transparentPng = TestFiles.BuildRasterImage("png", color: MagickColors.Transparent);

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(transparentPng), new ConversionContext(Formats.Png, Formats.Jpeg));

        using var decoded = new MagickImage(output);
        var pixel = decoded.GetPixels()[0, 0].ToColor();
        Assert.False(decoded.HasAlpha);
        // Allow for JPEG loss around pure white.
        Assert.True(pixel.R > 60000 && pixel.G > 60000 && pixel.B > 60000,
            $"expected near-white, got ({pixel.R}, {pixel.G}, {pixel.B})");
    }

    [Fact]
    public async Task GarbageInputIsRejected()
    {
        var ex = await Assert.ThrowsAsync<ConversionException>(() => Converter.ConvertAsync(
            new MemoryStream([1, 2, 3, 4]), new ConversionContext(Formats.Png, Formats.Jpeg)));
        Assert.Contains("could not be read as an image", ex.Message);
    }

    [Fact]
    public async Task OversizedPixelBudgetIsRejected()
    {
        var converter = new ImageTranscodeConverter(new ConverterSettings { ImageMaxPixels = 10 });
        var png = TestFiles.BuildRasterImage("png"); // 10x8 = 80 px

        var ex = await Assert.ThrowsAsync<ConversionException>(() => converter.ConvertAsync(
            new MemoryStream(png), new ConversionContext(Formats.Png, Formats.Jpeg)));
        Assert.Contains("too large", ex.Message);
    }

    [Fact]
    public async Task AnimatedFramesCountAgainstThePixelBudget()
    {
        var converter = new ImageTranscodeConverter(new ConverterSettings { ImageMaxPixels = 100 });

        using var collection = new MagickImageCollection();
        for (var i = 0; i < 3; i++)
        {
            collection.Add(new MagickImage(MagickColors.Green, 10, 8)); // 3 x 80 px
        }

        var gif = collection.ToByteArray(MagickFormat.Gif);
        await Assert.ThrowsAsync<ConversionException>(() => converter.ConvertAsync(
            new MemoryStream(gif), new ConversionContext(Formats.Gif, Formats.Gif)));
    }

    [Fact]
    public async Task DifferentlySizedFramesAreSummedNotExtrapolated()
    {
        // Budget 5000 px: a 1x1 first frame plus two 100x100 frames is 20001
        // px total but only 3 px under the old first-frame x count formula.
        var converter = new ImageTranscodeConverter(new ConverterSettings { ImageMaxPixels = 5000 });

        using var collection = new MagickImageCollection();
        collection.Add(new MagickImage(MagickColors.Red, 1, 1));
        collection.Add(new MagickImage(MagickColors.Green, 100, 100));
        collection.Add(new MagickImage(MagickColors.Blue, 100, 100));

        var gif = collection.ToByteArray(MagickFormat.Gif);
        var ex = await Assert.ThrowsAsync<ConversionException>(() => converter.ConvertAsync(
            new MemoryStream(gif), new ConversionContext(Formats.Gif, Formats.Gif)));
        Assert.Contains("too large", ex.Message);
    }

    [Fact]
    public async Task TransparentAnimatedGifFlattensOntoWhiteNotBlack()
    {
        using var collection = new MagickImageCollection();
        using var frame = new MagickImage(MagickColors.Transparent, 16, 16);
        using var dot = new MagickImage(MagickColors.Red, 4, 4);
        frame.Composite(dot, 2, 2, CompositeOperator.Over);
        collection.Add(frame);
        collection.Add(frame.Clone());
        var gif = collection.ToByteArray(MagickFormat.Gif);

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(gif), new ConversionContext(Formats.Gif, Formats.Png));

        using var decoded = new MagickImage(output);
        var corner = decoded.GetPixels()[15, 15].ToColor();
        Assert.True(corner.R > 60000 && corner.G > 60000 && corner.B > 60000,
            $"expected white background after flattening, got ({corner.R}, {corner.G}, {corner.B})");
    }

    [Fact]
    public async Task EmptyInputIsRejected()
    {
        var ex = await Assert.ThrowsAsync<ConversionException>(() => Converter.ConvertAsync(
            new MemoryStream(), new ConversionContext(Formats.Png, Formats.Jpeg)));
        Assert.Contains("empty", ex.Message);
    }
}
