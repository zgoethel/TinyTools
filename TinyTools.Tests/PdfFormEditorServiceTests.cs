using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using TinyTools.Web.Tools;
using TinyTools.Web.Tools.PdfFormEditor;
using UglyToad.PdfPig;
using UglyToad.PdfPig.AcroForms;
using UglyToad.PdfPig.AcroForms.Fields;
using UglyToad.PdfPig.Annotations;

namespace TinyTools.Tests;

/// <summary>
/// End-to-end tests for the /pdf-editor backend: every element kind is
/// written to a generated PDF fixture and re-verified independently with
/// PdfPig (the writer and the verifier share no code). LibreOffice-backed
/// fixtures self-skip when it is not installed (never in CI).
/// </summary>
public class PdfFormEditorServiceTests
{
    private static PdfFormEditorService CreateService() =>
        new(new ConverterSettings(), NullLogger<PdfFormEditorService>.Instance);

    private static async Task<byte[]> EditAsync(byte[] pdf, string elementsJson)
    {
        var service = CreateService();
        await using var input = new MemoryStream(pdf);
        await using var output = await service.EditAsync(input, elementsJson);
        using var copy = new MemoryStream();
        await output.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static async Task<byte[]> FixtureAsync()
    {
        Assert.True(TestFiles.LibreOfficeAvailable, "LibreOffice is required to build the PDF fixture.");
        return await TestFiles.BuildPagedPdfAsync(3);
    }

    private static string ElementJson(params string[] elements) =>
        "[" + string.Join(',', elements) + "]";

    [Fact]
    public async Task AllElementKinds_RoundTrip_ViaPdfPig()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":220,"h":24,"name":"full_name","value":"Jane Doe","fontSize":11,"color":"#1a1a1a"}""",
            """{"kind":"checkbox","page":1,"x":72,"y":660,"w":16,"h":16,"name":"i_agree","checked":true}""",
            """{"kind":"radio","page":1,"x":72,"y":630,"w":16,"h":16,"group":"size","state":"S","checked":false}""",
            """{"kind":"radio","page":1,"x":96,"y":630,"w":16,"h":16,"group":"size","state":"M","checked":true}""",
            """{"kind":"dropdown","page":2,"x":72,"y":700,"w":140,"h":20,"name":"country","options":["Denmark","Sweden","Norway"],"selected":"Sweden"}""",
            """{"kind":"note","page":1,"x":400,"y":700,"text":"Review this paragraph."}""",
            """{"kind":"page-text","page":3,"x":72,"y":60,"text":"Hello from the tests.","fontSize":14,"color":"#3e6e64"}"""));

        using var document = PdfDocument.Open(edited);

        // Text field.
        Assert.True(document.TryGetForm(out var acroForm));
        var fields = AcroFormExtensions.GetFields(acroForm).ToList();
        var textField = Assert.Single(fields.OfType<AcroTextField>(), f =>
            NameOf(f) == "full_name");
        Assert.Equal("Jane Doe", textField.Value);
        Assert.Equal(1, textField.PageNumber);

        // Checkbox.
        var checkbox = Assert.Single(fields.OfType<AcroCheckboxField>(), f => NameOf(f) == "i_agree");
        Assert.True(checkbox.IsChecked);

        // Radio group: two kids, M selected.
        var radioGroup = fields.OfType<AcroRadioButtonsField>()
            .Single(g => NameOf(g) == "size");
        Assert.Equal(2, radioGroup.Children.Count);
        var selected = radioGroup.Children.OfType<AcroRadioButtonField>()
            .Where(r => r.IsSelected).Select(r => r.CurrentValue.Data).ToList();
        Assert.Equal(new[] { "M" }, selected);

        // Dropdown on page 2.
        var dropdown = Assert.Single(fields.OfType<AcroComboBoxField>(), f => NameOf(f) == "country");
        Assert.Equal(2, dropdown.PageNumber);
        Assert.Equal(
            new[] { "Denmark", "Sweden", "Norway" },
            dropdown.Options.Select(o => o.Name));
        Assert.Equal("Sweden", Assert.Single(dropdown.Options, o => o.IsSelected).Name);

        // Sticky note on page 1.
        var note = Assert.Single(document.GetPage(1).GetAnnotations(),
            a => a.Type == AnnotationType.Text && a.Content == "Review this paragraph.");

        // Page text drawn on page 3.
        Assert.Contains("Hello from the tests.", document.GetPage(3).Text);

        // Sanity: the fixture's own text survived.
        Assert.Contains("Fixture page 1.", document.GetPage(1).Text);
    }

    [Fact]
    public async Task EditTwice_ExistingFieldsAndElementsSurvive()
    {
        var pdf = await FixtureAsync();
        var first = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"first","value":"one"}"""));
        var second = await EditAsync(first, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":660,"w":200,"h":22,"name":"second","value":"two"}""",
            """{"kind":"page-text","page":1,"x":72,"y":40,"text":"Second pass."}"""));

        using var document = PdfDocument.Open(second);
        Assert.True(document.TryGetForm(out var acroForm));
        var fields = AcroFormExtensions.GetFields(acroForm).ToList();
        Assert.Equal("one", Assert.Single(fields.OfType<AcroTextField>(), f => NameOf(f) == "first").Value);
        Assert.Equal("two", Assert.Single(fields.OfType<AcroTextField>(), f => NameOf(f) == "second").Value);
        Assert.Contains("Second pass.", document.GetPage(1).Text);
    }

    [Theory]
    [InlineData("""{"kind":"text-field","page":99,"x":72,"y":700,"w":200,"h":22,"name":"f","value":""}""", "only has")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":900,"h":22,"name":"f","value":""}""", "does not fit")]
    [InlineData("""{"kind":"text-field","page":1,"x":-50,"y":700,"w":200,"h":22,"name":"f","value":""}""", "does not fit")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":2,"h":22,"name":"f","value":""}""", "between")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"","value":""}""", "needs a name")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":"","fontSize":200}""", "font size")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":"","color":"red"}""", "#RRGGBB")]
    [InlineData("""{"kind":"dropdown","page":1,"x":72,"y":700,"w":140,"h":20,"name":"d","options":["a","b"],"selected":"c"}""", "one of its options")]
    [InlineData("""{"kind":"dropdown","page":1,"x":72,"y":700,"w":140,"h":20,"name":"d","options":[],"selected":""}""", "at least one option")]
    [InlineData("""{"kind":"radio","page":1,"x":72,"y":700,"w":16,"h":16,"group":"g","state":"","checked":false}""", "needs a name")]
    [InlineData("""{"kind":"radio","page":1,"x":72,"y":700,"w":16,"h":16,"group":"g","state":"Off","checked":false}""", "reserved")]
    [InlineData("""{"kind":"note","page":1,"x":72,"y":700,"text":"   "}""", "needs text")]
    [InlineData("""{"kind":"note","page":1,"x":72,"y":700,"w":2,"h":24,"text":"n"}""", "between")]
    [InlineData("""{"kind":"page-text","page":1,"x":72,"y":700,"text":""}""", "needs content")]
    [InlineData("""{"kind":"stamp","page":1,"x":72,"y":700,"w":10,"h":10}""", "unknown kind")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"æøå","value":""}""", "printable ASCII")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":"","placeholder":true}""", "placeholder needs text")]
    [InlineData("""{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":"   ","placeholder":true}""", "placeholder needs text")]
    public async Task InvalidElements_AreRejected(string elementJson, string expectedFragment)
    {
        var pdf = await FixtureAsync();
        var ex = await Assert.ThrowsAsync<ConversionException>(
            () => EditAsync(pdf, "[" + elementJson + "]"));
        Assert.Contains(expectedFragment, ex.Message);
    }

    [Fact]
    public async Task DuplicateFieldNames_AreRejected()
    {
        var pdf = await FixtureAsync();
        var ex = await Assert.ThrowsAsync<ConversionException>(() => EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"same","value":""}""",
            """{"kind":"checkbox","page":1,"x":72,"y":660,"w":16,"h":16,"name":"same","checked":true}""")));
        Assert.Contains("share the name", ex.Message);
    }

    [Fact]
    public async Task DuplicateRadioStates_AreRejected()
    {
        var pdf = await FixtureAsync();
        var ex = await Assert.ThrowsAsync<ConversionException>(() => EditAsync(pdf, ElementJson(
            """{"kind":"radio","page":1,"x":72,"y":700,"w":16,"h":16,"group":"g","state":"A","checked":false}""",
            """{"kind":"radio","page":1,"x":96,"y":700,"w":16,"h":16,"group":"g","state":"A","checked":true}""")));
        Assert.Contains("unique within a group", ex.Message);
    }

    [Fact]
    public async Task ElementCap_IsEnforced()
    {
        var pdf = await FixtureAsync();
        var elements = string.Join(',', Enumerable.Range(0, PdfFormElementParser.MaxElements + 1)
            .Select(i => $$"""{"kind":"page-text","page":1,"x":72,"y":{{40 + i * 0.001}},"text":"line {{i}}"}"""));
        var ex = await Assert.ThrowsAsync<ConversionException>(() => EditAsync(pdf, "[" + elements + "]"));
        Assert.Contains("Too many elements", ex.Message);
    }

    [Fact]
    public async Task NonAsciiValues_EncodeViaWinAnsi()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"nordic","value":"Ælle ø æ — €"}""",
            """{"kind":"page-text","page":1,"x":72,"y":60,"text":"Ælle ø æ"}"""));

        using var document = PdfDocument.Open(edited);
        Assert.True(document.TryGetForm(out var acroForm));
        var field = Assert.Single(AcroFormExtensions.GetFields(acroForm).OfType<AcroTextField>(),
            f => NameOf(f) == "nordic");
        // WinAnsi covers Æ/ø/æ/em-dash/euro; PdfPig decodes them back.
        Assert.Equal("Ælle ø æ — €", field.Value);
        Assert.Contains("Ælle ø æ", document.GetPage(1).Text);
    }

    [Fact]
    public async Task UnreadableFile_GivesFriendlyError()
    {
        var ex = await Assert.ThrowsAsync<ConversionException>(() =>
            EditAsync(Encoding.ASCII.GetBytes("this is not a PDF at all"), "[]"));
        Assert.Contains("could not be opened as a PDF", ex.Message);
    }

    [Fact]
    public async Task EmptyElementList_ReturnsTheInputUnmodified()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, "[]");
        using var document = PdfDocument.Open(edited);
        Assert.Equal(3, document.NumberOfPages);
        Assert.False(document.TryGetForm(out _));
    }

    [Fact]
    public async Task MultilinePageText_LandsOnSeparateLines()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"page-text","page":1,"x":72,"y":700,"w":100,"h":30,"text":"First line\nSecond line"}"""));

        using var document = PdfDocument.Open(edited);
        var text = document.GetPage(1).Text;
        Assert.Contains("First line", text);
        Assert.Contains("Second line", text);
        // Lines stack bottom-up from the anchor: first line above second.
        Assert.True(text.IndexOf("First line", StringComparison.Ordinal) <
                    text.IndexOf("Second line", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Widgets_AreListedInPageAnnots()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f1","value":""}""",
            """{"kind":"checkbox","page":1,"x":72,"y":660,"w":16,"h":16,"name":"f2"}""",
            """{"kind":"radio","page":1,"x":72,"y":630,"w":16,"h":16,"group":"g","state":"S","checked":true}""",
            """{"kind":"radio","page":1,"x":96,"y":630,"w":16,"h":16,"group":"g","state":"M","checked":false}""",
            """{"kind":"dropdown","page":2,"x":72,"y":700,"w":140,"h":20,"name":"f3","options":["A","B"],"selected":"A"}""",
            """{"kind":"note","page":1,"x":300,"y":700,"text":"n"}"""));

        // Viewers only paint annotations listed in the page's /Annots array;
        // widgets that live solely in /AcroForm/Fields are invisible (this
        // is exactly what broke field visibility before the fix). PdfPig
        // reads the saved bytes, so this is the ground truth.
        using var document = PdfDocument.Open(edited);
        var page1 = document.GetPage(1).GetAnnotations().ToList();
        var page2 = document.GetPage(2).GetAnnotations().ToList();
        Assert.Equal(4, page1.Count(a => a.Type == AnnotationType.Widget));
        Assert.Single(page1, a => a.Type == AnnotationType.Text);
        Assert.Single(page2, a => a.Type == AnnotationType.Widget);
    }

    [Fact]
    public async Task NoteFirst_WidgetsAndCrossPageRadioKids_AllLandInPageAnnots()
    {
        var pdf = await FixtureAsync();
        // Note FIRST so PdfSharp's typed page.Annotations collection creates
        // /Annots before any raw widget attach — the coexistence path the
        // raw-array append must share, not clobber. Radio kids then span two
        // pages: each kid must land on its OWN page's /Annots.
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"note","page":1,"x":300,"y":700,"text":"n"}""",
            """{"kind":"text-field","page":1,"x":72,"y":600,"w":200,"h":22,"name":"f1","value":"x"}""",
            """{"kind":"radio","page":1,"x":72,"y":560,"w":16,"h":16,"group":"g","state":"S","checked":true}""",
            """{"kind":"radio","page":2,"x":72,"y":560,"w":16,"h":16,"group":"g","state":"M","checked":false}"""));

        using var document = PdfDocument.Open(edited);
        var page1 = document.GetPage(1).GetAnnotations().ToList();
        var page2 = document.GetPage(2).GetAnnotations().ToList();
        // Page 1: the pre-existing note + appended widget + appended kid.
        Assert.Single(page1, a => a.Type == AnnotationType.Text);
        Assert.Equal(2, page1.Count(a => a.Type == AnnotationType.Widget));
        // Page 2: the other kid, on its own page.
        Assert.Single(page2, a => a.Type == AnnotationType.Widget);
    }

    [Fact]
    public async Task EmptyFields_AppearancesStillDrawABorder()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"empty_field","value":""}""",
            """{"kind":"dropdown","page":1,"x":72,"y":660,"w":140,"h":20,"name":"empty_choice","options":["A","B"],"selected":"A"}"""));

        // Viewers that only paint the appearance stream would show an empty
        // text field / dropdown as nothing at all without a border, so both
        // appearances must carry the border ops. Total count across the file
        // is 2 (the dropdown keeps a selected value — the border is what's
        // under test, not emptiness).
        var raw = Encoding.Latin1.GetString(edited);
        var count = System.Text.RegularExpressions.Regex.Matches(raw, "0\\.749 w").Count;
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task StickyNote_RespectsItsBox_AndOpensToShowTheText()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            // Resized note …
            """{"kind":"note","page":1,"x":400,"y":700,"w":200,"h":80,"text":"Big note."}""",
            // … and a legacy note WITHOUT w/h (the old fixed-icon payload):
            // the parser must default it to the classic 24x24.
            """{"kind":"note","page":1,"x":72,"y":600,"text":"Legacy note."}"""));

        var raw = Encoding.Latin1.GetString(edited);
        // PdfSharp writes /Rect as [x1 y1 x2 y2] — the resized note keeps
        // its box, the legacy one falls back to 24x24.
        Assert.Contains("/Rect[400 700 600 780]", raw);
        Assert.Contains("/Rect[72 600 96 624]", raw);
        // /Open true: viewers show the note contents without a click —
        // otherwise the configured text stays hidden behind the icon.
        Assert.Matches(@"/Open\s*true", raw);

        // And the text itself survives (PdfPig reads /Contents back).
        using var document = PdfDocument.Open(edited);
        var notes = document.GetPage(1).GetAnnotations()
            .Where(a => a.Type == AnnotationType.Text).ToList();
        Assert.Contains(notes, a => a.Content == "Big note.");
        Assert.Contains(notes, a => a.Content == "Legacy note.");
    }

    [Fact]
    public async Task PlaceholderTextField_EmptyValueAndGrayHint()
    {
        var pdf = await FixtureAsync();
        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"ph","value":"Your name here","placeholder":true,"fontSize":11,"color":"#1a1a1a"}"""));

        // The hint is NOT the field value: /V must stay empty so the
        // filler types straight over it without clearing anything.
        using var document = PdfDocument.Open(edited);
        Assert.True(document.TryGetForm(out var acroForm));
        var field = Assert.Single(AcroFormExtensions.GetFields(acroForm).OfType<AcroTextField>(),
            f => NameOf(f) == "ph");
        Assert.True(string.IsNullOrEmpty(field.Value));

        // The appearance stream draws the hint text in gray (0.55 0.55 0.55)
        // while /DA keeps the CHOSEN color (#1a1a1a -> 26/255 = 0.1 after
        // Fmt rounding): viewers regenerate the appearance from /DA once a
        // filler types, so typed text must come out in the configured color,
        // not gray.
        var raw = Encoding.Latin1.GetString(edited);
        Assert.Contains("0.55 0.55 0.55 rg", raw);
        // The gray op alone is not enough: the appearance must DRAW the hint
        // text (a regression once shipped `() Tj` — gray but blank).
        Assert.Contains("(Your name here) Tj", raw);
        // (/DA may be serialized with or without parentheses around the
        // literal — the content is what matters.)
        Assert.Matches(
            @"/DA\s*\(?\s*/Helv 11 Tf 0\.1 0\.1 0\.1 rg", raw);
    }

    [Fact]
    public void RadioGroupWithTwoCheckedKids_IsRejected()
    {
        // The parent's /V and the kids' /AS values must agree; two checked
        // kids would show two options selected at once.
        var ex = Assert.Throws<ConversionException>(() => PdfFormElementParser.Parse(ElementJson(
            """{"kind":"radio","page":1,"x":72,"y":700,"w":16,"h":16,"group":"g","state":"A","checked":true}""",
            """{"kind":"radio","page":1,"x":96,"y":700,"w":16,"h":16,"group":"g","state":"B","checked":true}""")));
        Assert.Contains("at most one", ex.Message);
    }

    [Fact]
    public void OversizedElementsJson_IsRejectedBeforeDeserialization()
    {
        // The cap must fire on the raw string length, before STJ
        // materializes anything (a legit payload lands around 1.5 MB).
        var json = new string('x', PdfFormElementParser.MaxElementsJsonLength + 1);
        var ex = Assert.Throws<ConversionException>(() => PdfFormElementParser.Parse(json));
        Assert.Contains("too large", ex.Message);
    }

    [Fact]
    public void NonEncodablePageText_IsRejected()
    {
        // Content-stream text is drawn with WinAnsi bytes; CJK would
        // silently become '?' on the page, so it is refused up front.
        var ex = Assert.Throws<ConversionException>(() => PdfFormElementParser.Parse(
            """[{"kind":"page-text","page":1,"x":72,"y":700,"text":"Hej 中文"}]"""));
        Assert.Contains("cannot be drawn", ex.Message);
    }

    [Theory]
    [InlineData("plain ASCII", true)]
    [InlineData("\u00C6lle \u00F8 \u00E6", true)]   // Latin-1
    [InlineData("\u2014 \u20AC \u2039>", true)]    // cp1252 specials
    [InlineData("\u00A0\u00AF", true)]              // NBSP + macron (0xA0-0xFF band)
    [InlineData("\u4E2D\u6587", false)]             // CJK
    [InlineData("\u0080", false)]                   // C1 band: becomes '?'
    [InlineData("\u0001", true)]                    // C0 controls pass through Encode unchanged
    public void WinAnsiIsEncodable_MatchesCp1252Coverage(string text, bool expected) =>
        Assert.Equal(expected, WinAnsi.IsEncodable(text));

    [Fact]
    public async Task PageText_DoesNotReuseExistingPageFontKey()
    {
        // Hand-built fixture (NOT LibreOffice/PdfSharp — this hostile
        // structure is exactly what no generator produces, and the fixture
        // must not share code with the writer): a one-page PDF whose page
        // resources already define /F1 as ZapfChancery. The writer must add
        // Helvetica under a fresh key instead of clobbering /F1.
        var pdf = BuildSinglePagePdf(new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                  "/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            [4] = "<< /Type /Font /Subtype /Type1 /BaseFont /ZapfChancery-MediumItalic " +
                  "/Encoding /WinAnsiEncoding >>",
        }, content: "BT /F1 24 Tf 72 700 Td (Handcrafted fixture.) Tj ET");

        var edited = await EditAsync(pdf, ElementJson(
            """{"kind":"page-text","page":1,"x":72,"y":60,"text":"Added text.","fontSize":12}"""));

        using var document = PdfDocument.Open(edited);
        Assert.Contains("Handcrafted fixture.", document.GetPage(1).Text);
        Assert.Contains("Added text.", document.GetPage(1).Text);

        // PdfSharp read-back (verification only — the fixture itself stays
        // hand-built): /F1 is still ZapfChancery and Helvetica landed under
        // the writer's first free key.
        using var doc = PdfSharp.Pdf.IO.PdfReader.Open(
            new MemoryStream(edited), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify);
        var fonts = doc.Pages[0].Resources.Elements.GetDictionary("/Font")!;
        var f1 = fonts.Elements.GetDictionary("/F1");
        Assert.NotNull(f1);
        Assert.Contains("ZapfChancery-MediumItalic", f1!.Elements.GetName("/BaseFont"));
        var helvetica = fonts.Elements.GetDictionary("/TTHelvetica2");
        Assert.NotNull(helvetica);
        Assert.Contains("/Helvetica", helvetica!.Elements.GetName("/BaseFont"));
    }

    [Fact]
    public async Task MalformedAcroForm_IsAUserFacingError()
    {
        // /AcroForm pointing at an integer instead of a dictionary: the old
        // code NRE'd deep in FieldArray(); it must surface as a
        // ConversionException instead.
        var pdf = BuildSinglePagePdf(new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            [4] = "42",
        });

        var ex = await Assert.ThrowsAsync<ConversionException>(() => EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":""}""")));
        Assert.Contains("malformed", ex.Message);
    }

    [Fact]
    public async Task NonArrayFieldList_IsAUserFacingError()
    {
        // A well-formed /AcroForm whose /Fields is not an array: same story.
        var pdf = BuildSinglePagePdf(new Dictionary<int, string>
        {
            [1] = "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>",
            [2] = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            [3] = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>",
            [4] = "<< /Fields 42 >>",
        });

        var ex = await Assert.ThrowsAsync<ConversionException>(() => EditAsync(pdf, ElementJson(
            """{"kind":"text-field","page":1,"x":72,"y":700,"w":200,"h":22,"name":"f","value":""}""")));
        Assert.Contains("malformed", ex.Message);
    }

    /// <summary>
    /// Assembles a minimal PDF from numbered object bodies with a computed
    /// xref table — for hostile structures no PDF generator produces.
    /// </summary>
    private static byte[] BuildSinglePagePdf(Dictionary<int, string> objects, string? content = null)
    {
        if (content is not null)
        {
            objects[5] = $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";
        }

        // Objects must be numbered 1..max with no gaps.
        var count = objects.Keys.Max();
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new Dictionary<int, long>();
        foreach (var (number, body) in objects.OrderBy(o => o.Key))
        {
            offsets[number] = sb.Length;
            sb.Append($"{number} 0 obj\n{body}\nendobj\n");
        }

        var xrefOffset = sb.Length;
        sb.Append($"xref\n0 {count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string? NameOf(AcroFieldBase field) =>
        field.Information.MappingName ?? field.Information.PartialName ?? field.Information.AlternateName;
}