using TinyTools.Web.Tools;

namespace TinyTools.Web.Pages.Converter;

/// <summary>
/// Snapshot for the /converter page: the "Convert to" dropdown options plus
/// the client-side detection data (compat map, display names, accepted
/// extensions, family labels) that converter.js needs. The source format is
/// deliberately not part of the rendered UI — it lives only in the page
/// script's memory, seeded with <see cref="From"/> (the routed URL pre-fill,
/// if any) and then replaced by drop detection.
/// </summary>
public sealed record ConverterControls(
    IReadOnlyList<ConversionFormat> Targets,
    string? From,
    string? To,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Compat,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> Extensions,
    IReadOnlyDictionary<string, string> Families,
    long MaxUploadBytes);
