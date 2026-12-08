using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class PdfToTextConverterTests
{
    private static readonly ConversionContext PdfToTxt = new(Formats.Pdf, Formats.Txt);

    [Fact]
    public async Task ExtractsParagraphsSeparatedByBlankLines()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // fixture generation needs LibreOffice
        }

        // The blank line makes LibreOffice leave a > 1.8-line gap in the PDF,
        // which is what the extractor uses to tell paragraphs from line wraps.
        var pdf = await TestFiles.BuildPdfAsync("First paragraph.", "", "Second paragraph.");
        await using var txt = await new PdfToTextConverter(new ConverterSettings()).ConvertAsync(new MemoryStream(pdf), PdfToTxt);
        using var reader = new StreamReader(txt, System.Text.Encoding.UTF8);
        var text = await reader.ReadToEndAsync();

        Assert.Contains("First paragraph.", text);
        Assert.Contains("Second paragraph.", text);
        Assert.Contains("paragraph.\n\nSecond", text);
    }

    [Fact]
    public async Task RejectsNonPdfContent()
    {
        await Assert.ThrowsAsync<ConversionException>(() =>
            new PdfToTextConverter(new ConverterSettings()).ConvertAsync(new MemoryStream(new byte[] { 1, 2, 3 }), PdfToTxt));
    }

    [Fact]
    public async Task RejectsPdfWithoutText()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        // LibreOffice PDF of a blank document: no extractable text.
        var blank = await TestFiles.ConvertDocumentAsync(
            TestFiles.BuildDocx(), Formats.Docx, Formats.Pdf);

        var ex = await Assert.ThrowsAsync<ConversionException>(() =>
            new PdfToTextConverter(new ConverterSettings()).ConvertAsync(new MemoryStream(blank), PdfToTxt));
        Assert.Contains("No extractable text", ex.Message);
    }

    [Fact]
    public async Task RejectsPdfOverPageBudget()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var pdf = await TestFiles.BuildPdfAsync("Budget test.");
        var converter = new PdfToTextConverter(new ConverterSettings { PdfMaxPages = 0 });

        var ex = await Assert.ThrowsAsync<ConversionException>(
            () => converter.ConvertAsync(new MemoryStream(pdf), PdfToTxt));
        Assert.Contains("pages", ex.Message);
    }
}
