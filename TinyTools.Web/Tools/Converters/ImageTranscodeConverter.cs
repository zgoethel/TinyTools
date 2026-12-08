namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Raster -> raster transcoding (PNG, JPEG, WebP, GIF, BMP, TIFF) via
/// Magick.NET: one handler covers every member pair of the
/// <see cref="Formats.RasterImages"/> family. Animated GIFs keep their
/// animation when the target is GIF and are flattened (composited onto
/// white) otherwise; sources with alpha are composited onto white for
/// formats without transparency.
/// </summary>
public sealed class ImageTranscodeConverter : IConverter
{
    // One decode at a time: a 50 MP RGBA bitmap is ~200 MB in memory, so
    // concurrent conversions of large uploads would multiply the peak.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ConverterSettings _settings;

    public ImageTranscodeConverter(ConverterSettings settings)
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
            using var frames = await RasterToolkit.DecodeAsync(input, _settings, cancellationToken);
            return await RasterToolkit.EncodeAsync(frames, context.To, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }
}
