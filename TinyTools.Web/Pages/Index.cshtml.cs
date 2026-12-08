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
        var from = route.From.Expand().First();
        var to = route.To.Expand()
                     .FirstOrDefault(t => !string.Equals(t.Id, from.Id, StringComparison.OrdinalIgnoreCase))
                 ?? route.To.Expand().First();

        var isGrouped = route.From is ConversionFamily || route.To is ConversionFamily;
        var description = isGrouped
            ? $"{Describe(route.From)} \u2192 {Describe(route.To)}"
            : $"Convert a {from.Extension} file to {to.Extension}.";

        return new ConversionCard(
            $"{route.From.DisplayName} \u2192 {route.To.DisplayName}",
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
    ];


    public void OnGet()
    {
    }

    private static string Describe(IConversionEndpoint endpoint) =>
        endpoint is ConversionFamily family
            ? string.Join("/", family.Members.Select(m => m.DisplayName))
            : endpoint.DisplayName;
}
