using System.Globalization;
using System.Runtime.CompilerServices;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.PostScript;

/// <summary>
/// The text of glyphs whose names say no character but a number. A glyph name is any name to PostScript (PLRM 5.3), and
/// printer drivers number theirs: Windows' driver writes the character code in hexadecimal (<c>G41</c> at code 65) or decimal
/// (<c>G65</c>, <c>c65</c>, <c>C65</c>), others the glyph's index in the TrueType font (<c>g36</c> at code 65). The number means
/// the code only where the font's Encoding bears it out, so a font numbered in another way keeps glyphs without text.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>What the numbers in a font's glyph names are.</summary>
    private enum GlyphNumbering
    {
        None,
        HexadecimalCode,
        DecimalCode,

        /// <summary>Glyph indexes in the order of Windows' TrueType fonts, whose glyph 3 is the space and which follow ASCII from there.</summary>
        GlyphIndex,
    }

    private sealed class EncodingNumbering
    {
        public int Version { get; set; } = -1;

        public GlyphNumbering Numbering { get; set; }

        /// <summary>The names at codes 1 to 8 whose number is the code, where no character is.</summary>
        public List<string> ControlNames { get; } = [];

        /// <summary>The name at code 32 when its number is the code.</summary>
        public string? SpaceName { get; set; }
    }

    /// <summary>From a glyph's index to its ASCII code in Windows' TrueType fonts.</summary>
    private const int FirstGlyphs = ' ' - 3;

    /// <summary>The bytes a Type 1 glyph that draws nothing needs: four random ones, two numbers of at most five, hsbw and endchar.</summary>
    private const int LongestEmptyGlyph = 16;

    private readonly ConditionalWeakTable<PsArray, EncodingNumbering> numberings = [];

    // The keys looked up for every glyph shown, made once.
    private PsObject? fontInfoKey, glyphNamesKey;

    /// <summary>The character a numbered glyph name stands for in a font with outlines, or null when the number says none.</summary>
    private string? NumberedGlyphText(PsDictionary font, string name, int selector)
    {
        if (selector is > ' ' and < 256 && FontEncodings.ZapfDingbats[selector] == name)
        {
            // ZapfDingbats under a name of the driver's: its glyphs are numbered, but not by code.
            return GlyphList.ToUnicode(name, dingbats: true);
        }

        if (name.Length is < 2 or > 4 || !char.IsAsciiLetter(name[0]) || !char.IsAsciiHexDigit(name[1])
            || Lookup(font, "Encoding") is not { Type: PsType.Array or PsType.PackedArray } encoding)
        {
            return null;
        }

        EncodingNumbering names = NumberingOf(encoding);
        int code = names.Numbering switch
        {
            GlyphNumbering.HexadecimalCode => Hexadecimal(name),
            GlyphNumbering.DecimalCode => Decimal(name),
            GlyphNumbering.GlyphIndex when Decimal(name) is >= 3 and <= '~' - FirstGlyphs and int index => index + FirstGlyphs,
            _ => -1,
        };
        if (code is < ' ' or > 255 || NumberedFromOne(font, names))
        {
            return null;
        }

        // The codes are the font's own in a symbol font, and Windows' Latin ones else.
        string fontName = Lookup(font, "FontName") is { } n ? Describe(n) : string.Empty;
        if (fontName.Contains("Dingbats", StringComparison.OrdinalIgnoreCase))
        {
            return GlyphList.ToUnicode(FontEncodings.ZapfDingbats[code], dingbats: true);
        }

        if (fontName.Contains("dings", StringComparison.OrdinalIgnoreCase))
        {
            // Wingdings and Webdings: pictures with codes of their own.
            return null;
        }

        string?[] characters = fontName.Contains("Symbol", StringComparison.OrdinalIgnoreCase) ? FontEncodings.Symbol : FontEncodings.ForName("WinAnsiEncoding")!;
        return GlyphList.ToUnicode(characters[code]);
    }

    /// <summary>
    /// Whether a font's glyphs are numbered from one in the order they were used, at the same codes: it then has glyphs where no
    /// character is. An Encoding that only names every code has none there, and a font that holds every code has an empty space
    /// at 32, where the 32nd glyph used would be drawn.
    /// </summary>
    private bool NumberedFromOne(PsDictionary font, EncodingNumbering names)
    {
        if (names.ControlNames.Count == 0 || Lookup(font, "CharStrings") is not { Type: PsType.Dictionary } charStrings)
        {
            return false;
        }

        foreach (string name in names.ControlNames)
        {
            if (charStrings.AsDictionary.Entries.ContainsKey(NameObject(name)))
            {
                return names.SpaceName is null || !charStrings.AsDictionary.Entries.TryGetValue(NameObject(names.SpaceName), out PsObject space)
                    || space.Type != PsType.String || space.Length > LongestEmptyGlyph;
            }
        }

        return false;
    }

    /// <summary>What the numbers in an Encoding's glyph names are: what most of them agree with.</summary>
    private EncodingNumbering NumberingOf(in PsObject encoding)
    {
        EncodingNumbering known = numberings.GetOrCreateValue(encoding.AsArray);
        if (known.Version == encoding.AsArray.Version)
        {
            return known;
        }

        ReadOnlySpan<PsObject> names = encoding.ArraySpan;
        int count = Math.Min(names.Length, 256), numbered = 0, hexadecimal = 0, decimals = 0, indexes = 0;
        known.ControlNames.Clear();
        known.SpaceName = null;
        Charge(16);
        for (int code = 0; code < count; code++)
        {
            if (names[code].Type != PsType.Name)
            {
                continue;
            }

            string name = names[code].AsName.ToString();
            if (name.Length is < 2 or > 4 || !char.IsAsciiLetter(name[0]) || !char.IsAsciiHexDigit(name[1]) || GlyphList.ToUnicode(name) is not null)
            {
                continue;
            }

            bool asHexadecimal = Hexadecimal(name) == code, asDecimal = Decimal(name) == code;
            numbered++;
            hexadecimal += asHexadecimal ? 1 : 0;
            decimals += asDecimal ? 1 : 0;
            indexes += code is >= ' ' and <= '~' && Decimal(name) == code - FirstGlyphs ? 1 : 0;
            if (code is >= 1 and <= 8 && (asHexadecimal || asDecimal))
            {
                known.ControlNames.Add(name);
            }

            if (code == ' ' && (asHexadecimal || asDecimal))
            {
                known.SpaceName = name;
            }
        }

        known.Version = encoding.AsArray.Version;
        known.Numbering = hexadecimal * 2 > numbered && hexadecimal >= decimals ? GlyphNumbering.HexadecimalCode
            : decimals * 2 > numbered ? GlyphNumbering.DecimalCode
            : indexes * 2 > numbered ? GlyphNumbering.GlyphIndex
            : GlyphNumbering.None;
        return known;
    }

    /// <summary>The number after a glyph name's letter, of two hexadecimal digits, or -1.</summary>
    private static int Hexadecimal(string name)
    {
        return name.Length == 3 && int.TryParse(name.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int number) ? number : -1;
    }

    /// <summary>The number after a glyph name's letter, or -1.</summary>
    private static int Decimal(string name)
    {
        return int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : -1;
    }

    /// <summary>
    /// The text the font itself gives a glyph, in the <c>GlyphNames2Unicode</c> dictionary Windows' driver adds to FontInfo: a
    /// string of UTF-16 code units by glyph name (or CID), or null.
    /// </summary>
    private string? FontInfoText(PsDictionary font, string? name, int selector)
    {
        if (!font.Entries.TryGetValue(fontInfoKey ??= NameObject("FontInfo"), out PsObject info) || info.Type != PsType.Dictionary
            || !info.AsDictionary.Entries.TryGetValue(glyphNamesKey ??= NameObject("GlyphNames2Unicode"), out PsObject texts) || texts.Type != PsType.Dictionary
            || texts.AsDictionary.Count == 0 || !texts.AsDictionary.Entries.TryGetValue(name is not null ? NameObject(name) : PsObject.Integer(selector), out PsObject text)
            || text.Type != PsType.String || text.Length is 0 or > 64 || text.Length % 2 != 0)
        {
            return null;
        }

        string made = System.Text.Encoding.BigEndianUnicode.GetString(text.StringSpan);
        return made.Contains('\0', StringComparison.Ordinal) || made.Contains('\uFFFD', StringComparison.Ordinal) ? null : made;
    }
}
