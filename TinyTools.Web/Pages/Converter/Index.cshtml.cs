using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Net.Http.Headers;
using TinyTools.Web.Tools;

namespace TinyTools.Web.Pages.Converter;

public class IndexModel : PageModel
{
    private readonly ConversionRegistry _registry;
    private readonly ConverterSettings _settings;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(
        ConversionRegistry registry,
        ConverterSettings settings,
        ILogger<IndexModel> logger)
    {
        _registry = registry;
        _settings = settings;
        _logger = logger;
    }

    public ConversionFormat? From { get; private set; }

    public ConversionFormat? To { get; private set; }

    /// <summary>The active conversion (null while the user is still picking a target).</summary>
    public ConversionRoute? Route => From is not null && To is not null
        ? _registry.Find(From.Id, To.Id)
        : null;

    /// <summary>
    /// Heading/tab label for the source side: the family name ("Image",
    /// "Document") when the routed format belongs to one, otherwise the
    /// format's own name, and "a file" on the landing page. Concrete
    /// formats are deliberately not shown — a routed pair is only a
    /// starting point. This is the INITIAL render: when drop detection
    /// replaces the in-memory source, converter.js rewrites the heading
    /// and tab title to the new source's family label (same rule, using
    /// the `families` map in the page's JSON block).
    /// </summary>
    public string SourceLabel => From is null
        ? "a file"
        : _registry.FamilyFor(From)?.DisplayName ?? From.DisplayName;

    public long MaxUploadBytes => _settings.MaxUploadBytes;

    /// <summary>
    /// accept= list for the universal file input every /converter page uses:
    /// every extension any source format accepts.
    /// </summary>
    public string AllSourceExtensions => string.Join(",", _registry.SourceFormats
        .SelectMany(f => f.AcceptExtensions)
        .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>Page snapshot (target dropdown + client detection data), set whenever the page renders.</summary>
    public ConverterControls? Controls { get; private set; }

    public IActionResult OnGet(string? from, string? to)
    {
        // /converter with nothing chosen: universal landing page. The browser
        // detects the source format from a dropped file's name (the registry's
        // extension index ships in the page data) and builds the conversion
        // form client-side; no redirect to a default pair anymore.
        if (string.IsNullOrEmpty(from))
        {
            Controls = BuildControls();
            return Page();
        }

        // Unknown "from", or one with no conversions at all: start over.
        var source = _registry.SourceFormats.FirstOrDefault(f =>
            f.Id.Equals(from, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            return Redirect("/converter");
        }

        if (string.IsNullOrEmpty(to))
        {
            From = source; // "to" deliberately left clear
            Controls = BuildControls();
            return Page();
        }

        // Incompatible (or identical) pair: drop the target instead of erroring.
        if (!_registry.CanConvert(source.Id, to))
        {
            return Redirect($"/converter/{source.Id}");
        }

        From = source;
        To = _registry.ResolveFormat(to)!;
        Controls = BuildControls();
        return Page();
    }

    /// <summary>Snapshot for the page: target dropdown + client data.</summary>
    private ConverterControls BuildControls() => new(
        From is null ? [] : _registry.TargetsFor(From.Id),
        From?.Id,
        To?.Id,
        _registry.CompatibilityMap,
        _registry.AllFormats.ToDictionary(f => f.Id, f => f.DisplayName, StringComparer.OrdinalIgnoreCase),
        _registry.ExtensionIndex,
        // Family labels for the heading, keyed by format id; standalone
        // formats (SVG, PDF, ICO) are absent and the script falls back to
        // their own display name — the same rule as SourceLabel.
        _registry.AllFormats
            .Select(f => (Format: f, Family: _registry.FamilyFor(f)))
            .Where(x => x.Family is not null)
            .ToDictionary(x => x.Format.Id, x => x.Family!.DisplayName, StringComparer.OrdinalIgnoreCase),
        _settings.MaxUploadBytes);

    public async Task<IActionResult> OnPostAsync(string? from, string? to, IFormFile? file)
    {
        var fromFormat = _registry.ResolveFormat(from ?? string.Empty);
        var toFormat = _registry.ResolveFormat(to ?? string.Empty);
        var route = _registry.Find(from ?? string.Empty, to ?? string.Empty);
        if (route is null || fromFormat is null || toFormat is null)
        {
            return BadRequest(new { error = "That conversion is not supported." });
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = "Choose a file to convert first." });
        }

        if (file.Length > _settings.MaxUploadBytes)
        {
            return BadRequest(new
            {
                error = $"The file is larger than the " +
                        $"{_settings.MaxUploadBytes / (1024 * 1024)} MB upload limit."
            });
        }

        if (!fromFormat.MatchesFile(file.FileName))
        {
            return BadRequest(new { error = $"Upload a {fromFormat.Extension} file for this conversion." });
        }

        try
        {
            await using var input = file.OpenReadStream();
            var output = await route.Converter.ConvertAsync(
                input,
                new ConversionContext(fromFormat, toFormat),
                HttpContext.RequestAborted);

            var downloadName = Path.GetFileNameWithoutExtension(file.FileName) + toFormat.Extension;
            Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileNameStar = downloadName,
            }.ToString();
            return File(output, toFormat.ContentType);
        }
        catch (ConversionException ex)
        {
            _logger.LogWarning(ex, "Conversion {From}->{To} failed", from, to);
            return BadRequest(new { error = ex.Message });
        }
    }
}
