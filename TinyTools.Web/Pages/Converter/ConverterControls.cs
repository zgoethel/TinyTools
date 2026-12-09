using TinyTools.Web.Tools;

namespace TinyTools.Web.Pages.Converter;

/// <summary>Data for the shared /converter header (the two dropdowns + swap).</summary>
public sealed record ConverterControls(
    IReadOnlyList<ConversionFormat> Sources,
    IReadOnlyList<ConversionFormat> Targets,
    string? From,
    string? To,
    bool CanSwap,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Compat,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> Extensions,
    long MaxUploadBytes);
