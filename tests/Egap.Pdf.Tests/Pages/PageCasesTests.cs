using System.Buffers.Binary;

using Egami;
using Egami.Pixels;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Pages;

/// <summary>Image pages, imports, drawing over pages, placed fields and PostScript header text.</summary>
public sealed class PageCasesTests
{
    private static readonly PdfReadOptions Strict = new() { Strict = true };

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Rewrite });
        return output.ToArray();
    }

    private static byte[] Built(FileBuilder file, int size) => file.StartXref(file.XrefTable($"/Size {size} /Root 1 0 R")).ToArray();

    /// <summary>A JPEG whose first segment is Exif, giving 300 dots per inch.</summary>
    private static byte[] ExifJpeg(int width, int height)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        using MemoryStream encoded = new();
        raster.Save(encoded, "jpg");
        byte[] jpeg = encoded.ToArray();
        int from = 2;
        if (jpeg[3] == 0xE0)
        {
            from += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(4));
        }

        // A little-endian TIFF block: XResolution, YResolution and ResolutionUnit (inch), their rationals after the entries.
        byte[] tiff = new byte[66];
        "II"u8.CopyTo(tiff);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(2), 42);
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 3);
        Entry(10, 0x011A, 5, 50);
        Entry(22, 0x011B, 5, 58);
        Entry(34, 0x0128, 3, 2);
        foreach (int at in new[] { 50, 58 })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at), 300);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at + 4), 1);
        }

        byte[] app1 = [0xFF, 0xE1, 0, (byte)(2 + 6 + tiff.Length), .. "Exif\0\0"u8, .. tiff];
        return [0xFF, 0xD8, .. app1, .. jpeg.AsSpan(from)];

        void Entry(int at, ushort tag, ushort type, uint value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), tag);
            BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at + 2), type);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at + 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at + 8), value);
        }
    }

    [Fact]
    public void AJpegsPageTakesTheResolutionInItsExif()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)ExifJpeg(300, 600)]);

        Assert.Equal(72, pdf.Pages[0].MediaBox.Width, 3);
        Assert.Equal(144, pdf.Pages[0].MediaBox.Height, 3);
    }

    [Fact]
    public void ACopyWithinOneDocumentStaysOnItsLayer()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [4 0 R] /D << /OFF [4 0 R] >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Properties << /L 4 0 R >> >> >>")
            .Object(4, "<< /Type /OCG /Name (Hidden) >>");
        using PdfDocument pdf = PdfDocument.Open(Built(file, 5));

        pdf.Pages.Import(pdf, [0]);

        PdfDictionary properties = pdf.Pages[1].Resources!.Get<PdfDictionary>("Properties")!;
        Assert.Equal(4, Assert.IsType<PdfReference>(properties["L"]).ObjectNumber);
    }

    /// <summary>One page with a text field that has no /DA or /Q of its own; the form gives them, and font F1.</summary>
    private static byte[] FieldForm(string font, string appearance, int quadding)
    {
        FileBuilder file = new FileBuilder()
            .Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DR << /Font << /F1 5 0 R >> >> /DA ({appearance}) /Q {quadding} >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R] >>")
            .Object(4, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /Rect [0 0 50 20] /P 3 0 R >>")
            .Object(5, $"<< /Type /Font /Subtype /Type1 /BaseFont /{font} >>");
        return Built(file, 6);
    }

    [Fact]
    public void ImportedFieldsKeepTheirFormsAppearanceAlignmentAndFont()
    {
        using PdfDocument source = PdfDocument.Open(FieldForm("Courier", "/F1 14 Tf 1 0 0 rg", 2));
        using PdfDocument target = PdfDocument.Open(FieldForm("Helvetica", "/F1 0 Tf 0 g", 0));

        target.Pages.Import(source);
        target.Pages.Import(source);

        PdfDictionary fonts = target.Form.DefaultResources!.Get<PdfDictionary>("Font")!;
        Assert.Equal(2, fonts.Count);
        foreach (PdfField field in target.Form.Skip(1))
        {
            string appearance = field.Dictionary.GetText("DA")!;
            Assert.EndsWith(" 14 Tf 1 0 0 rg", appearance, StringComparison.Ordinal);
            string font = appearance[1..appearance.IndexOf(' ', StringComparison.Ordinal)];
            Assert.Equal("Courier", fonts.Get<PdfDictionary>(font)!.GetName("BaseFont")!.Value);
            Assert.Equal(2, field.Dictionary.GetInt("Q"));
        }

        Assert.Null(target.Form[0].Dictionary.Get("DA"));
    }

    [Fact]
    public void CalculatedFieldsKeepTheirPlaceInTheCalculationOrder()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /CO [4 0 R] >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R] >>")
            .Object(4, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (total) /Rect [0 0 50 20] /P 3 0 R /AA << /C << /S /JavaScript /JS (x) >> >> >>");
        using PdfDocument source = PdfDocument.Open(Built(file, 5));

        using PdfDocument merged = PdfDocument.Merge(source, source);

        PdfArray order = merged.Catalog.Get<PdfDictionary>("AcroForm")!.Get<PdfArray>("CO")!;
        Assert.Equal(merged.Form.Select(f => f.Dictionary), Enumerable.Range(0, order.Count).Select(order.Get<PdfDictionary>));
    }

    /// <summary>One page on three layers: a print-only one with a usage rule, and two that are radio buttons, one locked.</summary>
    private static byte[] Layered()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [4 0 R 5 0 R 6 0 R] /D << /RBGroups [[5 0 R 6 0 R]] /Locked [6 0 R]"
                + " /AS [<< /Event /View /Category [/View] /OCGs [4 0 R] >>] >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << /Properties << /A 4 0 R /B 5 0 R /C 6 0 R >> >> >>")
            .Object(4, "<< /Type /OCG /Name (Watermark) /Usage << /View << /ViewState /OFF >> >> >>")
            .Object(5, "<< /Type /OCG /Name (One) >>")
            .Object(6, "<< /Type /OCG /Name (Two) >>");
        return Built(file, 7);
    }

    [Fact]
    public void ImportedLayersKeepTheirUsageRulesRadioGroupsAndLocks()
    {
        using PdfDocument source = PdfDocument.Open(Layered());
        using PdfDocument target = PdfDocument.Create();

        target.Pages.Import(source);

        PdfDictionary defaults = target.Catalog.Get<PdfDictionary>("OCProperties")!.Get<PdfDictionary>("D")!;
        PdfDictionary usage = Assert.IsType<PdfDictionary>(Assert.Single(defaults.Get<PdfArray>("AS")!).Resolve());
        Assert.Equal("View", usage.GetName("Event")!.Value);
        Assert.Equal("Watermark", usage.Get<PdfArray>("OCGs")!.Get<PdfDictionary>(0)!.GetText("Name"));
        Assert.Equal(2, Assert.IsType<PdfArray>(Assert.Single(defaults.Get<PdfArray>("RBGroups")!).Resolve()).Count);
        Assert.Equal("Two", defaults.Get<PdfArray>("Locked")!.Get<PdfDictionary>(0)!.GetText("Name"));
    }

    [Fact]
    public void AVisibleLayerStaysVisibleWhereLayersStartOff()
    {
        using PdfDocument source = PdfDocument.Open(Layered());
        using PdfDocument target = PdfDocument.Create();
        target.Catalog["OCProperties"] = new PdfDictionary { ["OCGs"] = new PdfArray(), ["D"] = new PdfDictionary { ["BaseState"] = PdfName.Get("OFF") } };

        target.Pages.Import(source);

        PdfDictionary defaults = target.Catalog.Get<PdfDictionary>("OCProperties")!.Get<PdfDictionary>("D")!;
        Assert.Equal(3, defaults.Get<PdfArray>("ON")?.Count);
    }

    private sealed class Matrices : PdfContentWalker
    {
        public List<PdfMatrix> Seen { get; } = [];

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint) => Seen.Add(State.Matrix);
    }

    [Theory]
    [InlineData("0.5 0 0 0.5 0 0 cm q q 0 0 1 1 re f")]
    [InlineData("Q Q 0.5 0 0 0.5 0 0 cm 0 0 1 1 re f")]
    [InlineData("BI /W 1 /H 1 /CS /G /BPC 8 ID Q\nEI (q q \\) Q) pop % q\n 0.5 0 0 0.5 0 0 cm q 0 0 1 1 re f")]
    public void DrawingOverAPageStartsCleanWhateverItsContentLeavesOpen(string old)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.AddContent(System.Text.Encoding.Latin1.GetBytes(old));

        page.AddContent("0 0 5 5 re f"u8);
        page.AddContent("0 0 6 6 re f"u8);

        Matrices walker = new();
        walker.Walk(page);
        Assert.Equal([PdfMatrix.Identity, PdfMatrix.Identity], walker.Seen.TakeLast(2));
    }

    [Fact]
    public void AnAppearanceHeldAsAStateDictionaryByReferenceIsDrawn()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R] >>")
            .Object(4, "<< /Type /Annot /Subtype /Widget /FT /Btn /T (box) /V /Yes /AS /Yes /F 4 /Rect [10 10 30 30] /AP << /N 5 0 R >> >>")
            .Object(5, "<< /Yes 6 0 R >>")
            .Stream(6, "/Type /XObject /Subtype /Form /BBox [0 0 20 20]", "0 g 0 0 20 20 re f"u8.ToArray());
        using PdfDocument source = PdfDocument.Open(Built(file, 7));
        using PdfDocument target = PdfDocument.Create();

        PdfFormXObject form = source.Pages[0].ToFormXObject(target);

        PdfDictionary drawn = form.Stream.Dictionary.Get<PdfDictionary>("Resources")!.Get<PdfDictionary>("XObject")!;
        Assert.IsType<PdfStream>(drawn["EgAp0"]!.Resolve());
    }

    [Fact]
    public void AnImportedPageDoesNotTakeOnWhatTheTargetsPageTreeGives()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 /Rotate 90 /CropBox [0 0 30 30] >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        using PdfDocument target = PdfDocument.Open(Built(file, 4));
        using PdfDocument source = PdfDocument.Create();
        source.Pages.AddBlank(new PdfRectangle(0, 0, 200, 300));

        target.Pages.Import(source);

        Assert.Equal(0, target.Pages[1].Rotate);
        Assert.Equal(new PdfRectangle(0, 0, 200, 300), target.Pages[1].CropBox);
    }

    /// <summary>A page turned a quarter with a field 20 wide and 200 high, its appearance turned to read upright.</summary>
    private static byte[] TurnedField()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /DA (/Helv 0 Tf 0 g) >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Rotate 90 /Annots [4 0 R] >>")
            .Object(4, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (Ada) /Rect [10 10 30 210] /MK << /R 90 >> /AP << /N 5 0 R >> >>")
            .Stream(5, "/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Matrix [0 1 -1 0 20 0]", "0 g 0 0 200 20 re f"u8.ToArray());
        return Built(file, 6);
    }

    [Fact]
    public void AFieldPlacedTurnedReadsAsItDidOnItsPage()
    {
        using PdfDocument source = PdfDocument.Open(TurnedField());
        using PdfDocument target = PdfDocument.Create();
        PdfPage sheet = target.Pages.AddBlank(new PdfRectangle(0, 0, 300, 300));
        PdfFormXObject form = source.Pages[0].ToFormXObject(target, PdfPageBox.CropBox, drawFormFields: false);
        PdfArray placed = form.Stream.Dictionary.Get<PdfArray>("Matrix")!;
        PdfMatrix matrix = new(placed.GetNumber(0)!.Value, placed.GetNumber(1)!.Value, placed.GetNumber(2)!.Value, placed.GetNumber(3)!.Value, placed.GetNumber(4)!.Value, placed.GetNumber(5)!.Value);

        target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], sheet, matrix)]);

        PdfDictionary widget = sheet.Annotations.Single().Dictionary;
        PdfStream appearance = (PdfStream)widget.Get<PdfDictionary>("AP")!["N"]!.Resolve()!;
        PdfArray turned = appearance.Dictionary.Get<PdfArray>("Matrix")!;
        Assert.Equal([1d, 0, 0, 1], Enumerable.Range(0, 4).Select(i => turned.GetNumber(i)!.Value));
        Assert.Equal(0, widget.Get<PdfDictionary>("MK")!.GetInt("R") ?? 0);
        PdfStream original = (PdfStream)source.Pages[0].Annotations.Single().Dictionary.Get<PdfDictionary>("AP")!["N"]!.Resolve()!;
        Assert.Equal(0, original.Dictionary.Get<PdfArray>("Matrix")!.GetNumber(0));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlacingAPageAgainLeavesTheFieldsItBroughtWhereTheyAre(bool imported)
    {
        using PdfDocument source = PdfDocument.Open(FieldForm("Helvetica", "/F1 0 Tf 0 g", 0));
        using PdfDocument target = PdfDocument.Create();
        if (imported)
        {
            target.Pages.Import(source);
        }
        else
        {
            target.Pages.AddBlank();
            target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], target.Pages[0], PdfMatrix.Translation(50, 0))]);
        }

        PdfRectangle before = target.Pages[0].Annotations.Single().Rectangle;
        PdfPage second = target.Pages.AddBlank();

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], second, PdfMatrix.Translation(50, 0))]);

        Assert.Equal(0, result.Widgets);
        Assert.Empty(second.Annotations);
        Assert.Equal(before, target.Pages[0].Annotations.Single().Rectangle);
    }

    [Fact]
    public void ALinkPlacedAgainLeadsToWhereThatCallPlacesItsPage()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [4 0 R 5 0 R] >>")
            .Object(4, "<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] /Dest [3 0 R /Fit] >>")
            .Object(5, "<< /Type /Annot /Subtype /Link /Rect [0 20 10 30] /A << /S /GoTo /D [3 0 R /Fit] >> >>");
        using PdfDocument source = PdfDocument.Open(Built(file, 6));
        using PdfDocument target = PdfDocument.Create();
        PdfPage first = target.Pages.AddBlank(), second = target.Pages.AddBlank();

        target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], first, PdfMatrix.Identity)]);
        target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], second, PdfMatrix.Identity)]);

        using PdfDocument reopened = PdfDocument.Open(Save(target), Strict);
        foreach (PdfAnnotation link in reopened.Pages[1].Annotations)
        {
            PdfArray destination = link.Dictionary.Get<PdfArray>("Dest") ?? link.Dictionary.Get<PdfDictionary>("A")!.Get<PdfArray>("D")!;
            Assert.Equal(reopened.Pages[1].Dictionary, destination.Get<PdfDictionary>(0));
        }
    }

    [Fact]
    public void PostScriptHeaderTextReadsOctalEscapes()
    {
        PostScriptInfo info = PostScriptInfo.Read("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 1 1\n%%Title: (M\\374ller \\101\\0612 \\).eps)\n%%EOF\n"u8.ToArray());

        Assert.Equal("Müller A12 ).eps", info.Title);
    }
}
