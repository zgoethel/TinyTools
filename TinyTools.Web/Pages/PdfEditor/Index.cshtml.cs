using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.PdfFormEditor;

namespace TinyTools.Web.Pages.PdfEditor;

/// <summary>
/// Thin adapter over <see cref="PdfFormEditorService"/>: the page owns the
/// upload cap and the download naming; all PDF work happens in the service
/// (plain C#, unit-tested). The element list arrives as a JSON string in a
/// hidden form field; pdf.js renders the preview client-side, so the file
/// makes exactly one round trip, on download.
/// </summary>
public class IndexModel : PageModel
{
    private readonly PdfFormEditorService _editor;
    private readonly ConverterSettings _settings;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        PdfFormEditorService editor,
        ConverterSettings settings,
        ILogger<IndexModel> logger)
    {
        _editor = editor;
        _settings = settings;
        _logger = logger;
    }

    public long MaxUploadBytes => _settings.MaxUploadBytes;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(IFormFile? file, string? elements)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = "Choose a PDF to edit first." });
        }

        if (file.Length > _settings.MaxUploadBytes)
        {
            return BadRequest(new
            {
                error = $"The file is larger than the " +
                        $"{_settings.MaxUploadBytes / (1024 * 1024)} MB upload limit.",
            });
        }

        try
        {
            await using var input = file.OpenReadStream();
            var result = await _editor.EditAsync(input, elements, HttpContext.RequestAborted);

            // file.FileName is client-controlled: strip control chars and path
            // separators so the download name can't break the header write.
            var baseName = new string(Path.GetFileNameWithoutExtension(file.FileName)
                .Where(c => !char.IsControl(c) && c is not ('"' or '\\' or '/')).ToArray());
            if (baseName.Length == 0)
            {
                baseName = "document";
            }

            Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileNameStar = $"{baseName}-edited.pdf",
            }.ToString();
            return File(result, "application/pdf");
        }
        catch (ConversionException ex)
        {
            _logger.LogWarning(ex, "PDF form edit of {FileName} failed", file.FileName);
            return BadRequest(new { error = ex.Message });
        }
    }
}
