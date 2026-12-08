namespace TinyTools.Web.Tools;

/// <summary>The formats known to the converter suite.</summary>
public static class Formats
{
    public static readonly ConversionFormat Docx = new(
        "docx", "Word (DOCX)", ".docx",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document");

    public static readonly ConversionFormat Pdf = new(
        "pdf", "PDF", ".pdf", "application/pdf");

    public static readonly ConversionFormat Png = new(
        "png", "PNG", ".png", "image/png");

    public static readonly ConversionFormat Jpeg = new(
        "jpg", "JPEG", ".jpg", "image/jpeg", [".jpeg", ".jpe"]);

    public static readonly ConversionFormat Webp = new(
        "webp", "WebP", ".webp", "image/webp");

    public static readonly ConversionFormat Gif = new(
        "gif", "GIF", ".gif", "image/gif");

    public static readonly ConversionFormat Bmp = new(
        "bmp", "BMP", ".bmp", "image/bmp");

    public static readonly ConversionFormat Tiff = new(
        "tiff", "TIFF", ".tiff", "image/tiff", [".tif"]);

    public static readonly ConversionFormat Svg = new(
        "svg", "SVG", ".svg", "image/svg+xml");

    public static readonly ConversionFormat Ico = new(
        "ico", "ICO", ".ico", "image/vnd.microsoft.icon");

    /// <summary>
    /// Pixel-based image formats that transcode interchangeably through a
    /// single handler. SVG deliberately stays outside this family: it is a
    /// vector format with its own one-way routes.
    /// </summary>
    public static readonly ConversionFamily RasterImages = new(
        "raster", "Image", [Png, Jpeg, Webp, Gif, Bmp, Tiff]);

    /// <summary>
    /// Formats the /resize tool can write. Uploads are accepted as any raster
    /// format ImageMagick identifies; this is the curated write-side matrix.
    /// </summary>
    public static readonly IReadOnlyList<ConversionFormat> ResizeTargets = [Png, Jpeg, Webp, Gif, Bmp, Tiff, Ico];
}
