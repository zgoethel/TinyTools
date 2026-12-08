using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// PDF -> DOCX. Best-effort, fully in-process: PdfPig extracts the text with
/// its coordinates (shared plumbing in <see cref="PdfTextExtractor"/>), and
/// DocumentFormat.OpenXml writes the reconstructed paragraphs out as a Word
/// document. Scanned/image-only PDFs have no extractable text and are
/// reported as such (no OCR).
/// </summary>
public sealed class PdfToDocxConverter : IConverter
{
    // One in-process conversion at a time: the upload buffer, the parsed PDF
    // and the generated DOCX are all in memory, so concurrent big uploads
    // would multiply peak memory and CPU without this gate.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ConverterSettings _settings;

    public PdfToDocxConverter(ConverterSettings settings)
    {
        _settings = settings;
    }

    public async Task<Stream> ConvertAsync(
        Stream input,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var pages = await PdfTextExtractor.ExtractAsync(
                input, _settings.PdfMaxPages, cancellationToken);
            return await Task.Run(() => BuildDocx(pages), cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static MemoryStream BuildDocx(List<List<string>> pageParagraphs)
    {
        var output = new MemoryStream();
        using (var document = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = main.Document = new Document();
            var bodyElement = body.AppendChild(new Body());

            foreach (var (paragraphs, pageIndex) in pageParagraphs.Select((p, i) => (p, i)))
            {
                if (pageIndex > 0)
                {
                    bodyElement.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                }

                foreach (var text in paragraphs)
                {
                    bodyElement.Append(new Paragraph(new Run(
                        new Text(text) { Space = SpaceProcessingModeValues.Preserve })));
                }
            }
        }

        output.Position = 0;
        return output;
    }
}
