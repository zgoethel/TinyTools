using ImageMagick;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Palette plan for the color raster -> SVG path: composites onto white,
/// quantizes to at most <see cref="MaxColors"/> flat colors (no dithering),
/// and emits one binary PBM (P4) mask per color for potrace to trace,
/// ordered bottom-up by how common each color is. Near-white colors are the
/// background: they get no layer, so the SVG background stays transparent
/// like the monochrome pass'. The plan is null — meaning "run the classic
/// single monochrome pass instead" — when nothing survives or when every
/// survivor is achromatic (black-on-white line art, anti-aliased or not:
/// grays would only add halo-ring layers the monochrome pass never drew).
/// </summary>
public static class RasterColorLayers
{
    // Ceiling on color layers: every layer is another potrace run serialized
    // behind the converter gate, and finer palettes vectorize into mush.
    public const int MaxColors = 12;

    // Channel values at or above this count as background white.
    private const byte WhiteThreshold = 250;

    // A palette whose surviving colors are all within this channel spread of
    // gray is achromatic line art: the monochrome pass traces it identically,
    // and anti-aliased edges would otherwise add halo-ring color layers.
    private const int AchromaticSpread = 16;

    // Cancellation granularity for the pixel passes (every 1 Mi pixels).
    private const int PassMask = 0xFFFFF;

    public sealed record Layer(byte Red, byte Green, byte Blue, byte[] Pbm);

    public sealed record Plan(int Width, int Height, IReadOnlyList<Layer> Layers);

    public static Plan? Build(IMagickImage<ushort> image, CancellationToken cancellationToken = default)
    {
        using var work = image.Clone();
        work.ColorAlpha(MagickColors.White);
        work.Quantize(new QuantizeSettings
        {
            Colors = MaxColors,
            DitherMethod = DitherMethod.No,
        });

        var width = (int)work.Width;
        var height = (int)work.Height;
        // Verified on v15.1.1: after an undithered quantize this hands back
        // exactly three bytes per pixel with the exact palette values. Do NOT
        // switch to a raw sample export: those scale by the content's bit
        // depth (see RasterToolkit.ToPbm).
        byte[]? rgb = work.GetPixels().ToByteArray(PixelMapping.RGB)
            ?? throw new ConversionException("The image could not be analyzed for colors.");

        var pixels = width * height;
        var counts = new Dictionary<int, int>();
        for (var p = 0; p < pixels; p++)
        {
            var key = (rgb[p * 3] << 16) | (rgb[p * 3 + 1] << 8) | rgb[p * 3 + 2];
            counts[key] = counts.GetValueOrDefault(key) + 1;
            if ((p & PassMask) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        var palette = counts
            .Where(kv => !IsWhite((byte)(kv.Key >> 16), (byte)(kv.Key >> 8), (byte)kv.Key))
            .OrderByDescending(kv => kv.Value)
            .ToList();
        // No colors, or only grays: line art (possibly anti-aliased) whose
        // color layers would be halo rings the monochrome pass never drew.
        if (palette.Count == 0 || palette.All(kv => IsAchromatic(kv.Key)))
        {
            return null;
        }

        var stride = (width + 7) / 8;
        var buffers = new byte[palette.Count][];
        var index = new Dictionary<int, int>(palette.Count);
        for (var i = 0; i < palette.Count; i++)
        {
            buffers[i] = new byte[stride * height];
            index[palette[i].Key] = i;
        }

        var p2 = 0;
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowBase = y * stride;
            for (var x = 0; x < width; x++, p2++)
            {
                var key = (rgb[p2 * 3] << 16) | (rgb[p2 * 3 + 1] << 8) | rgb[p2 * 3 + 2];
                // Background colors have no layer; their bits stay clear
                // (transparent, like the monochrome pass' white).
                if (index.TryGetValue(key, out var layer))
                {
                    buffers[layer][rowBase + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }
        // Release the full RGB copy before the serialized potrace runs.
        rgb = null;

        var layers = new List<Layer>(palette.Count);
        for (var i = 0; i < palette.Count; i++)
        {
            var key = palette[i].Key;
            var header = System.Text.Encoding.UTF8.GetBytes($"P4\n{width} {height}\n");
            var pbm = new byte[header.Length + buffers[i].Length];
            header.CopyTo(pbm, 0);
            buffers[i].CopyTo(pbm, header.Length);
            layers.Add(new Layer((byte)(key >> 16), (byte)(key >> 8), (byte)key, pbm));
        }
        return new Plan(width, height, layers);
    }

    private static bool IsWhite(byte r, byte g, byte b) =>
        r >= WhiteThreshold && g >= WhiteThreshold && b >= WhiteThreshold;

    // Max minus min channel of a packed RGB key.
    private static bool IsAchromatic(int key)
    {
        var r = key >> 16;
        var g = (key >> 8) & 0xFF;
        var b = key & 0xFF;
        return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= AchromaticSpread;
    }
}
