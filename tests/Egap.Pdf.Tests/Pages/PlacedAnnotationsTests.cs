using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Pages;

/// <summary>Form fields and links of pages drawn on other pages, moved to where they are drawn.</summary>
public sealed class PlacedAnnotationsTests
{
    private static readonly PdfReadOptions Strict = new() { Strict = true };

    /// <summary>
    /// Two 100 × 100 pages. Page 1 has a text field "name" (value Ada, widget 20 at 10 10 60 30 with a drawn appearance), a
    /// link to the named destination "second" (page 2 at 10, 90), a link to a web address and a link to page 1 itself.
    /// </summary>
    private static byte[] Source()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /DA (/Helv 0 Tf 0 g) >>"
                + " /Names << /Dests << /Names [(second) [4 0 R /XYZ 10 90 null]] >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Annots [20 0 R 21 0 R 23 0 R 24 0 R] >>")
            .Object(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Object(10, "<< /T (name) /FT /Tx /V (Ada) /Kids [20 0 R] >>")
            .Object(20, "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [10 10 60 30] /F 4 /P 3 0 R /AP << /N 22 0 R >> >>")
            .Stream(22, "/Type /XObject /Subtype /Form /BBox [0 0 50 20]", "0 g 0 0 50 20 re f"u8.ToArray())
            .Object(21, "<< /Type /Annot /Subtype /Link /Rect [10 40 60 50] /Dest (second) >>")
            .Object(23, "<< /Type /Annot /Subtype /Link /Rect [10 60 60 70] /A << /S /URI /URI (https://example.com/) >> >>")
            .Object(24, "<< /Type /Annot /Subtype /Link /Rect [10 80 60 90] /A << /S /GoTo /D [3 0 R /Fit] >> >>");
        return file.StartXref(file.XrefTable("/Size 25 /Root 1 0 R")).ToArray();
    }

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Rewrite });
        return output.ToArray();
    }

    private static readonly PdfMatrix Moved = PdfMatrix.Scale(2, 2) * PdfMatrix.Translation(100, 200);

    [Fact]
    public void FieldsComeAlongFillableWhereThePageIsDrawn()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage sheet = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], sheet, Moved)]);

        Assert.Equal(1, result.Widgets);
        Assert.Empty(result.RenamedFields);
        PdfTextField name = Assert.IsType<PdfTextField>(Assert.Single(target.Form));
        Assert.Equal("Ada", name.Value);
        PdfWidgetAnnotation widget = Assert.Single(name.Widgets);
        Assert.Equal(sheet, widget.Page);
        Assert.Equal(new PdfRectangle(120, 220, 220, 260), widget.Rectangle);

        name.Value = "Grace";
        using PdfDocument reopened = PdfDocument.Open(Save(target), Strict);
        Assert.Equal("Grace", Assert.IsType<PdfTextField>(Assert.Single(reopened.Form)).Value);
        Assert.Equal(reopened.Pages[0], reopened.Form[0].Widgets[0].Page);
    }

    [Fact]
    public void ATakenNameIsRenamedAndReported()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage sheet = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));
        target.Form.AddTextField("name", 0, new PdfRectangle(300, 300, 400, 320));

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], sheet, Moved)]);

        Assert.Equal([new PdfFieldRename("name", "name_2")], result.RenamedFields);
        Assert.Equal(["name", "name_2"], target.Form.Select(f => f.FullName));
        Assert.Equal("Ada", ((PdfTextField)target.Form[1]).Value);
    }

    [Fact]
    public void LinksLeadToWherePagesArePlaced()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage first = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));
        PdfPage second = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations(
        [
            new PdfPagePlacement(source.Pages[0], first, Moved),
            new PdfPagePlacement(source.Pages[1], second, PdfMatrix.Translation(50, 0)),
        ]);

        Assert.Equal(3, result.Links);
        PdfLinkAnnotation[] links = [.. first.Annotations.OfType<PdfLinkAnnotation>()];
        Assert.Equal(new PdfRectangle(120, 280, 220, 300), links[0].Rectangle);
        PdfDestination toSecond = links[0].Destination!;
        Assert.Equal(second.Reference, toSecond.PageReference);
        Assert.Equal((60.0, 90.0), (toSecond.Left, toSecond.Top));
        Assert.Equal("https://example.com/", Assert.IsType<PdfUriAction>(links[1].Action).Uri);
        Assert.Equal(first.Reference, Assert.IsType<PdfGoToAction>(links[2].Action).Destination!.PageReference);

        using PdfDocument reopened = PdfDocument.Open(Save(target), Strict);
        Assert.Equal(reopened.Pages[1].Reference, ((PdfLinkAnnotation)reopened.Pages[0].Annotations.First(a => a is PdfLinkAnnotation)).Destination!.PageReference);
    }

    [Fact]
    public void LinksToPagesNotPlacedAreLeftOut()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage sheet = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations(
            [new PdfPagePlacement(source.Pages[0], sheet, Moved) { FormFields = false }]);

        Assert.Equal((0, 2), (result.Widgets, result.Links));
        Assert.Empty(target.Form);
        Assert.All(sheet.Annotations.OfType<PdfLinkAnnotation>(), link => Assert.True(link.Destination is null || link.Destination.PageReference == sheet.Reference));
        Assert.Equal(2, sheet.Annotations.Count);
    }

    [Fact]
    public void APagePlacedTwiceBringsItsFieldsOnceAndItsLinksTwice()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage first = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));
        PdfPage second = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));

        PdfPlacedAnnotationsResult result = target.AddPlacedAnnotations(
        [
            new PdfPagePlacement(source.Pages[0], first, PdfMatrix.Identity),
            new PdfPagePlacement(source.Pages[0], second, PdfMatrix.Identity) { Links = false },
            new PdfPagePlacement(source.Pages[0], second, PdfMatrix.Identity),
        ]);

        Assert.Equal(1, result.Widgets);
        Assert.Equal(4, result.Links);
        Assert.Single(target.Form);
    }

    [Fact]
    public void PlacementsMustLeadFromAnotherDocumentToThisOne()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();
        PdfPage sheet = target.Pages.AddBlank(new PdfRectangle(0, 0, 500, 500));

        Assert.Throws<ArgumentException>(() => target.AddPlacedAnnotations([new PdfPagePlacement(sheet, sheet, PdfMatrix.Identity)]));
        Assert.Throws<ArgumentException>(() => target.AddPlacedAnnotations([new PdfPagePlacement(source.Pages[0], source.Pages[1], PdfMatrix.Identity)]));
    }

    [Fact]
    public void AFormCanLeaveFieldAppearancesOut()
    {
        using PdfDocument source = PdfDocument.Open(Source());
        using PdfDocument target = PdfDocument.Create();

        PdfFormXObject with = source.Pages[0].ToFormXObject(target, PdfPageBox.CropBox, drawFormFields: true);
        PdfFormXObject without = source.Pages[0].ToFormXObject(target, PdfPageBox.CropBox, drawFormFields: false);

        static int Drawn(PdfFormXObject form) =>
            form.Stream.Dictionary.Get<PdfDictionary>("Resources")?.Get<PdfDictionary>("XObject")?.Entries.Count() ?? 0;
        Assert.Equal(1, Drawn(with));
        Assert.Equal(0, Drawn(without));
    }
}
