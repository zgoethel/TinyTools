using ImageMagick;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

/// <summary>
/// Palette-plan tests: pure C# + Magick.NET, no potrace needed.
/// </summary>
public class RasterColorLayersTests
{
    private static MagickImage RedBlueOnWhite()
    {
        var image = new MagickImage(MagickColors.White, 24, 24);
        using var red = new MagickImage(MagickColors.Red, 8, 8);
        using var blue = new MagickImage(MagickColors.Blue, 8, 8);
        image.Composite(red, 2, 2, CompositeOperator.Over);
        image.Composite(blue, 14, 2, CompositeOperator.Over);
        return image;
    }

    [Fact]
    public void BlackOnWhiteFallsBackToMonochromePlan()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        using var block = new MagickImage(MagickColors.Black, 12, 12);
        image.Composite(block, 6, 6, CompositeOperator.Over);

        Assert.Null(RasterColorLayers.Build(image));
    }

    [Fact]
    public void SolidWhiteFallsBackToMonochromePlan()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        Assert.Null(RasterColorLayers.Build(image));
    }

    [Fact]
    public void ColoredImageGetsOneNonWhiteLayerPerColor()
    {
        using var image = RedBlueOnWhite();
        var plan = RasterColorLayers.Build(image);

        Assert.NotNull(plan);
        Assert.Equal(24, plan.Width);
        Assert.Equal(24, plan.Height);
        Assert.Equal(2, plan.Layers.Count);

        var colors = plan.Layers.Select(l => (l.Red, l.Green, l.Blue)).ToList();
        Assert.Single(colors, c => c == (255, 0, 0));
        Assert.Single(colors, c => c == (0, 0, 255));
        Assert.DoesNotContain(((byte)255, (byte)255, (byte)255), colors);

        // Each mask is a valid P4 PBM: header + ceil(w/8) * h bits, and the
        // red block's pixel at (5,5) must be a set bit in the red layer.
        var red = plan.Layers.Single(l => l.Red == 255 && l.Green == 0 && l.Blue == 0);
        var header = "P4\n24 24\n";
        Assert.StartsWith(header, System.Text.Encoding.UTF8.GetString(red.Pbm));
        var headerLength = System.Text.Encoding.UTF8.GetByteCount(header);
        var stride = (24 + 7) / 8;
        Assert.Equal(headerLength + stride * 24, red.Pbm.Length);

        Assert.True(
            (red.Pbm[headerLength + 5 * stride + (5 >> 3)] & (0x80 >> (5 & 7))) != 0,
            "pixel inside the red block must be traced foreground in the red layer");
        Assert.True(
            (red.Pbm[headerLength + 1 * stride + (1 >> 3)] & (0x80 >> (1 & 7))) == 0,
            "background pixel must stay clear in the red layer");
    }

    [Fact]
    public void SingleNonBlackColorBecomesItsOwnColorLayer()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        using var red = new MagickImage(MagickColors.Red, 12, 12);
        image.Composite(red, 6, 6, CompositeOperator.Over);

        var plan = RasterColorLayers.Build(image);

        Assert.NotNull(plan);
        Assert.Single(plan.Layers);
        Assert.Equal(255, plan.Layers[0].Red);
        Assert.Equal(0, plan.Layers[0].Green);
        Assert.Equal(0, plan.Layers[0].Blue);
    }

    [Fact]
    public void AchromaticLineArtFallsBackToMonochromePlan()
    {
        // Mid-gray and near-black artwork (and anti-aliased edges of either)
        // are achromatic: the monochrome pass traces them; color layers
        // would only add halo rings.
        foreach (var color in new[] { "#000000", "#050505", "#808080" })
        {
            using var image = new MagickImage(MagickColors.White, 24, 24);
            using var block = new MagickImage(new MagickColor(color), 12, 12);
            image.Composite(block, 6, 6, CompositeOperator.Over);

            Assert.Null(RasterColorLayers.Build(image));
        }
    }

    [Fact]
    public void NearWhiteShapesCountAsBackground()
    {
        using var image = new MagickImage(MagickColors.White, 24, 24);
        using var block = new MagickImage(new MagickColor("#FCFCFC"), 12, 12);
        image.Composite(block, 6, 6, CompositeOperator.Over);

        Assert.Null(RasterColorLayers.Build(image));
    }

    [Fact]
    public void ManyColorsAreCappedAtMaxLayers()
    {
        // A 4x4 grid of 16 saturated colors on nothing: at most
        // RasterColorLayers.MaxColors layers, none near-white.
        using var image = new MagickImage(MagickColors.Black, 32, 32);
        var hues = Enumerable.Range(0, 16)
            .Select(i => new MagickColor($"hsl({i * 22},100%,50%)"))
            .ToList();
        for (var i = 0; i < 16; i++)
        {
            using var cell = new MagickImage(hues[i], 8, 8);
            image.Composite(cell, (i % 4) * 8, (i / 4) * 8, CompositeOperator.Over);
        }

        var plan = RasterColorLayers.Build(image);

        Assert.NotNull(plan);
        Assert.InRange(plan.Layers.Count, 2, RasterColorLayers.MaxColors);
    }
}
