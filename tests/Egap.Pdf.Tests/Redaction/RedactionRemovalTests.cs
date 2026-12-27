using System.Globalization;
using System.Text;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>That what redaction takes off a page leaves the saved file too, and that what stays is left as it was.</summary>
public sealed class RedactionRemovalTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>";

    [Fact]
    public void AShadingStaysOutWhereAreasOverlap()
    {
        const string shading = "<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 595 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> /Extend [true true] >>";
        using PdfDocument pdf = Page("/S1 sh", $"<< /Shading << /S1 {shading} >> >>");

        Redact(pdf, new PdfRectangle(100, 100, 200, 200), new PdfRectangle(150, 150, 250, 250), new PdfRectangle(400, 100, 450, 150));

        using PdfDocument saved = Saved(pdf);
        using Raster<Rgba8> raster = saved.Pages[0].Render(cancellationToken: TestContext.Current.CancellationToken);
        foreach ((int x, int y) in new[] { (120, 120), (175, 175), (230, 230), (425, 125) })
        {
            Assert.Equal(new Rgba8(255, 255, 255, 255), raster.GetPixel(x, 842 - y));
        }

        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(300, 842 - 300));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(double.NaN)]
    public void AResolutionThatCannotBeRenderedChangesNothing(double dpi)
    {
        using PdfDocument pdf = Page("BT /F1 12 Tf 72 700 Td (Secret) Tj ET", $"<< /Font << /F1 {Helvetica} >> >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 200, 720)));

        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.ApplyRedactions(new PdfRedactionOptions { RasterizeDpi = dpi }));

        Assert.Contains("Secret", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Single(pdf.Pages[0].Annotations);
    }

    [Theory]
    [InlineData("f", "")]
    [InlineData("f", "W ")]
    public void APatternFillIsClippedFromOutsideItsPath(string paint, string clip)
    {
        const string shading = "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 595 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [1 0 0] /N 1 >> >> >>";
        using PdfDocument pdf = Page($"q /Pattern cs /P1 scn 0 0 595 842 re {clip}{paint} 0 0 1 rg 0 0 50 50 re f Q", $"<< /Pattern << /P1 {shading} >> >>");

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        using PdfDocument saved = Saved(pdf);
        List<string> operators = [.. saved.Pages[0].GetContent().Select(o => o.Operator)];
        Assert.Equal("re", operators[operators.IndexOf("f") - (clip.Length > 0 ? 2 : 1)]);
        using Raster<Rgba8> raster = saved.Pages[0].Render(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new Rgba8(255, 0, 0, 255), raster.GetPixel(400, 400));
        Assert.Equal(new Rgba8(255, 255, 255, 255), raster.GetPixel(150, 842 - 150));
        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.GetPixel(25, 842 - 25));
    }

    [Fact]
    public void ReplacedImagesAndFormsLeaveTheFileUnlessAnotherPageDrawsThem()
    {
        const string xobjects = "<< /Font << /F1 7 0 R >> /XObject << /Im0 5 0 R /Fm0 6 0 R /Im1 8 0 R >> >>";
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 9 0 R] /Count 2 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources 11 0 R >>",
            Stream("q 100 0 0 100 100 100 cm /Im0 Do Q /Fm0 Do q 100 0 0 100 100 400 cm /Im1 Do Q"),
            Image("secretsecretsecr"),
            Stream("BT /F1 12 Tf 72 700 Td (Form secret) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"),
            Helvetica,
            Image("sharedsharedshar"),
            "<< /Type /Page /Parent 2 0 R /Contents 10 0 R /Resources 11 0 R >>",
            Stream("q 100 0 0 100 100 400 cm /Im1 Do Q"),
            xobjects);

        Redact(pdf, new PdfRectangle(100, 100, 200, 200), new PdfRectangle(60, 690, 400, 720), new PdfRectangle(100, 400, 200, 500));

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Form secret"));
        Assert.False(Holds(saved, "secretsecretsecr"));

        // The second page still draws the image both pages had.
        Assert.True(Holds(saved, "sharedsharedshar"));
        Assert.Single(saved.Pages[1].GetImages());
        Assert.DoesNotContain("Im0", saved.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Key.Value));
    }

    [Theory]
    [InlineData("/Span << /ActualText (Ola Nordmann) /Alt (Ola Nordmann) >> BDC", "<< /Font << /F1 7 0 R >> >>")]
    [InlineData("/Span /P0 BDC", "<< /Font << /F1 7 0 R >> /Properties << /P0 6 0 R >> >>")]
    [InlineData("/P << /MCID 0 >> BDC", "<< /Font << /F1 7 0 R >> >>")]
    public void RedactedTextIsNotRepeatedByMarkedContent(string begin, string resources)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources {resources} >>",
            Stream($"{begin} BT /F1 12 Tf 72 700 Td (Ola Nordmann) Tj ET EMC /P << /MCID 1 >> BDC BT /F1 12 Tf 72 600 Td (kept) Tj ET EMC"),
            "null",
            "<< /ActualText (Ola Nordmann) >>",
            Helvetica,
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /Document /P 8 0 R /ActualText (Ola Nordmann) /K [10 0 R 11 0 R] >>",
            "<< /Type /StructElem /S /P /P 9 0 R /Pg 3 0 R /Alt (Ola Nordmann) /E (Ola Nordmann) /K 0 >>",
            "<< /Type /StructElem /S /P /P 9 0 R /Pg 3 0 R /Alt (Still here) /K 1 >>");

        Redact(pdf, new PdfRectangle(60, 690, 400, 720));

        using PdfDocument saved = Saved(pdf);

        // Only the sequences with an MCID lead to elements; the others' text is in the content alone.
        if (begin.Contains("MCID", StringComparison.Ordinal))
        {
            Assert.False(Holds(saved, "Ola Nordmann"));
            Assert.True(Holds(saved, "Still here"));
        }
        else
        {
            Assert.DoesNotContain("Ola", Encoding.Latin1.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
            Assert.False(saved.Pages[0].Resources!.Get<PdfDictionary>("Properties")?.ContainsKey("P0") ?? false);
        }
    }

    [Theory]
    [InlineData(2_000_000, "")]
    [InlineData(10, "/Filter /NoSuchDecode")]
    public void AFormThatCannotBeReadIsRemoved(int padding, string filter)
    {
        using PdfDocument built = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("BT /F1 12 Tf 72 700 Td (Form secret) Tj ET" + new string(' ', padding), "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> >> " + filter),
            Helvetica);
        using MemoryStream file = new();
        built.Save(file, new PdfSaveOptions { Compression = PdfCompression.None });
        using PdfDocument pdf = PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 1 << 20 });

        Redact(pdf, new PdfRectangle(60, 690, 400, 720));

        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Compression = PdfCompression.None });
        Assert.DoesNotContain("Form secret", Encoding.Latin1.GetString(output.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("10 Tc")]
    [InlineData("50 Tz")]
    [InlineData("40 Tw")]
    public void AFormIsRedactedInTheTextStateItInherits(string state)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 6 0 R >> /XObject << /Fm0 5 0 R >> >> >>",
            Stream($"/F1 12 Tf {state} /Fm0 Do"),
            Stream("BT 72 700 Td (Account 987654) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"),
            Helvetica);
        List<PdfTextGlyph> glyphs = [.. pdf.Pages[0].GetText().Glyphs];

        Redact(pdf, RedactionTextTests.Around(glyphs, "987654"));

        using PdfDocument saved = Saved(pdf);
        string text = saved.Pages[0].ExtractText();
        Assert.DoesNotContain(text, char.IsAsciiDigit);
        Assert.Contains("A", text, StringComparison.Ordinal);
        Assert.False(Holds(saved, "987654"));
    }

    [Fact]
    public void VerticalTextLosesTheCoveredCharacter()
    {
        using PdfDocument pdf = Page(
            "BT /V1 12 Tf 100 700 Td <000100020003> Tj ET",
            "<< /Font << /V1 << /Type /Font /Subtype /Type0 /BaseFont /Vertical /Encoding /Identity-V /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Vertical /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>] >> >> >>");

        // The second character hangs from 688 to 676.
        Redact(pdf, new PdfRectangle(94.5, 676.5, 105.5, 687.5));

        using PdfDocument saved = Saved(pdf);
        List<byte> shown = [.. saved.Pages[0].GetContent().Where(o => o.Operator == "TJ")
            .SelectMany(o => ((PdfArray)o.Operands[0]).OfType<PdfString>()).SelectMany(s => s.Bytes.ToArray())];
        Assert.Equal<byte>([0, 1, 0, 3], shown);
    }

    [Fact]
    public void ShadingsAndPatternFillsAreLeftWhenPathsAreLeft()
    {
        const string shading = "<< /Shading << /Sh0 << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 400 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> >> >> /Font << /F1 " + Helvetica + " >> >>";
        using PdfDocument pdf = Page("/Sh0 sh BT /F1 12 Tf 72 700 Td (Due 2025) Tj ET", shading);

        Assert.Single(pdf.ReplaceText("2025", "2026").Replaced);

        Assert.DoesNotContain(pdf.Pages[0].GetContent(), o => o.Operator == "W*");
    }

    [Fact]
    public void AShadingWhoseClipNoAreaReachesIsLeft()
    {
        const string shading = "<< /Shading << /Sh0 << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 400 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >> >> >> >>";
        using PdfDocument pdf = Page("q 0 0 50 50 re W n /Sh0 sh Q", shading);

        Redact(pdf, new PdfRectangle(100, 100, 200, 200));

        Assert.DoesNotContain(pdf.Pages[0].GetContent(), o => o.Operator == "W*");
    }

    [Theory]
    [InlineData("/Fm0 Do /Fm0 Do", 4)]
    [InlineData("/Fm0 Do", 2)]
    public void AFormThatDrawsItselfIsRedactedOnce(string again, int most)
    {
        using PdfDocument built = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /F1 6 0 R >> /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream($"{again} BT /F1 12 Tf 72 700 Td (Form secret) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 600 800]"),
            Helvetica);
        using MemoryStream file = new();
        built.Save(file);

        // A low nesting limit, so that without the loop check this ends too.
        using PdfDocument pdf = PdfDocument.Open(file.ToArray(), new PdfReadOptions { MaxNestingDepth = 10 });
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        Assert.InRange(pdf.ApplyRedactions().Forms, 1, most);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Form secret"));
    }

    [Theory]
    [InlineData(12, false, 12)]
    [InlineData(15, true, 25_000)]
    public void FormsDrawnOverAndOverAreRedactedOnceEachAndWithinABudget(int levels, bool moved, int most)
    {
        // Each form draws the next twice, at the same place or a new one.
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>",
            Stream("/F Do"),
        ];
        for (int level = 1; level < levels; level++)
        {
            double shift = moved ? Math.Pow(2, -level) : 0;
            string draw = string.Create(CultureInfo.InvariantCulture, $"/F Do q 1 0 0 1 {shift} 0 cm /F Do Q");
            objects.Add(Stream(draw, $"/Type /XObject /Subtype /Form /BBox [0 0 600 800] /Resources << /XObject << /F {level + 5} 0 R >> >>"));
        }

        objects.Add(Stream("BT /F1 12 Tf 72 700 Td (Form secret) Tj ET", $"/Type /XObject /Subtype /Form /BBox [0 0 600 800] /Resources << /Font << /F1 {levels + 5} 0 R >> >>"));
        objects.Add(Helvetica);
        using PdfDocument pdf = Build([.. objects]);
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        Assert.InRange(pdf.ApplyRedactions().Forms, 1, most);

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Form secret"));
    }

    [Theory]
    [InlineData("/FontBBox [0 -10 40 40]", "30 0 d0")]
    [InlineData("/FontBBox [0 0 0 0]", "30 0 0 0 30 30 d1")]
    public void BitmapTextIsAsHighAsItsFontSaysItIs(string box, string width)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Font << /T3 5 0 R >> >> >>",
            Stream("q 1 0 0 1 100 100 cm BT /T3 1 Tf (aaaa) Tj ET Q"),
            $"<< /Type /Font /Subtype /Type3 {box} /FontMatrix [1 0 0 1 0 0] /CharProcs << /a 6 0 R >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [30] >>",
            Stream($"{width} 0 0 30 30 re f"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(101, 105, 219, 135)));

        Assert.Equal(4, pdf.ApplyRedactions().Glyphs);
    }

    [Theory]
    [InlineData(40, 10)]
    [InlineData(10, 40)]
    public void TheCoveredPixelsAreThoseOfThePictureAsDecoded(int actual, int declared)
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(actual, actual, new Rgb8(0, 200, 0));
        using MemoryStream jpeg = new();
        source.Save(jpeg, JpegFormat.Info);
        using PdfDocument pdf = Page("q 100 0 0 100 100 100 cm /Im0 Do Q", "<< /XObject << /Im0 9 0 R >> >>");
        PdfStream image = new(new PdfDictionary
        {
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = declared,
            ["Height"] = declared,
            ["ColorSpace"] = PdfName.Get("DeviceRGB"),
            ["BitsPerComponent"] = 8,
            ["Filter"] = PdfName.Get("DCTDecode"),
        });
        image.SetEncodedBytes(jpeg.ToArray());
        pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!["Im0"] = pdf.Objects.Add(image);

        Redact(pdf, new PdfRectangle(100, 100, 200, 150));

        using PdfDocument saved = Saved(pdf);
        using Raster<Rgba8> raster = Assert.Single(saved.Pages[0].GetImages()).Image.ToRaster<Rgba8>();
        Assert.Equal(actual, raster.Width);
        for (int x = 0; x < actual; x++)
        {
            Assert.True(raster.GetPixel(x, actual - 1).G < 40);
            Assert.True(raster.GetPixel(x, actual / 2 + 1).G < 40);
            Assert.True(raster.GetPixel(x, 0).G > 150);
        }
    }

    [Fact]
    public void ACompressedStencilIsRedactedAsAPicture()
    {
        // 16 rows of Group 4 white, each one bit, with black as 1: every sample is 0 and paints.
        using PdfDocument pdf = Page("q 100 0 0 100 100 100 cm /Im0 Do Q", "<< /XObject << /Im0 9 0 R >> >>");
        PdfStream mask = new(new PdfDictionary
        {
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = 16,
            ["Height"] = 16,
            ["ImageMask"] = PdfBoolean.True,
            ["BitsPerComponent"] = 1,
            ["Filter"] = PdfName.Get("CCITTFaxDecode"),
            ["DecodeParms"] = new PdfDictionary { ["K"] = -1, ["Columns"] = 16, ["Rows"] = 16, ["BlackIs1"] = PdfBoolean.True },
        });
        mask.SetEncodedBytes([0xFF, 0xFF]);
        pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!["Im0"] = pdf.Objects.Add(mask);

        Redact(pdf, new PdfRectangle(100, 150, 200, 200));

        using PdfDocument saved = Saved(pdf);
        using Raster<Rgba8> raster = Assert.Single(saved.Pages[0].GetImages()).Image.ToRaster<Rgba8>();
        for (int x = 0; x < 16; x++)
        {
            Assert.Equal(0, raster.GetPixel(x, 3).A);
            Assert.Equal(255, raster.GetPixel(x, 12).A);
        }
    }

    [Theory]
    [InlineData("/Helv 0.05 Tf 0 g")]
    [InlineData("/Helv 0.05 Tf")]
    public void RepeatedOverlayTextHasASmallestSize(string appearance)
    {
        using PdfDocument pdf = Page("0 0 1 1 re f");
        PdfRedactAnnotation mark = pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 100, 130, 130)) { OverlayText = "X" });
        mark.Dictionary["DA"] = PdfString.FromText(appearance);
        mark.Dictionary["Repeat"] = PdfBoolean.True;

        pdf.ApplyRedactions();

        Assert.InRange(pdf.Pages[0].GetContent().Count, 1, 10_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RepeatedOverlayTextInAnEmptyAreaEnds()
    {
        using PdfDocument pdf = Page("0 0 1 1 re f");
        PdfRedactAnnotation mark = pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(100, 100, 100, 120)) { OverlayText = "X" });
        mark.Dictionary["Repeat"] = PdfBoolean.True;

        Ends(() => pdf.ApplyRedactions());
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData(1_000_000_000)]
    [InlineData(20_000_000)]
    public void RepeatedOverlayTextFarFromThePageEnds(double at)
    {
        // Numbers this large leave a row no room for text, or no next row.
        using PdfDocument pdf = Page("0 0 1 1 re f");
        PdfRedactAnnotation mark = pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(at, at, at + 1, at + 1)) { OverlayText = "X" });
        mark.Dictionary["Repeat"] = PdfBoolean.True;

        Ends(() => pdf.ApplyRedactions());
    }

    [Fact]
    public void APageWithVeryManyFormsKeepsThemAll()
    {
        // More forms than are walked again in one run, each walked once.
        const int Forms = 20_500;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << {string.Join(' ', Enumerable.Range(0, Forms).Select(i => $"/F{i} {6 + i} 0 R"))} >> >> >>",
            Stream(string.Join(' ', Enumerable.Range(0, Forms).Select(i => $"/F{i} Do"))),
            Helvetica,
        ];
        for (int i = 0; i < Forms; i++)
        {
            string text = i == Forms - 1 ? "Kept" : "x";
            objects.Add(Stream($"BT /F1 12 Tf 72 100 Td ({text}) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >>"));
        }

        using PdfDocument pdf = Build([.. objects]);
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        pdf.ApplyRedactions();

        Assert.DoesNotContain(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent);
        Assert.True(Holds(Saved(pdf), "(Kept)"));
    }

    [Fact]
    public void APatternCellEmptiedPastTheWalkLimitIsWarnedOf()
    {
        // The page reads the pattern, one form uses up exactly what may be read again, and a second form paints the pattern.
        const int Draws = 20_017;
        string draws = string.Concat(Enumerable.Range(0, Draws).Select(i => FormattableString.Invariant($"q 1 0 0 1 {i * 0.001} 0 cm /F0 Do Q\n")));
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F0 5 0 R /F1 6 0 R >> /Pattern << /P0 7 0 R >> >> >>",
            Stream($"q /Pattern cs /P0 scn 0 0 595 842 re f Q\n{draws}/F1 Do"),
            Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"),
            Stream("/Pattern cs /P0 scn 0 0 595 842 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Pattern << /P0 7 0 R >> >>"),
            Stream("0 0 1 1 re f", "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 595 842] /XStep 595 /YStep 842 /Resources << >>"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        pdf.ApplyRedactions();

        Assert.Single(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent && w.Message.Contains("removed whole", StringComparison.Ordinal));
    }

    [Fact]
    public void AFormRemovedPastTheWalkLimitIsWarnedOf()
    {
        // One form drawn more often, each time in another place, than it is read again.
        const int Draws = 20_100;
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /F0 5 0 R >> >> >>",
            Stream(string.Concat(Enumerable.Range(0, Draws).Select(i => FormattableString.Invariant($"q 1 0 0 1 {i * 0.001} 0 cm /F0 Do Q\n")))),
            Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)));

        pdf.ApplyRedactions();

        Assert.Single(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent && w.Message.Contains("removed whole", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/Helv 1.2.3 Tf")]
    [InlineData("0.5.1 g")]
    [InlineData(". . . rg")]
    public void AMalformedNumberInTheAppearanceTakesTheDefault(string appearance)
    {
        using PdfDocument pdf = Page("BT /F1 12 Tf 72 700 Td (Secret) Tj ET");
        PdfRedactAnnotation mark = pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(60, 690, 400, 720)) { OverlayText = "X" });
        mark.Dictionary["DA"] = PdfString.FromText(appearance);

        Assert.Equal(1, pdf.ApplyRedactions().Annotations);

        Assert.False(Holds(Saved(pdf), "Secret"));
    }

    [Fact]
    public void ARedactedPageAndItsCopiedFormsLoseThumbnailsAndPrivateData()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Thumb 7 0 R /PieceInfo << /App << /Private (page private) >> >> /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("BT /F1 12 Tf 72 700 Td (Secret) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /PieceInfo << /App << /Private (form private) >> >> /Metadata 8 0 R /Resources << /Font << /F1 6 0 R >> >>"),
            Helvetica,
            Image("thumbnailpicture"),
            Stream("form metadata", "/Type /Metadata /Subtype /XML"));

        Redact(pdf, new PdfRectangle(60, 690, 400, 720));

        using PdfDocument saved = Saved(pdf);
        foreach (string gone in (string[])["thumbnailpicture", "page private", "form private", "form metadata", "Secret"])
        {
            Assert.False(Holds(saved, gone), gone);
        }
    }

    [Fact]
    public void ARedactedFieldLeavesTheFormWithItsValue()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R 8 0 R] /CO [5 0 R] >> /StructTreeRoot 10 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [5 0 R 7 0 R 9 0 R 12 0 R] >>",
            Stream("0 0 1 1 re f"),
            "<< /Type /Annot /Subtype /Widget /Rect [100 700 300 720] /FT /Tx /T (SSN) /V (123-45-6789) /DV (987-65-4321) /RV (rich 123-45-6789) /P 3 0 R >>",
            "<< /FT /Tx /T (Twice) /V (seen elsewhere) /Kids [7 0 R 9 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [100 650 300 670] /Parent 6 0 R /P 3 0 R >>",
            "<< /T (Parent) /FT /Tx /V (inherited secret) /Kids [12 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Rect [100 100 300 120] /Parent 6 0 R /P 3 0 R >>",
            "<< /Type /StructTreeRoot /K 11 0 R >>",
            "<< /Type /StructElem /S /Form /P 10 0 R /Alt (123-45-6789) /K << /Type /OBJR /Obj 5 0 R /Pg 3 0 R >> >>",
            "<< /Type /Annot /Subtype /Widget /T (Child) /Rect [100 600 300 620] /Parent 8 0 R /P 3 0 R >>");

        Redact(pdf, new PdfRectangle(100, 600, 300, 720));

        using PdfDocument saved = Saved(pdf);
        PdfField left = Assert.Single(saved.Form.GetAllFields());
        Assert.Equal("Twice", left.FullName);
        Assert.Equal("seen elsewhere", ((PdfTextField)left).Value);
        Assert.Single(left.Widgets);
        foreach (string gone in (string[])["123-45-6789", "987-65-4321", "inherited secret"])
        {
            Assert.False(Holds(saved, gone), gone);
        }
    }

    internal static void Ends(Action action)
    {
        Task run = Task.Run(action, TestContext.Current.CancellationToken);
        Assert.True(Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).GetAwaiter().GetResult() == run, "did not end");
        run.GetAwaiter().GetResult();
    }

    internal static PdfDocument Page(string content, string? resources = null)
    {
        resources ??= "<< /Font << /F1 " + Helvetica + " >> >>";
        return Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources {resources} >>",
            Stream(content),
            "null",
            "null",
            "null",
            "null");
    }

    /// <summary>A stream object; its content is one byte per character.</summary>
    internal static string Stream(string content, string entries = "")
    {
        return $"<< {entries} /Length {content.Length} >>\nstream\n{content}\nendstream";
    }

    /// <summary>A 4 by 4 grey image whose 16 samples are the text.</summary>
    internal static string Image(string samples)
    {
        return Stream(samples, "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8");
    }

    /// <summary>A file of the objects given, numbered from 1; the first is the catalog.</summary>
    internal static PdfDocument Build(params string[] objects)
    {
        StringBuilder file = new("%PDF-1.7\n");
        List<int> offsets = [];
        foreach (string body in objects)
        {
            offsets.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }

        int xref = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {offsets.Count + 1}\n0000000000 65535 f\r\n");
        foreach (int offset in offsets)
        {
            file.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n\r\n");
        }

        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return PdfDocument.Open(Encoding.Latin1.GetBytes(file.ToString()));
    }

    internal static PdfDocument Saved(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Compression = PdfCompression.None });
        return PdfDocument.Open(output.ToArray());
    }

    /// <summary>Whether the text is anywhere in the file: in an object as written, or in a stream once decoded.</summary>
    internal static bool Holds(PdfDocument saved, string text)
    {
        using MemoryStream output = new();
        saved.Save(output, new PdfSaveOptions { Compression = PdfCompression.None });
        return Encoding.Latin1.GetString(output.ToArray()).Contains(text, StringComparison.Ordinal) || RedactionTextTests.StreamsContain(saved, text);
    }

    private static void Redact(PdfDocument pdf, params PdfRectangle[] areas)
    {
        foreach (PdfRectangle area in areas)
        {
            pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(area));
        }

        pdf.ApplyRedactions();
    }
}
