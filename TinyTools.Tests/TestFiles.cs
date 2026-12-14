using System.Text;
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

    /// <summary>
    /// Assembles a PDF from numbered object bodies with a computed xref
    /// table — for fixtures and hostile structures no PDF generator produces.
    /// Objects must be numbered 1..max with no gaps; an optional single
    /// content stream lands in the next free object number.
    /// </summary>
    public static byte[] BuildPdfFromObjects(
        Dictionary<int, string> objects, string? content = null)
    {
        if (content is not null)
        {
            var next = objects.Count == 0 ? 1 : objects.Keys.Max() + 1;
            objects[next] =
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";
        }

        var count = objects.Keys.Max();
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new Dictionary<int, long>();
        foreach (var (number, body) in objects.OrderBy(o => o.Key))
        {
            offsets[number] = sb.Length;
            sb.Append($"{number} 0 obj\n{body}\nendobj\n");
        }

        var xrefOffset = sb.Length;
        sb.Append($"xref\n0 {count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>A single blank Letter page (612x792), no content stream.</summary>
    public static byte[] BuildBlankPdf() => BuildPdfFromObjects(new Dictionary<int, string>
    {
        [1] = "<< /Type /Catalog /Pages 2 0 R >>",
        [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
    });

    /// <summary>
    /// A multi-page fixture with "Fixture page N." drawn on each page.
    /// Hand-built (no LibreOffice): the /pdf-editor tests never read page
    /// content beyond this sanity text, and a deterministic fixture keeps
    /// them runnable on a bare SDK machine.
    /// </summary>
    public static byte[] BuildPagedTextPdf(int pageCount)
    {
        var objects = new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = "<< /Type /Pages /Kids [" +
                  string.Join(' ', Enumerable.Range(0, pageCount)
                      .Select(i => $"{4 + i} 0 R")) +
                  "] /Count " + pageCount + " >>",
            [3] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica " +
                  "/Encoding /WinAnsiEncoding >>",
        };
        var firstContent = 4 + pageCount;
        for (var i = 0; i < pageCount; i++)
        {
            objects[4 + i] = $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                             $"/Resources << /Font << /F1 3 0 R >> >> " +
                             $"/Contents {firstContent + i} 0 R >>";
            var text = $"BT /F1 12 Tf 72 750 Td (Fixture page {i + 1}.) Tj ET";
            objects[firstContent + i] =
                $"<< /Length {text.Length} >>\nstream\n{text}\nendstream";
        }

        return BuildPdfFromObjects(objects);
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
