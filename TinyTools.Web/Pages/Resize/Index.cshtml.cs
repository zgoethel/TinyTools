using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Web.Pages.Resize;

public class IndexModel : PageModel
{
    private readonly ImageResizeService _resize;
    private readonly ConverterSettings _settings;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        ImageResizeService resize,
        ConverterSettings settings,
        ILogger<IndexModel> logger)
    {
        _resize = resize;
        _settings = settings;
        _logger = logger;
    }

    public long MaxUploadBytes => _settings.MaxUploadBytes;

    /// <summary>The formats the tool can write ("Same as source" is implicit).</summary>
    public IReadOnlyList<ConversionFormat> OutputFormats => Formats.ResizeTargets;

    // ICO is write-only: ImageMagick cannot identify an ICO blob on upload,
    // so the picker advertises the common readable raster set instead.
    public string AcceptExtensions =>
        string.Join(',', Formats.RasterImages.Members.SelectMany(f => f.AcceptExtensions));

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(
        IFormFile? file,
        string? mode,
        string? width,
        string? height,
        bool lockAspect,
        string? percent,
        string? targetSize,
        string? targetUnit,
        string? format)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = "Choose a file to resize first." });
        }

        if (file.Length > _settings.MaxUploadBytes)
        {
            return BadRequest(new
            {
                error = $"The file is larger than the " +
                        $"{_settings.MaxUploadBytes / (1024 * 1024)} MB upload limit.",
            });
        }

        if (!TryBuildRequest(mode, width, height, lockAspect, percent, targetSize, targetUnit, format,
                out var request, out var error))
        {
            return BadRequest(new { error });
        }

        try
        {
            await using var input = file.OpenReadStream();
            var result = await _resize.ResizeAsync(input, request!, HttpContext.RequestAborted);

            // file.FileName is client-controlled: strip control chars and path
            // separators so the download name can't break the header write.
            var baseName = new string(Path.GetFileNameWithoutExtension(file.FileName)
                .Where(c => !char.IsControl(c) && c is not ('"' or '\\' or '/')).ToArray());
            if (baseName.Length == 0)
            {
                baseName = "image";
            }

            var downloadName = $"{baseName}-" +
                               $"{result.Width}x{result.Height}{result.Format.Extension}";
            Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileNameStar = downloadName,
            }.ToString();
            if (!string.IsNullOrEmpty(result.Note))
            {
                Response.Headers["X-Resize-Note"] = result.Note;
            }
            return File(result.Stream, result.Format.ContentType);
        }
        catch (ConversionException ex)
        {
            _logger.LogWarning(ex, "Resize ({Mode}) of {FileName} failed", mode, file.FileName);
            return BadRequest(new { error = ex.Message });
        }
    }

    // Mode-specific fields arrive as strings: parse them with a single error
    // channel (BadRequest JSON) instead of mixing in ModelState HTML, and let
    // the service validate what the numbers mean.
    private bool TryBuildRequest(
        string? mode, string? width, string? height, bool lockAspect, string? percent,
        string? targetSize, string? targetUnit, string? format,
        out ImageResizeRequest? request, out string? error)
    {
        request = null;
        error = null;

        ConversionFormat? outputFormat = null;
        if (!string.IsNullOrWhiteSpace(format) &&
            !format.Equals("same", StringComparison.OrdinalIgnoreCase))
        {
            outputFormat = Formats.ResizeTargets
                .FirstOrDefault(f => f.Id.Equals(format, StringComparison.OrdinalIgnoreCase));
            if (outputFormat is null)
            {
                error = "That output format is not supported.";
                return false;
            }
        }

        switch (mode?.ToLowerInvariant())
        {
            case "dimensions":
                if (!TryParseInt(width, "width", out var widthValue, ref error) ||
                    !TryParseInt(height, "height", out var heightValue, ref error))
                {
                    return false;
                }

                request = new ImageResizeRequest(
                    ResizeMode.Dimensions, widthValue, heightValue, lockAspect, OutputFormat: outputFormat);
                return true;

            case "percent":
                if (!TryParseDouble(percent, "percentage", out var percentValue, ref error))
                {
                    return false;
                }

                request = new ImageResizeRequest(
                    ResizeMode.Percent, Percent: percentValue, OutputFormat: outputFormat);
                return true;

            case "filesize":
                if (!TryParseDouble(targetSize, "target size", out var sizeValue, ref error))
                {
                    return false;
                }

                var unit = targetUnit?.ToLowerInvariant();
                if (unit is not ("kb" or "mb"))
                {
                    error = "Choose KB or MB as the target unit.";
                    return false;
                }

                var bytes = (long)Math.Round(sizeValue!.Value * (unit == "mb" ? 1024 * 1024 : 1024));
                request = new ImageResizeRequest(
                    ResizeMode.FileSize, TargetBytes: bytes, OutputFormat: outputFormat);
                return true;

            default:
                error = "Choose a resize mode: width and height, percentage, or target file size.";
                return false;
        }
    }

    private static bool TryParseInt(string? value, string field, out int? parsed, ref string? error)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
        {
            error = $"Enter a whole number for {field}.";
            return false;
        }

        parsed = result;
        return true;
    }

    private static bool TryParseDouble(string? value, string field, out double? parsed, ref string? error)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(value) ||
            !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ||
            !double.IsFinite(result))
        {
            error = $"Enter a number for {field}.";
            return false;
        }

        parsed = result;
        return true;
    }
}
