using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;
using PdfSharp.Drawing;

namespace TinyTools.Web.Tools.PdfFormEditor;

/// <summary>
/// The <c>/pdf-editor</c> backend: adds AcroForm fields (text, checkbox,
/// radio, dropdown), sticky notes and free page text to an uploaded PDF.
/// PdfSharp 6.2's own AcroForms classes are read/fill-only, so the widgets
/// are hand-built dictionaries on PdfSharp primitives (appearance streams
/// are form XObjects drawn with Base-14 Helvetica); sticky notes use the
/// first-class <see cref="PdfTextAnnotation"/>. Verified independently with
/// PdfPig in the test suite.
/// </summary>
public sealed class PdfFormEditorService
{
    // One edit at a time: the whole PDF is parsed and re-serialized in memory.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly ConverterSettings _settings;
    private readonly ILogger<PdfFormEditorService> _logger;

    public PdfFormEditorService(ConverterSettings settings, ILogger<PdfFormEditorService> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    /// <summary>
    /// Applies <paramref name="elementsJson"/> (the client's element list) to
    /// the uploaded PDF and returns the edited document. Throws
    /// <see cref="ConversionException"/> for user-facing failures.
    /// </summary>
    public async Task<Stream> EditAsync(
        Stream input,
        string? elementsJson,
        CancellationToken cancellationToken = default)
    {
        // Parse + shape-validate before touching the PDF: most client bugs
        // (bad kinds, geometry, colors) fail here without opening anything.
        var elements = PdfFormElementParser.Parse(elementsJson);

        await Gate.WaitAsync(cancellationToken);
        try
        {
            var document = OpenDocument(input);
            try
            {
                if (document.PageCount > _settings.PdfMaxPages)
                {
                    throw new ConversionException(
                        $"The PDF has {document.PageCount} pages; the limit is " +
                        $"{_settings.PdfMaxPages}.");
                }

                var writer = new WidgetWriter(document);
                // Radio kids of one group must share a parent field
                // (the standard parent/kids structure), so they are
                // collected and written together after everything else.
                var radioGroups = new Dictionary<string, List<PdfFormElement>>(StringComparer.Ordinal);
                foreach (var element in elements)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ValidatePlacement(element, document);
                    if (element.Kind == PdfFormElementKind.Radio)
                    {
                        if (!radioGroups.TryGetValue(element.Group!, out var kids))
                        {
                            kids = [];
                            radioGroups[element.Group!] = kids;
                        }

                        kids.Add(element);
                    }
                    else
                    {
                        writer.Write(element);
                    }
                }

                foreach (var (group, kids) in radioGroups)
                {
                    writer.WriteRadioGroup(group, kids);
                }

                var output = new MemoryStream();
                document.Save(output, false);
                output.Position = 0;
                return output;
            }
            catch (Exception ex) when (ex is not ConversionException
                                           and not OperationCanceledException)
            {
                // Writer/save phase on a hostile or exotic PDF: surface a
                // friendly error (the page model only shows
                // ConversionExceptions) but keep the real cause in logs.
                _logger.LogError(ex, "PdfFormEditor failed while writing elements");
                throw new ConversionException(
                    "The PDF could not be edited; it may use features this editor does not support yet.",
                    ex);
            }
            finally
            {
                // Uniform release on every path — the success path used to
                // return without closing (no real leak: PdfSharp is pure
                // managed, but the invariant should not be asymmetric).
                document.Close();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private PdfDocument OpenDocument(Stream input)
    {
        try
        {
            return PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        }
        catch (Exception ex)
        {
            // PdfSharp has no IsEncrypted probe; encrypted files fail here
            // (or deeper in reader.Open with a password prompt exception).
            var message = ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                          ex.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase)
                ? "That PDF is password-protected; decrypt it first."
                : "That file could not be opened as a PDF.";
            _logger.LogDebug(ex, "PdfFormEditor could not open the upload");
            throw new ConversionException(message, ex);
        }
    }

    private void ValidatePlacement(PdfFormElement element, PdfDocument document)
    {
        if (element.Page > document.PageCount)
        {
            throw new ConversionException(
                $"Element on page {element.Page}: the PDF only has {document.PageCount} pages.");
        }

        var page = document.Pages[element.Page - 1];
        // The crop box is the unrotated page box in plain points, and may
        // start at a non-zero origin; the client's points are in the same
        // user space (pdf.js convertToPdfPoint includes the viewBox offset),
        // so containment is checked against the box in user space.
        var box = page.EffectiveCropBoxReadOnly;
        if (element.X < box.X1 - 0.5 || element.Y < box.Y1 - 0.5 ||
            element.X + element.W > box.X2 + 0.5 ||
            element.Y + element.H > box.Y2 + 0.5)
        {
            throw new ConversionException(
                $"Element on page {element.Page} does not fit inside the page " +
                $"({box.Width:0.#} x {box.Height:0.#} points).");
        }
    }
}

/// <summary>
/// Hand-builds widgets, notes and page text on a PdfSharp document. All
/// text uses Base-14 Helvetica (WinAnsiEncoding) so no font embedding is
/// needed; appearance streams are single-page form XObjects.
/// </summary>
file sealed class WidgetWriter
{
    private readonly PdfDocument _doc;
    private readonly PdfObject _helvetica;

    public WidgetWriter(PdfDocument doc)
    {
        _doc = doc;
        var helv = new PdfDictionary(doc);
        helv.Elements.SetName("/Type", "/Font");
        helv.Elements.SetName("/Subtype", "/Type1");
        helv.Elements.SetName("/BaseFont", "/Helvetica");
        helv.Elements.SetName("/Encoding", "/WinAnsiEncoding");
        doc.Internals.AddObject(helv);
        _helvetica = helv;
    }

    public void Write(PdfFormElement element)
    {
        var page = _doc.Pages[element.Page - 1];
        switch (element.Kind)
        {
            case PdfFormElementKind.TextField:
                AddTextField(page, element);
                break;
            case PdfFormElementKind.Checkbox:
                AddCheckbox(page, element);
                break;
            case PdfFormElementKind.Radio:
                // Radios never reach Write(): the service groups them and
                // calls WriteRadioGroup so every kid shares one parent.
                throw new InvalidOperationException("Radio elements must go through WriteRadioGroup.");
            case PdfFormElementKind.Dropdown:
                AddDropdown(page, element);
                break;
            case PdfFormElementKind.Note:
                AddStickyNote(page, element);
                break;
            case PdfFormElementKind.PageText:
                AddPageText(page, element);
                break;
        }
    }

    /// <summary>
    /// Writes one radio group in the standard parent/kids structure: a
    /// parent field dictionary (/FT /Btn, Radio flag, /T group, /V the
    /// selected state) referenced from /Fields, with one widget annotation
    /// kid per option carrying its own appearance. Kids may sit on
    /// different pages; the group's value lives on the parent.
    /// </summary>
    public void WriteRadioGroup(string group, IReadOnlyList<PdfFormElement> kids)
    {
        EnsureAcroForm();

        var parent = new PdfDictionary(_doc);
        parent.Elements.SetName("/FT", "/Btn");
        parent.Elements.SetInteger("/Ff", 32768); // Radio flag: kids toggle together
        parent.Elements.Add("/T", FieldString(group));
        var checkedKid = kids.FirstOrDefault(kid => kid.Checked);
        parent.Elements.Add("/V", new PdfName("/" + (checkedKid?.State ?? "Off")));
        // The parent must be indirect before the kids reference it.
        _doc.Internals.AddObject(parent);

        var kidRefs = new PdfArray(_doc);
        foreach (var kid in kids)
        {
            var rect = ToRectangle(kid);
            var page = _doc.Pages[kid.Page - 1];
            var w = kid.W;
            var h = kid.H;

            var widget = new PdfDictionary(_doc);
            widget.Elements.SetName("/Type", "/Annot");
            widget.Elements.SetName("/Subtype", "/Widget");
            widget.Elements.SetReference("/P", page);
            widget.Elements.SetReference("/Parent", parent);
            widget.Elements.SetRectangle("/Rect", rect);

            // /MK appearance characteristics: only spec-defined keys (ISO
            // 32000-1 Table 189) — /CA names this kid's own state's
            // appearance.
            var mk = new PdfDictionary(_doc);
            mk.Elements.Add("/CA", FieldString(kid.State!));
            widget.Elements.Add("/MK", mk);

            // This kid's own state shows a filled square when selected;
            // /Off is always the outline (shown when another kid holds the
            // value).
            var border = BorderOps(w, h);
            var stateXobj = MakeAppearance(rect, Encoding.ASCII.GetBytes(
                kid.Checked
                    ? $"{border} 0 0 0 rg {Fmt((w - 6) / 2)} {Fmt((h - 6) / 2)} {Fmt(w - 6)} {Fmt(h - 6)} re f"
                    : border));
            var offXobj = MakeAppearance(rect, Encoding.ASCII.GetBytes(border));

            var apDict = new PdfDictionary(_doc);
            apDict.Elements.SetReference("/" + kid.State!, stateXobj);
            apDict.Elements.SetReference("/Off", offXobj);
            widget.Elements.Add("/AP", apDict);
            // /AS selects the displayed appearance: this kid's own state
            // when it holds the group value, /Off otherwise. (Readers
            // match /AS against the parent's /V to know which kid is on.)
            widget.Elements.SetName("/AS", kid.Checked ? kid.State! : "Off");

            _doc.Internals.AddObject(widget);
            AttachWidgetToPage(page, widget);
            kidRefs.Elements.Add(widget.Reference!);
        }

        parent.Elements.Add("/Kids", kidRefs);
        FieldArray().Elements.Add(parent.Reference!);
    }

    private void EnsureAcroForm()
    {
        var catalog = _doc.Internals.Catalog;
        var acroForm = catalog.Elements.GetDictionary("/AcroForm");
        if (acroForm is not null)
        {
            return;
        }

        if (catalog.Elements.ContainsKey("/AcroForm"))
        {
            // Key present but not resolvable as a dictionary (null, name,
            // array, …): a broken form we can't safely merge into — and
            // GetDictionary() would have returned null for exactly that.
            throw new ConversionException(
                "The PDF's form (AcroForm) entry is malformed and cannot be edited.");
        }

        var created = new PdfDictionary(_doc);
        created.Elements.Add("/Fields", new PdfArray(_doc));
        _doc.Internals.AddObject(created);
        catalog.Elements.SetReference("/AcroForm", created);
    }

    private PdfArray FieldArray()
    {
        var acroForm = _doc.Internals.Catalog.Elements.GetDictionary("/AcroForm")
            ?? throw new ConversionException(
                "The PDF's form (AcroForm) entry is malformed and cannot be edited.");
        if (!acroForm.Elements.ContainsKey("/Fields"))
        {
            acroForm.Elements.Add("/Fields", new PdfArray(_doc));
        }

        // /Fields present but not an array → GetArray() returns null rather
        // than throwing; surface it as a user-facing error instead of NRE.
        return acroForm.Elements.GetArray("/Fields")
            ?? throw new ConversionException(
                "The PDF's form field list (/Fields) is malformed and cannot be edited.");
    }

    /// <summary>
    /// Lists a hand-built widget in its page's /Annots array: viewers
    /// (pdf.js, PDFium, Acrobat) only paint annotations they find there —
    /// a widget that lives solely in /AcroForm/Fields is invisible. The
    /// page dictionary serializes /Annots verbatim on save and
    /// PdfPage.Annotations wraps the same array, so widgets attached here
    /// coexist with notes added through the typed collection.
    /// </summary>
    private void AttachWidgetToPage(PdfPage page, PdfDictionary widget)
    {
        if (!page.Elements.ContainsKey("/Annots"))
        {
            page.Elements.Add("/Annots", new PdfArray(_doc));
        }

        // Same hostile-input posture as FieldArray: /Annots present but not
        // an array → GetArray() returns null; fail user-facing, not with an
        // NRE.
        var annots = page.Elements.GetArray("/Annots")
            ?? throw new ConversionException(
                "The PDF's page annotation list (/Annots) is malformed and cannot be edited.");
        annots.Elements.Add(widget.Reference!);
    }

    private PdfDictionary FontResource()
    {
        var resources = new PdfDictionary(_doc);
        var fonts = new PdfDictionary(_doc);
        fonts.Elements.SetReference("/F1", _helvetica);
        resources.Elements.Add("/Font", fonts);
        return resources;
    }

    private PdfDictionary DefaultResources()
    {
        var resources = new PdfDictionary(_doc);
        var fonts = new PdfDictionary(_doc);
        fonts.Elements.SetReference("/Helv", _helvetica);
        resources.Elements.Add("/Font", fonts);
        return resources;
    }

    /// <summary>Creates an indirect form-XObject appearance stream and registers it.</summary>
    private PdfObject MakeAppearance(PdfRectangle rect, byte[] content, PdfDictionary? resources = null)
    {
        var xobj = new PdfDictionary(_doc);
        xobj.Elements.SetName("/Type", "/XObject");
        xobj.Elements.SetName("/Subtype", "/Form");
        xobj.Elements.SetRectangle("/BBox", new PdfRectangle(new XPoint(0, 0), new XSize(rect.Width, rect.Height)));
        xobj.Elements.Add("/Matrix", new PdfLiteral("[1 0 0 1 0 0]"));
        xobj.Elements.Add("/Resources", resources ?? FontResource());
        xobj.CreateStream(content);
        _doc.Internals.AddObject(xobj);
        return xobj;
    }

    private static PdfRectangle ToRectangle(PdfFormElement element) =>
        new(new XPoint(element.X, element.Y), new XSize(element.W, element.H));

    private void AddTextField(PdfPage page, PdfFormElement element)
    {
        EnsureAcroForm();
        var rect = ToRectangle(element);
        var (r, g, b) = PdfFormElementParser.ParseColor(element.Color, 0);
        var colorOp = $"{Fmt(r / 255.0)} {Fmt(g / 255.0)} {Fmt(b / 255.0)} rg";

        // Placeholder mode: Value is hint text, not the field's value —
        // /V stays empty and the hint is drawn in gray so fillers can see
        // it isn't real and can type over it without clearing anything.
        // /DA deliberately keeps the chosen color: once a filler types,
        // viewers regenerate the appearance from /DA and the text comes
        // out in the configured color, not gray.
        var value = element.Placeholder ? "" : element.Value ?? "";
        // The appearance draws the HINT text in placeholder mode (gray) —
        // not the (empty) /V value.
        var drawnText = element.Placeholder ? element.Value ?? "" : value;
        var textColor = element.Placeholder ? "0.55 0.55 0.55 rg" : colorOp;

        var widget = NewWidget(page, rect, "/Tx");
        widget.Elements.Add("/T", FieldString(element.Name!));
        widget.Elements.Add("/V", FieldString(value));

        // A box shorter than the configured font size would push the drawn
        // baseline below the clip; shrink what we render (both /DA and the
        // appearance stream so readers agree) with a 2pt floor.
        var fontSize = Math.Min(element.FontSize, Math.Max(2, element.H - 2));
        widget.Elements.SetString("/DA", $"/Helv {Fmt(fontSize)} Tf {colorOp}");
        widget.Elements.Add("/DR", DefaultResources());
        widget.Elements.SetInteger("/Ff", element.ReadOnly ? 1 : 0);

        // Single-line appearance, vertically centered and left-inset 2pt; the
        // BBox clips overflow (multiline editing is a documented gap). The
        // border goes first so an EMPTY field is still visible — without it
        // appearance-painting viewers show nothing at all.
        var content = WinAnsi.Encode(
            BorderOps(element.W, element.H) + " " +
            $"BT /F1 {Fmt(fontSize)} Tf {textColor} " +
            $"1 0 0 1 2 {Fmt((element.H - fontSize) / 2)} Tm " +
            $"{WinAnsi.Literal(drawnText)} Tj ET");
        AttachAppearance(widget, rect, content, "/N");

        _doc.Internals.AddObject(widget);
        AttachWidgetToPage(page, widget);
        FieldArray().Elements.Add(widget.Reference!);
    }

    private void AddCheckbox(PdfPage page, PdfFormElement element)
    {
        EnsureAcroForm();
        var rect = ToRectangle(element);
        var w = element.W;
        var h = element.H;

        var widget = NewWidget(page, rect, "/Btn");
        widget.Elements.Add("/T", FieldString(element.Name!));
        widget.Elements.Add("/V", new PdfName("/" + (element.Checked ? "Yes" : "Off")));
        widget.Elements.SetInteger("/Ff", 0);

        var mk = new PdfDictionary(_doc);
        mk.Elements.Add("/CA", FieldString("Yes"));
        widget.Elements.Add("/MK", mk);

        var border = BorderOps(w, h);
        var offXobj = MakeAppearance(rect, Encoding.ASCII.GetBytes(border));
        // The checkmark path is authored in unit-box coordinates (0..1) and
        // scaled by the box: the form XObject's BBox is (0,0,w,h) with an
        // identity matrix, so unscaled coordinates would draw a sub-1pt
        // speck in the corner of any realistic widget.
        var onXobj = MakeAppearance(rect, Encoding.ASCII.GetBytes(
            $"q 0 0 {Fmt(w)} {Fmt(h)} re W n {border} " +
            $"1.2 w 0 G {Fmt(0.2 * w)} {Fmt(0.35 * h)} m " +
            $"{Fmt(0.4 * w)} {Fmt(0.15 * h)} l {Fmt(0.85 * w)} {Fmt(0.75 * h)} l S Q"));

        var apDict = new PdfDictionary(_doc);
        apDict.Elements.SetReference("/Off", offXobj);
        apDict.Elements.SetReference("/Yes", onXobj);
        widget.Elements.Add("/AP", apDict);

        _doc.Internals.AddObject(widget);
        AttachWidgetToPage(page, widget);
        FieldArray().Elements.Add(widget.Reference!);
    }

    private void AddDropdown(PdfPage page, PdfFormElement element)
    {
        EnsureAcroForm();
        var rect = ToRectangle(element);
        var w = element.W;
        var h = element.H;
        var (r, g, b) = PdfFormElementParser.ParseColor(element.Color, 0);
        var colorOp = $"{Fmt(r / 255.0)} {Fmt(g / 255.0)} {Fmt(b / 255.0)} rg";

        var widget = NewWidget(page, rect, "/Ch");
        widget.Elements.Add("/T", FieldString(element.Name!));
        widget.Elements.Add("/V", FieldString(element.Selected!));

        // Same fit-to-box clamp as text fields (see AddTextField).
        var fontSize = Math.Min(element.FontSize, Math.Max(2, h - 2));
        widget.Elements.SetString("/DA", $"/Helv {Fmt(fontSize)} Tf {colorOp}");
        widget.Elements.Add("/DR", DefaultResources());
        widget.Elements.SetInteger("/Ff", 131072); // Combo flag: dropdown, not list box

        var options = new PdfArray(_doc);
        foreach (var option in element.Options!)
        {
            options.Elements.Add(FieldString(option));
        }

        widget.Elements.Add("/Opt", options);

        // The down-arrow glyph needs ~20pt of width to sit clear of the text;
        // narrower boxes render the selection only.
        var arrow = w >= 20
            ? $"0.6 w 0 G {Fmt(w - 14)} {Fmt((h - 6) / 2)} m {Fmt(w - 8)} {Fmt((h - 6) / 2 - 4)} l " +
              $"{Fmt(w - 2)} {Fmt((h - 6) / 2)} l S"
            : "";
        var content = WinAnsi.Encode(
            BorderOps(w, h) + " " +
            $"BT /F1 {Fmt(fontSize)} Tf {colorOp} " +
            $"1 0 0 1 2 {Fmt((h - fontSize) / 2)} Tm {WinAnsi.Literal(element.Selected!)} Tj ET " +
            arrow);
        AttachAppearance(widget, rect, content, "/N");

        _doc.Internals.AddObject(widget);
        AttachWidgetToPage(page, widget);
        FieldArray().Elements.Add(widget.Reference!);
    }

    private void AddStickyNote(PdfPage page, PdfFormElement element)
    {
        var note = new PdfTextAnnotation(_doc)
        {
            // Resizable since the icon became a real box (the parser
            // defaults omitted w/h to the classic 24x24).
            Rectangle = new PdfRectangle(new XPoint(element.X, element.Y),
                new XSize(element.W, element.H)),
            Contents = element.Text!,
            Title = "TinyTools",
            Icon = PdfTextAnnotationIcon.Comment,
            // /Open true: viewers show the note's contents without a click —
            // otherwise the configured text is invisible until someone finds
            // and opens the tiny icon.
            Open = true,
        };
        page.Annotations.Add(note);
    }

    private void AddPageText(PdfPage page, PdfFormElement element)
    {
        var resources = page.Resources;
        if (!resources.Elements.ContainsKey("/Font"))
        {
            resources.Elements.Add("/Font", new PdfDictionary(_doc));
        }

        // GetDictionary returns null when the key exists but the value is
        // not a dictionary (hostile input) — guard it like the /AcroForm,
        // /Fields and /Annots reads instead of NRE-ing into the generic
        // wrapper.
        var fonts = resources.Elements.GetDictionary("/Font")
            ?? throw new ConversionException(
                "The PDF's page resources contain a malformed /Font dictionary.");
        // Never reuse an existing key: the page (or the Pages-tree node it
        // inherits resources from) may already define /F1 as a different
        // font, and the content stream below assumes Base-14 Helvetica.
        var fontKey = "/F1";
        var suffix = 1;
        while (fonts.Elements.ContainsKey(fontKey))
        {
            fontKey = "/TTHelvetica" + (++suffix);
        }

        fonts.Elements.SetReference(fontKey, _helvetica);

        var (r, g, b) = PdfFormElementParser.ParseColor(element.Color, 0);
        var colorOp = $"{Fmt(r / 255.0)} {Fmt(g / 255.0)} {Fmt(b / 255.0)} rg";
        var fontSize = element.FontSize;
        var leading = fontSize * 1.2;

        // Tj does not wrap and a raw newline inside a literal string renders
        // as garbage, so each line gets its own BT/ET. The element's (X, Y)
        // is the block's bottom-left corner (the same box semantics every
        // other element uses, and what ValidatePlacement checks): the last
        // line's baseline sits just above Y and earlier lines stack upward.
        // Blank lines still emit an (empty) Tj to keep the spacing.
        var lines = (element.Text ?? "")
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n');
        var content = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            var baseline = element.Y + 0.25 * fontSize + (lines.Length - 1 - i) * leading;
            content.Append(
                $"BT {fontKey} {Fmt(fontSize)} Tf {colorOp} " +
                $"1 0 0 1 {Fmt(element.X)} {Fmt(baseline)} Tm " +
                $"{WinAnsi.Literal(lines[i])} Tj ET\n");
        }

        var stream = page.Contents.AppendContent();
        stream.CreateStream(WinAnsi.Encode(content.ToString()));
    }

    /// <summary>
    /// Field-dictionary strings (/T, /V, /Opt, /CA, /D): plain PDF strings
    /// default to PDFDocEncoding when they carry no BOM, and WinAnsi and
    /// PDFDocEncoding disagree on the 0x80-0x9F band. Single-byte-safe
    /// values (ASCII + Latin-1, identical in both tables) go out as WinAnsi
    /// bytes; anything wider is written UTF-16BE-with-BOM, which every
    /// decoder handles unambiguously.
    /// </summary>
    private static PdfString FieldString(string value) =>
        WinAnsi.IsSingleByteSafe(value)
            ? new PdfString(value, PdfStringEncoding.WinAnsiEncoding)
            : new PdfString(value, PdfStringEncoding.Unicode);

    private PdfDictionary NewWidget(PdfPage page, PdfRectangle rect, string fieldType)
    {
        var widget = new PdfDictionary(_doc);
        widget.Elements.SetName("/Type", "/Annot");
        widget.Elements.SetName("/Subtype", "/Widget");
        widget.Elements.SetRectangle("/Rect", rect);
        widget.Elements.SetReference("/P", page);
        widget.Elements.SetName("/FT", fieldType);
        return widget;
    }

    private void AttachAppearance(PdfDictionary widget, PdfRectangle rect, byte[] content, string state)
    {
        var appearance = MakeAppearance(rect, content);
        var apDict = new PdfDictionary(_doc);
        apDict.Elements.SetReference(state, appearance);
        widget.Elements.Add("/AP", apDict);
    }

    /// <summary>
    /// Thin black border stroked along the box edge (0.5pt inset, 0.75pt
    /// stroke). Every widget appearance starts with this: viewers that only
    /// paint the appearance stream would otherwise show an empty text field
    /// or dropdown as literally nothing.
    /// </summary>
    private static string BorderOps(double w, double h) =>
        $"0.749 w 0 0 0 RG 0.5 0.5 m {Fmt(w - 1)} 0 l {Fmt(w - 1)} {Fmt(h - 1)} l 0.5 {Fmt(h - 1)} l h S";

    /// <summary>Round-trip-safe number formatting for content streams (invariant, max 2 decimals).</summary>
    private static string Fmt(double value) =>
        Math.Round(value, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
}