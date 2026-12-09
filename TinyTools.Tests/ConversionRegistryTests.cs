using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class ConversionRegistryTests
{
    private static ConversionRoute Route(ConversionFormat from, ConversionFormat to) =>
        new(from, to, new PdfToDocxConverter(new ConverterSettings()));

    private static ConversionFormat Format(string id) => new(id, id.ToUpperInvariant(), "." + id, "application/octet-stream");

    [Fact]
    public void TargetsForReturnsOnlyRegisteredTargets()
    {
        var registry = new ConversionRegistry([Route(Formats.Docx, Formats.Pdf)]);

        Assert.Equal([Formats.Pdf.Id], registry.TargetsFor(Formats.Docx.Id).Select(f => f.Id));
        Assert.Empty(registry.TargetsFor(Formats.Pdf.Id));
    }

    [Fact]
    public void SourceFormatsExcludesFormatsWithNoTargets()
    {
        // Formats.Pdf only appears as a target here, so it is not a valid "from".
        var registry = new ConversionRegistry([Route(Formats.Docx, Formats.Pdf)]);

        Assert.Equal([Formats.Docx.Id], registry.SourceFormats.Select(f => f.Id));
    }

    [Fact]
    public void CanSwapReflectsReverseRoute()
    {
        var registry = new ConversionRegistry([
            Route(Formats.Docx, Formats.Pdf),
            Route(Formats.Pdf, Formats.Docx),
        ]);

        Assert.True(registry.CanConvert(Formats.Docx.Id, Formats.Pdf.Id));
        Assert.True(registry.CanSwap(Formats.Docx.Id, Formats.Pdf.Id));
        Assert.False(new ConversionRegistry([Route(Formats.Docx, Formats.Pdf)])
            .CanSwap(Formats.Docx.Id, Formats.Pdf.Id));
    }

    [Fact]
    public void LookupsAreCaseInsensitiveAndUnknownIdsMiss()
    {
        var registry = new ConversionRegistry([Route(Formats.Docx, Formats.Pdf)]);

        Assert.NotNull(registry.Find("DOCX", "Pdf"));
        Assert.False(registry.CanConvert("docx", "zip"));
    }

    [Fact]
    public void ExtensionIndexCoversSourceFormatsIncludingAliases()
    {
        var registry = new ConversionRegistry([
            Route(Formats.Docx, Formats.Pdf),
            Route(Formats.Jpeg, Formats.Png),
        ]);

        var index = registry.ExtensionIndex;
        // Keys are stored lowercase: the JS copy is a case-sensitive object.
        Assert.All(index.Keys, k => Assert.Equal(k, k.ToLowerInvariant()));
        Assert.Equal(Formats.Docx.Id, index[".docx"]);
        Assert.Equal(Formats.Jpeg.Id, index[".jpeg"]); // alias
        Assert.Equal(Formats.Jpeg.Id, index[".jpe"]);  // alias
        Assert.Equal(Formats.Jpeg.Id, index[".JPEG"]); // case-insensitive lookup
        Assert.False(index.ContainsKey(".pdf"));       // target-only format is not a source
    }

    [Fact]
    public void DuplicateAndSelfRoutesAreRejected()
    {
        // Distinct instances with the same ids must be caught too, not just
        // reference-equal ones.
        Assert.Throws<ArgumentException>(() => new ConversionRegistry([
            Route(Formats.Docx, Formats.Pdf),
            Route(Format("docx"), Format("pdf")),
        ]));

        Assert.Throws<ArgumentException>(() => new ConversionRegistry([
            Route(Format("zip"), Format("zip")),
        ]));
    }

    [Fact]
    public void CompatibilityMapGroupsTargetsBySource()
    {
        var registry = new ConversionRegistry([
            Route(Formats.Docx, Formats.Pdf),
            Route(Formats.Pdf, Formats.Docx),
        ]);

        var map = registry.CompatibilityMap;
        Assert.Equal([Formats.Pdf.Id], map[Formats.Docx.Id]);
        Assert.Equal([Formats.Docx.Id], map[Formats.Pdf.Id]);
    }

    private static ConversionRegistry ImageRegistry() => new([
        new ConversionRoute(Formats.RasterImages, Formats.RasterImages, new PdfToDocxConverter(new ConverterSettings())),
        new ConversionRoute(Formats.Svg, Formats.RasterImages, new PdfToDocxConverter(new ConverterSettings())),
        new ConversionRoute(Formats.RasterImages, Formats.Svg, new PdfToDocxConverter(new ConverterSettings())),
    ]);

    [Fact]
    public void FamilyRoutesExpandToEveryMemberPairMinusSelf()
    {
        var registry = ImageRegistry();

        var targets = registry.TargetsFor(Formats.Png.Id).Select(f => f.Id);
        Assert.DoesNotContain(Formats.Png.Id, targets); // degenerate PNG -> PNG dropped
        Assert.Contains(Formats.Jpeg.Id, targets);
        Assert.Contains(Formats.Tiff.Id, targets);
        Assert.Contains(Formats.Svg.Id, targets); // via the raster -> SVG route
        Assert.Equal(7, registry.AllFormats.Count); // six rasters + SVG
        Assert.All(registry.SourceFormats, f => Assert.NotEqual(Formats.RasterImages.Id, f.Id));
    }

    [Fact]
    public void FamilyRoutesResolveConcreteMemberLookups()
    {
        var registry = ImageRegistry();

        Assert.NotNull(registry.Find("tiff", "jpg"));
        Assert.NotNull(registry.Find("svg", "bmp"));
        Assert.NotNull(registry.Find("bmp", "svg"));
        Assert.True(registry.CanSwap(Formats.Svg.Id, Formats.Png.Id));
        Assert.False(registry.CanConvert(Formats.Png.Id, Formats.Png.Id));
        Assert.Contains(Formats.Svg.Id, registry.CompatibilityMap[Formats.Jpeg.Id]);
    }

    [Fact]
    public void FamilyRouteCoveringOnlyItselfIsRejected()
    {
        var single = new ConversionFamily("solo", "Solo", [Format("zip")]);

        Assert.Throws<ArgumentException>(() => new ConversionRegistry([
            new ConversionRoute(single, single, new PdfToDocxConverter(new ConverterSettings())),
        ]));
    }

    [Fact]
    public void ExtensionAliasesMatchUploads()
    {
        Assert.True(Formats.Jpeg.MatchesFile("photo.JPEG"));
        Assert.True(Formats.Jpeg.MatchesFile("photo.jpg"));
        Assert.True(Formats.Tiff.MatchesFile("scan.tif"));
        Assert.False(Formats.Tiff.MatchesFile("scan.svg"));
        Assert.Equal([".jpg", ".jpeg", ".jpe"], Formats.Jpeg.AcceptExtensions);
    }
}
