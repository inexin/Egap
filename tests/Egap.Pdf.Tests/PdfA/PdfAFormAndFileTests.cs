using System.Globalization;
using System.Text;

namespace Egap.Pdf.Tests.PdfA;

/// <summary>PDF/A conversion of forms, attachments and colour spaces that files write in less usual ways.</summary>
public sealed class PdfAFormAndFileTests
{
    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }

    /// <summary>A form that asks viewers to draw it, with text the standard 14 fonts cannot show and, maybe, a stored appearance.</summary>
    private static PdfDocument UndrawableForm(bool stored)
    {
        PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfTextField field = pdf.Form.AddTextField("name", 0, new PdfRectangle(72, 700, 300, 720), new PdfTextFieldOptions { Value = "plain" });
        field.Value = "\u4E2D\u6587";
        if (stored)
        {
            PdfStream drawn = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(228), new PdfInteger(20) },
            });
            drawn.SetDecodedBytes("0 0 10 10 re f"u8);
            field.Widgets[0].Dictionary["AP"] = new PdfDictionary { ["N"] = pdf.Objects.Add(drawn) };
        }

        pdf.Form.NeedAppearances = true;
        return pdf;
    }

    [Fact]
    public void AStoredAppearanceIsKeptForTextThatCannotBeDrawn()
    {
        using PdfDocument pdf = UndrawableForm(stored: true);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream kept = pdf.Form.GetTerminalFields().Single().Widgets[0].GetAppearance()!;
        Assert.Equal("0 0 10 10 re f", Encoding.ASCII.GetString(kept.GetDecodedBytes()));
    }

    [Fact]
    public void TextThatCannotBeDrawnAndHasNoAppearanceIsAnUnmetRule()
    {
        using PdfDocument pdf = UndrawableForm(stored: false);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Unmet, i => !i.Fixable && i.Description.Contains("cannot be drawn", StringComparison.Ordinal));
        Assert.Empty(report.Fixes);
        Assert.True(pdf.Form.NeedAppearances);
    }

    [Fact]
    public void AnAssociatedFilesArrayThatIsAnObjectOfItsOwnGainsTheMissingFile()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Attachments.Add("a.txt", "a"u8, PdfAttachmentRelationship.Data, "text/plain");
        pdf.Attachments.Add("b.txt", "b"u8, PdfAttachmentRelationship.Data, "text/plain");
        PdfArray listed = pdf.Catalog.Get<PdfArray>("AF")!;
        pdf.Catalog["AF"] = pdf.Objects.Add(new PdfArray([listed[0]]));

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA3b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.Equal(2, pdf.Catalog.Get<PdfArray>("AF")!.Count);
    }

    [Fact]
    public void SeparationSpacesThatShareTintStreamsDecodeEachOnce()
    {
        byte[] input;
        using (PdfDocument made = PdfDocument.Create())
        {
            made.Pages.AddBlank();
            PdfReference first = Tint(made), second = Tint(made);
            PdfArray spaces = [];
            for (int i = 0; i < 100; i++)
            {
                spaces.Add(new PdfArray { PdfName.Get("Separation"), PdfName.Get("Gold"), PdfName.Get("DeviceRGB"), i == 0 ? first : second });
            }

            made.Catalog["Spaces"] = made.Objects.Add(spaces);
            input = Save(made);
        }

        using PdfDocument pdf = PdfDocument.Open(input);
        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA2b);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.DoesNotContain(report.Issues, i => i.Clause == "6.2.4.4");
        Assert.True(allocated < 100_000_000, allocated.ToString(CultureInfo.InvariantCulture));

        static PdfReference Tint(PdfDocument document)
        {
            PdfStream function = new(new PdfDictionary { ["FunctionType"] = new PdfInteger(4) });
            function.SetDecodedBytes(new byte[2_000_000]);
            return document.Objects.Add(function);
        }
    }
}
