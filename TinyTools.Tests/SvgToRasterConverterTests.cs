using ImageMagick;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class SvgToRasterConverterTests
{
    // A 10x8 red rectangle SVG; text-free so host fonts never matter.
    private const string RedRectSvg =
        """
        <svg xmlns="http://www.w3.org/2000/svg" width="10" height="8">
          <rect width="10" height="8" fill="#ff0000"/>
        </svg>
        """;

    private static readonly ConverterSettings Settings = new();
    private static readonly SvgToRasterConverter Converter = new(Settings);

    private static ConversionFormat Target(string id) =>
        Formats.RasterImages.Members.First(f => f.Id == id);

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("bmp")]
    [InlineData("tiff")]
    public async Task SvgRasterizesToEveryRasterTarget(string toId)
    {
        var svg = System.Text.Encoding.UTF8.GetBytes(RedRectSvg);

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(svg), new ConversionContext(Formats.Svg, Target(toId)));

        using var decoded = new MagickImage(output);
        Assert.Equal(TestFiles.RasterFormat(toId), decoded.Format);
        Assert.Equal(10u, decoded.Width);
        Assert.Equal(8u, decoded.Height);
        var pixel = decoded.GetPixels()[5, 4].ToColor();
        Assert.True(pixel.R > 60000 && pixel.G < 10000, $"expected red, got ({pixel.R}, {pixel.G}, {pixel.B})");
    }

    [Fact]
    public async Task HugeViewportScalesDownInsteadOfFailing()
    {
        var settings = new ConverterSettings { ImageMaxPixels = 1_000_000 };
        var converter = new SvgToRasterConverter(settings);
        var svg = System.Text.Encoding.UTF8.GetBytes(
            """
            <svg xmlns="http://www.w3.org/2000/svg" width="20000" height="10000">
              <rect width="20000" height="10000" fill="#00ff00"/>
            </svg>
            """);

        await using var output = await converter.ConvertAsync(
            new MemoryStream(svg), new ConversionContext(Formats.Svg, Formats.Png));

        using var decoded = new MagickImage(output);
        Assert.True((long)decoded.Width * decoded.Height <= 1_000_000,
            $"{decoded.Width}x{decoded.Height} exceeds the pixel budget");
    }

    [Fact]
    public async Task UnparsableSvgIsRejected()
    {
        var notSvg = System.Text.Encoding.UTF8.GetBytes("this is not svg at all");

        await Assert.ThrowsAsync<ConversionException>(() => Converter.ConvertAsync(
            new MemoryStream(notSvg), new ConversionContext(Formats.Svg, Formats.Png)));
    }

    [Fact]
    public async Task EmptySvgIsRejectedNotCrashed()
    {
        await Assert.ThrowsAsync<ConversionException>(() => Converter.ConvertAsync(
            new MemoryStream(), new ConversionContext(Formats.Svg, Formats.Png)));
    }

    [Fact]
    public async Task DegenerateSliverViewportIsClamped()
    {
        // Passes the area budget (40000x1 = 40k px) but would overflow naive
        // int casts; the side clamp must keep the render sane.
        var svg = System.Text.Encoding.UTF8.GetBytes(
            """
            <svg xmlns="http://www.w3.org/2000/svg" width="40000000" height="1000">
              <rect width="40000000" height="1000" fill="#0000ff"/>
            </svg>
            """);

        await using var output = await Converter.ConvertAsync(
            new MemoryStream(svg), new ConversionContext(Formats.Svg, Formats.Png));

        using var decoded = new MagickImage(output);
        Assert.True(decoded.Width <= 40_000 && decoded.Height <= 40_000,
            $"{decoded.Width}x{decoded.Height} exceeds the side clamp");
    }
}
