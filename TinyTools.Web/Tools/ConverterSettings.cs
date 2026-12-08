namespace TinyTools.Web.Tools;

/// <summary>
/// Settings for the converter suite, bound from the "Converter" section of
/// appsettings.json.
/// </summary>
public sealed class ConverterSettings
{
    public const string SectionName = "Converter";

    /// <summary>Maximum upload size for converter pages (defaults to 1 GB).</summary>
    public long MaxUploadBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>
    /// Path to the LibreOffice executable used by the DOCX->PDF handler.
    /// When empty, well-known locations (and PATH) are probed automatically.
    /// </summary>
    public string? LibreOfficePath { get; set; }

    /// <summary>How long a single LibreOffice conversion may run.</summary>
    public int LibreOfficeTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Path to the potrace executable used by the raster->SVG handler.
    /// When empty, well-known locations (and PATH) are probed automatically.
    /// </summary>
    public string? PotracePath { get; set; }

    /// <summary>How long a single potrace run may take.</summary>
    public int PotraceTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Decompression-bomb guard for the image converters: the maximum total
    /// pixel count (width x height, counting every frame of an animated
    /// image) an upload may expand to before it is rejected (default 50 MP).
    /// </summary>
    public long ImageMaxPixels { get; set; } = 50_000_000;

    /// <summary>
    /// Resource guard for the PDF return routes: the maximum page count a
    /// PDF upload may have before it is rejected. Paragraph reconstruction
    /// is quadratic in words per page and the whole PDF is parsed in
    /// memory (default 1000 pages).
    /// </summary>
    public int PdfMaxPages { get; set; } = 1000;
}
