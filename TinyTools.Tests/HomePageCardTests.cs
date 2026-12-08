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
        ]);

        return new IndexModel(registry);
    }

    [Fact]
    public void FamilySelfRouteCardCollapsesSameLabel()
    {
        var card = CreateModel().ConversionCards.First(c => c.Url == "/converter/docx/doc");

        Assert.Equal("Document", card.Title);
        Assert.Equal("DOCX/DOC/ODT/RTF/TXT", card.Description);
    }

    [Fact]
    public void MixedFamilyRouteCardKeepsArrow()
    {
        var card = CreateModel().ConversionCards.First(c => c.Url == "/converter/docx/pdf");

        Assert.Equal("Document \u2192 PDF", card.Title);
        Assert.Equal("DOCX/DOC/ODT/RTF/TXT \u2192 PDF", card.Description);
    }
}
