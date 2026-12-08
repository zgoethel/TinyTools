using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class PdfToDocxConverterTests
{
    private static readonly PdfToDocxConverter Converter = new(new ConverterSettings());

    private static readonly ConversionContext PdfToDocx = new(Formats.Pdf, Formats.Docx);

    [Fact]
    public async Task ConvertsTextIntoDocxParagraphs()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // PDF fixture generation depends on LibreOffice.
        }

        var pdf = await TestFiles.BuildPdfAsync(
            "First line of a paragraph that continues",
            "onto the next line. Second paragraph stands alone.");

        await using var docx = await Converter.ConvertAsync(new MemoryStream(pdf), PdfToDocx);

        var text = TestFiles.ReadDocxParagraphs(docx);
        Assert.Contains("First line of a paragraph that continues onto the next line.", text);
        Assert.Contains("Second paragraph stands alone.", text);
    }

    [Fact]
    public async Task WordOrderFollowsVisualOrder()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var pdf = await TestFiles.BuildPdfAsync("alpha beta gamma");

        await using var docx = await Converter.ConvertAsync(new MemoryStream(pdf), PdfToDocx);

        Assert.Equal("alpha beta gamma", TestFiles.ReadDocxParagraphs(docx));
    }

    [Fact]
    public async Task RejectsGarbageInput()
    {
        var garbage = new byte[] { 1, 2, 3, 4, 5 };

        var ex = await Assert.ThrowsAsync<ConversionException>(
            () => Converter.ConvertAsync(new MemoryStream(garbage), PdfToDocx));
        Assert.Contains("could not be read as a PDF", ex.Message);
    }

    [Fact]
    public async Task CancellationPropagatesAsOperationCanceledNotConversionError()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // A canceled token must surface as cancellation (client went away),
        // never as the "could not be read as a PDF" ConversionException.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Converter.ConvertAsync(new MemoryStream(new byte[] { 1, 2, 3 }), PdfToDocx, canceled.Token));
    }

    [Fact]
    public async Task RejectsPdfWithoutExtractableText()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var emptyPdf = await TestFiles.BuildPdfAsync();

        var ex = await Assert.ThrowsAsync<ConversionException>(
            () => Converter.ConvertAsync(new MemoryStream(emptyPdf), PdfToDocx));
        Assert.Contains("No extractable text", ex.Message);
    }
}
