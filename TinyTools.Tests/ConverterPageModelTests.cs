using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using TinyTools.Web.Pages.Converter;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

namespace TinyTools.Tests;

/// <summary>
/// Covers the /converter page model: route normalization (redirect rules
/// that keep the client-side detection/compat contract honest), the
/// family-level heading label, and upload validation.
/// </summary>
public class ConverterPageModelTests
{
    private sealed record FakeFile(string FileName, byte[] Bytes) : IFormFile
    {
        public string ContentType => "application/octet-stream";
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
        var registry = new ConversionRegistry([
            new ConversionRoute(
                Formats.Documents, Formats.Pdf,
                new DocumentTranscodeConverter(new LibreOfficeRunner(converterSettings))),
            new ConversionRoute(
                Formats.Documents, Formats.Documents,
                new DocumentTranscodeConverter(new LibreOfficeRunner(converterSettings))),
            new ConversionRoute(Formats.Pdf, Formats.Docx, new PdfToDocxConverter(new ConverterSettings())),
            new ConversionRoute(Formats.Pdf, Formats.Txt, new PdfToTextConverter(new ConverterSettings())),
            new ConversionRoute(
                Formats.RasterImages, Formats.RasterImages, new ImageTranscodeConverter(converterSettings)),
            new ConversionRoute(Formats.Svg, Formats.RasterImages, new SvgToRasterConverter(converterSettings)),
            new ConversionRoute(
                Formats.RasterImages, Formats.Svg,
                new RasterToSvgConverter(new PotraceRunner(converterSettings), converterSettings)),
        ]);

        var model = new IndexModel(registry, converterSettings, NullLogger<IndexModel>.Instance)
        {
            PageContext = new PageContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor())),
        };
        return model;
    }

    [Fact]
    public void GetWithoutFormatsRendersUniversalLandingPage()
    {
        var model = CreateModel();

        var result = model.OnGet(null, null);

        Assert.Equal("PageResult", result.GetType().Name);
        Assert.Null(model.From);
        Assert.Null(model.Route);
        Assert.NotNull(model.Controls);
        // Client-side detection data: extension → source id, and id → display
        // name for rebuilding the "to" dropdown without a page load.
        Assert.Equal(Formats.Docx.Id, model.Controls.Extensions[".docx"]);
        Assert.Equal(Formats.Jpeg.Id, model.Controls.Extensions[".jpeg"]);
        Assert.Equal(Formats.Jpeg.DisplayName, model.Controls.Names[Formats.Jpeg.Id]);
    }

    [Fact]
    public void UniversalAcceptCoversEverySourceExtension()
    {
        var model = CreateModel();
        model.OnGet(null, null);

        Assert.Contains(".png", model.AllSourceExtensions);
        Assert.Contains(".jpeg", model.AllSourceExtensions);
        Assert.Contains(".md", model.AllSourceExtensions); // txt alias
        Assert.DoesNotContain(".ico", model.AllSourceExtensions); // ICO is write-only, never a source
    }

    [Fact]
    public void GetWithUnknownFromRestartsAtRoot()
    {
        var result = CreateModel().OnGet("zip", "pdf");

        Assert.Equal("/converter", Assert.IsType<RedirectResult>(result).Url);
    }

    [Fact]
    public void GetWithToEqualToFromClearsTarget()
    {
        var result = CreateModel().OnGet("docx", "docx");

        Assert.Equal("/converter/docx", Assert.IsType<RedirectResult>(result).Url);
    }

    [Fact]
    public void GetWithoutTargetRendersWithTargetCleared()
    {
        var model = CreateModel();

        var result = model.OnGet("docx", null);
        Assert.Equal("PageResult", result.GetType().Name);
        Assert.NotNull(model.Controls);
        Assert.Equal(Formats.Docx.Id, model.From!.Id);
        Assert.Null(model.To);
        Assert.Null(model.Route);
    }

    [Fact]
    public void GetWithValidPairRendersActiveRoute()
    {
        var model = CreateModel();

        var result = model.OnGet("pdf", "docx");
        Assert.Equal("PageResult", result.GetType().Name);
        Assert.NotNull(model.Controls);
        Assert.NotNull(model.Route);
        Assert.Equal("pdf", model.From!.Id);
        Assert.Equal("docx", model.To!.Id);
    }

    [Fact]
    public void GetWithImagePairRendersFamilyRoute()
    {
        var model = CreateModel();

        var result = model.OnGet("png", "jpg");
        Assert.Equal("PageResult", result.GetType().Name);
        Assert.NotNull(model.Route);
        // The client data carries the compat map the "to" dropdown rebuilds from.
        Assert.Contains(Formats.Jpeg.Id, model.Controls!.Compat[Formats.Png.Id]);
    }

    [Fact]
    public void SourceLabelNamesTheFamilyNotTheConcreteFormat()
    {
        // The heading/tab title stay family-level: a routed pair is only a
        // starting point, so no concrete format is shown before the visitor
        // picks one (and converter.js never rewrites the label afterwards).
        var model = CreateModel();

        Assert.Equal("a file", model.SourceLabel); // landing: nothing chosen yet
        model.OnGet("png", "jpg");
        Assert.Equal("Image", model.SourceLabel);  // family label, not "PNG"
        // The client-side heading rewrite uses the same family map: members
        // are keyed by id, standalone formats (SVG) are absent so the script
        // falls back to their own display name.
        Assert.Equal("Image", model.Controls!.Families[Formats.Png.Id]);
        Assert.Equal("Document", model.Controls.Families[Formats.Docx.Id]);
        Assert.False(model.Controls.Families.ContainsKey(Formats.Svg.Id));
        model.OnGet("docx", null);
        Assert.Equal("Document", model.SourceLabel);
        model.OnGet("svg", null);
        Assert.Equal("SVG", model.SourceLabel);    // standalone: no family, own name
    }

    [Fact]
    public async Task SoftDisabledPdfRoutesAreInvisibleToThePage()
    {
        // Mirrors the production wiring: the PDF return routes stay
        // registered but soft-disabled, while document -> PDF is offered.
        var settings = new ConverterSettings();
        var registry = new ConversionRegistry([
            new ConversionRoute(
                Formats.Documents, Formats.Pdf,
                new DocumentTranscodeConverter(new LibreOfficeRunner(settings))),
            new ConversionRoute(Formats.Pdf, Formats.Docx, new PdfToDocxConverter(settings)) { Disabled = true },
            new ConversionRoute(Formats.Pdf, Formats.Txt, new PdfToTextConverter(settings)) { Disabled = true },
        ]);
        var model = new IndexModel(registry, settings, NullLogger<IndexModel>.Instance)
        {
            PageContext = new PageContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor())),
        };

        // PDF is no longer a source format: deep links restart at the landing
        // page instead of rendering the disabled pair.
        Assert.Equal("/converter", Assert.IsType<RedirectResult>(model.OnGet("pdf", "docx")).Url);

        // A hand-crafted POST never reaches the disabled converters: assert
        // the registry's rejection message, not just the 400 — "no file
        // chosen" is also a 400 and would keep this test green even if the
        // route were re-enabled.
        var disabledPost = Assert.IsType<BadRequestObjectResult>(
            await model.OnPostAsync("pdf", "docx", null));
        Assert.Contains("not supported", disabledPost.Value!.ToString());

        // The document -> PDF export is unaffected, and PDF stays a target.
        Assert.Equal("PageResult", model.OnGet("docx", null).GetType().Name);
        Assert.Contains(Formats.Pdf.Id, model.Controls!.Targets.Select(f => f.Id));

        // .pdf is not a source anymore, so it never appears in the accept=
        // list the dropzone renders.
        Assert.DoesNotContain(".pdf", model.AllSourceExtensions.Split(','));
    }

    [Fact]
    public void GetWithCrossDomainPairIsRejected()
    {
        // docx -> png has no route at all.
        var result = CreateModel().OnGet("docx", "png");

        Assert.Equal("/converter/docx", Assert.IsType<RedirectResult>(result).Url);
    }

    [Fact]
    public void PostWithUnknownPairIsRejected()
    {
        var result = CreateModel().OnPostAsync("zip", "pdf", null).Result;

        Assert.Equal(400, Assert.IsType<BadRequestObjectResult>(result).StatusCode);
    }

    [Fact]
    public void PostWithoutFormatsIsRejected()
    {
        // Landing/from-only pages render the same form, but its action is
        // only rewritten by JS once both formats are chosen; a formatless
        // POST (e.g. stale no-JS submit) must not reach a converter.
        var result = CreateModel().OnPostAsync(null, null, null).Result;

        Assert.Equal(400, Assert.IsType<BadRequestObjectResult>(result).StatusCode);
    }

    [Fact]
    public void PostWithoutFileIsRejected()
    {
        var result = CreateModel().OnPostAsync("pdf", "docx", null).Result;

        Assert.Equal(400, Assert.IsType<BadRequestObjectResult>(result).StatusCode);
    }

    [Fact]
    public void PostOverUploadCapIsRejected()
    {
        var model = CreateModel(new ConverterSettings { MaxUploadBytes = 10 });
        var file = new FakeFile("big.pdf", new byte[11]);

        var result = model.OnPostAsync("pdf", "docx", file).Result;

        Assert.Equal(400, Assert.IsType<BadRequestObjectResult>(result).StatusCode);
    }

    [Fact]
    public void PostWithWrongExtensionIsRejected()
    {
        var file = new FakeFile("notes.docx", TestFiles.BuildDocx("wrong slot"));

        var result = CreateModel().OnPostAsync("pdf", "docx", file).Result;

        Assert.Equal(400, Assert.IsType<BadRequestObjectResult>(result).StatusCode);
    }

    [Fact]
    public async Task PostWithValidPdfReturnsDocxFile()
    {
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // PDF fixture generation depends on LibreOffice.
        }

        var pdf = await TestFiles.BuildPdfAsync("Page model upload smoke test.");
        var file = new FakeFile("report.pdf", pdf);
        var model = CreateModel();

        var result = Assert.IsType<FileStreamResult>(await model.OnPostAsync("pdf", "docx", file));

        Assert.Equal(Formats.Docx.ContentType, result.ContentType);
        Assert.Contains("report.docx", model.Response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task PostWithValidPngReturnsJpeg()
    {
        var file = new FakeFile("pic.png", TestFiles.BuildRasterImage("png"));
        var model = CreateModel();

        var result = Assert.IsType<FileStreamResult>(await model.OnPostAsync("png", "jpg", file));

        Assert.Equal(Formats.Jpeg.ContentType, result.ContentType);
        Assert.Contains("pic.jpg", model.Response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task PostAcceptsExtensionAliases()
    {
        // photo.jpeg must be accepted for the "jpg" source (alias extension).
        var file = new FakeFile("photo.jpeg", TestFiles.BuildRasterImage("jpg"));
        var model = CreateModel();

        var result = Assert.IsType<FileStreamResult>(await model.OnPostAsync("jpg", "png", file));

        Assert.Equal(Formats.Png.ContentType, result.ContentType);
    }

    [Theory]
    [InlineData("notes.md")]
    [InlineData("notes.log")]
    public async Task PostAcceptsTextExtensionAliases(string fileName)
    {
        // .md/.log uploads must be accepted for the "txt" source (aliases).
        if (!TestFiles.LibreOfficeAvailable)
        {
            return; // txt→PDF conversion depends on LibreOffice.
        }

        var file = new FakeFile(fileName, "Hello, alias."u8.ToArray());

        var result = Assert.IsType<FileStreamResult>(await CreateModel().OnPostAsync("txt", "pdf", file));

        Assert.Equal(Formats.Pdf.ContentType, result.ContentType);
    }

    [Fact]
    public async Task PostWithDisguisedExecutableIsRejected()
    {
        // A disallowed extension never reaches a converter, even for "txt".
        var file = new FakeFile("x.exe", new byte[] { 1, 2, 3 });

        var result = Assert.IsType<BadRequestObjectResult>(
            await CreateModel().OnPostAsync("txt", "pdf", file));

        Assert.Equal(400, result.StatusCode);
    }
}
