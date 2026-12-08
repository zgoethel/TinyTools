using ImageMagick;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class RasterToSvgConverterTests
{
    /// <summary>White 24x24 PNG with a dark 12x12 block: potrace should trace one outline.</summary>
    private static byte[] DarkBlockOnWhite()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        using var block = new MagickImage(MagickColors.Black, 12, 12);
        image.Composite(block, 6, 6, CompositeOperator.Over);
        return image.ToByteArray(MagickFormat.Png);
    }

    [Fact]
    public async Task DarkShapeTracesToSvgPath()
    {
        if (!TestFiles.PotraceAvailable)
        {
            return; // potrace is optional on dev machines.
        }

        var converter = new RasterToSvgConverter(
            new PotraceRunner(new ConverterSettings()), new ConverterSettings());

        await using var output = await converter.ConvertAsync(
            new MemoryStream(DarkBlockOnWhite()), new ConversionContext(Formats.Png, Formats.Svg));

        var reader = new System.IO.StreamReader(output, System.Text.Encoding.UTF8);
        var svg = await reader.ReadToEndAsync();
        Assert.Contains("<svg", svg);
        Assert.Contains("<path", svg);

        // Orientation guard: rasterizing the traced SVG again must keep the
        // dark-on-white polarity (center dark, corners light).
        var rasterizer = new SvgToRasterConverter(new ConverterSettings());
        await using var back = await rasterizer.ConvertAsync(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg)),
            new ConversionContext(Formats.Svg, Formats.Png));
        using var decoded = new MagickImage(back);
        // Potrace SVGs have no background: flatten transparency onto white
        // before checking polarity (transparent pixels read as RGB 0).
        decoded.ColorAlpha(MagickColors.White);
        var center = decoded.GetPixels()[12, 12].ToColor();
        var corner = decoded.GetPixels()[0, 0].ToColor();
        Assert.True(center.R < 30000 && center.G < 30000, "center should be dark");
        Assert.True(corner.R > 60000 && corner.G > 60000, "corner should be light");
    }

    [Fact]
    public async Task MissingPotraceFailsWithActionableError()
    {
        var settings = new ConverterSettings { PotracePath = "/nonexistent/potrace" };
        var converter = new RasterToSvgConverter(new PotraceRunner(settings), settings);

        var ex = await Assert.ThrowsAsync<ConversionException>(() => converter.ConvertAsync(
            new MemoryStream(DarkBlockOnWhite()), new ConversionContext(Formats.Png, Formats.Svg)));
        Assert.Contains("potrace was not found", ex.Message);
    }

    /// <summary>White 24x24 PNG with a red and a blue block side by side.</summary>
    private static byte[] RedBlueOnWhite()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        using var red = new MagickImage(MagickColors.Red, 8, 8);
        using var blue = new MagickImage(MagickColors.Blue, 8, 8);
        image.Composite(red, 2, 2, CompositeOperator.Over);
        image.Composite(blue, 14, 2, CompositeOperator.Over);
        return image.ToByteArray(MagickFormat.Png);
    }

    [Fact]
    public async Task ColorBlocksTraceToColoredPaths()
    {
        if (!TestFiles.PotraceAvailable)
        {
            return; // potrace is optional on dev machines.
        }

        var converter = new RasterToSvgConverter(
            new PotraceRunner(new ConverterSettings()), new ConverterSettings());

        await using var output = await converter.ConvertAsync(
            new MemoryStream(RedBlueOnWhite()), new ConversionContext(Formats.Png, Formats.Svg));

        var svg = await new System.IO.StreamReader(output, System.Text.Encoding.UTF8).ReadToEndAsync();
        Assert.Contains("#ff0000", svg);
        Assert.Contains("#0000ff", svg);

        // Rasterizing the traced SVG again must keep each block's color:
        // (5,5) red, (18,5) blue, (0,0) background white.
        var rasterizer = new SvgToRasterConverter(new ConverterSettings());
        await using var back = await rasterizer.ConvertAsync(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(svg)),
            new ConversionContext(Formats.Svg, Formats.Png));
        using var decoded = new MagickImage(back);
        decoded.ColorAlpha(MagickColors.White);

        var red = decoded.GetPixels()[5, 5].ToColor();
        var blue = decoded.GetPixels()[18, 5].ToColor();
        var corner = decoded.GetPixels()[0, 0].ToColor();
        Assert.True(red.R > 50000 && red.G < 15000 && red.B < 15000, "red block should read red");
        Assert.True(blue.B > 50000 && blue.R < 15000 && blue.G < 15000, "blue block should read blue");
        Assert.True(corner.R > 60000 && corner.G > 60000 && corner.B > 60000, "background should read white");
    }

    [Fact]
    public async Task BlackOnWhiteKeepsTheMonochromeOutput()
    {
        if (!TestFiles.PotraceAvailable)
        {
            return; // potrace is optional on dev machines.
        }

        var converter = new RasterToSvgConverter(
            new PotraceRunner(new ConverterSettings()), new ConverterSettings());

        await using var output = await converter.ConvertAsync(
            new MemoryStream(DarkBlockOnWhite()), new ConversionContext(Formats.Png, Formats.Svg));

        var svg = await new System.IO.StreamReader(output, System.Text.Encoding.UTF8).ReadToEndAsync();
        // The monochrome pass returns potrace's own document (standalone
        // declaration, metadata notice); the color pass builds its own
        // wrapper and stacks fill-colored layer groups instead.
        Assert.Contains("standalone=\"no\"", svg);
        Assert.DoesNotContain("encoding=\"UTF-8\"", svg);
    }

    [Fact]
    public void ExtractSvgBodyKeepsLayerGroupsAndDropsMetadata()
    {
        const string traced = """
            <?xml version="1.0" standalone="no"?>
            <svg version="1.0" xmlns="http://www.w3.org/2000/svg" width="8pt">
            <metadata>
            Created by potrace 1.16, written by Peter Selinger 2001-2019
            </metadata>
            <g transform="translate(0.000000,8.000000) scale(0.100000,-0.100000)"
            fill="#ff0000" stroke="none">
            <path d="M20 45 z"/>
            </g>
            </svg>
            """;

        var body = RasterToSvgConverter.ExtractSvgBody(traced);
        Assert.DoesNotContain("metadata", body);
        Assert.DoesNotContain("<?xml", body);
        Assert.DoesNotContain("<svg", body);
        Assert.Contains("fill=\"#ff0000\"", body);
        Assert.Contains("<path d=", body);
    }

    [Fact]
    public void ExtractSvgBodyIgnoresTagsInsideMetadata()
    {
        // The metadata block must never participate in the <svg> tag scan.
        const string traced = """
            <svg xmlns="http://www.w3.org/2000/svg">
            <metadata>bogus </svg> <svg> markup</metadata>
            <path d="M0 0 z"/>
            </svg>
            """;

        var body = RasterToSvgConverter.ExtractSvgBody(traced);
        Assert.DoesNotContain("metadata", body);
        Assert.Contains("<path d=\"M0 0 z\"/>", body);
    }

    [Fact]
    public void ExtractSvgBodyRejectsTruncatedOutput()
    {
        var ex = Assert.Throws<ConversionException>(
            () => RasterToSvgConverter.ExtractSvgBody("<svg xmlns=\"x\"><path d=\"z\""));
        Assert.Contains("unexpected SVG output", ex.Message);
    }
}
