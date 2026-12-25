using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using Egap.Pdf.PdfA;
using Egap.Pdf.Tests.Redaction;

namespace Egap.Pdf.Tests.PdfA;

/// <summary>PDF/A checking and conversion of files whose structures repeat, loop or lie about their sizes.</summary>
public sealed class PdfALimitTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";

    private static readonly Typeface Noto = Typeface.FromFile(System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"));

    [Fact]
    [Trait("Category", "Timing")]
    public void ColourantsNamedManyTimesAreReadOnce()
    {
        // Each DeviceN space names the next as six colourants; the last one's alternate is DeviceCMYK.
        const int levels = 12;
        List<string> objects =
        [
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R /Resources << /ColorSpace << /C 5 0 R >> >> >>",
            RedactionRemovalTests.Stream("/C cs 0 sc 0 0 1 1 re f"),
        ];
        for (int level = 0; level < levels; level++)
        {
            string colorants = string.Join(' ', Enumerable.Range(1, 6).Select(i => $"/C{i} {6 + level} 0 R"));
            objects.Add($"[/DeviceN [/A] /DeviceGray null << /Colorants << {colorants} >> >>]");
        }

        objects.Add("[/Separation /X /DeviceCMYK null]");
        using PdfDocument pdf = RedactionRemovalTests.Build([.. objects]);

        Bounded.Ends(() =>
        {
            ColorScan scan = new(pdf);
            scan.Run([]);
            Assert.True(scan.UsesCmyk);
        });
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void SeparationSpacesHoldingThemselvesOrManyAlikeAreCompared()
    {
        // Two chains of arrays that each name the next twice, then two arrays that hold each other.
        const int levels = 30;
        List<string> objects =
        [
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Resources << /ColorSpace << /A 4 0 R /B 5 0 R /C 8 0 R /D 9 0 R >> >> >>",
            "[/Separation /Deep 10 0 R null]",
            $"[/Separation /Deep {10 + levels} 0 R null]",
            "[/X 7 0 R]",
            "[/X 6 0 R]",
            "[/Separation /Loop 6 0 R null]",
            "[/Separation /Loop 7 0 R null]",
        ];
        foreach (int first in (int[])[10, 10 + levels])
        {
            for (int level = 0; level < levels; level++)
            {
                objects.Add(level + 1 < levels ? $"[{first + level + 1} 0 R {first + level + 1} 0 R]" : "[/X /X]");
            }
        }

        using PdfDocument pdf = RedactionRemovalTests.Build([.. objects]);

        Bounded.Ends(() => Assert.DoesNotContain(PdfAConverter.Check(pdf, PdfAConformance.PdfA2b).Issues, i => i.Clause == "6.2.4.4"));
    }

    [Theory]
    [InlineData("\0\0\0\u0026jp2h\0\0\0\u0016ihdr\0\0\0\u0001\0\0\0\u0001\0\u0003\u0007\u0007\0\0\u007f\u00ff\u00ff\u00ffxxxx")]
    [InlineData("\0\0\0\u0008abcd\0\0\0\u0001jp2h\u007f\u00ff\u00ff\u00ff\u00ff\u00ff\u00ff\u00ffxxxxxxxx")]
    public void AJpeg2000BoxLongerThanTheDataIsNotReadPast(string data)
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Resources << /XObject << /I 4 0 R >> >> >>",
            RedactionRemovalTests.Stream(data, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /Filter /JPXDecode"));

        Assert.False(PdfAConverter.Check(pdf, PdfAConformance.PdfA2b).Succeeded);
    }

    [Fact]
    public void AFormWithoutResourcesKeepsWhatItDrawsFromThePage()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R /Im0 6 0 R >> >> >>",
            RedactionRemovalTests.Stream("/Fm0 Do"),
            RedactionRemovalTests.Stream("q 100 0 0 100 0 0 cm /Im0 Do Q", "/Type /XObject /Subtype /Form /BBox [0 0 200 200]"),
            RedactionRemovalTests.Image("0123456789abcdef"));

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream form = pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("Fm0")!;
        Assert.Contains("/Im0 Do", Encoding.Latin1.GetString(form.GetDecodedBytes()), StringComparison.Ordinal);
        Assert.NotNull(form.Dictionary.Get<PdfDictionary>("Resources")?.Get<PdfDictionary>("XObject")?.Get("Im0"));
    }

    [Fact]
    public void AFormDrawnWhereANameMeansTwoThingsIsLeftAlone()
    {
        const string page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 5 0 R /Resources << /XObject << /Fm0 6 0 R /Im0 {0} 0 R >> >> >>";
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            page.Replace("{0}", "7", StringComparison.Ordinal),
            page.Replace("{0}", "8", StringComparison.Ordinal),
            RedactionRemovalTests.Stream("/Fm0 Do"),
            RedactionRemovalTests.Stream("/Im0 Do", "/Type /XObject /Subtype /Form /BBox [0 0 200 200]"),
            RedactionRemovalTests.Image("0123456789abcdef"),
            RedactionRemovalTests.Image("fedcba9876543210"));

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Issues, i => i.Clause == "6.2.2" && !i.Fixable);
        PdfStream form = pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("Fm0")!;
        Assert.Contains("/Im0 Do", Encoding.Latin1.GetString(form.GetDecodedBytes()), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyUnknownOperatorsAreRemovedInOnePass()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>",
            RedactionRemovalTests.Stream(string.Concat(Enumerable.Repeat("xx ", 500_000)) + "0 0 1 1 re f"));

        Bounded.Ends(() => PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b), 15);

        Assert.Equal(["re", "f"], pdf.Pages[0].GetContent().Select(o => o.Operator));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALayerOrderThatHoldsItselfIsWalkedOnce()
    {
        using PdfDocument pdf = RedactionRemovalTests.Build(
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /Name (x) /Order 4 0 R >> >> >>",
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] >>",
            "[4 0 R 4 0 R 4 0 R]",
            "<< /Type /OCG /Name (Layer) >>");

        Bounded.Ends(() => Assert.Contains(PdfAConverter.Check(pdf, PdfAConformance.PdfA2b).Issues, i => i.Clause == "6.9"));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xFF })]
    public void ASubsetWhoseMapReachesNoGlyphIsStillJudged(byte[] map)
    {
        using PdfDocument plain = PdfDocument.Create();
        PdfPage page = plain.Pages.AddBlank(new PdfRectangle(0, 0, 300, 300));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawText("Kept", new Vector2(20, 40), new Font(Noto, 14), new SolidPaint(new RgbaF32(0, 0, 0, 1)));
        }

        using MemoryStream saved = new();
        plain.Save(saved);
        using PdfDocument pdf = PdfDocument.Open(saved.ToArray());
        PdfDictionary fonts = pdf.Pages[0].Resources!.Get<PdfDictionary>("Font")!;
        PdfDictionary cid = fonts.Get<PdfDictionary>(Assert.Single(fonts.Keys))!.Get<PdfArray>("DescendantFonts")!.Get<PdfDictionary>(0)!;
        cid.Get<PdfDictionary>("FontDescriptor")!.Remove("CIDSet");
        PdfStream empty = new();
        empty.SetDecodedBytes(map);
        cid["CIDToGIDMap"] = pdf.Objects.Add(empty);

        Assert.Contains(PdfAConverter.Check(pdf, PdfAConformance.PdfA1b).Issues, i => i.Clause == "6.3.5");
    }

    [Fact]
    public void TablesThatAddUpToFarMoreThanTheFontAreNotCopied()
    {
        const int tables = 500;
        byte[] font = new byte[100_000];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), tables);
        for (int i = 0; i < tables; i++)
        {
            Span<byte> record = font.AsSpan(12 + (16 * i), 16);
            Encoding.ASCII.GetBytes($"t{i:D3}", record);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)font.Length);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool can = SfntMetrics.CanSetAdvances(font);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(can);
        Assert.InRange(allocated, 0, 1_000_000);
        Assert.True(SfntMetrics.CanSetAdvances(File.ReadAllBytes(System.IO.Path.Combine(AppContext.BaseDirectory, "files", "fonts", "NotoSans-Latin.ttf"))));
    }
}
