namespace TinyTools.Web.Tools.Converters;

/// <summary>
/// DOCX -> PDF. Delegated to headless LibreOffice, which provides faithful
/// layout (tables, styles, images). Fails with a friendly
/// <see cref="ConversionException"/> when LibreOffice is not installed.
/// </summary>
public sealed class DocxToPdfConverter : IConverter
{
    // Caps concurrent headless soffice instances (each spawns its own LibreOffice
    // profile); pairs with PdfToDocxConverter's gate as overall back-pressure.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly LibreOfficeRunner _libreOffice;

    public DocxToPdfConverter(LibreOfficeRunner libreOffice)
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
            var bytes = await _libreOffice.ConvertAsync(
                input, context.From.Extension, context.To.Extension, cancellationToken);
            return new MemoryStream(bytes);
        }
        finally
        {
            Gate.Release();
        }
    }
}
