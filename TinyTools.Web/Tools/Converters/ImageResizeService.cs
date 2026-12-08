using ImageMagick;

namespace TinyTools.Web.Tools.Converters;

/// <summary>How <c>/resize</c> picks the output size.</summary>
public enum ResizeMode
{
    Dimensions,
    Percent,
    FileSize,
}

/// <summary>One resize request; the service validates the mode-specific fields.</summary>
public sealed record ImageResizeRequest(
    ResizeMode Mode,
    int? Width = null,
    int? Height = null,
    bool LockAspectRatio = true,
    double? Percent = null,
    long? TargetBytes = null,
    ConversionFormat? OutputFormat = null);

/// <summary>Encoded result plus what actually happened, for download naming and hints.</summary>
public sealed record ResizeResult(
    Stream Stream,
    ConversionFormat Format,
    int Width,
    int Height,
    long Bytes,
    string? Note = null);

/// <summary>
/// Image resizing behind <c>/resize</c>: width x height (aspect lock = fit
/// inside the box, unlocked = stretch exactly), percent scaling, and a
/// target-file-size search. Decoding reuses the shared header-first pixel
/// budget; encoding reuses the shared animation/alpha rules and gains an
/// output pixel-budget guard so huge enlargements cannot blow up memory.
/// The file-size mode is a bounded search: quality (JPEG/WebP only) first,
/// then scale, recovering quality at the winning scale; it strips metadata
/// so byte targets are reachable and deterministic.
/// </summary>
public sealed class ImageResizeService
{
    // Resizes keep one encode pipeline busy (full bitmaps are decoded in memory).
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private const int LossyQuality = 90;
    private const int MinQuality = 1;
    private const int MinDimension = 16;
    private const int MaxIcoSide = 256;
    private const int MaxPercent = 10_000;
    private const int MaxSide = 65_535;
    private const double MinScaleSpan = 0.004;

    // ImageMagick happily "reads" these, but they are not pixel images.
    private static readonly HashSet<MagickFormat> NotRaster =
    [
        MagickFormat.Svg, MagickFormat.Svgz, MagickFormat.Mvg, MagickFormat.Html,
        MagickFormat.Pdf, MagickFormat.Ps, MagickFormat.Eps, MagickFormat.Xps,
    ];

    private readonly ConverterSettings _settings;

    public ImageResizeService(ConverterSettings settings) => _settings = settings;

    public async Task<ResizeResult> ResizeAsync(
        Stream input, ImageResizeRequest request, CancellationToken cancellationToken = default)
    {
        Validate(request);

        await Gate.WaitAsync(cancellationToken);
        try
        {
            byte[] data;
            using (var buffered = new MemoryStream())
            {
                await input.CopyToAsync(buffered, cancellationToken);
                data = buffered.ToArray();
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

            var sourceFormat = info.Format;

            if (NotRaster.Contains(sourceFormat))
            {
                throw new ConversionException(
                    "Resizing works on raster images; convert SVG or document " +
                    "formats first on the Converters page.");
            }

            // The file-size mode means "at most this many bytes": an upload that
            // already fits and keeps its format is returned untouched — no
            // re-encode, no metadata loss, byte-identical output.
            var sameFormat = MapFormat(sourceFormat);
            if (request.Mode == ResizeMode.FileSize && request.TargetBytes >= data.Length &&
                sameFormat is not null &&
                (request.OutputFormat is null || request.OutputFormat.Id == sameFormat.Id))
            {
                return new ResizeResult(
                    new MemoryStream(data, writable: false), sameFormat,
                    (int)info.Width, (int)info.Height, data.Length,
                    "The upload is already within the maximum size; it was returned unchanged.");
            }

            using var frames = await RasterToolkit.DecodeAsync(
                new MemoryStream(data, writable: false), _settings, cancellationToken);
            if (frames.Count == 0)
            {
                throw new ConversionException("The file could not be read as an image.");
            }

            if (frames.Count > 1)
            {
                frames.Coalesce();
            }

            var target = request.OutputFormat ?? MapFormat(sourceFormat) ?? Formats.Png;
            var note = request.OutputFormat is null && MapFormat(sourceFormat) is null
                ? $"{sourceFormat.ToString().ToUpperInvariant()} cannot be written back directly; the output is PNG."
                : null;

            return request.Mode switch
            {
                ResizeMode.Percent => await ResizeByPercentAsync(frames, request, target, note, cancellationToken),
                ResizeMode.Dimensions => await ResizeByDimensionsAsync(frames, request, target, note, cancellationToken),
                _ => await ResizeByFileSizeAsync(frames, request, target, note, cancellationToken),
            };
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<ResizeResult> ResizeByPercentAsync(
        MagickImageCollection frames, ImageResizeRequest request, ConversionFormat target,
        string? note, CancellationToken cancellationToken)
    {
        var percent = request.Percent!.Value;
        var scale = percent / 100.0;
        foreach (var frame in frames)
        {
            CheckOutputLimits(target, frame,
                Ceil(frame.Width * scale), Ceil(frame.Height * scale), frames.Count);
        }

        // Resize to the exact Ceil'd geometry rather than trusting ImageMagick's
        // percentage rounding, so the reported size matches the download name.
        foreach (var frame in frames)
        {
            var geometry = new MagickGeometry(Px(frame.Width * scale), Px(frame.Height * scale))
            {
                IgnoreAspectRatio = true,
            };
            frame.Resize(geometry);
        }

        return await FinishAsync(frames, target, note, quality: null, cancellationToken);
    }

    private async Task<ResizeResult> ResizeByDimensionsAsync(
        MagickImageCollection frames, ImageResizeRequest request, ConversionFormat target,
        string? note, CancellationToken cancellationToken)
    {
        if (!request.LockAspectRatio)
        {
            var width = (uint)request.Width!.Value;
            var height = (uint)request.Height!.Value;
            foreach (var frame in frames)
            {
                CheckOutputLimits(target, frame, width, height, frames.Count);
            }

            var stretch = new MagickGeometry(width, height) { IgnoreAspectRatio = true };
            foreach (var frame in frames)
            {
                frame.Resize(stretch);
            }

            return await FinishAsync(frames, target, note, quality: null, cancellationToken);
        }

        // Aspect-locked: fit each frame inside the requested box. Compute the
        // fitted size up front (for budget checks and exact naming) and resize
        // to it, rather than trusting ImageMagick's geometry rounding.
        foreach (var frame in frames)
        {
            var scale = (request.Width, request.Height) switch
            {
                (null, var h) => (double)h!.Value / frame.Height,
                (var w, null) => (double)w!.Value / frame.Width,
                (var w, var h) => Math.Min((double)w!.Value / frame.Width, (double)h!.Value / frame.Height),
            };
            CheckOutputLimits(target, frame,
                Ceil(frame.Width * scale), Ceil(frame.Height * scale), frames.Count);
        }

        foreach (var frame in frames)
        {
            var scale = (request.Width, request.Height) switch
            {
                (null, var h) => (double)h!.Value / frame.Height,
                (var w, null) => (double)w!.Value / frame.Width,
                (var w, var h) => Math.Min((double)w!.Value / frame.Width, (double)h!.Value / frame.Height),
            };
            var geometry = new MagickGeometry(Px(frame.Width * scale), Px(frame.Height * scale))
            {
                IgnoreAspectRatio = true,
            };
            frame.Resize(geometry);
        }

        return await FinishAsync(frames, target, note, quality: null, cancellationToken);
    }

    private async Task<ResizeResult> ResizeByFileSizeAsync(
        MagickImageCollection frames, ImageResizeRequest request, ConversionFormat target,
        string? note, CancellationToken cancellationToken)
    {
        var targetBytes = request.TargetBytes!.Value;
        var lossy = target.Id is "jpg" or "webp";
        var longestSide = frames.Max(f => Math.Max(f.Width, f.Height));

        // Scale search bounds: never below a 16px side; ICO also never above 256.
        var ceiling = target.Id == Formats.Ico.Id
            ? Math.Min(1.0, (double)MaxIcoSide / longestSide)
            : 1.0;
        var floor = Math.Min(ceiling, (double)MinDimension / longestSide);
        var baseQuality = lossy ? LossyQuality : (int?)null;

        if (await TryEncodeBytesAsync(frames, ceiling, baseQuality, target, cancellationToken) <= targetBytes)
        {
            var (unchanged, fitWidth, fitHeight) = await EncodeScaledAsync(
                frames, ceiling, target, baseQuality, cancellationToken);
            return new ResizeResult(
                unchanged, target, fitWidth, fitHeight, unchanged.Length,
                note ?? (ceiling < 1.0
                    ? $"The upload already fits the target size; it was capped at {MaxIcoSide}px and metadata was stripped."
                    : "The upload already fits the target size; only metadata was stripped."));
        }

        double scale;
        int? quality;
        if (lossy)
        {
            if (await TryEncodeBytesAsync(frames, 1.0, MinQuality, target, cancellationToken) <= targetBytes)
            {
                // Full size, quality-only: binary search the highest quality that fits.
                var (lo, hi) = (MinQuality, LossyQuality);
                while (hi - lo > 1)
                {
                    var mid = (lo + hi) / 2;
                    if (await TryEncodeBytesAsync(frames, 1.0, mid, target, cancellationToken) <= targetBytes)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                (scale, quality) = (1.0, lo);
            }
            else
            {
                if (await TryEncodeBytesAsync(frames, floor, MinQuality, target, cancellationToken) > targetBytes)
                {
                    throw new ConversionException(
                        $"Even the smallest ({MinDimension}px) {target.DisplayName} output exceeds " +
                        $"{FormatBytes(targetBytes)}; choose a larger target size.");
                }

                scale = await SearchScaleAsync(frames, floor, targetBytes, MinQuality, target, cancellationToken);
                quality = await SearchQualityAsync(frames, scale, targetBytes, target, cancellationToken);
            }
        }
        else
        {
            if (await TryEncodeBytesAsync(frames, floor, null, target, cancellationToken) > targetBytes)
            {
                throw new ConversionException(
                    $"Even the smallest ({MinDimension}px) {target.DisplayName} output exceeds " +
                    $"{FormatBytes(targetBytes)}; JPEG or WebP output reaches much smaller file sizes.");
            }

            scale = await SearchScaleAsync(frames, floor, targetBytes, null, target, cancellationToken);
            scale = Math.Min(scale, ceiling);
            quality = null;
        }

        var (output, outWidth, outHeight) = await EncodeScaledAsync(frames, scale, target, quality, cancellationToken);
        return new ResizeResult(output, target, outWidth, outHeight, output.Length, note);
    }

    private async Task<double> SearchScaleAsync(
        MagickImageCollection frames, double fits, long targetBytes, int? quality,
        ConversionFormat target, CancellationToken cancellationToken)
    {
        // `fits` encodes at or below targetBytes; the scale above it does not.
        var (lo, hi) = (fits, 1.0);
        while (hi - lo > MinScaleSpan)
        {
            var mid = (lo + hi) / 2;
            if (await TryEncodeBytesAsync(frames, mid, quality, target, cancellationToken) <= targetBytes)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private async Task<int> SearchQualityAsync(
        MagickImageCollection frames, double scale, long targetBytes,
        ConversionFormat target, CancellationToken cancellationToken)
    {
        if (await TryEncodeBytesAsync(frames, scale, LossyQuality, target, cancellationToken) <= targetBytes)
        {
            return LossyQuality;
        }

        var (lo, hi) = (MinQuality, LossyQuality);
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (await TryEncodeBytesAsync(frames, scale, mid, target, cancellationToken) <= targetBytes)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private async Task<long> TryEncodeBytesAsync(
        MagickImageCollection frames, double scale, int? quality,
        ConversionFormat target, CancellationToken cancellationToken)
    {
        using var attempt = CloneFrames(frames);
        ApplyScale(attempt, scale);
        using var encoded = await EncodeStrippedAsync(attempt, target, quality, cancellationToken);
        return encoded.Length;
    }

    private static async Task<(Stream Stream, int Width, int Height)> EncodeScaledAsync(
        MagickImageCollection frames, double scale, ConversionFormat target,
        int? quality, CancellationToken cancellationToken)
    {
        using var attempt = CloneFrames(frames);
        ApplyScale(attempt, scale);
        var (width, height) = ((int)attempt[0].Width, (int)attempt[0].Height);
        var encoded = await EncodeStrippedAsync(attempt, target, quality, cancellationToken);
        return (encoded, width, height);
    }

    private static async Task<Stream> EncodeStrippedAsync(
        MagickImageCollection attempt, ConversionFormat target, int? quality, CancellationToken cancellationToken)
    {
        foreach (var frame in attempt)
        {
            frame.Strip();
        }

        return await RasterToolkit.EncodeAsync(attempt, target, cancellationToken, quality);
    }

    private static MagickImageCollection CloneFrames(MagickImageCollection frames)
    {
        var copy = new MagickImageCollection();
        foreach (var frame in frames)
        {
            copy.Add(frame.Clone());
        }

        return copy;
    }

    private static void ApplyScale(MagickImageCollection frames, double scale)
    {
        foreach (var frame in frames)
        {
            var geometry = new MagickGeometry(Px(frame.Width * scale), Px(frame.Height * scale))
            {
                IgnoreAspectRatio = true,
            };
            frame.Resize(geometry);
        }
    }

    private async Task<ResizeResult> FinishAsync(
        MagickImageCollection frames, ConversionFormat target, string? note,
        int? quality, CancellationToken cancellationToken)
    {
        var output = await RasterToolkit.EncodeAsync(frames, target, cancellationToken, quality);
        return new ResizeResult(output, target, (int)frames[0].Width, (int)frames[0].Height, output.Length, note);
    }

    /// <summary>Guards against enlargement past the pixel budget and oversized ICOs.</summary>
    private void CheckOutputLimits(ConversionFormat target, IMagickImage<ushort> frame, long width, long height, int frameCount)
    {
        var pixels = width * height * frameCount;
        if (pixels > _settings.ImageMaxPixels)
        {
            throw new ConversionException(
                $"The resized image ({width}x{height} per frame, {frameCount} frame(s)) exceeds " +
                $"the {_settings.ImageMaxPixels / 1_000_000} megapixel resize limit.");
        }

        if (target.Id == Formats.Ico.Id && (width > MaxIcoSide || height > MaxIcoSide))
        {
            throw new ConversionException(
                $"ICO output is limited to {MaxIcoSide}x{MaxIcoSide} pixels; " +
                $"{width}x{height} does not fit.");
        }
    }

    private void Validate(ImageResizeRequest request)
    {
        if (request.OutputFormat is { } format && !Formats.ResizeTargets.Contains(format))
        {
            throw new ConversionException($"Resizing to {format.DisplayName} is not supported.");
        }

        switch (request.Mode)
        {
            case ResizeMode.Dimensions:
                if (request.Width is null && request.Height is null)
                {
                    throw new ConversionException("Enter a target width and/or height.");
                }

                if (!request.LockAspectRatio && (request.Width is null || request.Height is null))
                {
                    throw new ConversionException("Width and height are both required when the aspect ratio is unlocked.");
                }

                if (request.Width is <= 0 or > MaxSide || request.Height is <= 0 or > MaxSide)
                {
                    throw new ConversionException($"Width and height must be between 1 and {MaxSide} pixels.");
                }

                break;

            case ResizeMode.Percent:
                if (request.Percent is null or <= 0 or > MaxPercent ||
                    !double.IsFinite(request.Percent!.Value))
                {
                    throw new ConversionException($"Enter a percentage greater than 0 and at most {MaxPercent}.");
                }

                break;

            case ResizeMode.FileSize:
                if (request.TargetBytes is null or <= 0 || request.TargetBytes > _settings.MaxUploadBytes)
                {
                    throw new ConversionException(
                        $"Enter a target file size greater than 0 and at most " +
                        $"{_settings.MaxUploadBytes / (1024 * 1024)} MB.");
                }

                break;
        }
    }

    private static ConversionFormat? MapFormat(MagickFormat format) => format switch
    {
        MagickFormat.Png => Formats.Png,
        MagickFormat.Jpeg => Formats.Jpeg,
        MagickFormat.WebP => Formats.Webp,
        MagickFormat.Gif => Formats.Gif,
        MagickFormat.Bmp => Formats.Bmp,
        MagickFormat.Tiff => Formats.Tiff,
        _ => null,
    };

    private static long Ceil(double value) => (long)Math.Ceiling(value);

    private static uint Px(double value) => (uint)Math.Max(1, (long)Math.Ceiling(value));

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{bytes / 1024.0:0.#} KB";
}
