using System.Globalization;
using System.Text;

using Egap.Pdf.Fonts;

namespace Egap.Pdf.Tests.Fonts;

/// <summary>CMaps and CID fonts that ask for more than real files do.</summary>
public sealed class FontLimitTests
{
    private static readonly int[] Codes = [0, 0x10, 0x17, 0x18, 0x19, 0x30, 0x100];

    [Fact]
    public void TheCodespacesOfACMapAreLimited()
    {
        StringBuilder cmap = new("1000 begincodespacerange ");
        for (int i = 0; i < 1000; i++)
        {
            cmap.Append(CultureInfo.InvariantCulture, $"<{i:X4}><{i:X4}> ");
        }

        CMap map = CMap.Parse(Encoding.ASCII.GetBytes(cmap.Append("endcodespacerange").ToString()));

        Assert.Equal((200, 2), map.Next([0x00, 200], 0));
        Assert.Equal(1, map.Next([0x03, 0x84], 0).Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(200)]
    public void TheLatestOfOverlappingRangesWins(int others)
    {
        // With others far from the codes asked about, the ranges are too many to walk.
        string far = string.Concat(Enumerable.Repeat("1 beginbfrange <F000> <F001> <0041> endbfrange ", others));
        CMap map = CMap.Parse(Encoding.ASCII.GetBytes(far + "3 beginbfrange <0000> <00FF> <0041> <0010> <001F> <0061> <0018> <0018> <0030> endbfrange"));

        Assert.Equal(
            ["A", "a", "h", "0", "j", "q", null],
            Codes.Select(c => map.ToUnicode(c, 2)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyRangesAreSearchedQuickly()
    {
        string block = "100 beginbfrange " + string.Concat(Enumerable.Repeat("<FFFF><FFFF><0041> ", 100)) + "endbfrange ";
        CMap map = CMap.Parse(Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(block, 400))));
        long start = Environment.TickCount64;

        for (int i = 0; i < 100_000; i++)
        {
            map.ToUnicode(0, 2);
        }

        Assert.InRange(Environment.TickCount64 - start, 0, 2000);
    }

    [Fact]
    public void ARangeAcrossTheSignBitOfACodeIsNotAllCodes()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfFont font = PdfFont.FromDictionary(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type1"),
            ["BaseFont"] = PdfName.Get("Helvetica"),
            ["ToUnicode"] = pdf.Objects.Add(Stream("1 beginbfrange <80000000> <7FFFFFFF> <D800DC00> endbfrange")),
        });

        Assert.Equal("", font.ToUnicode([5]).Trim('\u0005'));
    }

    [Theory]
    [InlineData("1 begincidchar <41> -5 endcidchar")]
    [InlineData("1 begincidchar <41> 2147483647 endcidchar")]
    [InlineData("1 begincidrange <40> <42> -5 endcidrange")]
    [InlineData("1 begincidrange <00> <FF> 65535 endcidrange")]
    public void CidsOutsideTheRangeAreNotMapped(string mapping)
    {
        CMap map = CMap.Parse(Encoding.ASCII.GetBytes("1 begincodespacerange <00> <FF> endcodespacerange " + mapping));

        int cid = map.ToCid(0x41, 1) ?? 0;

        Assert.InRange(cid, 0, ushort.MaxValue);
    }

    [Fact]
    public void ACidToGidMapIsReadOnce()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfFont font = Composite(pdf, new PdfArray(), gidMap: true);
        Assert.NotNull(font.GetGlyphId(1));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            font.GetGlyphId(i);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }

    [Fact]
    public void AWidthRunWithAHugeEndFinishes()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Exception? failed = null;
        Thread thread = new(() =>
        {
            try
            {
                Composite(pdf, new PdfArray { new PdfInteger(int.MaxValue), new PdfInteger(long.MaxValue), new PdfInteger(500) }, gidMap: false);
                Composite(pdf, new PdfArray { new PdfInteger(0), new PdfInteger(long.MaxValue), new PdfInteger(500) }, gidMap: false);
            }
            catch (Exception e)
            {
                failed = e;
            }
        })
        { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "reading /W did not finish");
        Assert.Null(failed);
    }

    [Fact]
    public void TheWidthsOfOneArrayAreLimitedTogether()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfArray widths = [];
        for (int i = 0; i < 17; i++)
        {
            widths.Add(new PdfInteger(0));
            widths.Add(new PdfInteger(65535));
            widths.Add(new PdfInteger(500));
        }

        widths.Add(new PdfInteger(0));
        widths.Add(new PdfInteger(0));
        widths.Add(new PdfInteger(999));

        Assert.Equal(500, Composite(pdf, widths, gidMap: false).GetWidth(0));
    }

    [Theory]
    [InlineData("ToUnicode/Japan1")]
    [InlineData("ToUnicode/GB1")]
    public void ACidToUnicodeTableIsNotACMap(string name)
    {
        PdfFont font = PdfFont.FromDictionary(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type0"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["Encoding"] = PdfName.Get(name),
        });

        Assert.Null(PredefinedCMaps.Get(name));
        Assert.False(PredefinedCMaps.Has(name));
        Assert.Equal(2, font.GetCodes([0, 1, 0, 2]).Count);
    }

    private static PdfFont Composite(PdfDocument pdf, PdfArray widths, bool gidMap)
    {
        PdfDictionary descriptor = new() { ["Type"] = PdfName.Get("FontDescriptor") };
        PdfDictionary cid = new() { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("CIDFontType2"), ["W"] = widths, ["FontDescriptor"] = descriptor };
        if (gidMap)
        {
            PdfStream program = new();
            program.SetDecodedBytes(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf")));
            descriptor["FontFile2"] = pdf.Objects.Add(program);
            PdfStream map = new();
            map.SetDecodedBytes(new byte[131072]);
            cid["CIDToGIDMap"] = pdf.Objects.Add(map);
        }

        return PdfFont.FromDictionary(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type0"),
            ["BaseFont"] = PdfName.Get("Test"),
            ["Encoding"] = PdfName.Get("Identity-H"),
            ["DescendantFonts"] = new PdfArray { cid },
        });
    }

    private static PdfStream Stream(string text)
    {
        PdfStream stream = new();
        stream.SetDecodedBytes(Encoding.ASCII.GetBytes(text));
        return stream;
    }
}
