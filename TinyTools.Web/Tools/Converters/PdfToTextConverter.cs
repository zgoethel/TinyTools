using System.Text;

namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// PDF -> TXT. Best-effort, fully in-process via the shared PdfPig plumbing
/// (<see cref="PdfTextExtractor"/>): reconstructed paragraphs are separated
/// by blank lines, pages by a form feed. Layout, images and fonts are not
/// preserved by design.
/// </summary>
public sealed class PdfToTextConverter : IConverter
{
    // Its own gate to match the suite's one-conversion-per-handler pattern;
    // the parse is CPU-heavy and holds the upload plus per-page word lists.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ConverterSettings _settings;

    public PdfToTextConverter(ConverterSettings settings)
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
            return await Task.Run(() => BuildText(pages), cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static MemoryStream BuildText(List<List<string>> pageParagraphs)
    {
        var sb = new StringBuilder();
        foreach (var (paragraphs, pageIndex) in pageParagraphs.Select((p, i) => (p, i)))
        {
            if (pageIndex > 0)
            {
                sb.Append("\f\n"); // classic form-feed page break
            }

            sb.Append(string.Join("\n\n", paragraphs));
            sb.Append('\n');
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        return new MemoryStream(bytes);
    }
}
