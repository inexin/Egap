using System.Diagnostics;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Words and files around what uses something a removed layer changed.</summary>
public sealed class LayerUseTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 8 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>";

    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] >>";

    private const string Layered = "/OC /L BDC 0 0 1 1 re f EMC";

    private const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /Properties << /L 5 0 R >> >>";

    [Theory]
    [InlineData("/Pattern cs /P scn /Span <</ActualText (Spoken words)>> BDC 0 0 9 9 re f EMC")]
    [InlineData("q /Masked gs /Span <</ActualText (Spoken words)>> BDC 0 0 9 9 re f EMC Q")]
    [InlineData("BT /T 12 Tf /Span <</ActualText (Spoken words)>> BDC (a) Tj EMC ET")]
    public void WordsAroundWhatPaintsWithSomethingChangedGo(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 6 0 R >> /ExtGState << /Masked << /SMask << /S /Alpha /G 7 0 R >> >> >> /Font << /T 9 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /Resources << /Properties << /L 5 0 R >> >>"),
            Stream(Layered, Form),
            "<< /Type /StructTreeRoot >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 10 0 R >> /Resources << /Properties << /L 5 0 R >> >> >>",
            Stream("9 0 d0 " + Layered));

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("<< /Type /OBJR /Obj 6 0 R /Pg 3 0 R >>")]
    [InlineData("<< /Type /OBJR /Obj 7 0 R /Pg 3 0 R >>")]
    public void AnElementThatNamesWhatLostContentNoLongerSaysIt(string reference)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [7 0 R] /Resources << /XObject << /F 6 0 R >> >> >>",
            Stream("/F Do"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " 0 0 2 2 re f", Form),
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 9 9] /AP << /N 6 0 R >> >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            $"<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K {reference} >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("/AF /File BDC 0 0 1 1 re f EMC")]
    [InlineData("/AF /File DP")]
    public void AFileNamedInsideARemovedRegionGoes(string marked)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /File 6 0 R >> >> >>",
            Stream($"/OC /L BDC 1 0 0 rg {marked} EMC 0 0 1 1 re f"),
            "<< /Type /OCG /Name (L) >>",
            "<< /Type /Filespec /F (a.txt) /AFRelationship /Data /EF << /F 7 0 R >> >>",
            Stream("attached words", "/Type /EmbeddedFile"),
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "attached words"));
    }

    [Fact]
    public void FormsThatShareResourcesAreListedOnce()
    {
        const int forms = 1500;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> /XObject << "
                + string.Concat(Enumerable.Range(0, forms).Select(i => $"/F{i} {6 + i} 0 R ")) + ">> >> >>",
            Stream("/F0 Do"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered, "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
        ];
        objects.AddRange(Enumerable.Range(1, forms - 1).Select(_ => Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]")));
        using PdfDocument pdf = Build([.. objects]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int removed = pdf.Layers[0].RemoveContent();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Listed again for every form, the shared resources alone take over 100 MB.
        Assert.True(removed > 0);
        Assert.True(allocated < 60_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    public void AFormNothingDrawsAnyMoreGoesThoughAnElementNamesIt()
    {
        using PdfDocument pdf = Build(
            Catalog, "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 300 300] /Resources << /XObject << /F 6 0 R >> /Properties << /L 5 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>",
            Stream("/OC /L BDC /F Do EMC"),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered + " BT (hidden words) Tj ET", Form),
            "<< >>",
            "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K << /Type /OBJR /Obj 6 0 R /Pg 3 0 R >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "hidden words"));
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    [InlineData("/OC /L BDC /Span /P BDC 1 0 0 rg 0 0 1 1 re f EMC EMC")]
    public void APropertyListThatNamesAnObjectLosesItsWords(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            "<< /ActualText (Spoken words) /MCID 0 /Lang (nb) /Extra 7 0 R >>",
            "<< >>",
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.Contains("/MCID 0", Encoding.Latin1.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
    }

    [Fact]
    public void AWidgetsPropertyListThatNamesAnObjectIsRedacted()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /P 5 0 R >> >> >>",
            Stream("/Span /P BDC 0 0 9 9 re f EMC"),
            "<< /ActualText (Spoken words) /Extra 6 0 R >>",
            "<< >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void ALongPropertyListIsNotWrittenOutAtEveryUse()
    {
        string content = string.Concat(Enumerable.Repeat("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC ", 50));
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            $"<< /ActualText (Spoken words) /Long ({new string('a', 10_000)}) >>",
            "<< /Type /StructTreeRoot >>",
            "<< >>");

        pdf.Layers[0].RemoveContent();

        byte[] written = pdf.Pages[0].GetContent().ToBytes();
        Assert.True(written.Length < 20_000);
        Assert.DoesNotContain("/P BDC", Encoding.Latin1.GetString(written), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Font << /T 9 0 R >>")]
    public void AFontAGraphicsStateSelectsLosesItsLayerAndTheWordsAroundItsText(string fonts)
    {
        // The second page's resources name the font, when any do.
        using PdfDocument pdf = Build(
            Catalog, "<< /Type /Pages /Kids [3 0 R 11 0 R] /Count 2 /MediaBox [0 0 300 300] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /ExtGState << /G << /Font [9 0 R 12] >> >> >> >>",
            Stream("/G gs BT /Span <</ActualText (Spoken words)>> BDC (a) Tj EMC ET"),
            "<< /Type /OCG /Name (L) >>",
            "<< >>", "<< >>",
            "<< /Type /StructTreeRoot >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 10 0 R >> /Resources << /Properties << /L 5 0 R >> >> >>",
            Stream("9 0 d0 /OC /L BDC BT (hidden words) Tj ET EMC"),
            $"<< /Type /Page /Parent 2 0 R /Resources << {fonts} >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "hidden words"));
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Theory]
    [InlineData("/Pattern cs /P scn /F Do", "")]
    [InlineData("q /Masked gs /F Do Q", "")]
    [InlineData("/Pattern cs /P scn /G Do", "/Resources << /XObject << /F 7 0 R >> >>")]
    public void AFormThatPaintsWithWhatItsCallerChangedLosesItsWords(string content, string between)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Pattern << /P 6 0 R >> /ExtGState << /Masked << /SMask << /S /Alpha /G 10 0 R >> >> >> /XObject << /F 7 0 R /G 9 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            Stream(Layered, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /Resources << /Properties << /L 5 0 R >> >>"),
            Stream("/P <</MCID 0 /ActualText (Spoken words)>> BDC 0 0 9 9 re f EMC", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
            "<< /Type /StructTreeRoot /K 11 0 R >>",
            Stream("/F Do", $"/Type /XObject /Subtype /Form /BBox [0 0 9 9] {between}"),
            Stream(Layered, Form),
            "<< /Type /StructElem /S /P /P 8 0 R /Alt (Element words) /K << /Type /MCR /Stm 7 0 R /Pg 3 0 R /MCID 0 >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.False(Holds(saved, "Element words"));
    }

    [Fact]
    public void FormsThatShareAnXObjectListAreLinkedOnce()
    {
        const int forms = 1500;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> /XObject 6 0 R >> >>",
            Stream("/F0 Do"),
            "<< /Type /OCG /Name (L) >>",
            "<< " + string.Concat(Enumerable.Range(0, forms).Select(i => $"/F{i} {7 + i} 0 R ")) + ">>",
            Stream(Layered, "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject 6 0 R /Properties << /L 5 0 R >> >>"),
        ];
        objects.AddRange(Enumerable.Range(1, forms - 1).Select(_ => Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject 6 0 R >>")));
        using PdfDocument pdf = Build([.. objects]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int removed = pdf.Layers[0].RemoveContent();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(removed > 0);
        Assert.True(allocated < 60_000_000, $"{allocated} bytes allocated");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void AFontsGlyphsAreNotLookedThroughAtEveryGraphicsState()
    {
        const int glyphs = 10_000;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << >> >> >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /ExtGState << /G << /Font [6 0 R 12] >> >> /XObject << /F 7 0 R >> >> >>",
            Stream("/F Do " + string.Concat(Enumerable.Repeat("/G gs ", 20_000))),
            "<< /Type /OCG /Name (L) >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /CharProcs << "
                + string.Concat(Enumerable.Range(0, glyphs).Select(i => $"/g{i} {8 + i} 0 R ")) + ">> >>",
            Stream(Layered, Form),
        ];
        objects.AddRange(Enumerable.Range(0, glyphs).Select(_ => Stream("9 0 d0")));
        using PdfDocument pdf = Build([.. objects]);

        Stopwatch clock = Stopwatch.StartNew();
        int removed = pdf.Layers[0].RemoveContent();

        Assert.True(removed > 0);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed}");
    }

    [Theory]
    [InlineData("/Span /P BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    [InlineData("/Span <</ActualText (Spoken words) /BBox [0 0 9 9]>> BDC /OC /L BDC 0 0 1 1 re f EMC EMC")]
    public void APropertyListWithAShortArrayLosesItsWords(string content)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /L 5 0 R /P 6 0 R >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            "<< /ActualText (Spoken words) /BBox [0 0 9 9] >>",
            "<< >>",
            "<< /Type /StructTreeRoot >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
        Assert.Contains("/BBox", Encoding.Latin1.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/Span /P BDC 0 0 9 9 re f EMC", "/Properties << /P 5 0 R >>")]
    [InlineData("/Span <</ActualText (Spoken words) /BBox [0 0 9 9]>> BDC 0 0 9 9 re f EMC", "")]
    public void APropertyListWithAShortArrayIsRedacted(string content, string resources)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", Pages,
            $"<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << {resources} >> >>",
            Stream(content),
            "<< /ActualText (Spoken words) /BBox [0 0 9 9] >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void ADictionaryThatListsStatesAndIsAlsoAnAppearanceIsReadAsBoth()
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R 6 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 9 9] /AP << /N 7 0 R >> >>",
            "<< /Type /OCG /Name (L) >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [20 20 29 29] /AP 7 0 R >>",
            "<< /N << /On 9 0 R >> >>",
            "<< /Type /StructTreeRoot /K 10 0 R >>",
            Stream("/OC /L BDC BT (hidden words) Tj ET EMC", Form),
            "<< /Type /StructElem /S /Figure /P 8 0 R /Alt (Spoken words) /K << /Type /OBJR /Obj 6 0 R /Pg 3 0 R >> >>");

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.False(Holds(saved, "hidden words"));
        Assert.False(Holds(saved, "Spoken words"));
    }

    [Fact]
    public void AGlyphOfAFontAGraphicsStateSetsKeepsItsPicture()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 5 0 R] /Count 2 /MediaBox [0 0 300 300] >>",
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /I 9 0 R >> >> >>",
            Stream("q 9 0 0 9 0 0 cm /I Do Q"),
            "<< /Type /Page /Parent 2 0 R /Contents 6 0 R /Resources << /ExtGState << /G << /Font [7 0 R 12] >> >> >> >>",
            Stream("/G gs BT (a) Tj ET"),
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 8 0 R >> /Resources << /XObject << /I 9 0 R >> >> >>",
            Stream("9 0 d0 /I Do"),
            Image("abcdefghijklmnop"));
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 20, 20)));

        pdf.ApplyRedactions(new PdfRedactionOptions { Images = PdfRedactImages.Remove });

        using PdfDocument saved = Saved(pdf);
        PdfDictionary font = saved.Pages[1].Resources!.Get<PdfDictionary>("ExtGState")!.Get<PdfDictionary>("G")!.Get<PdfArray>("Font")!.Get<PdfDictionary>(0)!;
        Assert.NotNull(font.Get<PdfDictionary>("Resources")!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("I"));
    }

    [Theory]
    [InlineData("<< /Type /MCR /Stm 6 0 R /Pg 3 0 R /MCID 0 >>")]
    [InlineData("<< /Type /OBJR /Obj 6 0 R /Pg 3 0 R >>")]
    public void AnAppearanceAnotherAnnotationStillShowsKeepsItsTags(string reference)
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /StructTreeRoot 7 0 R >>", Pages,
            "<< /Type /Page /Parent 2 0 R /Annots [4 0 R 5 0 R] >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [100 100 200 120] /AP << /N 6 0 R >> >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [10 10 90 30] /AP << /N 6 0 R >> >>",
            Stream("0 0 9 9 re f", "/Type /XObject /Subtype /Form /BBox [0 0 100 20]"),
            "<< /Type /StructTreeRoot /K 8 0 R >>",
            $"<< /Type /StructElem /S /Figure /P 7 0 R /Alt (Spoken words) /K {reference} >>");
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(90, 90, 250, 125)));

        pdf.ApplyRedactions();

        using PdfDocument saved = Saved(pdf);
        Assert.True(Holds(saved, "Spoken words"));
        Assert.True(saved.Structure.Children[0].Dictionary.ContainsKey("K"));
    }

    [Fact]
    public void PagesThatShareTheirAnnotationsLinkEachOnce()
    {
        const int pages = 1000, annotations = 1000;
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [3 0 R] /D << >> >> >>",
            "<< /Type /Pages /Kids [" + string.Concat(Enumerable.Range(0, pages).Select(i => $"{6 + i} 0 R ")) + $"] /Count {pages} /MediaBox [0 0 300 300] >>",
            "<< /Type /OCG /Name (L) >>",
            "[" + string.Concat(Enumerable.Range(0, annotations).Select(i => $"{6 + pages + i} 0 R ")) + "]",
            Stream(Layered, Form.Replace("/L 5 0 R", "/L 3 0 R")),
        ];
        objects.AddRange(Enumerable.Range(0, pages).Select(_ => "<< /Type /Page /Parent 2 0 R /Annots 4 0 R >>"));
        objects.AddRange(Enumerable.Range(0, annotations).Select(_ => "<< /Type /Annot /Subtype /Stamp /Rect [0 0 9 9] /AP << /N 5 0 R >> >>"));
        using PdfDocument pdf = Build([.. objects]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int removed = pdf.Layers[0].RemoveContent();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(removed > 0);
        Assert.True(allocated < 400_000_000, $"{allocated} bytes allocated");
    }

    [Theory]
    [InlineData("BT /T 9 Tf (a) Tj /F 9 Tf ET /X Do", true, true)]
    [InlineData("q /G gs BT (a) Tj ET /H gs /X Do Q", true, true)]
    [InlineData("/Pattern cs /P scn 0 0 1 1 re f 0 g /X Do", true, true)]
    [InlineData("BT /T 9 Tf (a) Tj ET /X Do", false, true)]
    [InlineData("BT /T 9 Tf (a) Tj /F Tf ET /X Do", false, true)]
    [InlineData("/Pattern cs /P scn 0 0 1 1 re f g /X Do", false, false)]
    [InlineData("/Pattern CS /P SCN 0 0 1 1 re S /X Do", false, true)]
    public void WhatTakesThePlaceOfAChangedSelectionEndsIt(string content, bool textKept, bool pathKept)
    {
        using PdfDocument pdf = Build(
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /X 9 0 R >> /Pattern << /P 11 0 R >> " +
                "/Font << /T 6 0 R /F 10 0 R >> /ExtGState << /G << /Font [6 0 R 9] >> /H << /Font [10 0 R 9] >> >> >> >>",
            Stream(content),
            "<< /Type /OCG /Name (L) >>",
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 9 9] /FontMatrix [0.1 0 0 0.1 0 0] /FirstChar 97 /LastChar 97 /Widths [9] /Encoding << /Differences [97 /a] >> /CharProcs << /a 7 0 R >> /Resources << /Properties << /L 5 0 R >> >> >>",
            Stream("9 0 d0 " + Layered),
            "<< /Type /StructTreeRoot >>",
            Stream("/Span <</ActualText (Spoken words)>> BDC BT (a) Tj ET EMC /Span <</ActualText (Drawn words)>> BDC 0 0 1 1 re f EMC", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream(Layered, "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /Resources << /Properties << /L 5 0 R >> >>"));

        pdf.Layers[0].RemoveContent();

        using PdfDocument saved = Saved(pdf);
        Assert.Equal(textKept, Holds(saved, "Spoken words"));
        Assert.Equal(pathKept, Holds(saved, "Drawn words"));
    }
}
