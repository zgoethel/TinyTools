using ImageMagick;
using SkiaSharp;
using Svg.Skia;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// SVG -> raster (any member of <see cref="Formats.RasterImages"/>).
/// Svg.Skia parses and renders the vector into a Skia surface; encoding then
/// goes through the shared ImageMagick path so every target format works.
/// Very large viewports are scaled down to the configured pixel budget
/// rather than rejected. SVG text only renders for fonts installed on the
/// host.
/// </summary>
public sealed class SvgToRasterConverter : IConverter
{
    // One rasterization at a time: the surface is width x height x 4 bytes
    // of native memory on top of the parsed document.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // Skia parses the whole document into a UTF-16 string under the gate, so
    // cap the markup itself well below the 1 GB upload limit; a side-length
    // clamp keeps degenerate viewports (50,000,000x1 passes an area budget)
    // from blowing up surface allocation.
    private const long MaxSvgBytes = 32L * 1024 * 1024;
    private const double MaxSvgSide = 40_000;

    private readonly ConverterSettings _settings;

    public SvgToRasterConverter(ConverterSettings settings)
    {
        _settings = settings;
    }

    public async Task<Stream> ConvertAsync(
        Stream input,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            using var buffered = new MemoryStream();
            await input.CopyToAsync(buffered, cancellationToken);
            if (buffered.Length > MaxSvgBytes)
            {
                throw new ConversionException(
                    $"The SVG is too large to rasterize ({buffered.Length / (1024 * 1024)} MB); " +
                    $"the limit is {MaxSvgBytes / (1024 * 1024)} MB.");
            }
            buffered.Position = 0;

            using var png = Rasterize(buffered);
            return await EncodePngAsync(png, context.To, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Re-encodes the rasterized PNG to the target format. Deliberately NOT
    /// RasterToolkit.DecodeAsync/EncodeAsync: that would run the pixel-budget
    /// check on our own raster output (the budget was already enforced on the
    /// SVG viewport in Rasterize) and pay an extra PNG decode round-trip.
    /// </summary>
    private async Task<Stream> EncodePngAsync(Stream png, ConversionFormat target, CancellationToken cancellationToken)
    {
        using var frames = new MagickImageCollection { new MagickImage(png) };
        return await RasterToolkit.EncodeAsync(frames, target, cancellationToken);
    }

    /// <summary>Renders the SVG losslessly to a PNG stream at a bounded size.</summary>
    private MemoryStream Rasterize(Stream svgStream)
    {
        var text = new StreamReader(svgStream).ReadToEnd();

        SKSvg svg;
        try
        {
            svg = SKSvg.CreateFromSvg(text);
        }
        catch (Exception ex)
        {
            throw new ConversionException("The file could not be parsed as SVG.", ex);
        }

        using (svg)
        {
            var picture = svg.Picture;
            if (picture is null || picture.CullRect.Width <= 0 || picture.CullRect.Height <= 0)
            {
                throw new ConversionException(
                    "The SVG has no visible drawing area (missing or zero width/height).");
            }

            var bounds = picture.CullRect;

            // Fit huge viewports into the pixel budget instead of rejecting them.
            var scale = 1d;
            if ((double)bounds.Width * bounds.Height > _settings.ImageMaxPixels)
            {
                scale = Math.Sqrt(_settings.ImageMaxPixels / ((double)bounds.Width * bounds.Height));
            }

            // Also clamp each side: an area budget alone lets slivers like
            // 50,000,000x1 through, and (int) casts of those silently overflow.
            scale = Math.Min(scale, Math.Min(
                MaxSvgSide / Math.Max(1.0, bounds.Width),
                MaxSvgSide / Math.Max(1.0, bounds.Height)));

            var width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
            var height = Math.Max(1, (int)Math.Round(bounds.Height * scale));

            using var surface = SKSurface.Create(new SKImageInfo(width, height))
                ?? throw new ConversionException(
                    $"The SVG viewport is too large to rasterize ({bounds.Width:0}x{bounds.Height:0}).");
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale((float)scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);

            using var snapshot = surface.Snapshot();
            using var data = snapshot.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new ConversionException("The SVG could not be rasterized.");

            var png = new MemoryStream();
            data.SaveTo(png);
            png.Position = 0;
            return png;
        }
    }
}
