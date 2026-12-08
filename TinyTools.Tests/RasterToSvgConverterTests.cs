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
}
