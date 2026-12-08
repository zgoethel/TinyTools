namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// Editable document transcoding (doc, DOCX, ODT, RTF, TXT member pairs of
/// the <see cref="Formats.Documents"/> family, plus every member to PDF),
/// delegated to headless LibreOffice, which provides faithful layout
/// (tables, styles, images). The concrete pair arrives via
/// <see cref="ConversionContext"/>. Fails with a friendly
/// <see cref="ConversionException"/> when LibreOffice is not installed.
/// TXT is lossy in both directions: formatting collapses to plain text on
/// the way out, and LibreOffice wraps long lines on the way in.
/// </summary>
public sealed class DocumentTranscodeConverter : IConverter
{
    // Caps concurrent headless soffice instances (each spawns its own LibreOffice
    // profile); pairs with PdfToDocxConverter's gate as overall back-pressure.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly LibreOfficeRunner _libreOffice;

    public DocumentTranscodeConverter(LibreOfficeRunner libreOffice)
    {
        _libreOffice = libreOffice;
    }

    public async Task<Stream> ConvertAsync(
        Stream input,
        ConversionContext context,
        CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            // Without a pinned filter, LibreOffice picks a locale-dependent
            // codepage for text export; pin UTF-8 instead.
            var filter = context.To.Id == Formats.Txt.Id
                ? "txt:Text (encoded):UTF8"
                : null;

            var bytes = await _libreOffice.ConvertAsync(
                input, context.From.Extension, context.To.Extension,
                cancellationToken, filter);
            return new MemoryStream(bytes);
        }
        finally
        {
            Gate.Release();
        }
    }
}
