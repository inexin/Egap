using System.Text;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Navigation;

/// <summary>Moving and removing outline items, and looking up destination names in any encoding.</summary>
public sealed class NavigationEditingTests
{
    private static byte[] File(string catalog, params (int Number, string Body)[] extra)
    {
        FileBuilder file = new FileBuilder()
            .Object(1, $"<< /Type /Catalog /Pages 2 0 R {catalog} >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>")
            .Object(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] >>");
        foreach ((int number, string body) in extra)
        {
            file.Object(number, body);
        }

        return file.StartXref(file.XrefTable($"/Size {extra.Select(e => e.Number + 1).DefaultIfEmpty(5).Max()} /Root 1 0 R")).ToArray();
    }

    private static byte[] ThreeItems(string catalog = "/Outlines 10 0 R")
    {
        return File(
            catalog,
            (10, "<< /Type /Outlines /First 11 0 R /Last 13 0 R /Count 3 >>"),
            (11, "<< /Title (A) /Parent 10 0 R /Next 12 0 R >>"),
            (12, "<< /Title (B) /Parent 10 0 R /Prev 11 0 R /Next 13 0 R >>"),
            (13, "<< /Title (C) /Parent 10 0 R /Prev 12 0 R >>"));
    }

    private static string Titles(PdfOutlineNode node)
    {
        return string.Concat(node.Children.Select(c => c.Title));
    }

    [Fact]
    public void RemovingAnItemTwiceKeepsTheOthers()
    {
        using PdfDocument pdf = PdfDocument.Open(ThreeItems());
        PdfOutlineItem b = pdf.Outline.Children[1];

        b.Remove();
        b.Remove();

        Assert.Equal("AC", Titles(pdf.Outline));
    }

    [Fact]
    public void ARemovedItemCanBePutBack()
    {
        using PdfDocument pdf = PdfDocument.Open(ThreeItems());
        PdfOutlineItem b = pdf.Outline.Children[1];

        b.Remove();
        b.MoveTo(pdf.Outline, 0);

        Assert.Equal("BAC", Titles(pdf.Outline));
    }

    [Fact]
    public void AMoveToAnIndexThatIsNotThereChangesNothing()
    {
        using PdfDocument pdf = PdfDocument.Open(ThreeItems());
        PdfOutlineItem b = pdf.Outline.Children[1];

        Assert.Throws<ArgumentOutOfRangeException>(() => b.MoveTo(pdf.Outline, 3));

        Assert.Equal("ABC", Titles(pdf.Outline));
    }

    [Fact]
    public void AnItemMovesUnderAnOutlineWrittenInTheCatalog()
    {
        using PdfDocument pdf = PdfDocument.Open(File(
            "/Outlines << /Type /Outlines /First 11 0 R /Last 12 0 R /Count 2 >>",
            (11, "<< /Title (A) /Next 12 0 R /First 13 0 R /Last 13 0 R /Count 1 >>"),
            (12, "<< /Title (B) /Prev 11 0 R >>"),
            (13, "<< /Title (C) /Parent 11 0 R >>")));
        PdfOutlineItem c = pdf.Outline.Children[0].Children[0];

        c.MoveTo(pdf.Outline, 0);

        using MemoryStream output = new();
        pdf.Save(output);
        using PdfDocument saved = PdfDocument.Open(output.ToArray());
        Assert.Equal("CAB", Titles(saved.Outline));
    }

    public static TheoryData<string> Encodings => ["utf-16BE", "utf-16", "utf-8"];

    [Theory]
    [MemberData(nameof(Encodings))]
    public void ADestinationNameIsFoundInTheEncodingItIsStoredIn(string encoding)
    {
        Encoding text = Encoding.GetEncoding(encoding);
        string key = $"<{Convert.ToHexString([.. text.GetPreamble(), .. text.GetBytes("intro")])}>";
        byte[] bytes = File(
            "/Names << /Dests << /Names [" + key + " [4 0 R /Fit]] >> >> /Outlines 10 0 R",
            (10, "<< /Type /Outlines /First 11 0 R /Last 11 0 R /Count 1 >>"),
            (11, $"<< /Title (A) /Parent 10 0 R /Dest {key} >>"));
        using PdfDocument pdf = PdfDocument.Open(bytes);

        Assert.Equal(["intro"], pdf.NamedDestinations.GetNames());
        Assert.True(pdf.NamedDestinations.TryGet("intro", out PdfDestination destination));
        Assert.NotNull(pdf.Outline.Children[0].Destination);
        Assert.Equal(destination, pdf.Outline.Children[0].Destination);
        Assert.True(pdf.NamedDestinations.Remove("intro"));
        Assert.Empty(pdf.NamedDestinations.GetNames());
    }
}
