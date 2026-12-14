using Microsoft.AspNetCore.Http.Features;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.Converters;
using TinyTools.Web.Tools.PdfFormEditor;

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

if (converterSettings.PdfMaxPages <= 0)
{
    // Same foot-gun as the pixel budget: a zero/negative page limit would
    // reject every PDF (the /pdf-editor page-count guard and the PDF
    // converters).
    converterSettings.PdfMaxPages = new ConverterSettings().PdfMaxPages;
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
builder.Services.AddSingleton<DocumentTranscodeConverter>();
builder.Services.AddSingleton<PdfToDocxConverter>();
builder.Services.AddSingleton<PdfToTextConverter>();
builder.Services.AddSingleton<ImageTranscodeConverter>();
builder.Services.AddSingleton<SvgToRasterConverter>();
builder.Services.AddSingleton<RasterToSvgConverter>();
// The /resize tool is not a from->to conversion, so it sits outside the
// registry; it shares the raster plumbing and upload limits.
builder.Services.AddSingleton<ImageResizeService>();
// The PDF form editor is likewise not a from->to conversion; it shares the
// upload limits and the PdfMaxPages page-count guard.
builder.Services.AddSingleton<PdfFormEditorService>();
builder.Services.AddSingleton(sp => new ConversionRegistry(
[
    // One family route covers every document x document pair (doc, DOCX,
    // ODT, RTF, TXT; self-pairs dropped) plus every document -> PDF export;
    // PDF stays outside the family like SVG does for images: parsing PDF
    // back is best-effort text only, hence the two explicit return routes.
    // The return routes are soft-disabled (Disabled = true): the converters
    // and their registrations stay wired, but the pairs are hidden from the
    // UI and rejected until the flag is flipped back deliberately.
    new ConversionRoute(Formats.Documents, Formats.Pdf, sp.GetRequiredService<DocumentTranscodeConverter>()),
    new ConversionRoute(Formats.Documents, Formats.Documents, sp.GetRequiredService<DocumentTranscodeConverter>()),
    new ConversionRoute(Formats.Pdf, Formats.Docx, sp.GetRequiredService<PdfToDocxConverter>()) { Disabled = true },
    new ConversionRoute(Formats.Pdf, Formats.Txt, sp.GetRequiredService<PdfToTextConverter>()) { Disabled = true },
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
