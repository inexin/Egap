using System.Globalization;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>That what sanitising and removing a layer take away is not in the saved file, wherever it was held.</summary>
public sealed class SanitizeRemovalTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>";

    /// <summary>A catalog with one layer, object 5, hidden.</summary>
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] >> >> >>";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHiddenLayersAnnotationsAppearancesAndPatternsGo(bool sanitize)
    {
        using PdfDocument pdf = Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [6 0 R 8 0 R] /Resources << /Pattern << /P0 9 0 R >> /Properties << /Hid 5 0 R /Off 10 0 R >> >> >>",
            Stream("/Pattern cs /P0 scn 0 0 10 10 re f 0 g /OC /Off BDC 0 0 7 7 re f EMC"),
            "<< /Type /OCG /Name (Hidden) >>",
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /OC 5 0 R /Contents (hidden note) /AP << /N 7 0 R >> >>",
            Stream("% hidden picture", "/Type /XObject /Subtype /Form /BBox [0 0 50 50]"),
            "<< /Type /Annot /Subtype /Stamp /Rect [0 0 50 50] /Contents (kept note) /AP << /N 11 0 R >> >>",
            Stream("/OC /Hid BDC 12345 678 9 9 re f EMC 1 1 2 2 re f", "/Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << /Properties << /Hid 5 0 R >> >>"),
            "<< /Type /OCMD /OCGs 5 0 R /P /AllOff >>",
            Stream("/OC /Hid BDC 4321 876 9 9 re f EMC", "/Type /XObject /Subtype /Form /BBox [0 0 50 50] /Resources << /Properties << /Hid 5 0 R >> >>"));

        if (sanitize)
        {
            pdf.Sanitize(new PdfSanitizeOptions { Comments = false });
        }
        else
        {
            Assert.True(pdf.Layers.Remove(pdf.Layers[0], removeContent: true));
        }

        using PdfDocument saved = Saved(pdf);
        Assert.Equal("kept note", Assert.Single(saved.Pages[0].Annotations).Contents);
        foreach (string gone in (string[])["hidden note", "hidden picture", "12345 678", "4321 876"])
        {
            Assert.False(Holds(saved, gone), gone);
        }

        // Content shown while the layer was off is still shown with no layer left to name.
        Assert.Contains("7 7 re", Encoding.ASCII.GetString(saved.Pages[0].GetContent().ToBytes()), StringComparison.Ordinal);
        using var raster = saved.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }, TestContext.Current.CancellationToken);
        Assert.Equal(0, raster.GetPixel(3, 842 - 6).R);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExpressionUsedOverAndOverIsEvaluatedOnce(bool render)
    {
        // Each array takes the next twice over: 2^18 evaluations for 18 arrays when nothing is remembered.
        List<string> objects =
        [
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /Properties << /MC0 6 0 R >> >> >>",
            Stream("/OC /MC0 BDC 0 0 1 1 re f EMC"),
            "<< /Type /OCG /Name (Hidden) >>",
            "<< /Type /OCMD /VE 7 0 R >>",
        ];
        for (int i = 7; i < 25; i++)
        {
            objects.Add(string.Create(CultureInfo.InvariantCulture, $"[/And {i + 1} 0 R {i + 1} 0 R]"));
        }

        // The last one is true for the hidden group as each caller first asks: off when rendering, on when removing.
        objects.Add(render ? "[/Not 5 0 R]" : "[/And 5 0 R]");
        using PdfDocument pdf = Build([.. objects]);
        long before = GC.GetAllocatedBytesForCurrentThread();

        Evaluate(pdf, render);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000_000);

        // And an array that names itself.
        using PdfDocument itself = Build(
            Catalog, Pages, objects[2], objects[3], objects[4], "<< /Type /OCMD /VE 7 0 R >>", "[/And 7 0 R 7 0 R 7 0 R 7 0 R]");
        Evaluate(itself, render);

        static void Evaluate(PdfDocument pdf, bool render)
        {
            if (render)
            {
                using var raster = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 4 }, TestContext.Current.CancellationToken);
            }
            else
            {
                pdf.Layers[0].RemoveContent();
            }
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALayerListThatHoldsItselfTwiceIsWalkedOnce()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] /Order 6 0 R >> >> >>",
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>",
            Stream("0 0 1 1 re f"),
            "<< /Type /OCG /Name (Hidden) >>",
            "[6 0 R 6 0 R 5 0 R]");

        Ends(() => Assert.True(pdf.Layers.Remove(pdf.Layers[0])));

        Assert.Empty(pdf.Layers);
    }

    [Fact]
    public void NoFieldKeepsAValueInRichTextOrAParent()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R] >> >>",
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Annots [5 0 R 7 0 R] >>",
            Stream("0 0 1 1 re f"),
            "<< /Type /Annot /Subtype /Widget /Rect [100 700 300 720] /FT /Tx /T (Rich) /V (Ada Lovelace) /RV (<body><p>Ada Lovelace</p></body>) >>",
            "<< /T (Parent) /FT /Tx /V (inherited secret) /RV (rich secret) /Kids [7 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /T (Child) /Rect [100 600 300 620] /Parent 6 0 R >>");

        pdf.Sanitize();

        using PdfDocument saved = Saved(pdf);
        Assert.Equal(3, saved.Form.GetAllFields().Count);
        foreach (string gone in (string[])["Ada Lovelace", "inherited secret", "rich secret"])
        {
            Assert.False(Holds(saved, gone), gone);
        }
    }

    [Fact]
    public void HiddenTextInAFormAndHiddenPicturesGoFromTheFile()
    {
        using PdfDocument pdf = Build(
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /Resources << /XObject << /Fm0 6 0 R /Im1 8 0 R /Fm1 9 0 R >> /Properties << /Hid 5 0 R >> >> >>",
            Stream("/Fm0 Do /OC /Hid BDC q 200 0 0 200 100 100 cm /Im1 Do Q /Fm1 Do EMC /Span << /ActualText (Hidden words) >> BDC /OC /Hid BDC BT /F1 12 Tf (Hidden words) Tj ET EMC EMC"),
            "<< /Type /OCG /Name (Hidden) >>",
            Stream("/OC /Hid BDC BT /F1 12 Tf 72 600 Td (Hidden layer text) Tj ET EMC BT /F1 12 Tf 72 500 Td (Shown) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /Resources << /Font << /F1 7 0 R >> /Properties << /Hid 5 0 R >> >>"),
            Helvetica,
            Image("hiddenpicturepix"),
            Stream("BT /F1 12 Tf (Hidden form text) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 595 842]"));

        pdf.Sanitize();

        using PdfDocument saved = Saved(pdf);
        foreach (string gone in (string[])["Hidden layer text", "hiddenpicturepix", "Hidden form text", "Hidden words"])
        {
            Assert.False(Holds(saved, gone), gone);
        }

        Assert.Contains("Shown", saved.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void FilesMetadataAndPrivateDataGoFromEveryObject()
    {
        using PdfDocument pdf = Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R /AF [9 0 R] /Resources << /XObject << /Fm0 5 0 R >> >> >>",
            Stream("/Fm0 Do"),
            Stream("/Im0 Do", "/Type /XObject /Subtype /Form /BBox [0 0 595 842] /AF [11 0 R] /Resources << /XObject << /Im0 6 0 R /Fm1 7 0 R >> >>"),
            Stream("sharedsharedshar", "/Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace /DeviceGray /BitsPerComponent 8 /Metadata 8 0 R"),
            Stream("% nested form", "/Type /XObject /Subtype /Form /BBox [0 0 1 1] /PieceInfo << /App << /Private (illustrator private) >> >>"),
            Stream("author and place", "/Type /Metadata /Subtype /XML"),
            "<< /Type /Filespec /F (a.txt) /EF << /F 10 0 R >> >>",
            Stream("page attachment", "/Type /EmbeddedFile"),
            "<< /Type /Filespec /F (b.txt) /EF << /F 12 0 R >> >>",
            Stream("form attachment", "/Type /EmbeddedFile"));

        PdfSanitizeResult result = pdf.Sanitize();

        Assert.Equal((1, 2, 1), (result.Metadata, result.Attachments, result.PrivateData));
        using PdfDocument saved = Saved(pdf);
        foreach (string gone in (string[])["author and place", "illustrator private", "page attachment", "form attachment"])
        {
            Assert.False(Holds(saved, gone), gone);
        }

        Assert.True(Holds(saved, "sharedsharedshar"));
    }

    [Fact]
    public void AnActionChainTooLongToReadIsNotKept()
    {
        List<string> objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /OpenAction 5 0 R >>",
            Pages,
            "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>",
            Stream("0 0 1 1 re f"),
        ];
        for (int i = 5; i < 1006; i++)
        {
            objects.Add(string.Create(CultureInfo.InvariantCulture, $"<< /S /GoTo /D [3 0 R /Fit] /Next {i + 1} 0 R >>"));
        }

        objects.Add("<< /S /JavaScript /JS (app.alert(1)) >>");
        using PdfDocument pdf = Build([.. objects]);

        pdf.Sanitize();

        Assert.False(Holds(Saved(pdf), "app.alert"));
    }
}
