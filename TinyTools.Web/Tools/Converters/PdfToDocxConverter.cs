using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// PDF -> DOCX. Best-effort, fully in-process: PdfPig extracts the text with
/// its coordinates, lines are reconstructed from word positions, consecutive
/// lines are grouped into paragraphs, and DocumentFormat.OpenXml writes them
/// out as a Word document. Scanned/image-only PDFs have no extractable text
/// and are reported as such (no OCR).
/// </summary>
public sealed class PdfToDocxConverter : IConverter
{
    // One in-process conversion at a time: the upload buffer, the parsed PDF
    // and the generated DOCX are all in memory, so concurrent big uploads
    // would multiply peak memory and CPU without this gate.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<Stream> ConvertAsync(
        Stream input,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await ConvertCoreAsync(input, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<Stream> ConvertCoreAsync(Stream input, CancellationToken cancellationToken)
    {
        // PdfPig needs a seekable buffer; the upload stream is not guaranteed to be.
        using var buffered = new MemoryStream();
        await input.CopyToAsync(buffered, cancellationToken);
        buffered.Position = 0;

        List<List<string>> pages;
        try
        {
            using var pdf = PdfDocument.Open(buffered);
            pages = [];
            foreach (var page in pdf.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();
                pages.Add(ExtractParagraphs(page, cancellationToken));
            }
        }
        catch (ConversionException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw; // client cancel must not look like a corrupt PDF
        }
        catch (Exception ex)
        {
            throw new ConversionException("The file could not be read as a PDF.", ex);
        }

        if (pages.Sum(p => p.Count) == 0 || pages.All(p => p.Count == 0))
        {
            throw new ConversionException(
                "No extractable text was found in the PDF. Scanned documents " +
                "need OCR first, which this converter does not perform.");
        }

        return await Task.Run(() => BuildDocx(pages), cancellationToken);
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

    /// <summary>
    /// Rebuilds paragraph text for one page: words are clustered into lines by
    /// vertical overlap, sorted left-to-right, then consecutive lines with a
    /// normal inter-line gap are joined into a single paragraph.
    /// </summary>
    private static List<string> ExtractParagraphs(Page page, CancellationToken cancellationToken)
    {
        var words = page.GetWords().ToList();
        if (words.Count == 0)
        {
            return [];
        }

        var lines = GroupIntoLines(words);
        var heights = lines.SelectMany(l => l).Select(w => w.BoundingBox.Height).OrderBy(h => h).ToList();
        var medianHeight = heights[heights.Count / 2];

        var paragraphs = new List<string>();
        var current = new List<string>();
        double previousBottom = double.NaN;

        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (current.Count > 0)
            {
                // In PDF coordinates y grows upward, so the blank space
                // between the previous line and this one is:
                var gap = previousBottom - line.Max(w => w.BoundingBox.Top);
                if (gap > medianHeight * 1.8)
                {
                    paragraphs.Add(string.Join(' ', current));
                    current.Clear();
                }
            }

            current.Add(JoinWords(line, medianHeight));
            previousBottom = line.Min(w => w.BoundingBox.Bottom);
        }

        if (current.Count > 0)
        {
            paragraphs.Add(string.Join(' ', current));
        }

        return paragraphs;
    }

    /// <summary>
    /// Joins the words of a line, re-inserting a space whenever there is a
    /// visible horizontal gap between neighbouring words (PDFs drop the
    /// whitespace characters themselves).
    /// </summary>
    private static string JoinWords(List<Word> line, double medianHeight)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0)
            {
                var gap = line[i].BoundingBox.Left - line[i - 1].BoundingBox.Right;
                if (gap > medianHeight * 0.1)
                {
                    sb.Append(' ');
                }
            }

            sb.Append(line[i].Text);
        }

        return sb.ToString();
    }

    /// <summary>Clusters words into text lines using vertical span overlap.</summary>
    private static List<List<Word>> GroupIntoLines(List<Word> words)
    {
        var lines = new List<List<Word>>();
        foreach (var word in words.OrderByDescending(w => w.BoundingBox.Top).ThenBy(w => w.BoundingBox.Left))
        {
            var box = word.BoundingBox;
            var line = lines.FirstOrDefault(l =>
            {
                var overlap = Math.Min(l.Max(w => w.BoundingBox.Top), box.Top)
                            - Math.Max(l.Min(w => w.BoundingBox.Bottom), box.Bottom);
                var minHeight = Math.Min(
                    l.Min(w => w.BoundingBox.Height),
                    box.Height);
                return overlap > minHeight * 0.5;
            });

            if (line is null)
            {
                lines.Add([word]);
            }
            else
            {
                line.Add(word);
            }
        }

        foreach (var line in lines)
        {
            line.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
        }

        lines.Sort((a, b) => b.Max(w => w.BoundingBox.Top).CompareTo(a.Max(w => w.BoundingBox.Top)));
        return lines;
    }
}
