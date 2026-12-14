using TinyTools.Web.Pages;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class HomePageCardTests
{
    private static IndexModel CreateModel()
    {
        var settings = new ConverterSettings();
        var registry = new ConversionRegistry([
            new ConversionRoute(
                Formats.Documents, Formats.Pdf,
                new DocumentTranscodeConverter(new LibreOfficeRunner(settings))),
            new ConversionRoute(
                Formats.Documents, Formats.Documents,
                new DocumentTranscodeConverter(new LibreOfficeRunner(settings))),
            new ConversionRoute(
                Formats.Pdf, Formats.Docx,
                new PdfToDocxConverter(new ConverterSettings())),
        ]);

        return new IndexModel(registry);
    }

    [Fact]
    public void ConcretePairCardDescriptionUsesArrowedExtensions()
    {
        // PDF → DOCX is a concrete (non-family) route: its description must
        // read like the family cards' ("A → B"), using extensions.
        var card = CreateModel().ConversionCards.First(c => c.Url == "/converter/pdf/docx");

        Assert.Equal(".pdf \u2192 .docx", card.Description);
    }

    [Fact]
    public void FamilySelfRouteCardCollapsesSameLabel()
    {
        var card = CreateModel().ConversionCards.First(c => c.Url == "/converter/docx/doc");

        Assert.Equal("Document", card.Title);
        Assert.Equal(".docx/.doc/.odt/.rtf/.txt", card.Description);
    }

    [Fact]
    public void MixedFamilyRouteCardKeepsArrow()
    {
        var card = CreateModel().ConversionCards.First(c => c.Url == "/converter/docx/pdf");

        Assert.Equal("Document \u2192 PDF", card.Title);
        Assert.Equal(".docx/.doc/.odt/.rtf/.txt \u2192 .pdf", card.Description);
    }

    [Fact]
    public void ToolCardsCoverTheNonConverterTools()
    {
        // /resize and /pdf-editor are not registry routes; both must surface
        // as home-page tool cards.
        var cards = CreateModel().ToolCards;

        Assert.Contains(cards, c => c.Url == "/resize");
        Assert.Contains(cards, c => c.Url == "/pdf-editor");
    }

    [Fact]
    public void DisabledRouteGetsNoHomeCard()
    {
        // Soft-disabled routes stay registered but must not surface as tiles.
        var registry = new ConversionRegistry([
            new ConversionRoute(
                Formats.Documents, Formats.Pdf,
                new DocumentTranscodeConverter(new LibreOfficeRunner(new ConverterSettings()))),
            new ConversionRoute(
                Formats.Pdf, Formats.Docx,
                new PdfToDocxConverter(new ConverterSettings())) { Disabled = true },
        ]);

        Assert.DoesNotContain(
            new IndexModel(registry).ConversionCards,
            c => c.Url == "/converter/pdf/docx");
    }
}
