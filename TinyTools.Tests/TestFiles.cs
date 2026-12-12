using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ImageMagick;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

/// <summary>Helpers for producing small sample DOCX/PDF/image payloads in tests.</summary>
internal static class TestFiles
{
    /// <summary>LibreOffice powers the DOCX->PDF handler; tests needing generated PDFs depend on it.</summary>
    public static bool LibreOfficeAvailable { get; } =
        new LibreOfficeRunner(new ConverterSettings()).FindExecutable() is not null;

    /// <summary>potrace powers the raster->SVG handler; tests for it self-skip when missing.</summary>
    public static bool PotraceAvailable { get; } =
        new PotraceRunner(new ConverterSettings()).FindExecutable() is not null;

    public static byte[] BuildDocx(params string[] paragraphs)
    {
        using var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = main.Document = new Document();
            var bodyElement = body.AppendChild(new Body());
            foreach (var paragraph in paragraphs)
            {
                bodyElement.Append(new Paragraph(new Run(new Text(paragraph))));
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Builds a DOCX with one paragraph per line, then converts it with LibreOffice.</summary>
    public static async Task<byte[]> BuildPdfAsync(params string[] lines) =>
        await ConvertDocumentAsync(BuildDocx(lines), Formats.Docx, Formats.Pdf);

    /// <summary>
    /// Builds a PDF with one paragraph per page (explicit page breaks), for
    /// tests that need a deterministic multi-page fixture.
    /// </summary>
    public static async Task<byte[]> BuildPagedPdfAsync(int pageCount)
    {
        using var buffer = new MemoryStream();
        using (var document = WordprocessingDocument.Create(buffer, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = main.Document = new Document();
            var bodyElement = body.AppendChild(new Body());
            for (var i = 0; i < pageCount; i++)
            {
                bodyElement.Append(new Paragraph(new Run(new Text($"Fixture page {i + 1}."))));
                if (i < pageCount - 1)
                {
                    bodyElement.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                }
            }
        }

        return await ConvertDocumentAsync(buffer.ToArray(), Formats.Docx, Formats.Pdf);
    }

    /// <summary>Runs one headless LibreOffice conversion (fixture building + reuse).</summary>
    public static async Task<byte[]> ConvertDocumentAsync(
        byte[] input, ConversionFormat from, ConversionFormat to)
    {
        var converter = new DocumentTranscodeConverter(new LibreOfficeRunner(new ConverterSettings()));
        await using var output = await converter.ConvertAsync(
            new MemoryStream(input), new ConversionContext(from, to));
        using var copy = new MemoryStream();
        await output.CopyToAsync(copy);
        return copy.ToArray();
    }

    public static string ReadDocxParagraphs(Stream docx)
    {
        using var document = WordprocessingDocument.Open(docx, false);
        var paragraphs = document.MainDocumentPart!
            .Document!.Body!
            .Elements<Paragraph>()
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text)))
            .ToList();
        return string.Join("\n", paragraphs);
    }

    /// <summary>Builds a solid-color raster image in the given raster format.</summary>
    public static byte[] BuildRasterImage(string formatId, uint width = 10, uint height = 8, MagickColor? color = null)
    {
        using var image = new MagickImage(color ?? MagickColors.Red, width, height);
        return image.ToByteArray(RasterFormat(formatId));
    }

    internal static MagickFormat RasterFormat(string formatId) => formatId switch
    {
        "png" => MagickFormat.Png,
        "jpg" => MagickFormat.Jpeg,
        "webp" => MagickFormat.WebP,
        "gif" => MagickFormat.Gif,
        "bmp" => MagickFormat.Bmp,
        "tiff" => MagickFormat.Tiff,
        _ => throw new ArgumentException($"Unknown raster format id '{formatId}'.", nameof(formatId)),
    };
}
