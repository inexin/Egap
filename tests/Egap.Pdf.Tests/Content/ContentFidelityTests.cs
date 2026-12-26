using System.Text;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.Tests.Content;

/// <summary>Content, CMaps and composite fonts read as the specification has them.</summary>
public sealed class ContentFidelityTests
{
    [Theory]
    [InlineData("/F /A85", "5l~>")]
    [InlineData("/F /AHx", "41>")]
    [InlineData("/F [/A85 /Fl]", "5l~>")]
    [InlineData("/F /Fl", "\u0078\u009c\u0003\u0001")]
    [InlineData("/F /DCT", "\u00ff\u00d8\u00ff\u00d9")]
    public void AnInlineImageEndsAtAnEiThatFollowsItsDataDirectly(string filter, string data)
    {
        PdfContent content = PdfContent.Parse(Encoding.Latin1.GetBytes($"q BI /W 1 /H 1 /BPC 8 /CS /G {filter} ID {data}EI Q BT (Hello) Tj ET"));

        Assert.Equal(["q", "BI", "Q", "BT", "Tj", "ET"], content.Select(o => o.Operator));
        Assert.Equal(data, Encoding.Latin1.GetString(((PdfInlineImage)content[1]).Data));
    }

    [Theory]
    [InlineData("/F /AHx ID Q q\nEI Q BI /F /AHx ID ff>EI Q", "Q q")]
    [InlineData("/F /AHx ID ff>\0\0\0\0", "ff>\0\0\0\0")]
    [InlineData("/F /A85 ID 5l\nEI Q BI /F /A85 ID 5l~>EI Q", "5l")]
    public void AnAsciiFilteredImageDoesNotReachPastItsOwnData(string image, string data)
    {
        PdfContent content = PdfContent.Parse(Encoding.Latin1.GetBytes($"BI /W 1 /H 1 /BPC 8 /CS /G {image}"));

        Assert.Equal(data, Encoding.Latin1.GetString(((PdfInlineImage)content[0]).Data));
    }

    [Fact]
    public void AFilteredInlineImageStillEndsAtAnEiAfterWhiteSpace()
    {
        PdfContent content = PdfContent.Parse("BI /W 1 /H 1 /F /Fl ID xEI yy\nEI Q"u8.ToArray());

        Assert.Equal("xEI yy", Encoding.ASCII.GetString(((PdfInlineImage)content[0]).Data));
        Assert.Equal(["BI", "Q"], content.Select(o => o.Operator));
    }

    [Fact]
    public void ARestoreTooManyInAFormLeavesThePagesSavedStatesAlone()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(100) },
        });
        form.SetDecodedBytes("Q 0 0 1 1 re f"u8.ToArray());
        PdfDictionary resources = new() { ["XObject"] = new PdfDictionary { ["Fm"] = pdf.Objects.Add(form) } };
        Matrices walker = new();

        walker.Walk(PdfContent.Parse("q 1 0 0 1 100 100 cm q 2 0 0 2 0 0 cm /Fm Do Q 0 0 1 1 re f Q 0 0 1 1 re f"u8.ToArray()), resources, PdfMatrix.Identity);

        Assert.Equal([new PdfMatrix(2, 0, 0, 2, 100, 100), new PdfMatrix(1, 0, 0, 1, 100, 100), PdfMatrix.Identity], walker.Painted);
    }

    [Theory]
    [InlineData(5, -5)]
    [InlineData(-2, -12)]
    public void CharacterSpacingIsAddedToTheVerticalAdvance(int spacing, int second)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfDictionary resources = new() { ["Font"] = new PdfDictionary { ["F"] = Composite(pdf, "Identity-V", "Identity") } };
        Matrices walker = new();

        walker.Walk(PdfContent.Parse(Encoding.ASCII.GetBytes($"BT /F 10 Tf {spacing} Tc <00010002> Tj ET")), resources, PdfMatrix.Identity);

        Assert.Equal(second, walker.Glyphs[1] - walker.Glyphs[0], 6);
    }

    [Fact]
    public void AColourSpaceResourceMayBeAName()
    {
        PdfDictionary resources = new() { ["ColorSpace"] = new PdfDictionary { ["CS0"] = PdfName.Get("DeviceRGB") } };
        Matrices walker = new();

        walker.Walk(PdfContent.Parse("/CS0 cs 1 0 0 sc 0 0 10 10 re f"u8.ToArray()), resources, PdfMatrix.Identity, new PdfReadOptions { Strict = true });

        Assert.Equal("DeviceRGB [1 0 0]", walker.Fill);
    }

    [Fact]
    public void ALongBlockOfMappingsKeepsEveryOne()
    {
        StringBuilder cmap = new("1 begincodespacerange <0000> <FFFF> endcodespacerange 2500 beginbfchar ");
        for (int i = 0; i < 2500; i++)
        {
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"<{i:X4}> <{0x4E00 + i:X4}> ");
        }

        cmap.Append("endbfchar 1500 beginbfrange ");
        for (int i = 0; i < 1500; i++)
        {
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"<{0x2000 + i:X4}> <{0x2000 + i:X4}> <{0x6000 + i:X4}> ");
        }

        cmap.Append("endbfrange 1 beginbfrange <4000> <5387> [");
        for (int i = 0; i < 5000; i++)
        {
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"<{0x7000 + i:X4}>");
        }

        CMap map = CMap.Parse(Encoding.ASCII.GetBytes(cmap.Append("] endbfrange").ToString()));

        foreach (int i in (int[])[0, 1023, 1500, 2499])
        {
            Assert.Equal(((char)(0x4E00 + i)).ToString(), map.ToUnicode(i, 2));
        }

        foreach (int i in (int[])[0, 700, 1499])
        {
            Assert.Equal(((char)(0x6000 + i)).ToString(), map.ToUnicode(0x2000 + i, 2));
        }

        Assert.Equal("\u7000", map.ToUnicode(0x4000, 2));
        Assert.Equal(((char)(0x7000 + 4999)).ToString(), map.ToUnicode(0x5387, 2));
    }

    [Fact]
    public void AFourByteUtf16CodeIsItsSurrogatePair()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfFont font = PdfFont.FromDictionary(Composite(pdf, "UniJIS-UTF16-H", "Japan1"));

        Assert.Equal("\U00020B9F", font.ToUnicode([0xD8, 0x42, 0xDF, 0x9F]));
    }

    [Fact]
    public void OnlyCollectionsWithATableAreLookedUp()
    {
        string unknown = new('x', 1 << 20);

        Assert.Null(PredefinedCMaps.CidToUnicode(unknown, 1));
        Assert.Null(PredefinedCMaps.CidToUnicode("Nowhere", 1));
        Assert.NotNull(PredefinedCMaps.CidToUnicode("Japan1", 1));

        // Names from files are not kept for the life of the process.
        System.Collections.IDictionary kept = (System.Collections.IDictionary)typeof(PredefinedCMaps)
            .GetField("Unicode", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        Assert.False(kept.Contains(unknown));
        Assert.False(kept.Contains("Nowhere"));
    }

    private static PdfDictionary Composite(PdfDocument pdf, string encoding, string ordering)
    {
        PdfDictionary descendant = new()
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("CIDFontType0"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["CIDSystemInfo"] = new PdfDictionary { ["Registry"] = PdfString.FromText("Adobe"), ["Ordering"] = PdfString.FromText(ordering), ["Supplement"] = new PdfInteger(0) },
        };
        return new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type0"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["Encoding"] = PdfName.Get(encoding),
            ["DescendantFonts"] = new PdfArray { pdf.Objects.Add(descendant) },
        };
    }

    private sealed class Matrices : PdfContentWalker
    {
        public List<PdfMatrix> Painted { get; } = [];

        public List<double> Glyphs { get; } = [];

        public string Fill { get; private set; } = "";

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint)
        {
            Painted.Add(State.Matrix);
            Fill = State.FillColor.ToString();
        }

        protected override void OnGlyph(PdfGlyph glyph) => Glyphs.Add(glyph.Matrix.F);
    }
}
