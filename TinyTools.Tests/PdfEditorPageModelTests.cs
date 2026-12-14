using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using TinyTools.Web.Pages.PdfEditor;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.PdfFormEditor;
using Xunit;

namespace TinyTools.Tests;

/// <summary>
/// Covers the /pdf-editor page model: upload cap, the happy-path download
/// naming, and the service-error-to-BadRequest-JSON channel. The PDF editing
/// itself is covered by <see cref="PdfFormEditorServiceTests"/>.
/// </summary>
public class PdfEditorPageModelTests
{
    private sealed record FakeFile(string FileName, byte[] Bytes) : IFormFile
    {
        public string ContentType => "application/pdf";
        public string ContentDisposition => string.Empty;
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => Bytes.Length;
        public string Name => "file";

        public void CopyTo(Stream target) => OpenReadStream().CopyTo(target);

        public Task CopyToAsync(Stream target, CancellationToken cancellation = default) =>
            OpenReadStream().CopyToAsync(target, cancellation);

        public Stream OpenReadStream() => new MemoryStream(Bytes);
    }

    private static IndexModel CreateModel(ConverterSettings? settings = null)
    {
        var converterSettings = settings ?? new ConverterSettings();
        return new IndexModel(
            new PdfFormEditorService(converterSettings, NullLogger<PdfFormEditorService>.Instance),
            converterSettings,
            NullLogger<IndexModel>.Instance)
        {
            PageContext = new PageContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor())),
        };
    }

    [Fact]
    public async Task PostWithoutFileIsRejected()
    {
        var result = await CreateModel().OnPostAsync(null, "[]");

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostOverUploadCapIsRejected()
    {
        var model = CreateModel(new ConverterSettings { MaxUploadBytes = 100 });
        var file = new FakeFile("doc.pdf", new byte[101]);

        var result = await model.OnPostAsync(file, "[]");

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostWithNonPdfIsRejected()
    {
        var model = CreateModel();
        var file = new FakeFile("not-a-pdf.pdf", "junk"u8.ToArray());

        // The service rejects it with a ConversionException, which the page
        // model maps to BadRequest JSON (the message itself is covered in
        // PdfFormEditorServiceTests).
        var result = await model.OnPostAsync(file, "[]");

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task HappyPathDownloadsEditedPdfNamedAfterSource()
    {
        var model = CreateModel();
        // Hand-built fixture (no LibreOffice needed): the page model never
        // reads page content, it only exercises the upload → edit → download
        // channel.
        var pdf = TestFiles.BuildBlankPdf();
        var file = new FakeFile("contract.pdf", pdf);

        var elements = """
            [{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"signee","value":"","fontSize":10,"color":"#1a1a1a"}]
            """;
        var result = await model.OnPostAsync(file, elements);

        var fileResult = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
        Assert.Contains("contract-edited.pdf",
            model.HttpContext.Response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task EmptyElementListStillDownloadsThePdf()
    {
        var model = CreateModel();
        var pdf = TestFiles.BuildBlankPdf();
        var file = new FakeFile("plain.pdf", pdf);

        var result = await model.OnPostAsync(file, "[]");

        Assert.IsType<FileStreamResult>(result);
    }

    [Theory]
    [InlineData("bad\u0007name.pdf", "badname-edited.pdf")]   // control chars stripped
    [InlineData("../../etc/passwd.pdf", "passwd-edited.pdf")]   // path separators collapse
    [InlineData("\u0001\u0002.pdf", "document-edited.pdf")]   // nothing left → fallback
    public async Task DownloadNameIsSanitized(string uploadName, string expected)
    {
        // file.FileName is client-controlled: it must not be able to break
        // the Content-Disposition header write or smuggle a path.
        var model = CreateModel();
        var file = new FakeFile(uploadName, TestFiles.BuildBlankPdf());

        var result = Assert.IsType<FileStreamResult>(await model.OnPostAsync(file, "[]"));
        Assert.Contains(expected,
            model.HttpContext.Response.Headers.ContentDisposition.ToString());
    }
}
