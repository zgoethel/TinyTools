using System.Text;
using ImageMagick;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Raster -> SVG. Best-effort vectorization with potrace: the image is
/// decoded with Magick.NET, quantized to flat color layers
/// (<see cref="RasterColorLayers"/>) and each layer's mask is traced by its
/// own potrace run, the filled paths being stacked bottom-up into one color
/// SVG. Black-on-white artwork (and white-only images) skip the palette and
/// keep the classic single monochrome trace. Photos become posterized blobs:
/// color detail survives only as up to RasterColorLayers.MaxColors flat
/// layers; gradients and photographic detail are lost.
/// </summary>
public sealed class RasterToSvgConverter : IConverter
{
    // Ceiling on the layered output across ALL layers: photographic uploads
    // explode into absurd path counts (PotraceRunner caps each single run).
    private const int MaxLayeredSvgChars = 48 * 1024 * 1024;

    // The decode is gated like the transcoder's; the potrace subprocess runs
    // are cheap individually but serialized along with everything else.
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
            var image = flattened ?? frames[0];

            var plan = RasterColorLayers.Build(image, cancellationToken);
            if (plan is null)
            {
                var svg = await _potrace.TraceAsync(RasterToolkit.ToPbm(image), cancellationToken);
                return new MemoryStream(svg);
            }

            return await TraceLayersAsync(plan, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<Stream> TraceLayersAsync(RasterColorLayers.Plan plan, CancellationToken cancellationToken)
    {
        // The layer loop shares one overall wall-clock budget: runs are
        // serialized, so the per-process timeout alone would allow
        // MaxColors x a single run of gate-holding time. The budget is the
        // tighter bound in practice (each layer's mask is a strict subset of
        // the image, so its run should be far quicker than the 3x allows).
        // The linked token reaching PotraceRunner means the runner can no
        // longer tell budget from client cancellation; this caller classifies
        // via the ORIGINAL token below and the runner rethrows accordingly.
        var budget = TimeSpan.FromSeconds(Math.Max(1, _settings.PotraceTimeoutSeconds) * 3);
        using var budgetSource = new CancellationTokenSource(budget);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budgetSource.Token);

        var body = new StringBuilder();
        try
        {
            foreach (var layer in plan.Layers)
            {
                var fill = $"#{layer.Red:x2}{layer.Green:x2}{layer.Blue:x2}";
                var traced = Encoding.UTF8.GetString(
                    await _potrace.TraceAsync(layer.Pbm, linked.Token, fill));
                body.Append(ExtractSvgBody(traced));
                if (body.Length > MaxLayeredSvgChars)
                {
                    throw new ConversionException(
                        "The image is too complex to vectorize in color: the traced layers exceed " +
                        $"{MaxLayeredSvgChars / (1024 * 1024)} MB of path data. Use simpler artwork.");
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConversionException(
                $"Color vectorization exceeded its {budget.TotalSeconds:0}s budget while tracing " +
                $"{plan.Layers.Count} color layers. Use simpler artwork or a smaller image.");
        }

        var svg = new StringBuilder(body.Length + 256);
        svg.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n")
           .Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" version=\"1.0\" " +
                   $"width=\"{plan.Width}\" height=\"{plan.Height}\" " +
                   $"viewBox=\"0 0 {plan.Width} {plan.Height}\">\n")
           .Append(body)
           .Append("\n</svg>\n");
        return new MemoryStream(Encoding.UTF8.GetBytes(svg.ToString()));
    }

    // potrace writes a whole XML document per run; keep only what is inside
    // the <svg> element so the layers stack into one document. Strip the
    // per-run <metadata> notice FIRST (its content must never skew the tag
    // scan) and keep the per-layer <g transform> AND its fill (-C): the
    // transform is potrace's 10x flipped coordinate space and carries the
    // layer color.
    internal static string ExtractSvgBody(string svg)
    {
        for (var metadata = svg.IndexOf("<metadata", StringComparison.Ordinal);
             metadata >= 0;
             metadata = svg.IndexOf("<metadata", StringComparison.Ordinal))
        {
            var metadataEnd = svg.IndexOf("</metadata>", metadata, StringComparison.Ordinal);
            if (metadataEnd < 0)
            {
                break;
            }
            svg = string.Concat(svg.AsSpan(0, metadata), svg.AsSpan(metadataEnd + "</metadata>".Length));
        }

        var open = svg.IndexOf("<svg", StringComparison.Ordinal);
        var openEnd = open < 0 ? -1 : svg.IndexOf('>', open);
        var close = openEnd < 0 ? -1 : svg.LastIndexOf("</svg>", StringComparison.Ordinal);
        if (openEnd < 0 || close < openEnd)
        {
            throw new ConversionException("potrace produced unexpected SVG output.");
        }
        return svg[(openEnd + 1)..close].Trim();
    }
}
