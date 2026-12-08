using ImageMagick;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Raster -> SVG. Best-effort monochrome vectorization: the image is decoded
/// with Magick.NET, thresholded to a 1-bit PBM (dark pixels are the
/// foreground), and potrace traces the outlines. Color, gradients and
/// photographic detail are lost; black-on-white artwork traces best.
/// </summary>
public sealed class RasterToSvgConverter : IConverter
{
    // The decode is gated like the transcoder's; the potrace subprocess is
    // cheap but serialized along with it.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly PotraceRunner _potrace;
    private readonly ConverterSettings _settings;

    public RasterToSvgConverter(PotraceRunner potrace, ConverterSettings settings)
    {
        _potrace = potrace;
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
            // Probe potrace before paying for the decode, and flatten onto
            // white explicitly (the no-arg overload composites onto black).
            _potrace.EnsureInstalled();

            using var frames = await RasterToolkit.DecodeAsync(input, _settings, cancellationToken);
            using var flattened = frames.Count > 1 ? frames.Flatten(MagickColors.White) : null;
            var pbm = RasterToolkit.ToPbm(flattened ?? frames[0]);

            var svg = await _potrace.TraceAsync(pbm, cancellationToken);
            return new MemoryStream(svg);
        }
        finally
        {
            Gate.Release();
        }
    }
}
