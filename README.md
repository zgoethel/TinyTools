![TinyTools — suite of small tools and file converters](TinyTools.Web/wwwroot/images/readme-header.png)

[![Release](https://img.shields.io/github/v/release/zgoethel/TinyTools?style=flat-square&color=3e6e64)](https://github.com/zgoethel/TinyTools/releases)
[![Tests](https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/zgoethel/TinyTools/badges/coverage.json&query=%24.tests&label=tests&style=flat-square)](https://github.com/zgoethel/TinyTools/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/badge/dynamic/json?url=https://raw.githubusercontent.com/zgoethel/TinyTools/badges/coverage.json&query=%24.lineCoverage&suffix=%25&label=coverage&color=3e6e64&style=flat-square)](https://github.com/zgoethel/TinyTools/actions/workflows/ci.yml)

## Quick start (Docker)

The simplest way to run TinyTools — the image carries everything (headless
LibreOffice, potrace, fonts), so no host dependencies are needed:

```bash
docker compose up --build       # serves http://localhost:8080
```

Prebuilt images are published to the GitHub Container Registry with every
[release](https://github.com/zgoethel/TinyTools/releases) (cut automatically on
each merge to `main`), versioned `YYYY.MM.DD.N` by merge date, plus a rolling
`latest`:

```bash
docker pull ghcr.io/zgoethel/tinytools:latest
docker run -p 8080:8080 ghcr.io/zgoethel/tinytools:latest
```

## Running from source

Requires the **.NET 10 SDK**. The app itself is plain ASP.NET Core and runs
anywhere .NET does; two optional host tools unlock the converters that need
them. Without them, those conversions fail with an actionable error while
everything else keeps working:

| Dependency | Powers | Install (auto-probed locations) |
|---|---|---|
| LibreOffice | document ⇄ document (DOCX, DOC, ODT, RTF, TXT), document → PDF | macOS: `brew install --cask libreoffice` (probed at `/Applications/LibreOffice.app/Contents/MacOS/soffice`); Debian/Ubuntu: `apt-get install libreoffice-writer-nogui fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea` (probed at `/usr/bin/soffice` and friends) |
| potrace | raster → SVG | Ubuntu/Debian: `apt-get install potrace`; macOS: `brew install potrace` (also probed at `/opt/homebrew/bin`, `/usr/local/bin`, `~/.local/bin`) |

Windows is not exercised by the project; if your executables are not on `PATH`,
point `Converter:LibreOfficePath` / `Converter:PotracePath` at them (see
[Converter settings](#converter-settings-appsettingsjson)).

The **PDF form editor** (`/pdf-editor`) additionally needs its pdf.js
assets in `wwwroot/lib/pdfjs` — they are no longer committed but installed
from npm (pinned in `package.json`) by `npm ci`, whose postinstall script
copies exactly the runtime files into place. That needs Node.js 22.13+
(`nvm install --lts` gets you there); the Docker image and CI do it
automatically. Without this step every other tool still works — only
`/pdf-editor` fails to load.

```bash
npm ci                                     # once, for /pdf-editor's pdf.js
dotnet run --project TinyTools.Web        # http://localhost:5049
dotnet run --project TinyTools.Web --launch-profile https   # https://localhost:7273
```

Build and test:

```bash
dotnet build TinyTools.slnx
dotnet test TinyTools.slnx
```

Tests that depend on LibreOffice skip themselves when it is not installed, so
the suite passes on a bare SDK machine.

## Platform Specifications

- **.NET SDK:** 10.0 (target framework `net10.0`; SDK 10.0.404 is used locally)
- **Web:** ASP.NET Core Razor Pages (`.cshtml`) with Bootstrap 5 / jQuery from the
  default template — intentionally simple, no SPA framework or JS build step
- **Tests:** xUnit
- **Solution format:** `.slnx` (the XML solution format introduced with .NET 10;
  requires SDK 10+ or a recent Visual Studio)
- **Storage/DB:** none — tools are stateless converters

## Docker image

The container listens on plain HTTP on port 8080 (TLS is expected to be
terminated by an upstream reverse proxy, if any), built for `linux/amd64`.
The image is multi-stage (`sdk:10.0` build → `aspnet:10.0` runtime); the
compose file builds it from the repo root. The runtime installs headless
LibreOffice (plus metric-compatible fonts) so DOCX→PDF works in the container,
and `potrace` for raster→SVG.

## Converters

Available conversions (home page lists them; all live under `/converter/{from}/{to}`):

| Conversion | Powered by | Notes |
|---|---|---|
| document ⇄ document (DOCX, DOC, ODT, RTF, TXT) | headless LibreOffice | one route covers every member pair; TXT is lossy both directions (formatting collapses going out, long lines get wrapped coming in); TXT also accepts `.md`, `.text`, `.log`, `.asc` uploads |
| document → PDF | headless LibreOffice | requires LibreOffice on the host (macOS: `brew install --cask libreoffice`); the app auto-probes `/Applications/LibreOffice.app/...`, PATH and standard Linux locations |
| raster → raster (PNG, JPEG, WebP, GIF, BMP, TIFF) | Magick.NET (in-process) | one route covers every member pair; animated GIFs stay animated when the target is GIF (otherwise all frames flatten onto white); transparent sources are composited onto white for JPEG/BMP/TIFF |
| SVG → raster | Svg.Skia (in-process) | huge viewports are scaled down to `ImageMaxPixels` instead of rejected; SVG `<text>` only renders with fonts installed on the host |
| raster → SVG | potrace subprocess | color vectorization: uploads are quantized to ≤12 flat color layers, each traced by its own potrace pass and stacked as filled paths; photos become posterized blobs. Needs `potrace` on the host (Ubuntu: `apt-get install potrace`, macOS: `brew install potrace`) |

The PDF → DOCX / TXT return routes are currently **soft-disabled** due to lackluster results; the
converters (PdfPig + Open XML, in-process) and their registrations stay in
the code behind a registry flag, but no home tile, conversion option, or
endpoint offers them at this time.

### Converter settings (`appsettings.json`)

```json
"Converter": {
  "MaxUploadBytes": 1073741824,
  "LibreOfficePath": "",
  "LibreOfficeTimeoutSeconds": 120,
  "PotracePath": "",
  "PotraceTimeoutSeconds": 120,
  "ImageMaxPixels": 50000000,
  "PdfMaxPages": 1000
}
```

- `MaxUploadBytes` — upload cap for converter pages (default 1 GB); it also
  raises Kestrel's and the form binder's request-size limits.
- `LibreOfficePath` — optional explicit path to the `soffice` executable;
  empty means probe the well-known locations.
- `LibreOfficeTimeoutSeconds` — per-conversion timeout for the LibreOffice
  subprocess.
- `PotracePath` — optional explicit path to the `potrace` executable; empty
  means probe the well-known locations (incl. `~/.local/bin/potrace`).
- `PotraceTimeoutSeconds` — per-trace timeout for the potrace subprocess.
- `ImageMaxPixels` — decompression-bomb guard for image conversions: the max
  total pixels (all frames counted) an upload may expand to (default 50 MP).
  SVG→raster scales huge viewports down to this budget instead of failing.
- `PdfMaxPages` — page-count guard for the PDF return routes (currently
  soft-disabled): PDFs with more pages than this are rejected before parsing
  (default 1000).

## Image resize (`/resize`)

A separate tool at `/resize` resizes any raster image format ImageMagick can
read. Output format is selectable among PNG, JPEG, WebP, GIF, BMP, TIFF and
ICO (defaults to the source format, falling back to PNG when that cannot be
written back). Three modes:

- **Dimensions** — set a target width and/or height; choosing a file fills in
  its current size, and the *aspect-ratio lock* checkbox (on by default)
  mirrors your edits to the other box so the image is fitted, not stretched.
- **Percent** — scale by a percentage (enlargement allowed, up to the
  `ImageMaxPixels` budget); the page previews the resolution, e.g.
  `400x300 -> 200x150`.
- **Maximum file size** — enter a size in KB/MB and the result never exceeds
  it; an upload already smaller than the maximum (with the format unchanged)
  is returned as-is. Otherwise the tool searches quality (JPEG/WebP) and then
  scale until the output fits, re-encoding and stripping metadata. The page
  tells you which case applies before you submit. Animated GIFs keep their
  frames; ICO output is capped at 256x256.

## PDF form editor (`/pdf-editor`)

A WYSIWYG editor for adding fillable form fields to an existing PDF — no
desktop PDF software needed. Upload a PDF, the page renders it (pdf.js), and
you place elements directly on the document:

- **Text fields**, **checkboxes**, **radio groups** and **dropdowns** — drag
  a box or click to drop the default size, then fine-tune everything
  (name, value/options, font size, color, exact X/Y/W/H) in the property
  panel. Radio options with the same group name form one group; each new
  radio joins the most recently added radio's group, so consecutive
  placements build one option list. Text fields have a **placeholder**
  option: the text is drawn inside the field in gray as a hint but is
  *not* stored as the field's value, so fillers can type straight over it
  without selecting and deleting anything first.
- **Sticky notes** (classic 24×24 pt icon by default, resizable; the note
  text is written into the annotation and marked *open*, so viewers show
  it right away instead of hiding it behind the icon) and **page text**
  (multiline text drawn onto the page).
- Move, resize and delete placed elements (drag to move, corner handle to
  resize, `Delete` key removes the selection); zoom (25–400%) and page
  navigation included. Rotated pages (`/Rotate 90` etc.) are fully
  supported.
- The icon toolbar above the page has a **grid toggle** (10 pt snapping grid
  with an optional visible overlay) and elements **snap to each other** —
  edges and centers of other elements on the same page light up dashed
  alignment guides as you drag/resize. Hold `Ctrl`/`Cmd` during a drag to
  ignore all snapping.

**Download** posts the upload plus your element list; the server
writes real AcroForm widgets (standard fields — they work in Acrobat,
Chrome, Firefox; see the viewer caveat below), the annotations and the
page text, and returns `<name>-edited.pdf` as a download. Everything runs
in-process (PdfSharp, MIT); the PDF never leaves the server except as the
download.

Limitations: this tool **adds** elements — it does not edit or remove
content that is already in the PDF (including pre-existing form fields,
which are left untouched), appearances use the built-in Helvetica font
(no embedding) so text must be Western-script (page text with other
characters is rejected), PDFs over 1000 pages are rejected by the same
guard the other PDF tools use (even when you added nothing), and
encrypted PDFs are rejected. Open the result in **Acrobat, Chrome or
Firefox** to see and fill the fields — macOS Preview does not render
AcroForm widgets at all. Viewers that regenerate a field's appearance
from its (empty) value while you type may drop the gray placeholder
hint at that moment; pdf.js's interactive form mode (Firefox) ignores
appearance streams entirely, so it shows the hint only until you focus
the field.
