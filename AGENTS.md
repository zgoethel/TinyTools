# Agent Notes

Working notes for anyone (human or AI) changing this codebase. Read this before
touching the project. See README.md for user-facing setup.

## Layout at a glance

- `TinyTools.slnx` — solution in the new .NET 10 XML solution format (not `.sln`).
- `TinyTools.Web/` — ASP.NET Core Razor Pages app. All tools are pages under
  `TinyTools.Web/Pages/` (one page + page-model class per tool); shared layout
  in `Pages/Shared/_Layout.cshtml`. Page-top headers use the shared
  `.page-title` class (`wwwroot/css/site.css`, Bootstrap h3 sizing) instead of
  ad-hoc h1–h6 utility sizing classes.
- `TinyTools.Web/Tools/` — converter core, all plain C# (no MVC references):
  `ConversionRegistry` is the centralized from→to mapping (it drives both the
  `/converter` UI and the POST handlers); route endpoints are either a
  concrete `ConversionFormat` or a `ConversionFamily` of interchangeable
  formats (raster⇄raster and document⇄document are ONE family route
  each instead of N×N pair routes); converters receive a
  `ConversionContext(From, To)` so one handler knows the concrete pair, and
  `ConversionRoute.RepresentativePair()` expands a family route to the
  concrete pair used by the home-page card links. A route can be
  **soft-disabled** with `ConversionRoute.Disabled`: it stays registered
  (converter code and duplicate/self-pair validation intact) but is excluded
  from `Routes`/`AllFormats` and every source/target query and `Find`, so it
  is invisible to the UI and rejected on POST — flip the flag back to
  re-offer it. The PDF→DOCX and PDF→TXT return routes are currently
  soft-disabled this way (the converters stay wired).
  `ConversionRegistry.FamilyFor` maps a format to the family that covers
  it on some offered route's **from**-side (null when it stands alone) —
  the family-level label behind the /converter heading.
  `ConversionRegistry.ExtensionIndex` maps every source-format extension
  (aliases included) to its format id — the client-side detection data for
  `/converter` pages. Format extensions are lowercase and
  dot-prefixed by convention; home-page tile descriptions render them
  directly (".pdf → .docx", families as ".docx/.doc/… → .pdf").
  `IConverter` implementations live in
  `Tools/Converters/`:
  `RasterToolkit` is the shared Magick.NET decode/encode plumbing (with the
  pixel-budget guard), `DocumentTranscodeConverter` handles every
  doc/docx/odt/rtf/txt pair plus →PDF via `LibreOfficeRunner` (headless
  `soffice`; one extension-generic run, TXT output pins the
  `txt:Text (encoded):UTF8` filter), `PdfTextExtractor` is the shared PdfPig
  paragraph reconstruction behind PDF→DOCX and PDF→TXT,
  `RasterColorLayers` reduces raster uploads to ≤12 flat-color PBM masks
  for the color raster→SVG path (null = classic monochrome pass), and
  `PotraceRunner` (in `Tools/`, not `Tools/Converters/`) shells out to
  `potrace` for raster→SVG;
  `ConverterSettings` binds the `Converter` section of appsettings.
- `TinyTools.Web/Pages/Converter/` — one dynamic page, route
  `{from?}/{to?}`; layout is a dropzone on top with the "Convert to"
  dropdown below it (both inside the universal form).
  `_ConverterControls.cshtml` is gone — `_ConverterLayout.cshtml` renders
  `@RenderBody()` + the `#converterData` JSON block + converter.js (the
  layout reads the page model's `Controls` snapshot: target options + the
  client-side detection data). The source format has NO dropdown: it is
  memory-only in `wwwroot/js/converter.js` (the `fromFormat` variable),
  seeded from the JSON block's `from` (the routed URL pre-fill) and then set
  by drop detection; there is no swap button either.
  Every page state — landing (`/converter`, no `from`), from-only, and routed
  pairs — renders the SAME universal dropzone/form: dropping a file detects
  the source format from its extension via `exts` in the JSON block,
  rebuilds the `to` dropdown from `compat`/`names`, and re-aims the form at
  `/converter/{from}/{to}` — no navigation, no re-upload; a chosen `to` only
  survives when it is still a valid target for the detected source. The
  routed URL (home tiles link to representative pairs) is the initial
  pre-fill only; as the selection changes the address bar mirrors the
  on-screen pair via `history.replaceState` (format ids, no history
  entries). The h1/tab title name the source *family*, never a concrete
  format: `IndexModel.SourceLabel` renders the initial value (routed
  format through `ConversionRegistry.FamilyFor`, the format's own name
  when it stands alone; landing = "Convert a file" / "File converter"),
  and drop detection rewrites both client-side (`updateHeadings`, using
  the `families` map in the JSON block — same family-or-own-name rule).
  Target picks never affect the heading/title. The
  tag-helper-rendered action seeds the initial submit URL until JS rewrites
  it, and the FormTagHelper injects the antiforgery token; the submit button
  ships server-side disabled, so conversion requires JS (as before this
  feature). The form keeps `asp-page="/Converter/Index"` + `asp-route-*` for
  the initial action URL (JS rewrites it); the antiforgery token itself is
  injected by the FormTagHelper into **every** server-rendered
  `<form method="post">` — verified on `/resize` and `/pdf-editor`, whose
  plain forms carry the token and accept `fetch(..., { body: new FormData(form) })`.
- `TinyTools.Web/wwwroot/fonts/` — self-hosted brand fonts: latin variable-weight
  woff2 subsets of **Space Grotesk** (titles: `.page-title`, `.navbar-brand`) and
  **Source Sans 3** (body), both OFL (license files shipped alongside), plus
  `@font-face` declarations in `site.css`. No third-party font CDNs — keep it
  that way (containerized app, no external calls).
- Brand assets: `wwwroot/favicon.svg` is the source of truth for the mark
  (eucalyptus squircle + off-white "T"); `wwwroot/favicon.ico` (16/32/48) and
  `wwwroot/images/readme-header.png` (README banner) are rendered derivatives
  of the same geometry (Pillow + the Space Grotesk TTF from google/fonts) —
  if you tweak the mark, re-render both. Brand colors live in `site.css`
  `:root` tokens (`--tt-accent` #3e6e64 eucalyptus, `--tt-paper` #fbfaf8,
  `--tt-ink` #24312e) and are pushed into Bootstrap via `--bs-*` overrides;
  there is exactly one accent — don't add a second hue.
- `TinyTools.Web/wwwroot/lib/` — **entirely generated, nothing vendored**:
  git-ignored and .dockerignored; `npm ci` at the repo root installs the
  exact-pinned packages (root `package.json`) and the postinstall hook runs
  `scripts/copy-pdfjs.mjs` + `scripts/copy-bootstrap.mjs`.
  **Bootstrap** (5.3.3, MIT) is copied min-only (`dist/css/bootstrap.min.css`,
  `dist/js/bootstrap.bundle.min.js` — the BUNDLE variant carries Popper — and
  LICENSE renamed to `LICENSE.txt` for the licenses-modal link) into the
  `dist/…` paths `_Layout.cshtml` already references; the package's
  unminified/maps/RTL files are never served and stay out of git.
  **jQuery and the jquery-validation stack are GONE** (deleted, not npm-ified):
  Bootstrap 5 needs no jQuery, every app script is vanilla, no page used
  `data-val` attributes and `_ValidationScriptsPartial.cshtml` was referenced
  by nothing — the template's dead weight. Bumping a lib = change the pin in
  `package.json`, `npm install`, commit the refreshed `package-lock.json`.
  pdf.js: `lib/pdfjs/` is the layout `pdf-editor.js` expects —
  `build/pdf.min.mjs` + `build/pdf.worker.min.mjs` renamed to the top level,
  plus whole `cmaps/`/`standard_fonts/`/`wasm/` dirs (wasm/ carries the decoder
  LICENSE files next to the binaries — keep copying it whole) and the LICENSE.
  pdfjs-dist (6.5.438, Apache-2.0) needs Node ≥ 22.13, hence the dedicated
  Docker **webassets** stage (node:24-slim, placed above `build` — BuildKit
  refuses forward refs) running the same `npm ci`; the build stage copies the
  whole assembled `wwwroot/lib` dir in before publish. The
  `lib/** linguist-vendored` rule in `.gitattributes` is now only a guard
  against hand-re-vendoring.
- Footer: copyright + a static "Open-source licenses" modal (plain markup in
  `_Layout.cshtml`, Bootstrap modal only — no new deps). Keep the component
  list in sync when dependencies or container tools change.
- `/resize` is NOT a conversion route (the registry has no X→X routes and
  `ConversionContext` carries no size params): `Pages/Resize/` +
  `Tools/Converters/ImageResizeService.cs` (singleton, its own
  `SemaphoreSlim(1,1)` gate) implement Dimensions (with aspect lock),
  Percent and FileSize modes; output formats come from `Formats.ResizeTargets`,
  input accepts any raster ImageMagick identifies (ICO is write-only — see
  quirks), client behaviour in
  `wwwroot/js/resize.js`. Layout: the form + result alerts sit in the
  shared `.tool-form` column (`site.css`, max-width 34rem) so every control
  shares the same edges; the mode radios are real `input[name="mode"]`
  radios styled as a `btn-group` segmented control (`btn-check`), which
  resize.js drives unchanged. FileSize mode means "at most": an upload already
  under the maximum (with format unchanged) is returned byte-identical
  (no-op); otherwise it searches quality (jpg/webp only) then scale (longest
  side never below 16px), stripping metadata. The JS probes the picked image
  (dimensions/aspect prefill, live aspect-lock sync, percent previews,
  fit hints).
- `/pdf-editor` is NOT a conversion route either: a WYSIWYG editor that adds
  AcroForm fields (text, checkbox, radio groups, dropdown), sticky notes and
  page text to an uploaded PDF. `Pages/PdfEditor/` is a thin adapter over the
  singleton `PdfFormEditorService` (`Tools/PdfFormEditor/`, its own static
  `SemaphoreSlim(1,1)` gate); `PdfFormElements.cs` holds the element DTOs +
  the hostile-input parser/validation, `PdfFormEditorService.cs` the
  PdfSharp writing (hand-built widget dictionaries — PdfSharp's own AcroForm
  classes are read/fill-only). Every widget must be listed in **both**
  `/AcroForm/Fields` and its page's `/Annots` (`AttachWidgetToPage` adds the
  raw reference to `page.Elements` — `PdfPage.Annotations` wraps the same
  array, so it coexists with notes added via the typed collection); a widget
  that lives only in `/Fields` is invisible to every real viewer (pdf.js,
  PDFium, Acrobat) even though PdfPig-based tests stay green — that exact
  orphaning broke field visibility once, and `Widgets_AreListedInPageAnnots`
  is the regression test. The client is `wwwroot/js/pdf-editor.js` +
  **pdf.js** from npm (`pdfjs-dist`, generated into `wwwroot/lib/pdfjs/` by
  `npm ci` — see the `wwwroot/lib/` bullet; ESM-only min bundles +
  `cmaps/`/`standard_fonts/`/`wasm/`, Apache-2.0, license file copied
  alongside) rendering into a canvas with a DOM overlay for
  drag-create/move/resize and a per-kind property panel. Coordinate
  convention everywhere: element `(x, y)` is the **bottom-left of the box in
  unrotated PDF user space**; rotation is always a multiple of 90°, handled
  via `viewport.convertToViewportPoint`/`convertToPdfPoint` (the overlay box
  math normalizes the two converted corners with min/max — a naive
  `br - tl` goes negative under 90/270° — and resize anchors the display
  top-left corner, whose user-space identity depends on the rotation).
  Failed renders are a first-class state: `renderFailed` nulls the
  viewport/page proxies and clears the overlay, so a blank canvas means an
  inert editor (no edits riding on an invisible page); `renderOverlay`,
  pointermove and the X/Y input bounds each guard against null proxies,
  and `loadFile` nulls the proxies at commit time (not just on rollback)
  so the pointer guard's null check really does block the stale-document
  window. The Enter-key guard blocks implicit submit for every focused
  control except TEXTAREA/BUTTON. The file input is cleared right after
  selection (re-picking the same file must fire `change`), so the
  download POST explicitly `body.set('file', state.file, …)` —
  `FormData(form)` silently omits an empty file input and the server
  would 400 with "Choose a PDF to edit first."
  Quirks: radio buttons are written parent/kids (parent `/FT /Btn` + `/Ff
  32768` + `/T` group + `/V`, kids with `/Parent`, `/MK /CA`, `/AP` state +
  `/Off`, and per-kid `/AS` = own state or `/Off` — PdfPig and standard
  readers need the per-kid `/AS`); `/Off` is a reserved state name and a
  group may have **at most one checked kid** (validator-enforced, else the
  parent `/V` is ambiguous); notes are `PdfTextAnnotation`s with a real
  resizable box — the client defaults them to the classic 24×24 icon size
  and the parser enforces the same 4..4096 bounds as fields, defaulting
  omitted/zero w/h to 24×24 (legacy payloads). `/Open true` makes
  viewers show the note contents without a click (otherwise the configured
  text hides behind the icon), and the overlay renders the text in the
  post-it (`.note-text`, fixed 10px — annotation icons don't scale with
  zoom; the box keeps `overflow: visible` so the resize handle stays
  hittable); page text is multiline with baselines stacked
  upward from `(x, y)` (leading = 1.2×fontSize) and must be WinAnsi-encodable
  (`WinAnsi.IsEncodable` — content-stream text would otherwise silently
  become '?'); every widget appearance starts with `BorderOps` (a thin black
  border) — without it an EMPTY text field/dropdown renders as literally
  nothing in appearance-painting viewers; text fields carry a
  **placeholder** option (DTO `Placeholder` + validator: placeholder text
  is required, blank/whitespace is rejected) that reuses `Value` as hint
  text — `AddTextField` writes an empty `/V`, draws the hint in gray
  (`0.55 0.55 0.55 rg`) and keeps the chosen color in `/DA` so viewers
  that regenerate the appearance from `/DA` render TYPED text in the
  configured color, not gray (client mirrors: gray `#8c8c8c` overlay +
  pre-submit blank check). Viewer caveat: viewers regenerating from the
  empty `/V` may drop the hint mid-typing, and pdf.js forms-mode
  (Firefox) ignores appearances so it never shows the hint;
  placeholder + read-only is deliberately ALLOWED (acts as a static
  label: `/Ff 1` + empty `/V` + gray hint) — and since a hint exists
  ONLY in the appearance stream, a non-WinAnsi hint renders as '?' with
  no `/V` fallback (same Encode path as values, but with nothing behind
  it);
  field strings are WinAnsi when
  single-byte-safe else UTF-16BE (`FieldString`), names/groups/states/options
  restricted to printable ASCII; the elements JSON is length-capped
  (`MaxElementsJsonLength`, 32 MB) before deserialization; a malformed
  existing `/AcroForm`, `/Fields` or page `/Annots` is a `ConversionException`,
  not an NRE, and the write/save phase wraps anything else PdfSharp throws
  into one too (real cause logged); appearance font sizes are clamped to the
  box height (`min(FontSize, max(2, H-2))`, `/DA` + appearance stream alike)
  and the dropdown arrow is skipped under 20 pt width; the route is
  explicitly `@page "/pdf-editor"` (Razor Pages' default `/PdfEditor` does
  not match the hyphenated URL); the download POST is `fetch` + `FormData(form)`
  (the plain form carries the antiforgery token). Appearances use Base-14
  Helvetica (WinAnsiEncoding), no font embedding. Viewer caveat (tell users):
  macOS Preview does not render or fill AcroForm widget appearances — verify
  results in Acrobat, Chrome or Firefox, not Preview. The page-count guard
  reuses `Converter:PdfMaxPages`. Client-side pre-submit checks mirror the
  server's text-required rules (note/page text) so an empty note fails
  without a round-trip; the client also caches every page's view box at load
  (`state.views`) so clamping works for elements on non-displayed pages.
  The form is `novalidate`: the download is a fetch from the submit handler
  with its own checks, and drag-placed elements carry step-mismatched
  coordinates that native constraint validation would block the submit over;
  `numInput` clamps element STATE on every keystroke but only rewrites the
  box on `change`/blur (rewriting mid-typing corrupts in-progress values).
  The icon toolbar is one sticky `.editor-bar` above the stage with three
  `.bar-group` sections (tools / snap+zoom / pages) + actions; the actions
  are right-aligned via `margin-right: auto` on the LAST group
  (`.bar-group:has(+ .bar-actions)`) — not `margin-left: auto` on
  `.bar-actions`, which would drag the wrapped actions to the END of
  their new line instead of the start on narrow screens. Tool
  buttons keep the `.tool-btn` + `data-tool` contract (inline
  Feather-style SVGs, no icon dep), the grid toggle is `#gridToggle`
  (`aria-pressed`), and the download/upload buttons carry `.bar-label`
  spans — JS updates the label textContent, never the button's. The
  **Upload** button calls `fileInput.click()` directly (the input lives in
  the upload panel, which `loadFile` hides once the page renders — only
  after success, so a render error leaves the upload UI in place); the
  `#uploadHint` "Editing …" line lives OUTSIDE that panel so it survives
  the hide. Picking a new file resets the editor (`loadFile` wipes
  `state.elements`), so Upload confirms via `window.confirm` whenever a
  document is already open, naming the file and counting the placed
  elements.
  **Snapping**: `GRID_SIZE` = 10 pt, element-snap threshold `SNAP_PX` = 6
  CSS px (÷ `state.scale`); element snap aligns box edges+centers of other
  same-page elements and wins over grid snap; resize snaps only the
  pointer-following edges (`applyResizeSnap`, whose edge choice depends on
  rotation). Guides are dashed accent `.snap-guide` divs in `#pageWrap`,
  drawn only for lines the box truly lands on **after clamping** (the
  honored-check in `drawGuides`, eps 0.011 — a snapped edge the clamp
  pushed off its line loses its guide instead of lying). `Ctrl`/`Cmd` held
  during any drag bypasses grid + element snap (pointermove reads it per
  event, pointerup re-checks for click placement). Guides derive their
  display orientation from the CONVERTED endpoints, never the user axis —
  under /Rotate 90/270 a user-space vertical line is a display-horizontal
  line, and a hardcoded axis class collapses the guide to a 0-length
  sliver. The grid overlay is a `#gridLayer` div of repeating-linear-gradients
  whose phase/period come
  from `convertToViewportPoint(0,0)` + `GRID_SIZE * scale` — one formula
  covers all rotations; `renderOverlay` re-renders element DOM, so client
  code holding an `.pdf-el` reference across a re-render must re-query.
  **Overlay CSS quirks** (all observed): the corner `.resize-handle`
  (13 px, centered on the corner via `right/bottom: -6.5px`) must NOT sit
  under an ancestor with `overflow: hidden` — that clipped it to a ~5×5 px
  hittable sliver; `.el-text-field`/`.el-dropdown`/`.el-page-text` keep
  `overflow: visible` and clip their own text instead (`.el-text`
  `min-width: 0; max-width: 100%`, `.pt-text` `max-width/max-height: 100%;
  overflow: hidden`). Do NOT extend the handle's hit area with `::after` —
  it would cover the whole 16×16 checkbox and break move-drag. The
  properties panel is a flex sibling of the stage; `.pdf-stage` needs
  `flex-basis: 0` or its content-based basis pushes the panel to wrap
  below the 72vh stage (panel invisible when zoomed/narrow) — internal
  stage scrolling already handles big canvases; `@media (max-width: 36rem)`
  stacks them instead.
- Converters apply back-pressure with static `SemaphoreSlim(1,1)` gates (one
  conversion per handler at a time): PDF→DOCX and PDF→TXT keep upload
  buffer + parsed PDF + output document in memory, and
  `DocumentTranscodeConverter`'s single static gate (shared by its two
  registered routes) caps concurrent soffice instances.
- `TinyTools.Tests/` — xUnit test suite, project-references `TinyTools.Web`.
  Add one test class per tool/converter. PDF fixtures are generated via
  LibreOffice (`TestFiles.BuildPdfAsync`); LibreOffice-dependent tests return
  early when it is not installed.
- `Dockerfile` + `docker-compose.yml` — multi-stage image (node:24-slim
  `webassets` → sdk:10.0 `build` → aspnet:10.0 `runtime`; the `webassets`
  stage runs `npm ci` so the generated `wwwroot/lib` (pdf.js + Bootstrap) is
  assembled inside the image, and `build` copies the whole dir in before
  publish; runtime stage installs
  headless LibreOffice); compose serves
  the app on host port 8080. The Dockerfile also carries a **`ci-test`** stage
  (between `build` and `runtime` — BuildKit rejects forward stage references)
  that runs the whole test suite in a Linux container; the shared `APT_TOOLS`
  ARG keeps its tool install identical to the runtime stage's. See CI &
  releases below.

## Working rules for agents

- **Feature branches are named `feat/feature-name`** (e.g.
  `feat/auto-detect-from`), cut from `main`.
- **PR format is fixed** — every PR uses this shape so reviewers always know
  where to look. Hand PR bodies to the user as one fenced Markdown codeblock
  (````markdown …````) so they can copy it verbatim:
  - **Title:** one line, imperative mood, no prefix ("Auto-detect source
    format on drop across /converter", not "feat: …" or "Fixed …").
  - **Body:** Markdown with exactly these sections, in order:
    - `## What` — 2–4 sentences: the user-visible change, one paragraph.
    - `## Why` — the problem/motivation it solves (old behavior, complaints,
      inconsistencies), grounded in what was actually observed.
    - `## How` — bullet list of the implementation: registry/page-model/JS
      changes, notable robustness work, cleanup, and which docs changed.
      Cite file/class names; no code dumps.
    - `## Testing` — test-suite result (e.g. "135/135 pass") with the new
      coverage named, plus any manual smoke steps actually run.
    - `## Notes for reviewers` (optional) — load-bearing quirks, deliberate
      scope cuts, and things that look odd but are intentional. Omit the
      section entirely when there's nothing to flag.
  Write the body from the branch's commits + review rounds; don't pad it —
  a section with nothing honest to say gets dropped rather than filler.
- **Docs are part of the change.** Update AGENTS.md (layout, quirks, invariants,
  gaps) and README.md (user-facing behavior, artifact formats) in the same
  commit as the code they describe. Remove notes that become irrelevant — a
  stale doc is worse than none; do not accrete dead instructions.
- **Delegate discovery and mapping to subagents.** Inventory sweeps (every site
  touching X, artifact read/write contracts), library edge-behavior probes, and
  design-option research go to `explore`/`general` subagents; work from their
  compact reports (file:line facts, plan proposals with tradeoffs — summaries,
  not file dumps). Keep parent-agent context for decisions, design judgment,
  and edits; push reading/exploration down to reduce parent token usage.
- **Code-review loop after nontrivial changes.** Launch a review subagent over
  the diff/changed files; it reports suspected bugs and misalignment with the
  original request back to the parent. Fix what's real, re-run tests + smoke,
  and iterate while it keeps finding substantive issues — bounded (roughly
  2–3 rounds) and always in service of the original task, not gold-plating.

## Environment quirks (all observed, not hypothetical)

- **`dotnet` PATH setup:** the official `.pkg` (dotnet-sdk-10.0.404-osx-arm64)
  installs to `/usr/local/share/dotnet` and makes it discoverable via
  `/etc/paths.d/dotnet` — macOS runs `path_helper` from `/etc/zprofile`, which
  applies **only to new login shells**. Already-open terminals and
  non-login shells (VS Code integrated terminal, scripts, this agent harness)
  never pick it up, and the pkg deliberately creates no `/usr/local/bin/dotnet`
  symlink (see dotnet/sdk#50990 — Microsoft discusses it, hasn't shipped it).
  Consequence: automation shells need `/usr/local/share/dotnet/dotnet` by full
  path, `zsh -lic '...'`, or a user-created `/usr/local/bin/dotnet` symlink.
  Quirk: `/etc/paths.d/dotnet-cli-tools` contains a literal `~/.dotnet/tools`
  that `path_helper` can't expand, so `dotnet tool` installs aren't on PATH.
- **NVM** manages Node here (`~/.nvm`, v26.15.0 installed, default alias
  `lts/*`) — same PATH story as dotnet: non-login/automation shells must
  `export NVM_DIR="$HOME/.nvm"; . "$NVM_DIR/nvm.sh"` before `node`/`npm`.
  pdfjs-dist needs Node ≥ 22.13, which is why the Dockerfile assembles
  pdf.js in its own node:24-slim stage instead of apt's nodejs.
- **Docker Desktop** is installed (CLI at `~/.docker/bin`, on login-shell PATH;
  daemon verified running). Automation shells may need the full
  `~/.docker/bin/docker` path.
- `dotnet new sln` on SDK 10 creates **`TinyTools.slnx`**, not `.sln`. CLI
  commands must reference the `.slnx` name.
- `dotnet sln <file> add` works with paths, but `dotnet add reference` needs to
  be run from inside the referencing project's directory.
- HTTPS: the container exposes plain HTTP only (`ASPNETCORE_URLS=http://+:8080`)
  and `app.UseHttpsRedirection()` was deliberately removed — a redirect would
  target an unmapped 443 in Docker. Local HTTPS dev relies on the Kestrel
  `https` launch profile (dev cert).
- **potrace** (raster→SVG) is NOT packaged by Homebrew here (no Homebrew at
  all): 1.16 was built from source and installed at `~/.local/bin/potrace`
  (which `PotraceRunner` probes). To rebuild: download
  https://potrace.sourceforge.net/dist/potrace-1.16.tar.gz, then
  `./configure && make` and copy `src/potrace` to `~/.local/bin/potrace`.
  potrace is GPL: keep it a subprocess (never link a GPL port like
  BitmapToVector into this MIT app). It accepts PBM/PGM/PPM/BMP only —
  `RasterToSvgConverter` thresholds to a P4 PBM in C# first.
- **Never adopt SixLabors.ImageSharp ≥3.2/4.x**: since 4.0.0 (backported to
  3.2.0) its MSBuild targets hard-fail Release builds without a registered
  license key even for open-source projects; the Docker publish build breaks.
  Magick.NET-Q16-AnyCPU (Apache-2.0, bundled natives incl. osx-arm64 and
  linux-arm64) covers the full raster matrix instead. SkiaSharp alone encodes
  only PNG/JPEG/WebP (no GIF/BMP/TIFF at all in 3.x/4.x).
- **LibreOffice** is installed on this Mac at
  `/Applications/LibreOffice.app/Contents/MacOS/soffice` (no `soffice` symlink
  on PATH; `LibreOfficeRunner` probes that app path plus standard Linux
  locations). It must be quoted exactly for manual runs and always given its
  own `-env:UserInstallation` profile — two `soffice` runs sharing a profile
  race and one exits 1 with no output.
- The `aspnet:10.0` Docker base is **Ubuntu 24.04 (noble)**, not Debian: use
  noble package names (`libreoffice-writer-nogui`, `fonts-liberation2`).
- **Docker publish must be RID-restored AND RID-published.** Magick.NET and
  SkiaSharp pick their natives via RID-conditional NuGet groups, so a plain
  `dotnet restore` leaves no `net10.0/linux-<arch>` target in the assets file
  and `dotnet publish -r linux-<arch> --no-restore` fails NETSDK1047; the
  Dockerfile restores with the same `-r`. Keep both RIDs identical, and keep
  the `-r` pin or AnyCPU copies ~300 MB of every RID's ImageMagick in.
- Exactly-`MaxUploadBytes` uploads would be rejected because multipart framing
  adds bytes on top of the file; `Program.cs` therefore raises Kestrel's and
  `FormOptions` limits by 64 KiB headroom and the page model enforces the
  exact cap. Large uploads spool to temp files — budget ~2.5× the upload size
  of free temp disk.
- PdfPig drags in `System.Security.Cryptography.Pkcs`; an explicit 11.0.0
  PackageReference in TinyTools.Web silences the NU1902/NU1903 advisories on
  the transitive 8.0.1.
- `PdfSharp` ≥ 6.5 is AGPL + runtime license checks (only ≤6.2 is MIT), so
  TinyTools.Web pins **PdfSharp 6.2.4** for `/pdf-editor`'s server-side
  writing — never bump past 6.2 without a license decision. Its AcroForm
  classes are read/fill-only, so widgets are hand-built dictionaries
  (`PdfFormEditorService`); dictionary keys/values need the leading `/`,
  indirect objects go through `doc.Internals.AddObject`, and
  `PdfStringEncoding.Unicode` emits UTF-16BE hex. Test fixtures are still
  generated with LibreOffice (never PdfSharp), but the editor tests verify
  output independently with PdfPig.

## Hard invariants (tests enforce some; think before breaking the rest)

- Target framework is `net10.0` everywhere (Web + Tests); bump deliberately and
  update the Docker base images (`mcr.microsoft.com/dotnet/{sdk,aspnet}:10.0`)
  in the same change.
- Conversion/tool logic stays in plain C# classes under `TinyTools.Web/Tools/`,
  not in page-model methods, and gets unit tests in `TinyTools.Tests/`. Page
  models are thin adapters.
- `ConversionRegistry` is the single source of truth for what can convert to
  what: adding a tool means a new `IConverter` + one `ConversionRoute` in
  `Program.cs` (against concrete formats or a `ConversionFamily`) — the
  `/converter` source detection, target dropdown and home page cards all
  derive from it. Never hardcode format lists in pages or JS.
- Image conversions must go through the pixel-budget check (`Converter:
  ImageMaxPixels`) before decoding; decoder pixel buffers are native
  allocations invisible to the GC, so a 1 GB upload can otherwise OOM the box.
  Likewise PDF→DOCX/TXT enforce `Converter:PdfMaxPages` before parsing
  (line grouping is quadratic in words per page), and cancel checks run
  inside the grouping loops so one huge page cannot hold the gate open.
- Each tool is a Razor page under `TinyTools.Web/Pages/` linked from the home
  page once it exists.
- Server request-size limits (`Kestrel.MaxRequestBodySize`,
  `FormOptions.MultipartBodyLengthLimit`) must keep reading from
  `ConverterSettings.MaxUploadBytes` **plus** the 64 KiB multipart headroom;
  per-file enforcement stays in the page model.
- The app must not re-enable `app.UseHttpsRedirection()` without also mapping
  an HTTPS port in `docker-compose.yml`.

## Known gaps (be honest about these in any work)

- PDF→DOCX and PDF→TXT are currently **soft-disabled** (`ConversionRoute.Disabled`
  in `Program.cs`): the converters and their routes stay registered and tested,
  but no home tile, dropdown option, or POST accepts them, and `.pdf` is no
  longer a droppable source extension. When re-enabled they are best-effort
  text only: no images, tables, two-column layout or OCR; scanned PDFs are
  rejected with a clear error. Paragraphs are reconstructed heuristically
  (blank vertical gaps > 1.8× the median glyph height split paragraphs;
  consecutive lines are joined).
- raster→SVG (potrace) is color layering, not true tracing: uploads are
  quantized to ≤12 flat colors (`RasterColorLayers.MaxColors`), one potrace
  run per color mask (serialized, with an overall budget = 3×
  `PotraceTimeoutSeconds`), stacked as filled paths; near-white colors are
  background (transparent in the SVG). Fully achromatic images (grays
  included) keep the single monochrome trace. Photos become posterized blobs;
  gradients and photo detail are still lost.
- SVG→raster renders `<text>` only for fonts installed on the host (the
  container has Liberation via the LibreOffice font packages); animated GIFs
  flatten onto a white canvas when converting to non-GIF targets.
- Document conversions (doc/docx/odt/rtf/txt ⇄ each other and →PDF) need
  LibreOffice on the host (installed in the Docker image and on this Mac);
  without it the conversion fails with an actionable message. TXT is lossy
  both directions: formatting collapses on the way out, and LibreOffice
  wraps long lines on the way in (.csv is deliberately NOT accepted: it
  would route to Calc). LibreOffice's import is forgiving — junk bytes
  named .docx may open as plain text and "convert" rather than error.
- Resize: ICO output is capped at 256x256; FileSize mode always re-encodes and
  strips metadata (and can only guarantee the byte target for jpg/webp/lossy
  paths — lossless targets rely on downscaling); source formats ImageMagick
  can read but not write fall back to PNG output; enlargement is capped by the
  `Converter:ImageMaxPixels` budget. Quirk: ImageMagick cannot auto-identify
  ICO *blobs* (magic bytes unsupported on read) — re-reading resize output
  must pass an explicit `MagickFormat`, and tests probe ICO via the file
  extension/format hint.
- PDF editor: only ADDS elements — editing/removing pre-existing PDF content
  (text, images, existing form fields) is explicitly out of scope (future
  work); the editor opens PDFs in PdfSharp "modify" mode but its parser
  rejects any payload that isn't a plain element list. Appearances use the
  Base-14 Helvetica, so non-WinAnsi characters show up as '?' in the drawn
  appearance of text fields and dropdowns (the field's `/V` still carries
  the true Unicode value; names must be printable ASCII anyway), and page
  text containing characters that cannot be drawn is rejected up front
  (`WinAnsi.IsEncodable` lets every C0 control char through — raw bytes in
  the content stream, drawn as spaces/glyphs depending on the viewer; not
  worth a validation round-trip). Overlay text stays screen-horizontal on
  /Rotate 90/270 pages (cosmetic client limitation — the PDF output itself
  is rotation-correct; reusing the rotated page transform for the DOM text
  would need a canvas-matrix wrapper per element).
  Page text drawn on a page is real content stream text, not a field.
  Placement validation contains the element's BOX, but page text is not
  wrapped (no font metrics server-side), so a long line at a large font
  can still extend past its box — and past the page edge — in the drawn
  output. Existing form fields in an
  uploaded PDF are neither shown nor editable in the overlay — PdfSharp's
  Modify save keeps the existing `/AcroForm` entries intact, but the client
  cannot see or edit them. Notes and page text are capped at
  `MaxNoteTextLength` characters; encrypted PDFs are rejected with an
  actionable message.
- No HTTPS/TLS story inside the container; termination (if any) is an upstream
  deployment concern.
- LICENSE still contains the `[Year]` placeholder from the MIT template —
  needs the owner's decision.
- The upload pipeline buffers to temp disk (multipart spool + LibreOffice
  work dir): a 1 GB upload transiently needs ~2.5 GB of free temp space.

## Getting starteds

Common commands (see README.md for full details; in shells that don't source
`~/.zprofile`, use the full `/usr/local/share/dotnet/dotnet` path — see quirks):

```bash
npm ci                                      # once, for the generated web assets
dotnet build TinyTools.slnx
dotnet run --project TinyTools.Web          # http://localhost:5049
dotnet test TinyTools.slnx
docker compose up --build                   # http://localhost:8080
```

## Testing

Single xUnit project; run the whole suite with:

```bash
dotnet test TinyTools.slnx
```

Filter a single class/test with `--filter "FullyQualifiedName~SmokeTests"`.

## CI & releases

- `.github/workflows/ci.yml` (check name **`test`**) is a single **fully
  Dockerized** job: it builds the `runtime` target (validates the production
  image graph — including the `pdfjs` npm stage, so a broken pdf.js copy
  script fails CI too) and the `ci-test` target of the same Dockerfile, then runs the
  whole suite + XPlat coverage **inside the ci-test container** — the
  LibreOffice/potrace-backed converters execute for real, so the coverage
  number is honest (no guard-skipped tests dragging it down) and image-side
  breakage fails the same check. The trade-off is speed: minutes per run cold;
  gha build cache keeps rebuilds cheap. Coverage is **measured, never gated** —
  there is deliberately no minimum-coverage requirement; don't add one. On
  `main` it also publishes `{tests, lineCoverage, updated}` JSON to an orphan
  **`badges`** branch, which the README badges read from raw.githubusercontent.
  The badges only refresh on `main` (a red run does update them, via an
  `always()` step); until the first post-merge run the badge URLs 404.
  Quirks: ci-test stages `FROM build` (it has the SDK; runtime doesn't) and
  must sit ABOVE runtime in the Dockerfile — BuildKit refuses forward stage
  references, and a multi-`-f` overlay file does NOT share stages either
  (tested). The ci-test build needs **`load: true`**: the buildx builder is
  itself a container, so without exporting into the runner's local daemon the
  `docker run` steps get "pull access denied". The coverage run overrides the
  image entrypoint (`--entrypoint dotnet`) and bind-mounts `/src/coverage`
  out to the runner, because the image CMD runs the plain suite without
  coverage collection. The `TestFiles.LibreOfficeAvailable` guards still exist
  for local bare-runner runs; in CI they never trigger.
- **Branch protection must be enabled by a repo admin** (no `gh` CLI on this
  machine): Settings → Branches → main → require the **`test`** check to pass.
  Until then the CI runs but does not block merges.
- `.github/workflows/docker-release.yml` fires on every push to `main` (i.e.
  PR merges): builds the Dockerfile (amd64, the ubuntu runner's arch), pushes
  `ghcr.io/zgoethel/tinytools:YYYY.MM.DD.N` + `:latest` to GHCR, and cuts a
  GitHub Release with the same version. `N` is the per-day merge count derived
  from existing tags; a `concurrency` group serializes releases so two merges
  can't race on the number.
