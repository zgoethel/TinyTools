using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Shared PdfPig text extraction behind the PDF -> DOCX and PDF -> TXT
/// handlers: words are clustered into lines by vertical overlap, sorted
/// left-to-right, and consecutive lines with a normal inter-line gap are
/// joined into a paragraph. Scanned/image-only PDFs have no extractable
/// text and are reported as such (no OCR).
/// </summary>
internal static class PdfTextExtractor
{
    /// <summary>One entry per page; a page is a list of paragraph texts.</summary>
    public static async Task<List<List<string>>> ExtractAsync(
        Stream input, int maxPages, CancellationToken cancellationToken)
    {
        // PdfPig needs a seekable buffer; the upload stream is not guaranteed to be.
        using var buffered = new MemoryStream();
        await input.CopyToAsync(buffered, cancellationToken);
        buffered.Position = 0;

        List<List<string>> pages;
        try
        {
            using var pdf = PdfDocument.Open(buffered);
            if (pdf.NumberOfPages > maxPages)
            {
                throw new ConversionException(
                    $"The PDF has {pdf.NumberOfPages} pages, more than the " +
                    $"{maxPages} this converter accepts.");
            }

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

        if (pages.All(p => p.Count == 0))
        {
            throw new ConversionException(
                "No extractable text was found in the PDF. Scanned documents " +
                "need OCR first, which this converter does not perform.");
        }

        return pages;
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

        var lines = GroupIntoLines(words, cancellationToken);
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

    /// <summary>Clusters words into text lines using vertical span overlap.
    /// Quadratic in word count, so it checks cancellation per word: one huge
    /// page must not tie up the handler gate after the client disconnects.</summary>
    private static List<List<Word>> GroupIntoLines(List<Word> words, CancellationToken cancellationToken)
    {
        var lines = new List<List<Word>>();
        foreach (var word in words.OrderByDescending(w => w.BoundingBox.Top).ThenBy(w => w.BoundingBox.Left))
        {
            cancellationToken.ThrowIfCancellationRequested();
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
