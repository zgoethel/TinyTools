using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using TinyTools.Web.Pages.Resize;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;
using Xunit;

namespace TinyTools.Tests;

/// <summary>
/// Covers the /resize page model: upload cap, mode/format parsing into a
/// service request, and the download naming on the happy path.
/// </summary>
public class ResizePageModelTests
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
        return new IndexModel(
            new ImageResizeService(converterSettings),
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
        var result = await CreateModel().OnPostAsync(null, "percent", null, null, true, "50", null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostOverUploadCapIsRejected()
    {
        var model = CreateModel(new ConverterSettings { MaxUploadBytes = 100 });
        var file = new FakeFile("photo.png", new byte[101]);

        var result = await model.OnPostAsync(file, "percent", null, null, true, "50", null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostWithUnknownModeIsRejected()
    {
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png"));

        var result = await CreateModel().OnPostAsync(file, "diagonal", null, null, true, null, null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostWithUnparseablePercentIsRejected()
    {
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png"));

        var result = await CreateModel().OnPostAsync(file, "percent", null, null, true, "wide", null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostWithBadFileSizeUnitIsRejected()
    {
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png"));

        var result = await CreateModel().OnPostAsync(
            file, "filesize", null, null, true, null, "10", "gigabytes", null);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PostWithUnknownOutputFormatIsRejected()
    {
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png"));

        var result = await CreateModel().OnPostAsync(file, "percent", null, null, true, "50", null, null, "exr");

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task PercentResizeDownloadsResizedPngNamedAfterDimensions()
    {
        var model = CreateModel();
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png", 100, 80));

        var result = await model.OnPostAsync(file, "percent", null, null, true, "50", null, null, null);

        var fileResult = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("image/png", fileResult.ContentType);
        Assert.Contains("photo-50x40.png",
            model.HttpContext.Response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task FormatSwitchDownloadsTheRequestedExtension()
    {
        var model = CreateModel();
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png", 100, 80));

        var result = await model.OnPostAsync(file, "dimensions", "40", "40", true, null, null, null, "jpg");

        var fileResult = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("image/jpeg", fileResult.ContentType);
        Assert.Contains("photo-40x32.jpg",
            model.HttpContext.Response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public async Task ServiceErrorsComeBackAsBadRequestJson()
    {
        var model = CreateModel();
        var file = new FakeFile("photo.png", TestFiles.BuildRasterImage("png", 100, 80));

        // unlocked aspect ratio without a height: service-level validation error
        var result = await model.OnPostAsync(file, "dimensions", "40", null, false, null, null, null, null);

        Assert.IsType<BadRequestObjectResult>(result);
    }
}
