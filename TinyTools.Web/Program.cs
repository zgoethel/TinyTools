using Microsoft.AspNetCore.Http.Features;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();

// Converter settings. MaxUploadBytes (default 1 GB) also raises Kestrel's and
// the form binder's request-size limits, which default far below 1 GB.
var converterSettings = builder.Configuration
    .GetSection(ConverterSettings.SectionName)
    .Get<ConverterSettings>() ?? new ConverterSettings();
if (converterSettings.ImageMaxPixels <= 0)
{
    // A zero/negative budget would reject every image; fall back to default.
    converterSettings.ImageMaxPixels = new ConverterSettings().ImageMaxPixels;
}
builder.Services.AddSingleton(converterSettings);
// Multipart framing adds bytes on top of the file itself, so the server-side
// limits get headroom; the page model enforces the exact per-file cap.
var requestSizeHeadroom = 64 * 1024;
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = converterSettings.MaxUploadBytes + requestSizeHeadroom);
builder.WebHost.ConfigureKestrel(options =>
    options.Limits.MaxRequestBodySize = converterSettings.MaxUploadBytes + requestSizeHeadroom);

// Converters and the central registry. Registering a ConversionRoute here is
// all a new tool needs to appear in the /converter UI and backend.
builder.Services.AddSingleton<LibreOfficeRunner>();
builder.Services.AddSingleton<PotraceRunner>();
builder.Services.AddSingleton<DocxToPdfConverter>();
builder.Services.AddSingleton<PdfToDocxConverter>();
builder.Services.AddSingleton<ImageTranscodeConverter>();
builder.Services.AddSingleton<SvgToRasterConverter>();
builder.Services.AddSingleton<RasterToSvgConverter>();
// The /resize tool is not a from->to conversion, so it sits outside the
// registry; it shares the raster plumbing and upload limits.
builder.Services.AddSingleton<ImageResizeService>();
builder.Services.AddSingleton(sp => new ConversionRegistry(
[
    new ConversionRoute(Formats.Docx, Formats.Pdf, sp.GetRequiredService<DocxToPdfConverter>()),
    new ConversionRoute(Formats.Pdf, Formats.Docx, sp.GetRequiredService<PdfToDocxConverter>()),
    // One family route covers every raster x raster pair (self-pairs like
    // PNG -> PNG are dropped by the registry); SVG gets its own one-way pair.
    new ConversionRoute(Formats.RasterImages, Formats.RasterImages, sp.GetRequiredService<ImageTranscodeConverter>()),
    new ConversionRoute(Formats.Svg, Formats.RasterImages, sp.GetRequiredService<SvgToRasterConverter>()),
    new ConversionRoute(Formats.RasterImages, Formats.Svg, sp.GetRequiredService<RasterToSvgConverter>()),
]));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

app.Run();
