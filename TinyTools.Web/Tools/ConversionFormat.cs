namespace TinyTools.Web.Tools;

/// <summary>
/// One side of a <see cref="ConversionRoute"/>: either a concrete format
/// (e.g. PNG) or a family of formats (e.g. raster images), so a single
/// route+handler pair can cover every member combination.
/// </summary>
public interface IConversionEndpoint
{
    /// <summary>Registry-scoped identity (a format id or a family id).</summary>
    string Id { get; }

    /// <summary>Human-readable label for UI (dropdowns, cards).</summary>
    string DisplayName { get; }

    /// <summary>True when this endpoint accepts <paramref name="format"/>.</summary>
    bool Matches(ConversionFormat format);

    /// <summary>All concrete formats covered by this endpoint.</summary>
    IReadOnlyList<ConversionFormat> Expand();
}

/// <summary>
/// A file format that can participate in conversions (e.g. DOCX, PNG).
/// </summary>
public sealed record ConversionFormat(
    string Id,
    string DisplayName,
    string Extension,
    string ContentType,
    IReadOnlyList<string>? Aliases = null) : IConversionEndpoint
{
    /// <summary>All extensions files of this format may use, primary first.</summary>
    public IReadOnlyList<string> AcceptExtensions =>
        Aliases is null or { Count: 0 } ? [Extension] : [Extension, .. Aliases];

    /// <summary>True when <paramref name="fileName"/> ends with this format's extension (or an alias).</summary>
    public bool MatchesFile(string fileName) =>
        AcceptExtensions.Any(ext => fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public bool Matches(ConversionFormat format) =>
        string.Equals(Id, format.Id, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<ConversionFormat> Expand() => [this];
}

/// <summary>
/// A named group of interchangeable formats (e.g. PNG/JPEG/WEBP raster
/// images). Routes written against a family apply to every member pair,
/// minus degenerate self-conversions.
/// </summary>
public sealed record ConversionFamily(
    string Id,
    string DisplayName,
    IReadOnlyList<ConversionFormat> Members) : IConversionEndpoint
{
    public bool Matches(ConversionFormat format) =>
        Members.Any(m => string.Equals(m.Id, format.Id, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<ConversionFormat> Expand() => Members;
}
