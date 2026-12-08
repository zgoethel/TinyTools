using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

public class DocumentTranscodeConverterTests
{
    private static readonly LibreOfficeRunner Runner = new(new ConverterSettings());

    private static DocumentTranscodeConverter Converter => new(Runner);

    private static ConversionFormat Format(string id) =>
        Formats.Documents.Members.Concat([Formats.Pdf]).First(f => f.Id == id);

    private static async Task AssertConvertedAsync(byte[] input, ConversionFormat from, ConversionFormat to)
    {
        await using var output = await Converter.ConvertAsync(new MemoryStream(input), new ConversionContext(from, to));

        Assert.True(output.Length > 10, $"{from.Id}->{to.Id} produced {output.Length} bytes");
    }

    [Theory]
    [InlineData("docx", "pdf")]
    [InlineData("docx", "odt")]
    [InlineData("docx", "rtf")]
    [InlineData("docx", "txt")]
    [InlineData("rtf", "docx")]
    [InlineData("txt", "docx")]
    [InlineData("txt", "pdf")]
    [InlineData("odt", "docx")]
    [InlineData("odt", "pdf")]
    public async Task ConvertsDocumentFamilyPairs(string fromName, string toName)
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // LibreOffice is an optional local dependency; nothing to verify without it.
        }

        var from = Format(fromName);
        var to = Format(toName);
        var input = await TestFiles.ConvertDocumentAsync(
            TestFiles.BuildDocx("Hello from the document converter."), Formats.Docx, from);

        await AssertConvertedAsync(input, from, to);
    }

    [Fact]
    public async Task ConvertsLegacyDocToDocx()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        // Build a legacy .doc fixture: RTF saved through LibreOffice as DOC.
        var rtf = @"{\rtf1\ansi\deff0 Hello from the legacy DOC fixture.}";
        await using var doc = await Converter.ConvertAsync(
            new MemoryStream(System.Text.Encoding.ASCII.GetBytes(rtf)),
            new ConversionContext(Formats.Rtf, Formats.Doc));

        using var docBytes = new MemoryStream();
        await doc.CopyToAsync(docBytes);

        await AssertConvertedAsync(docBytes.ToArray(), Formats.Doc, Formats.Docx);
    }

    [Fact]
    public async Task ConvertsDocxToPdfBytes()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var docx = TestFiles.BuildDocx("Hello from the DOCX to PDF converter.");

        await using var pdf = await Converter.ConvertAsync(new MemoryStream(docx), new ConversionContext(Formats.Docx, Formats.Pdf));

        Assert.True(pdf.Length > 1000);
        var header = new byte[5];
        pdf.Position = 0;
        await pdf.ReadExactlyAsync(header);
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(header));
    }

    [Fact]
    public async Task PlainTextOutputIsUtf8Text()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return;
        }

        var docx = TestFiles.BuildDocx("Line one.", "Line two.");
        await using var txt = await Converter.ConvertAsync(new MemoryStream(docx), new ConversionContext(Formats.Docx, Formats.Txt));
        using var reader = new StreamReader(txt, System.Text.Encoding.UTF8);
        var text = await reader.ReadToEndAsync();

        Assert.Contains("Line one.", text);
        Assert.Contains("Line two.", text);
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

        await using var pdf = await Converter.ConvertAsync(new MemoryStream(docx), new ConversionContext(Formats.Docx, Formats.Pdf));
        await using var backToDocx = await new PdfToDocxConverter(new ConverterSettings()).ConvertAsync(pdf, new ConversionContext(Formats.Pdf, Formats.Docx));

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
            () => new DocumentTranscodeConverter(runner).ConvertAsync(new MemoryStream(docx), new ConversionContext(Formats.Docx, Formats.Pdf)));
        Assert.Contains("timed out", ex.Message);
    }
}
