using ImageMagick;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Shared Magick.NET decode/encode plumbing for the raster converters. The
/// pixel budget is checked from headers only (MagickImageInfo, header-only;
/// ReadCollection gives one header info per animation frame) before anything
/// is decoded, so decompression bombs never allocate their full bitmap.
/// Exception names follow v15: MagickMissingDelegateErrorException (garbage)
/// and MagickCorruptImageErrorException (truncated) both derive from
/// MagickErrorException.
/// </summary>
internal static class RasterToolkit
{
    private const int LossyQuality = 90;

    // ReadCollection materializes one header info per frame before yielding,
    // so a megafame animation of tiny frames is its own memory attack.
    private const int MaxFrames = 500;

    /// <summary>
    /// Reads headers, enforces <see cref="ConverterSettings.ImageMaxPixels"/>
    /// across all frames, then decodes every frame of the upload.
    /// </summary>
    public static async Task<MagickImageCollection> DecodeAsync(
        Stream input, ConverterSettings settings, CancellationToken cancellationToken)
    {
        using var buffered = new MemoryStream();
        await input.CopyToAsync(buffered, cancellationToken);
        var data = buffered.ToArray();
        if (data.Length == 0)
        {
            throw new ConversionException("The file is empty, so it cannot be read as an image.");
        }

        MagickImageInfo info;
        try
        {
            info = new MagickImageInfo(data);
        }
        catch (MagickErrorException ex)
        {
            throw new ConversionException("The file could not be read as an image.", ex);
        }

        IMagickImageInfo[] infos;
        try
        {
            infos = [.. MagickImageInfo.ReadCollection(data)];
        }
        catch (MagickErrorException)
        {
            infos = [];
        }

        if (infos.Length > MaxFrames)
        {
            throw new ConversionException(
                $"This image has too many animation frames ({infos.Length}); " +
                $"the limit is {MaxFrames}.");
        }

        // Sum every frame's own dimensions: a first-frame-times-count budget
        // lets a bomb with a 1x1 first frame and huge later frames through.
        var totalPixels = infos.Length > 0
            ? infos.Sum(i => (long)i.Width * i.Height)
            : (long)info.Width * info.Height;
        var frameCount = Math.Max(1, infos.Length);
        if (totalPixels > settings.ImageMaxPixels)
        {
            throw new ConversionException(
                $"This image is too large to convert ({info.Width}x{info.Height}, " +
                $"{frameCount} frame(s); the limit is " +
                $"{settings.ImageMaxPixels / 1_000_000} megapixels).");
        }

        var collection = new MagickImageCollection();
        try
        {
            collection.Read(data);
            return collection;
        }
        catch (MagickErrorException ex)
        {
            collection.Dispose();
            throw new ConversionException("The file could not be read as an image.", ex);
        }
    }

    /// <summary>
    /// Encodes decoded frames to the concrete target format. Animated sources
    /// keep their animation when the target is GIF and are flattened
    /// otherwise; targets without an alpha channel are composited onto white
    /// so transparency does not collapse to black.
    /// </summary>
    public static async Task<Stream> EncodeAsync(
        MagickImageCollection frames,
        ConversionFormat target,
        CancellationToken cancellationToken,
        int? quality = null)
    {
        var format = FormatFor(target);
        return await Task.Run(() =>
        {
            var output = new MemoryStream();
            try
            {
                if (frames.Count == 0)
                {
                    throw new ConversionException("The file could not be read as an image.");
                }

                if (frames.Count > 1 && format == MagickFormat.Gif)
                {
                    frames.Write(output, format);
                }
                else
                {
                    // Flatten onto WHITE explicitly: the no-arg overload uses
                    // the image's background color, which Magick.NET defaults
                    // to BLACK (transparent animated sources invert).
                    using var flattened = frames.Count > 1 ? frames.Flatten(MagickColors.White) : null;
                    var image = flattened ?? frames[0]; // IMagickImage<ushort> (Q16)
                    if (NeedsOpaqueTarget(target.Id))
                    {
                        // ColorAlpha composites the alpha channel onto the given
                        // color; Settings.BackgroundColor + Alpha(Remove) would
                        // composite onto BLACK instead (verified in v15.1.1).
                        image.ColorAlpha(MagickColors.White);
                    }

                    if (format is MagickFormat.Jpeg or MagickFormat.WebP)
                    {
                        image.Quality = (uint)(quality ?? LossyQuality);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    image.Write(output, format);
                }
            }
            catch (MagickErrorException ex)
            {
                output.Dispose();
                throw new ConversionException($"The image could not be encoded as {target.DisplayName}.", ex);
            }

            output.Position = 0;
            return (Stream)output;
        }, cancellationToken);
    }

    /// <summary>
    /// Composites onto white, reduces to grayscale, thresholds at 50% and
    /// writes a binary PBM (P4): bit set = black = potrace foreground.
    /// Do NOT hand-roll this from a raw Gray export: ImageMagick sizes the
    /// raw samples by the CONTENT's bit depth (a pure black/white image
    /// exports 1 bit per pixel, not 2), while the PBM writer is
    /// deterministic and un-dithered (verified in v15.1.1).
    /// </summary>
    public static byte[] ToPbm(IMagickImage<ushort> image)
    {
        using var mono = image.Clone();
        mono.ColorAlpha(MagickColors.White);
        mono.ColorSpace = ColorSpace.Gray;
        mono.Threshold(new Percentage(50));

        using var pbm = new MemoryStream();
        mono.Write(pbm, MagickFormat.Pbm);
        return pbm.ToArray();
    }

    private static MagickFormat FormatFor(ConversionFormat target) =>
        target.Id.ToLowerInvariant() switch
        {
            "png" => MagickFormat.Png,
            "jpg" => MagickFormat.Jpeg,
            "webp" => MagickFormat.WebP,
            "gif" => MagickFormat.Gif,
            "bmp" => MagickFormat.Bmp,
            "tiff" => MagickFormat.Tiff,
            "ico" => MagickFormat.Ico,
            _ => throw new ConversionException($"Conversion to {target.DisplayName} is not supported."),
        };

    private static bool NeedsOpaqueTarget(string formatId) =>
        formatId.Equals(Formats.Jpeg.Id, StringComparison.OrdinalIgnoreCase) ||
        formatId.Equals(Formats.Bmp.Id, StringComparison.OrdinalIgnoreCase) ||
        formatId.Equals(Formats.Tiff.Id, StringComparison.OrdinalIgnoreCase);
}
