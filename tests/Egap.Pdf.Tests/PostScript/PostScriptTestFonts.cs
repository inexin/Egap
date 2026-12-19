using System.Globalization;
using System.Text;

using Egami.Fonts;

using Egap.Pdf.Fonts;

using Type1Font = Egap.Pdf.Fonts.Type1Font;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// Font programs for the PostScript font tests, made here: a Type 1 font whose charstrings are assembled from the Type 1
/// spec's operators (glyph shapes drawn for these tests), the same glyphs as a CFF FontSet and as a CIDFontType 0 font,
/// and Type 42 and CIDFontType 2 fonts built from <c>files/fonts/NotoSans-Latin.ttf</c> (SIL Open Font License).
/// </summary>
internal static class PostScriptTestFonts
{
    /// <summary>The Type 1 test glyphs (1000 units per em), with the Subrs they call.</summary>
    public static readonly (string Name, byte[] CharString)[] Glyphs =
    [
        (".notdef", Cs(0, 250, "hsbw", "endchar")),
        ("space", Cs(0, 300, "hsbw", "endchar")),
        ("A", Cs(0, 600, "hsbw", 50, 0, "rmoveto", 500, 0, "rlineto", -250, 700, "rlineto", "closepath", "endchar")),
        ("B", Cs(0, 500, "hsbw", 50, 0, "rmoveto", 400, 0, "rlineto", 0, 600, "rlineto", -400, 0, "rlineto", "closepath", "endchar")),
        ("acute", Cs(0, 300, "hsbw", 100, 750, "rmoveto", 100, 0, "rlineto", -50, 100, "rlineto", "closepath", "endchar")),

        // seac (Type 1 spec 6.4): A with the acute moved 150 units right.
        ("Aacute", Cs(0, 600, "hsbw", 0, 150, 0, 65, 194, "seac")),

        // Flex (Type 1 spec 8.3) from (50, 0) through (250, 20) to (450, 0), then up and back.
        ("F", Cs(0, 600, "hsbw", 50, 0, "rmoveto", 1, "callsubr",
            200, 20, "rmoveto", 2, "callsubr", -150, -10, "rmoveto", 2, "callsubr", 100, 10, "rmoveto", 2, "callsubr",
            50, 0, "rmoveto", 2, "callsubr", 50, 0, "rmoveto", 2, "callsubr", 100, -10, "rmoveto", 2, "callsubr",
            50, -10, "rmoveto", 2, "callsubr", 50, 450, 0, 0, "callsubr", 0, 300, "rlineto", -400, 0, "rlineto", "closepath", "endchar")),

        // Hint replacement (Type 1 spec 8.1) and dot sections (6.3) around a square.
        ("H", Cs(0, 600, "hsbw", 0, 100, "hstem", 50, 0, "rmoveto", 4, 1, 3, "callothersubr", "pop", "callsubr",
            "dotsection", 500, 0, "rlineto", 0, 500, "rlineto", "dotsection", -500, 0, "rlineto", "closepath", "endchar")),

        // A glyph whose name the glyph list does not know.
        ("g123x", Cs(0, 400, "hsbw", 50, 0, "rmoveto", 300, 300, "rlineto", -300, 0, "rlineto", "closepath", "endchar")),
        ("quoteright", Cs(0, 200, "hsbw", 50, 500, "rmoveto", 100, 200, "rlineto", -50, 0, "rlineto", "closepath", "endchar")),
    ];

    /// <summary>The Subrs: the four the spec reserves for flex and hint replacement, and the replacement hints.</summary>
    public static readonly byte[][] Subrs =
    [
        Cs(3, 0, "callothersubr", "pop", "pop", "setcurrentpoint", "return"),
        Cs(0, 1, "callothersubr", "return"),
        Cs(0, 2, "callothersubr", "return"),
        Cs("return"),
        Cs(0, 50, "vstem", "return"),
    ];

    /// <summary>Codes of the Type 1 test font's Encoding (StandardEncoding codes where it has them).</summary>
    public static readonly (int Code, string Name)[] Encoding =
    [
        (32, "space"), (65, "A"), (66, "B"), (70, "F"), (72, "H"), (97, "Aacute"), (194, "acute"), (120, "g123x"), (39, "quoteright"),
        (121, "nosuchglyph"),
    ];

    /// <summary>
    /// A Type 1 font program: the clear part, then the Private dictionary and CharStrings encrypted with eexec (hexadecimal
    /// or binary), the charstrings encrypted with <paramref name="lenIV"/> random bytes (-1: not encrypted).
    /// </summary>
    public static string Type1(string fontName = "EgapTest", bool binary = false, int lenIV = 4, bool standardEncoding = false, int? truncateAt = null)
    {
        StringBuilder clear = new();
        clear.Append("%!PS-AdobeFont-1.0: ").Append(fontName).Append(" 001\n12 dict begin\n");
        clear.Append("/FontInfo 2 dict dup begin /FullName (Egap Test) readonly def end readonly def\n");
        clear.Append("/FontName /").Append(fontName).Append(" def\n");
        if (standardEncoding)
        {
            clear.Append("/Encoding StandardEncoding def\n");
        }
        else
        {
            clear.Append("/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for\n");
            foreach ((int code, string name) in Encoding)
            {
                clear.Append(CultureInfo.InvariantCulture, $"dup {code} /{name} put\n");
            }

            clear.Append("readonly def\n");
        }

        clear.Append("/PaintType 0 def\n/FontType 1 def\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/FontBBox {0 0 600 900} readonly def\n");
        clear.Append("currentdict end\ncurrentfile eexec\n");

        using MemoryStream priv = new();
        void Text(string s) => priv.Write(Latin1(s));
        Text("dup /Private 9 dict dup begin\n/RD {string currentfile exch readstring pop} executeonly def\n");
        Text("/ND {noaccess def} executeonly def\n/NP {noaccess put} executeonly def\n");
        Text(string.Create(CultureInfo.InvariantCulture, $"/lenIV {lenIV} def\n/MinFeature {{16 16}} def\n/password 5839 def\n/BlueValues [] def\n"));
        Text("/OtherSubrs [ {} {} {} {pop 3} ] def\n");
        Text(string.Create(CultureInfo.InvariantCulture, $"/Subrs {Subrs.Length} array\n"));
        for (int i = 0; i < Subrs.Length; i++)
        {
            byte[] cs = EncryptCharString(Subrs[i], lenIV);
            Text(string.Create(CultureInfo.InvariantCulture, $"dup {i} {cs.Length} RD "));
            priv.Write(cs);
            Text(" NP\n");
        }

        Text("ND\n");
        Text(string.Create(CultureInfo.InvariantCulture, $"2 index /CharStrings {Glyphs.Length} dict dup begin\n"));
        foreach ((string name, byte[] charString) in Glyphs)
        {
            byte[] cs = EncryptCharString(charString, lenIV);
            Text(string.Create(CultureInfo.InvariantCulture, $"/{name} {cs.Length} RD "));
            priv.Write(cs);
            Text(" ND\n");
        }

        Text("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
        byte[] cipher = Eexec(priv.ToArray());
        if (truncateAt is int cut)
        {
            cipher = cipher[..Math.Min(cut, cipher.Length)];
        }

        StringBuilder program = new(clear.ToString());
        if (binary)
        {
            program.Append(System.Text.Encoding.Latin1.GetString(cipher));
        }
        else
        {
            string hex = Convert.ToHexString(cipher).ToLowerInvariant();
            for (int i = 0; i < hex.Length; i += 64)
            {
                program.Append(hex.AsSpan(i, Math.Min(64, hex.Length - i))).Append('\n');
            }
        }

        program.Append('\n');
        for (int i = 0; i < 8; i++)
        {
            program.Append('0', 64).Append('\n');
        }

        program.Append("cleartomark\n");
        return program.ToString();
    }

    /// <summary>
    /// A Type 1 font whose glyphs have the names given, each at its code: a triangle as wide as any, or nothing for the code of
    /// the space. <paramref name="extra"/> goes into the font dictionary, and <paramref name="glyphs"/> names those the font holds
    /// when the Encoding names more.
    /// </summary>
    public static string Type1Named(string fontName, IEnumerable<(int Code, string Name)> encoding, string extra = "", IEnumerable<string>? glyphs = null)
    {
        StringBuilder font = new();
        font.Append(CultureInfo.InvariantCulture, $"16 dict begin /FontName /{fontName} def /FontType 1 def /PaintType 0 def /FontMatrix [0.001 0 0 0.001 0 0] def\n");
        font.Append("/FontBBox {0 0 600 900} def /Private << /lenIV 4 /BlueValues [] /password 5839 /MinFeature {16 16} /Subrs [] >> def\n");
        font.Append("/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for\n");
        HashSet<string> empty = [".notdef"], drawn = [];
        foreach ((int code, string name) in encoding)
        {
            font.Append(CultureInfo.InvariantCulture, $"dup {code} /{name} put\n");
            _ = code == ' ' ? empty.Add(name) : drawn.Add(name);
        }

        font.Append("def ").Append(extra).Append("\n/CharStrings 300 dict dup begin\n");
        string space = Convert.ToHexString(EncryptCharString(Cs(0, 600, "hsbw", "endchar"), 4));
        string triangle = Convert.ToHexString(EncryptCharString(Cs(0, 600, "hsbw", 50, 0, "rmoveto", 500, 0, "rlineto", -250, 700, "rlineto", "closepath", "endchar"), 4));
        HashSet<string>? held = glyphs is null ? null : [.. glyphs, ".notdef"];
        foreach (string name in empty.Concat(drawn.Except(empty)).Where(n => held?.Contains(n) != false))
        {
            font.Append(CultureInfo.InvariantCulture, $"/{name} <{(empty.Contains(name) ? space : triangle)}> def\n");
        }

        return font.Append(CultureInfo.InvariantCulture, $"end def currentdict end /{fontName} exch definefont pop\n").ToString();
    }

    /// <summary>The test glyphs as a CFF font, through Egap's Type 1 to CFF conversion.</summary>
    public static byte[] Cff(string fontName)
    {
        return Type1Font.FromParts(fontName, [0, 0, 600, 900], Glyphs.Select(g => (g.Name, g.CharString, (IReadOnlyList<byte[]?>)Subrs)), 1_000_000).Cff;
    }

    /// <summary>A CFF FontSet resource (5176 appendix): FontSetInit's StartData followed by the CFF bytes.</summary>
    public static string CffFontSet(string fontName)
    {
        byte[] cff = Cff(fontName);
        return "%!PS-Adobe-3.0 Resource-FontSet\n/FontSetInit /ProcSet findresource begin\n"
            + string.Create(CultureInfo.InvariantCulture, $"/{fontName} {cff.Length} StartData ") + System.Text.Encoding.Latin1.GetString(cff) + "\nend\n";
    }

    /// <summary>
    /// A CIDFontType 0 font (5014) through the CIDInit procset: the test glyphs A and B at CIDs 34 and 35 (A and B in
    /// Adobe-Japan1), .notdef at CID 0, in GlyphData behind a CIDMap.
    /// </summary>
    public static string CidType0(string name = "EgapCID", bool hex = false)
    {
        const int CidCount = 40;
        Dictionary<int, byte[]> byCid = new()
        {
            [0] = Glyphs[0].CharString,
            [34] = Glyphs[2].CharString,
            [35] = Glyphs[3].CharString,
        };
        using MemoryStream data = new();
        int offset = (CidCount + 1) * 5;
        List<byte[]> bodies = [];
        for (int cid = 0; cid <= CidCount; cid++)
        {
            data.WriteByte(0);
            data.Write([(byte)(offset >> 24), (byte)(offset >> 16), (byte)(offset >> 8), (byte)offset]);
            if (cid < CidCount && byCid.TryGetValue(cid, out byte[]? cs))
            {
                bodies.Add(cs);
                offset += cs.Length;
            }
        }

        foreach (byte[] body in bodies)
        {
            data.Write(body);
        }

        byte[] glyphData = data.ToArray();
        string payload = hex ? Convert.ToHexString(glyphData) + ">" : System.Text.Encoding.Latin1.GetString(glyphData);
        return "%!PS-Adobe-3.0 Resource-CIDFont\n/CIDInit /ProcSet findresource begin\n20 dict begin\n"
            + $"/CIDFontName /{name} def\n/CIDFontType 0 def\n"
            + "/CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Japan1) def /Supplement 0 def end def\n"
            + "/FontBBox [0 0 600 900] def\n/FontMatrix [1 0 0 1 0 0] def\n"
            + string.Create(CultureInfo.InvariantCulture, $"/CIDMapOffset 0 def\n/FDBytes 1 def\n/GDBytes 4 def\n/CIDCount {CidCount} def\n")
            + "/FDArray 1 array dup 0 << /FontType 1 /FontMatrix [0.001 0 0 0.001 0 0] /PaintType 0 /Private << /lenIV -1 >> >> put def\n"
            + string.Create(CultureInfo.InvariantCulture, $"({(hex ? "Hex" : "Binary")}) {glyphData.Length} StartData ") + payload + "\n";
    }

    /// <summary>A CMap through the CIDInit procset: one-byte codes, A and B to CIDs 34 and 35.</summary>
    public static string CMap(string name = "EgapTest-H", int wmode = 0)
    {
        return "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n"
            + "/CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Japan1) def /Supplement 0 def end def\n"
            + $"/CMapName /{name} def\n/CMapType 1 def\n/WMode {wmode} def\n"
            + "1 begincodespacerange <00> <FF> endcodespacerange\n1 begincidrange <41> <42> 34 endcidrange\n"
            + "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n";
    }

    /// <summary>The bytes of NotoSans-Latin.ttf.</summary>
    public static byte[] NotoSans => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));

    /// <summary>A font's glyph id for a character.</summary>
    public static ushort GlyphOf(byte[] font, char c)
    {
        Typeface face = Typeface.FromMemory(font);
        return face.TryGetGlyph(c, out ushort g) ? g : (ushort)0;
    }

    /// <summary>The sfnts array of a TrueType font: hexadecimal strings of at most 65,534 bytes.</summary>
    public static string Sfnts(byte[] font)
    {
        StringBuilder sfnts = new("[");
        for (int i = 0; i < font.Length; i += 65534)
        {
            sfnts.Append('<').Append(Convert.ToHexString(font, i, Math.Min(65534, font.Length - i))).Append(">\n");
        }

        return sfnts.Append(']').ToString();
    }

    /// <summary>A Type 42 font (5012) of NotoSans with A and B encoded at their usual codes.</summary>
    public static string Type42(string fontName = "NotoT42")
    {
        byte[] font = NotoSans;
        ushort a = GlyphOf(font, 'A'), b = GlyphOf(font, 'B');
        return $"/{fontName} << /FontType 42 /FontName /{fontName} /FontMatrix [1 0 0 1 0 0] /PaintType 0 /FontBBox [0 0 0 0]\n"
            + "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 65 /A put dup 66 /B put\n"
            + string.Create(CultureInfo.InvariantCulture, $"/CharStrings << /.notdef 0 /A {a} /B {b} >>\n")
            + "/sfnts " + Sfnts(font) + " >> definefont pop\n";
    }

    /// <summary>
    /// NotoSans as a program that adds glyphs as it goes sends it (PLRM 5.9.4): the font without glyf and loca and with an
    /// empty gdir, and each glyph's description. With <paramref name="metrics"/> false it has no hmtx either.
    /// </summary>
    public static (byte[] Font, Func<int, byte[]> Glyph, Func<int, byte[]> Metrics) Incremental(bool metrics = true)
    {
        byte[] font = NotoSans;
        Dictionary<string, (int Offset, int Length)> tables = [];
        int U16(int at) => (font[at] << 8) | font[at + 1];
        int U32(int at) => (U16(at) << 16) | U16(at + 2);
        for (int i = 0; i < U16(4); i++)
        {
            tables[System.Text.Encoding.ASCII.GetString(font, 12 + (i * 16), 4)] = (U32(20 + (i * 16)), U32(24 + (i * 16)));
        }

        bool wide = U16(tables["head"].Offset + 50) == 1;
        int Loca(int g) => wide ? U32(tables["loca"].Offset + (g * 4)) : U16(tables["loca"].Offset + (g * 2)) * 2;
        int longMetrics = U16(tables["hhea"].Offset + 34);
        string[] kept = [.. tables.Keys.Where(t => t is "cvt " or "fpgm" or "head" or "hhea" or "maxp" or "prep" || (metrics && t == "hmtx")).Order(StringComparer.Ordinal)];
        using MemoryStream made = new();
        void Put(int value, int size)
        {
            for (int s = (size - 1) * 8; s >= 0; s -= 8)
            {
                made.WriteByte((byte)(value >> s));
            }
        }

        Put(0x10000, 4);
        Put(kept.Length + 1, 2);
        Put(0, 6);
        int at = 12 + ((kept.Length + 1) * 16);
        foreach (string tag in kept)
        {
            made.Write(System.Text.Encoding.ASCII.GetBytes(tag));
            Put(0, 4);
            Put(at, 4);
            Put(tables[tag].Length, 4);
            at += (tables[tag].Length + 3) & ~3;
        }

        made.Write("gdir"u8);
        Put(0, 12);
        foreach (string tag in kept)
        {
            made.Write(font, tables[tag].Offset, tables[tag].Length);
            Put(0, (4 - (tables[tag].Length % 4)) % 4);
        }

        return (made.ToArray(),
            g => font[(tables["glyf"].Offset + Loca(g))..(tables["glyf"].Offset + Loca(g + 1))],
            g => g < longMetrics ? font[(tables["hmtx"].Offset + (g * 4))..(tables["hmtx"].Offset + (g * 4) + 4)] : throw new InvalidOperationException());
    }

    /// <summary>A CIDFontType 2 font of NotoSans whose CIDs are its glyph ids.</summary>
    public static string CidType2(string name = "NotoCID2")
    {
        byte[] font = NotoSans;
        return $"/{name} << /CIDFontType 2 /CIDFontName /{name} /FontMatrix [1 0 0 1 0 0] /FontBBox [0 0 0 0]\n"
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /CIDCount 65535 /GDBytes 2 /CIDMap 0\n"
            + "/CharStrings << /.notdef 0 >> /Encoding [] /sfnts " + Sfnts(font) + " >> /CIDFont defineresource pop\n";
    }

    /// <summary>Type 1 charstring encoding (Type 1 spec 6.2): numbers and operator names.</summary>
    public static byte[] Cs(params object[] items)
    {
        List<byte> bytes = [];
        foreach (object item in items)
        {
            if (item is int v)
            {
                if (v is >= -107 and <= 107)
                {
                    bytes.Add((byte)(v + 139));
                }
                else if (v is >= 108 and <= 1131)
                {
                    int w = v - 108;
                    bytes.Add((byte)((w >> 8) + 247));
                    bytes.Add((byte)w);
                }
                else if (v is >= -1131 and <= -108)
                {
                    int w = -v - 108;
                    bytes.Add((byte)((w >> 8) + 251));
                    bytes.Add((byte)w);
                }
                else
                {
                    bytes.Add(255);
                    bytes.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
                }

                continue;
            }

            bytes.AddRange((string)item switch
            {
                "hstem" => [1],
                "vstem" => [3],
                "vmoveto" => [4],
                "rlineto" => [5],
                "hlineto" => [6],
                "vlineto" => [7],
                "rrcurveto" => [8],
                "closepath" => [9],
                "callsubr" => [10],
                "return" => [11],
                "hsbw" => [13],
                "endchar" => [14],
                "rmoveto" => [21],
                "hmoveto" => [22],
                "dotsection" => [12, 0],
                "seac" => [12, 6],
                "sbw" => [12, 7],
                "div" => [12, 12],
                "callothersubr" => [12, 16],
                "pop" => [12, 17],
                "setcurrentpoint" => [12, 33],
                string other => throw new ArgumentException(other),
            });
        }

        return [.. bytes];
    }

    /// <summary>Charstring encryption (Type 1 spec 7.2): key 4330 after <paramref name="lenIV"/> lead bytes; -1 leaves it plain.</summary>
    public static byte[] EncryptCharString(byte[] plain, int lenIV)
    {
        return lenIV < 0 ? plain : Encrypt([.. new byte[lenIV], .. plain], 4330);
    }

    /// <summary>eexec encryption (Type 1 spec 7.2): key 55665 after four lead bytes.</summary>
    public static byte[] Eexec(byte[] plain)
    {
        return Encrypt([.. "egap"u8, .. plain], 55665);
    }

    private static byte[] Encrypt(byte[] plain, ushort key)
    {
        byte[] cipher = new byte[plain.Length];
        ushort r = key;
        for (int i = 0; i < plain.Length; i++)
        {
            byte c = (byte)(plain[i] ^ (r >> 8));
            r = (ushort)(((c + r) * 52845) + 22719);
            cipher[i] = c;
        }

        return cipher;
    }

    private static byte[] Latin1(string s) => System.Text.Encoding.Latin1.GetBytes(s);
}
