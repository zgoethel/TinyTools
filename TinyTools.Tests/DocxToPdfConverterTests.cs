using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class DocxToPdfConverterTests
{
    private static readonly LibreOfficeRunner Runner = new(new ConverterSettings());

    private static readonly ConversionContext DocxToPdf = new(Formats.Docx, Formats.Pdf);
    private static readonly ConversionContext PdfToDocx = new(Formats.Pdf, Formats.Docx);

    [Fact]
    public async Task ConvertsDocxToPdfBytes()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // LibreOffice is an optional local dependency; nothing to verify without it.
        }

        var docx = TestFiles.BuildDocx("Hello from the DOCX to PDF converter.");

        await using var pdf = await new DocxToPdfConverter(Runner).ConvertAsync(new MemoryStream(docx), DocxToPdf);

        Assert.True(pdf.Length > 1000);
        var header = new byte[5];
        pdf.Position = 0;
        await pdf.ReadExactlyAsync(header);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(header));
    }

    [Fact]
    public async Task RoundTripDocxToPdfToDocxKeepsText()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        const string text = "Round trip text should survive DOCX to PDF to DOCX.";
        var docx = TestFiles.BuildDocx(text);

        await using var pdf = await new DocxToPdfConverter(Runner).ConvertAsync(new MemoryStream(docx), DocxToPdf);
        await using var backToDocx = await new PdfToDocxConverter().ConvertAsync(pdf, PdfToDocx);

        var extracted = TestFiles.ReadDocxParagraphs(backToDocx);
        Assert.Contains("Round trip text should survive", extracted);
        Assert.Contains("DOCX to PDF to DOCX.", extracted);
    }

    [Fact]
    public void FindExecutableHonoursConfiguredPath()
    {
        var settings = new ConverterSettings { LibreOfficePath = "/nonexistent/soffice" };
        Assert.Null(new LibreOfficeRunner(settings).FindExecutable());
    }

    [Fact]
    public void FindExecutableAcceptsValidConfiguredPath()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var discovered = new LibreOfficeRunner(new ConverterSettings()).FindExecutable()!;
        var settings = new ConverterSettings { LibreOfficePath = discovered };
        Assert.Equal(discovered, new LibreOfficeRunner(settings).FindExecutable());
    }

    [Fact]
    public async Task ZeroTimeoutYieldsFriendlyTimeoutError()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var runner = new LibreOfficeRunner(new ConverterSettings { LibreOfficeTimeoutSeconds = 0 });
        var docx = TestFiles.BuildDocx("This conversion should time out immediately.");

        var ex = await Assert.ThrowsAsync<ConversionException>(
            () => new DocxToPdfConverter(runner).ConvertAsync(new MemoryStream(docx), DocxToPdf));
        Assert.Contains("timed out", ex.Message);
    }
}
