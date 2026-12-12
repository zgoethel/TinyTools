using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TinyTools.Web.Tools;

namespace TinyTools.Web.Pages;

/// <summary>Home page summary card for one registered conversion route.</summary>
public sealed record ConversionCard(string Title, string Description, string Url);

public class IndexModel : PageModel
{
    private readonly ConversionRegistry _registry;

    public IndexModel(ConversionRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>
    /// One card per route. Family routes stay a single card (rather than a
    /// card per member pair) and link to a representative first pair.
    /// </summary>
    public IReadOnlyList<ConversionCard> ConversionCards => _registry.Routes.Select(route =>
    {
        var (from, to) = route.RepresentativePair();

        // Every card description reads "A → B" in file extensions —
        // lowercase, leading dot — whether the endpoint is a concrete format
        // or a family listing its members (".docx/.doc/.odt/.rtf/.txt →
        // .pdf"). Identical labels on both sides collapse to one.
        var description = Join(Describe(route.From), Describe(route.To));

        return new ConversionCard(
            Join(route.From.DisplayName, route.To.DisplayName),
            description,
            $"/converter/{from.Id}/{to.Id}");
    }).ToList();

    /// <summary>
    /// Tools that are not format-to-format conversions and therefore not
    /// registry routes (currently just /resize); they get their own home cards.
    /// </summary>
    public IReadOnlyList<ConversionCard> ToolCards =>
    [
        new ConversionCard(
            "Resize images",
            "Scale an image by resolution, percentage, or target file size.",
            "/resize"),
        new ConversionCard(
            "PDF form editor",
            "Add fillable form fields, sticky notes and page text to a PDF.",
            "/pdf-editor"),
    ];

    public void OnGet()
    {
    }

    /// <summary>
    /// The endpoint's file extensions: the single one for a concrete format,
    /// all members' joined with "/" for a family. Extensions are lowercase
    /// and dot-prefixed by convention (see <see cref="Formats"/>).
    /// </summary>
    private static string Describe(IConversionEndpoint endpoint) =>
        endpoint is ConversionFamily family
            ? string.Join("/", family.Members.Select(m => m.Extension))
            : endpoint.Expand().Single().Extension;

    /// <summary>"A → B", collapsing to one label when both sides read the same.</summary>
    private static string Join(string from, string to) =>
        from == to ? from : $"{from} \u2192 {to}";
}
