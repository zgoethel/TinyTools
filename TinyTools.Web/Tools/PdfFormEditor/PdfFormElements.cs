using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TinyTools.Web.Tools.PdfFormEditor;

/// <summary>The element kinds the editor can create.</summary>
public enum PdfFormElementKind
{
    TextField,
    Checkbox,
    Radio,
    Dropdown,
    Note,
    PageText,
}

/// <summary>
/// One element the client asks the editor to add: a form field (text,
/// checkbox, radio kid, dropdown), a sticky note, or free text drawn onto
/// the page. Coordinates are PDF points in the page's unrotated user space
/// (bottom-left origin), exactly what the browser sends after
/// pdf.js <c>viewport.convertToPdfPoint</c>.
/// </summary>
public sealed record PdfFormElement(
    PdfFormElementKind Kind,
    int Page,
    double X,
    double Y,
    double W,
    double H)
{
    // Field-only properties.
    public string? Name { get; init; }
    public string? Value { get; init; }
    public bool ReadOnly { get; init; }
    /// <summary>
    /// When true, <see cref="Value"/> is placeholder (hint) text: drawn in
    /// gray inside the appearance but NOT stored as the field value, so
    /// fillers can type without clearing it first.
    /// </summary>
    public bool Placeholder { get; init; }
    public bool Checked { get; init; }
    public string? Group { get; init; }
    public string? State { get; init; }
    public IReadOnlyList<string>? Options { get; init; }
    public string? Selected { get; init; }

    // Note / page-text properties.
    public string? Text { get; init; }

    // Shared look.
    public double FontSize { get; init; } = 10;
    public string Color { get; init; } = "#1a1a1a";
}

/// <summary>
/// Wire shape of one element (the client's JSON): a single object per kind
/// with the irrelevant properties left null. Kept separate from the
/// validated record so parsing failures and validation failures stay
/// distinguishable, and so the JSON contract lives in one place.
/// </summary>
public sealed class PdfFormElementDto
{
    [JsonPropertyName("kind")]
    public string? Kind { get; set; }

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }

    [JsonPropertyName("w")]
    public double W { get; set; }

    [JsonPropertyName("h")]
    public double H { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("value")]
    public string? Value { get; set; }

    [JsonPropertyName("readOnly")]
    public bool ReadOnly { get; set; }

    [JsonPropertyName("placeholder")]
    public bool Placeholder { get; set; }

    [JsonPropertyName("checked")]
    public bool Checked { get; set; }

    [JsonPropertyName("group")]
    public string? Group { get; set; }

    [JsonPropertyName("state")]
    public string? State { get; set; }

    [JsonPropertyName("options")]
    public List<string>? Options { get; set; }

    [JsonPropertyName("selected")]
    public string? Selected { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }

    [JsonPropertyName("fontSize")]
    public double FontSize { get; set; } = 10;

    [JsonPropertyName("color")]
    public string Color { get; set; } = "#1a1a1a";
}

/// <summary>
/// Parses and validates the client's element list against an opened PDF.
/// Every failure is a <see cref="ConversionException"/> with a message
/// safe to show the user.
/// </summary>
public static class PdfFormElementParser
{
    public const int MaxElements = 500;
    public const int MaxNameLength = 64;
    public const int MaxFieldValueLength = 2000;
    public const int MaxNoteTextLength = 4000;
    public const int MaxOptionLength = 100;
    public const int MaxOptions = 100;
    public const double MinFontSize = 4;
    public const double MaxFontSize = 72;
    public const double MinBoxSide = 4;
    public const double MaxBoxSide = 4096;

    /// <summary>
    /// Cap on the raw elements JSON string. 500 elements with every
    /// length cap maxed out lands around 1.5 MB; 32 MB is already
    /// absurd headroom and still far below the multipart upload limit,
    /// so deserialization can't be turned into a memory amplifier.
    /// </summary>
    public const int MaxElementsJsonLength = 32 * 1024 * 1024;

    private static readonly JsonSerializerOptions DeserializeOptions = new()
    {
        // The client sends camelCase; tolerate unknown properties so a newer
        // client can add fields without breaking an older server.
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Parses the JSON array payload into validated elements.</summary>
    public static IReadOnlyList<PdfFormElement> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        // The shape rules cap a legitimate payload at a few MB (500 elements
        // × the per-field length limits); reject anything wilder before STJ
        // materializes it — the multipart limit alone (~1 GB) would otherwise
        // let a caller push a multi-hundred-MB string through the pipeline.
        if (json.Length > MaxElementsJsonLength)
        {
            throw new ConversionException(
                $"The editor payload is too large (limit {MaxElementsJsonLength / (1024 * 1024)} MB).");
        }

        List<PdfFormElementDto>? dtos;
        try
        {
            dtos = JsonSerializer.Deserialize<List<PdfFormElementDto>>(json, DeserializeOptions);
        }
        catch (JsonException)
        {
            throw new ConversionException("The editor payload is not valid JSON.");
        }

        if (dtos is null || dtos.Count == 0)
        {
            return [];
        }

        if (dtos.Count > MaxElements)
        {
            throw new ConversionException(
                $"Too many elements ({dtos.Count}); the limit is {MaxElements}.");
        }

        var elements = new List<PdfFormElement>(dtos.Count);
        for (var i = 0; i < dtos.Count; i++)
        {
            // STJ happily deserializes a literal `null` array entry; without
            // this guard ValidateShape NREs and the request 500s instead of
            // failing with the documented user-safe ConversionException.
            if (dtos[i] is null)
            {
                throw new ConversionException(
                    $"Element {i + 1}: malformed payload (expected an object).");
            }
            elements.Add(ValidateShape(dtos[i], i + 1));
        }

        ValidateCrossElement(elements);
        return elements;
    }

    private static PdfFormElement ValidateShape(PdfFormElementDto dto, int position)
    {
        var kind = dto.Kind?.Trim().ToLowerInvariant() switch
        {
            "text-field" => PdfFormElementKind.TextField,
            "checkbox" => PdfFormElementKind.Checkbox,
            "radio" => PdfFormElementKind.Radio,
            "dropdown" => PdfFormElementKind.Dropdown,
            "note" => PdfFormElementKind.Note,
            "page-text" => PdfFormElementKind.PageText,
            _ => throw new ConversionException(
                $"Element {position}: unknown kind '{dto.Kind}'."),
        };

        if (dto.Page < 1)
        {
            throw new ConversionException($"Element {position}: the page number must be 1 or greater.");
        }

        if (!IsFinite(dto.X) || !IsFinite(dto.Y) || !IsFinite(dto.W) || !IsFinite(dto.H))
        {
            throw new ConversionException($"Element {position}: geometry must be numbers.");
        }

        // Notes are resizable now, but legacy/hostile payloads may omit w/h
        // (they used to be fixed at 24x24): default those to the classic
        // icon size before the bound check. Page text is drawn content (its
        // box is only a client-side handle), so it skips box bounds here.
        if (kind == PdfFormElementKind.Note)
        {
            if (dto.W <= 0) { dto.W = 24; }
            if (dto.H <= 0) { dto.H = 24; }
        }

        if (kind is PdfFormElementKind.TextField or PdfFormElementKind.Checkbox
            or PdfFormElementKind.Radio or PdfFormElementKind.Dropdown
            or PdfFormElementKind.Note)
        {
            if (dto.W < MinBoxSide || dto.W > MaxBoxSide || dto.H < MinBoxSide || dto.H > MaxBoxSide)
            {
                throw new ConversionException(
                    $"Element {position}: width and height must be between " +
                    $"{MinBoxSide:0.#} and {MaxBoxSide:0} points.");
            }
        }

        if (dto.FontSize is < MinFontSize or > MaxFontSize)
        {
            throw new ConversionException(
                $"Element {position}: font size must be between " +
                $"{MinFontSize:0.#} and {MaxFontSize:0} points.");
        }

        // Validate the color now so the record can keep the original string.
        ParseColor(dto.Color, position);

        switch (kind)
        {
            case PdfFormElementKind.TextField:
                RequireName(dto.Name, position);
                if ((dto.Value?.Length ?? 0) > MaxFieldValueLength)
                {
                    throw new ConversionException(
                        $"Element {position}: the field value is longer than " +
                        $"{MaxFieldValueLength} characters.");
                }

                if (dto.Placeholder && string.IsNullOrWhiteSpace(dto.Value))
                {
                    throw new ConversionException(
                        $"Element {position}: a placeholder needs text — " +
                        "uncheck it for an empty value.");
                }

                break;

            case PdfFormElementKind.Checkbox:
                RequireName(dto.Name, position);
                break;

            case PdfFormElementKind.Radio:
                RequireName(dto.Group, position, "radio group");
                RequireState(dto.State, position);
                break;

            case PdfFormElementKind.Dropdown:
                RequireName(dto.Name, position);
                ValidateOptions(dto, position);
                break;

            case PdfFormElementKind.Note:
                if (string.IsNullOrWhiteSpace(dto.Text))
                {
                    throw new ConversionException($"Element {position}: a sticky note needs text.");
                }

                if (dto.Text!.Length > MaxNoteTextLength)
                {
                    throw new ConversionException(
                        $"Element {position}: the note text is longer than {MaxNoteTextLength} characters.");
                }

                break;

            case PdfFormElementKind.PageText:
                if (string.IsNullOrWhiteSpace(dto.Text))
                {
                    throw new ConversionException($"Element {position}: page text needs content.");
                }

                if (dto.Text!.Length > MaxNoteTextLength)
                {
                    throw new ConversionException(
                        $"Element {position}: the text is longer than {MaxNoteTextLength} characters.");
                }

                // Content-stream text is drawn with Base-14 Helvetica +
                // WinAnsi bytes; anything outside that table would silently
                // appear as '?' in the output PDF, so refuse it up front.
                if (!WinAnsi.IsEncodable(dto.Text))
                {
                    throw new ConversionException(
                        $"Element {position}: page text contains characters that cannot be drawn " +
                        "(only ASCII, Latin-1 and common typographic characters are supported).");
                }

                break;
        }

        return new PdfFormElement(kind, dto.Page, dto.X, dto.Y, dto.W, dto.H)
        {
            Name = dto.Name?.Trim(),
            Value = dto.Value,
            ReadOnly = dto.ReadOnly,
            Placeholder = dto.Placeholder,
            Checked = dto.Checked,
            Group = dto.Group?.Trim(),
            State = dto.State?.Trim(),
            Options = dto.Options?.Select(o => o.Trim()).ToList(),
            Selected = dto.Selected?.Trim(),
            Text = dto.Text,
            FontSize = dto.FontSize,
            Color = dto.Color,
        };
    }

    // Name uniqueness: text fields, checkboxes and dropdowns each own their
    // name; radio kids share the group name and must not reuse a state.
    private static void ValidateCrossElement(IReadOnlyList<PdfFormElement> elements)
    {
        var ownedNames = new HashSet<string>(StringComparer.Ordinal);
        var radioStates = new HashSet<string>(StringComparer.Ordinal);
        var checkedGroups = new HashSet<string>(StringComparer.Ordinal);

        foreach (var element in elements)
        {
            switch (element.Kind)
            {
                case PdfFormElementKind.TextField:
                case PdfFormElementKind.Checkbox:
                case PdfFormElementKind.Dropdown:
                    if (!ownedNames.Add(element.Name!))
                    {
                        throw new ConversionException(
                            $"Two fields share the name '{element.Name}'; field names must be unique.");
                    }

                    break;

                case PdfFormElementKind.Radio:
                    if (!radioStates.Add($"{element.Group}\u0000{element.State}"))
                    {
                        throw new ConversionException(
                            $"The radio group '{element.Group}' has two options named " +
                            $"'{element.State}'; option names must be unique within a group.");
                    }

                    // One selected kid per group: the parent's /V and the
                    // kids' /AS values must agree, or readers show two
                    // options selected at once.
                    if (element.Checked && !checkedGroups.Add(element.Group!))
                    {
                        throw new ConversionException(
                            $"The radio group '{element.Group}' has more than one option " +
                            "selected by default; a radio button allows at most one.");
                    }

                    break;
            }
        }

        // A radio group name must not collide with another field's name.
        foreach (var element in elements.Where(e => e.Kind == PdfFormElementKind.Radio))
        {
            if (ownedNames.Contains(element.Group!))
            {
                throw new ConversionException(
                    $"The radio group '{element.Group}' collides with a field of the same name.");
            }
        }
    }

    private static void RequireName(string? name, int position, string what = "field")
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ConversionException($"Element {position}: the {what} needs a name.");
        }

        if (name!.Length > MaxNameLength)
        {
            throw new ConversionException(
                $"Element {position}: the {what} name is longer than {MaxNameLength} characters.");
        }

        RequirePrintableAscii(name, position, what);
    }

    private static void RequireState(string? state, int position)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            throw new ConversionException($"Element {position}: a radio option needs a name.");
        }

        if (state!.Length > MaxOptionLength)
        {
            throw new ConversionException(
                $"Element {position}: the radio option name is longer than {MaxOptionLength} characters.");
        }

        RequirePrintableAscii(state, position, "radio option");

        if (string.Equals(state, "Off", StringComparison.Ordinal))
        {
            throw new ConversionException(
                $"Element {position}: 'Off' is reserved as the unselected radio state; " +
                "choose a different option name.");
        }
    }

    // Names, groups, states and options become PDF *names* (/AP keys, /CA
    // appearance states) or exact-match values; PdfSharp escapes non-ASCII
    // names as UTF-8 #XX hex, which viewers do not reliably match back
    // against the /CA string. Printable ASCII keeps every writer/reader
    // agreeing; free text (values, notes, page text) may be wider.
    private static void RequirePrintableAscii(string value, int position, string what)
    {
        if (value.Any(c => c is < (char)0x20 or > (char)0x7E))
        {
            throw new ConversionException(
                $"Element {position}: the {what} may only contain printable ASCII " +
                "characters (the standard PDF fonts cover Western European text only).");
        }
    }

    private static void ValidateOptions(PdfFormElementDto dto, int position)
    {
        if (dto.Options is null || dto.Options.Count == 0)
        {
            throw new ConversionException($"Element {position}: a dropdown needs at least one option.");
        }

        if (dto.Options.Count > MaxOptions)
        {
            throw new ConversionException(
                $"Element {position}: a dropdown takes at most {MaxOptions} options.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in dto.Options)
        {
            if (string.IsNullOrWhiteSpace(option))
            {
                throw new ConversionException(
                    $"Element {position}: dropdown options must not be blank.");
            }

            if (option.Trim().Length > MaxOptionLength)
            {
                throw new ConversionException(
                    $"Element {position}: dropdown options are limited to {MaxOptionLength} characters.");
            }

            RequirePrintableAscii(option.Trim(), position, "dropdown option");

            if (!seen.Add(option.Trim()))
            {
                throw new ConversionException(
                    $"Element {position}: the dropdown option '{option.Trim()}' appears twice.");
            }
        }

        if (string.IsNullOrWhiteSpace(dto.Selected) ||
            !dto.Options.Any(o => o.Trim() == dto.Selected!.Trim()))
        {
            throw new ConversionException(
                $"Element {position}: the dropdown's selected value must be one of its options.");
        }
    }

    /// <summary>Parses #RRGGBB; returns null-safe failures as ConversionException.</summary>
    public static (byte R, byte G, byte B) ParseColor(string? color, int position)
    {
        if (color is null ||
            color.Length != 7 || color[0] != '#' ||
            !uint.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            throw new ConversionException(
                $"Element {position}: colors must be #RRGGBB hex (e.g. #1a1a1a).");
        }

        return ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
}

/// <summary>
/// WinAnsi (cp1252) byte encoding for hand-written PDF content streams:
/// Latin-1 range maps to the same byte value, the cp1252 specials map to
/// their fixed bytes, everything else becomes '?'. Dependency-free so the
/// editor needs no codepages registration.
/// </summary>
public static class WinAnsi
{
    // Unicode code point -> cp1252 byte, for the 27 non-Latin-1 specials.
    private static readonly Dictionary<int, byte> Specials = new()
    {
        [0x20AC] = 0x80, [0x201A] = 0x82, [0x0192] = 0x83, [0x201E] = 0x84,
        [0x2026] = 0x85, [0x2020] = 0x86, [0x2021] = 0x87, [0x02C6] = 0x88,
        [0x2030] = 0x89, [0x0160] = 0x8A, [0x2039] = 0x8B, [0x0152] = 0x8C,
        [0x017D] = 0x8E, [0x2018] = 0x91, [0x2019] = 0x92, [0x201C] = 0x93,
        [0x201D] = 0x94, [0x2022] = 0x95, [0x2013] = 0x96, [0x2014] = 0x97,
        [0x02DC] = 0x98, [0x2122] = 0x99, [0x0161] = 0x9A, [0x203A] = 0x9B,
        [0x0153] = 0x9C, [0x017E] = 0x9E, [0x0178] = 0x9F,
    };

    public static byte[] Encode(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c < 0x80)
            {
                bytes[i] = (byte)c;
            }
            else if (c is >= (char)0x80 and <= (char)0x9F)
            {
                // The C1 control band: cp1252 assigns it to the specials
                // below, which never come from Latin-1 text.
                bytes[i] = (byte)'?';
            }
            else if (c <= (char)0xFF)
            {
                // Latin-1 range: cp1252 shares the byte values.
                bytes[i] = (byte)c;
            }
            else if (Specials.TryGetValue(c, out var special))
            {
                bytes[i] = special;
            }
            else
            {
                // Includes the C1 control band 0x80-0x9F, which cp1252
                // assigns to the specials above (never from Latin-1 text).
                bytes[i] = (byte)'?';
            }
        }

        return bytes;
    }

    /// <summary>Encloses a WinAnsi-encoded PDF literal string, escaping ( ) and \.</summary>
    public static string Literal(string text)
    {
        var builder = new StringBuilder(text.Length + 2);
        builder.Append('(');
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\':
                case '(':
                case ')':
                    builder.Append('\\').Append(c);
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }

        builder.Append(')');
        return builder.ToString();
    }

    /// <summary>
    /// True when every character survives BOTH single-byte string tables
    /// (ASCII + Latin-1, identical in WinAnsiEncoding and PDFDocEncoding).
    /// Anything else (the 0x80-0x9F band, CJK, …) must be written
    /// UTF-16BE-with-BOM, because plain PDF strings default to
    /// PDFDocEncoding — a different table for exactly that band.
    /// </summary>
    public static bool IsSingleByteSafe(string text) =>
        text.All(c => c < 0x80 || (c >= (char)0xA0 && c <= (char)0xFF));

    /// <summary>
    /// True when every character has a WinAnsi (cp1252) representation —
    /// i.e. the text survives the '?' substitution in <see cref="Encode"/>
    /// unchanged. Page text and text-field appearances are drawn with
    /// Base-14 Helvetica + WinAnsi bytes, so anything else would show up
    /// as literal '?' in the PDF.
    /// </summary>
    public static bool IsEncodable(string text) =>
        text.All(c => c < 0x80 || (c >= (char)0xA0 && c <= (char)0xFF) || Specials.ContainsKey(c));
}