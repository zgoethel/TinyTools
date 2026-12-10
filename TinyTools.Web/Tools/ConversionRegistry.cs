namespace TinyTools.Web.Tools;

/// <summary>
/// One registered from/to conversion (concrete formats or whole families)
/// with the handler that powers it.
/// </summary>
public sealed record ConversionRoute(
    IConversionEndpoint From,
    IConversionEndpoint To,
    IConverter Converter)
{
    /// <summary>
    /// Soft-disable switch: a disabled route stays registered — its converter
    /// and registration remain in the code — but is hidden from every UI
    /// surface (dropdowns, home tiles) and rejected by lookups and POSTs,
    /// exactly as if it were never registered. Flip this back to re-offer a
    /// conversion without touching anything else.
    /// </summary>
    public bool Disabled { get; init; }

    /// <summary>
    /// A concrete (from, to) pair with distinct formats that stands in for
    /// this route in links (family routes have no format ids of their own).
    /// </summary>
    public (ConversionFormat From, ConversionFormat To) RepresentativePair()
    {
        var from = From.Expand().First();
        var to = To.Expand()
                     .FirstOrDefault(t => !string.Equals(t.Id, from.Id, StringComparison.OrdinalIgnoreCase))
                 ?? To.Expand().First();
        return (from, to);
    }
}

/// <summary>
/// Centralized mapping of which formats can be converted to which, together
/// with the handler for each pair. Routes may cover entire format families
/// (e.g. raster image transcoding), which keeps N interchangeable formats to
/// a handful of routes. The UI (source detection, target dropdown, home
/// cards) and the backend (conversion requests) both read from this
/// registry, so a new tool only needs to register a route here.
/// </summary>
public sealed class ConversionRegistry
{
    private readonly List<ConversionRoute> _routes;
    private readonly List<ConversionRoute> _active;

    public ConversionRegistry(IEnumerable<ConversionRoute> routes)
    {
        _routes = routes.ToList();
        foreach (var route in _routes)
        {
            if (_routes.Count(r =>
                    string.Equals(r.From.Id, route.From.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.To.Id, route.To.Id, StringComparison.OrdinalIgnoreCase)) > 1)
            {
                throw new ArgumentException($"Duplicate route {route.From.Id} -> {route.To.Id}.");
            }

            // A route is degenerate when its expansion contains no (from, to)
            // pair with distinct formats (e.g. "docx -> docx").
            bool hasUsablePair = route.From.Expand().Any(from =>
                route.To.Expand().Any(to =>
                    !string.Equals(from.Id, to.Id, StringComparison.OrdinalIgnoreCase)));
            if (!hasUsablePair)
            {
                throw new ArgumentException($"'{route.From.Id}' cannot convert to itself.");
            }
        }

        // Validation above runs against every registered route, disabled ones
        // included: flipping Disabled back on must never expose a duplicate or
        // degenerate pair.
        _active = _routes.Where(r => !r.Disabled).ToList();
    }

    /// <summary>
    /// Routes currently offered: everything registered except soft-disabled
    /// ones. The UI (dropdowns, home tiles) and request handling all read
    /// from here.
    /// </summary>
    public IReadOnlyList<ConversionRoute> Routes => _active;

    /// <summary>Every concrete format covered by an offered route, ordered by display name.</summary>
    public IReadOnlyList<ConversionFormat> AllFormats => _active
        .SelectMany(r => r.From.Expand().Concat(r.To.Expand()))
        .DistinctBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// Formats that can act as a conversion source: only formats that
    /// actually have at least one conversion target. Drives the accepted
    /// upload extensions, the detection index and the compat map.
    /// </summary>
    public IReadOnlyList<ConversionFormat> SourceFormats => AllFormats
        .Where(f => _active.Any(r => r.From.Matches(f)))
        .ToList();

    /// <summary>
    /// Formats a given source can be converted to (for the "Convert to"
    /// dropdown). Family targets expand to their members; degenerate
    /// self-conversions (e.g. PNG -> PNG) are dropped.
    /// </summary>
    public IReadOnlyList<ConversionFormat> TargetsFor(string fromId)
    {
        var from = ResolveFormat(fromId);
        if (from is null)
        {
            return [];
        }

        return _active
            .Where(r => r.From.Matches(from))
            .SelectMany(r => r.To.Expand())
            .Where(to => !string.Equals(to.Id, from.Id, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool CanConvert(string fromId, string toId) => Find(fromId, toId) is not null;

    /// <summary>
    /// The family a format belongs to (the first offered route whose
    /// from-side endpoint covers it), or null for formats that stand alone
    /// (SVG, PDF, ICO). Drives the /converter heading, which names the
    /// family rather than a concrete format the visitor has not picked yet.
    /// </summary>
    public ConversionFamily? FamilyFor(ConversionFormat format) =>
        _active
            .Select(r => r.From)
            .OfType<ConversionFamily>()
            .FirstOrDefault(family => family.Matches(format));

    public ConversionRoute? Find(string fromId, string toId)
    {
        var from = ResolveFormat(fromId);
        var to = ResolveFormat(toId);
        if (from is null || to is null ||
            string.Equals(from.Id, to.Id, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _active.FirstOrDefault(r => r.From.Matches(from) && r.To.Matches(to));
    }

    /// <summary>Look up a concrete format by id (case-insensitive), or null.</summary>
    public ConversionFormat? ResolveFormat(string formatId) =>
        AllFormats.FirstOrDefault(f => string.Equals(f.Id, formatId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Extension (with leading dot) → source format id, for detecting the
    /// "from" format client-side from a dropped file's name. Only source
    /// formats appear (a target-only format cannot be detected); keys are
    /// stored lowercase because the JS copy of this map is a plain object
    /// with case-sensitive lookup. On a (currently nonexistent) collision the
    /// first source in display-name order wins.
    /// </summary>
    public IReadOnlyDictionary<string, string> ExtensionIndex
    {
        get
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var format in SourceFormats)
            {
                foreach (var ext in format.AcceptExtensions)
                {
                    map.TryAdd(ext.ToLowerInvariant(), format.Id);
                }
            }
            return map;
        }
    }

    /// <summary>
    /// Compatibility map for client-side filtering of the dropdowns:
    /// source id -> list of concrete target ids (families expanded).
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CompatibilityMap => SourceFormats
        .ToDictionary(
            f => f.Id,
            f => (IReadOnlyList<string>)TargetsFor(f.Id).Select(t => t.Id).OrderBy(x => x).ToList());
}
