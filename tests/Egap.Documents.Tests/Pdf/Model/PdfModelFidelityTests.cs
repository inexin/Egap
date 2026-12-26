using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Model;

/// <summary>What the document model takes over from a PDF: colours, font names, lists, alignment, positions and sections.</summary>
public sealed class PdfModelFidelityTests
{
    [Fact]
    public void ASpotColourKeepsItsColour()
    {
        using PdfDocument pdf = RawPdf.Page("BT /S cs 1 scn /F1 12 Tf 72 700 Td (Printed in a spot colour) Tj ET");
        PdfDictionary tint = new()
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = new PdfArray([new PdfInteger(0), new PdfInteger(1)]),
            ["C0"] = new PdfArray([new PdfInteger(1), new PdfInteger(1), new PdfInteger(1)]),
            ["C1"] = new PdfArray([new PdfInteger(1), new PdfInteger(0), new PdfInteger(0)]),
            ["N"] = new PdfInteger(1),
        };
        pdf.Pages[0].Resources!["ColorSpace"] = new PdfDictionary { ["S"] = new PdfArray([PdfName.Get("Separation"), PdfName.Get("Spot"), PdfName.Get("DeviceRGB"), tint]) };

        Document model = Convert(pdf);

        Run run = model.Descendants<Run>().First(r => r.Text.Contains("spot", StringComparison.Ordinal));
        Egami.Pixels.Rgba8 colour = run.GetEffectiveFormat().Color.Rgb;
        Assert.Equal((255, 0, 0), (colour.R, colour.G, colour.B));
    }

    [Theory]
    [InlineData("SimSun", "SimSun")]
    [InlineData("MingLiU", "MingLiU")]
    [InlineData("MicrosoftYaHei", "Microsoft YaHei")]
    [InlineData("DejaVuSans", "DejaVu Sans")]
    [InlineData("DejaVuSerifCondensed", "DejaVu Serif Condensed")]
    public void AFontNameKeepsItsWords(string pdfName, string family)
    {
        Assert.Equal(family, FontNames.Map(pdfName));
    }

    [Theory]
    [InlineData("a) b) c) d) e)")]
    [InlineData("g) h) i) j) k)")]
    [InlineData("u) v) w) x) y)")]
    public void LetteredItemsThatLookLikeRomanNumeralsStayLetters(string markers)
    {
        string[] labels = markers.Split(' ');
        string lines = string.Concat(labels.Select((label, i) => $"BT /F1 12 Tf 72 {700 - (i * 48)} Td ({label.Replace(")", "\\)", StringComparison.Ordinal)} Item number {i} of the list, which is long enough to go) Tj 18 -14 Td (on to a second line.) Tj ET "));
        using PdfDocument pdf = RawPdf.Page(lines);

        List<Paragraph> items = [.. Convert(pdf).Descendants<Paragraph>().Where(p => p.ListLabel is not null)];

        Assert.Equal(labels, items.Select(p => p.ListLabel!.Text));
        // One list, so that it goes on, restarts and exports as one.
        Assert.Single(items.Select(p => p.Format.List).Distinct());
    }

    [Fact]
    public void OneCentredLineDoesNotCentreTheLinesOfItsStyle()
    {
        using PdfDocument pdf = RawPdf.Page(
            "BT /F1 12 Tf 269.3 740 Td (A centred line) Tj ET BT /F1 12 Tf 72 660 Td (First line on its own) Tj ET "
            + "BT /F1 12 Tf 72 560 Td (Second line on its own, which is quite a lot longer) Tj ET BT /F1 12 Tf 72 460 Td (Third one) Tj ET "
            + "BT /F1 12 Tf 72 360 Td (A line that runs the whole way from the left margin to the right margin of this page) Tj ET");

        List<Paragraph> paragraphs = [.. Convert(pdf).Descendants<Paragraph>()];

        Paragraph third = paragraphs.Single(p => p.GetText().Trim() == "Third one");
        Assert.Equal(ParagraphAlignment.Left, third.GetEffectiveFormat().Alignment);
    }

    [Fact]
    public void ATaggedListItemLosesItsLabelAndNothingElse()
    {
        // The item's text follows its label with no space, so the two read as one word.
        TaggedRawPdf tagged = new("BT /F1 12 Tf 72 700 Td /Lbl <</MCID 0>> BDC (1.) Tj EMC /LBody <</MCID 1>> BDC (First item of the list) Tj EMC ET");
        using PdfDocument pdf = tagged.Tree(tagged.Element("L", tagged.Element("LI", tagged.Element("Lbl", 0), tagged.Element("LBody", 1))));

        Paragraph item = Assert.Single(Convert(pdf).Descendants<Paragraph>(), p => p.ListLabel is not null);

        Assert.Equal("First item of the list", item.GetText().Trim());
    }

    [Fact]
    public void ExactModeKeepsEachSideOfAWideGapInItsPlace()
    {
        using PdfDocument pdf = RawPdf.Page("BT /F1 12 Tf 72 700 Td (Left side) Tj 330 0 Td (Right side) Tj ET");

        List<Shape> frames = [.. Convert(pdf, PdfToDocumentMode.Exact).Descendants<Shape>()];

        Assert.Equal(["Left side", "Right side"], frames.Select(f => f.TextBox!.GetText().Trim()));
        Assert.InRange(frames[1].Floating!.HorizontalOffset, 390, 400);
    }

    [Fact]
    public void ExactModeTurnsAFrameTheWayItsTextRuns()
    {
        using PdfDocument pdf = RawPdf.Page("BT /F1 12 Tf 0 1 -1 0 100 300 Tm (Text that runs up the page) Tj ET");

        Shape frame = Assert.Single(Convert(pdf, PdfToDocumentMode.Exact).Descendants<Shape>());

        Assert.Equal(270, frame.Rotation, 1);
        Assert.True(frame.Width > 100 && frame.Height < 30);
    }

    [Fact]
    public void NumberingThatStartsAgainStartsASection()
    {
        using PdfDocument pdf = Pages(8, i => Footer(i < 4 ? ((string[])["i", "ii", "iii", "iv"])[i] : (i - 3).ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Document model = Convert(pdf);

        Assert.Equal(2, model.Sections.Count);
        Assert.Equal(1, model.Sections[1].PageSetup.PageNumberStart);
    }

    [Fact]
    public void PagesBeforeTheFirstNumberDoNotTakeANumberBelowOne()
    {
        using PdfDocument pdf = Pages(7, i => i < 3 ? "" : Footer((i - 2).ToString(System.Globalization.CultureInfo.InvariantCulture)));

        Document model = Convert(pdf);

        Assert.Equal(2, model.Sections.Count);
        Assert.Null(model.Sections[0].PageSetup.PageNumberStart);
        Assert.Equal(1, model.Sections[1].PageSetup.PageNumberStart);
    }

    [Fact]
    public void RunningHeadersThatChangeForGoodStartASection()
    {
        using PdfDocument pdf = Pages(8, i => $"BT /F1 10 Tf 72 760 Td ({(i < 4 ? "Planting the orchard" : "Harvest and storage")}) Tj ET");

        Document model = Convert(pdf);

        Assert.Equal(["Planting the orchard", "Harvest and storage"],
            model.Sections.Select(s => s.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).GetText().Trim()));
    }

    private static string Footer(string number)
    {
        return $"BT /F1 10 Tf 300 30 Td ({number}) Tj ET";
    }

    private static PdfDocument Pages(int count, Func<int, string> furniture)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(RawPdf.Font("Helvetica"));
        for (int i = 0; i < count; i++)
        {
            PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 612, 792));
            page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
            string body = string.Concat(Enumerable.Range(0, 12).Select(line =>
                $"BT /F1 12 Tf 72 {700 - (line * 16)} Td (Body text of this page goes on, line {(char)('a' + line)} of page {(char)('A' + i)} in full.) Tj ET "));
            page.SetContent(PdfContent.Parse(System.Text.Encoding.Latin1.GetBytes(body + furniture(i))));
        }

        return pdf;
    }

    private static Document Convert(PdfDocument pdf, PdfToDocumentMode mode = PdfToDocumentMode.Flow)
    {
        return PdfToDocument.Convert(pdf, new PdfToDocumentOptions { Mode = mode }, TestContext.Current.CancellationToken);
    }
}
