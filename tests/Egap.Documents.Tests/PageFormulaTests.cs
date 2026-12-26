using System.Text;
using System.Text.RegularExpressions;

using Egap.Documents.Odf;
using Egap.Documents.Pdf;

namespace Egap.Documents.Tests;

/// <summary>Formulas that count from the page's own number, such as <c>{ = { PAGE } - 1 }</c>, on every page.</summary>
public sealed class PageFormulaTests
{
    /// <summary>What each page's footer shows between brackets.</summary>
    private static string[] Footers(Document document)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream);
        using Egap.Pdf.PdfDocument pdf = Egap.Pdf.PdfDocument.Open(stream.ToArray());
        return [.. pdf.Pages.Select(p => Regex.Match(p.ExtractText(), @"\[([^\]]*)\]", RegexOptions.None, TimeSpan.FromSeconds(5)).Groups[1].Value.Trim())];
    }

    private static Document Model(string before, string after, int pages = 3)
    {
        Document document = new();
        Section section = document.AddSection();
        for (int i = 0; i < pages; i++)
        {
            section.Body.AddParagraph("page").Format.PageBreakBefore = i > 0;
        }

        Paragraph footer = section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("[");
        footer.Inlines.Add(new FieldStart(document));
        footer.Inlines.Add(new Run(document, before));
        footer.AddField("PAGE", "1");
        footer.Inlines.Add(new Run(document, after));
        footer.Inlines.Add(new FieldSeparator(document));
        footer.Inlines.Add(new Run(document, "9"));
        footer.Inlines.Add(new FieldEnd(document));
        footer.Inlines.Add(new Run(document, "]"));
        return document;
    }

    private static Document Odt(string attributes)
    {
        string flat = "<office:document xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:style=\"urn:oasis:names:tc:opendocument:xmlns:style:1.0\" "
            + "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:fo=\"urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0\" "
            + "office:mimetype=\"application/vnd.oasis.opendocument.text\" office:version=\"1.3\">"
            + "<office:automatic-styles><style:style style:name=\"B\" style:family=\"paragraph\"><style:paragraph-properties fo:break-before=\"page\"/></style:style></office:automatic-styles>"
            + $"<office:master-styles><style:master-page style:name=\"Standard\"><style:footer><text:p>[<text:page-number {attributes}>9</text:page-number>]</text:p></style:footer></style:master-page></office:master-styles>"
            + "<office:body><office:text><text:p>one</text:p><text:p text:style-name=\"B\">two</text:p><text:p text:style-name=\"B\">three</text:p></office:text></office:body></office:document>";
        return OdtFormat.Load(new MemoryStream(Encoding.UTF8.GetBytes(flat)));
    }

    [Theory]
    [InlineData("= ", " - 1", new[] { "0", "1", "2" })]
    [InlineData("= ", " + 3 ", new[] { "4", "5", "6" })]
    [InlineData("= ", " + 1 \\* roman", new[] { "ii", "iii", "iv" })]
    [InlineData("= ", " * 2", new[] { "9", "9", "9" })]
    public void APageFormulaIsWorkedOutOnEveryPage(string before, string after, string[] expected)
    {
        Assert.Equal(expected, Footers(Model(before, after)));
    }

    [Theory]
    [InlineData("text:select-page=\"current\" text:page-adjust=\"1\"", new[] { "2", "3", "" })]
    [InlineData("text:select-page=\"current\" text:page-adjust=\"-1\"", new[] { "", "1", "2" })]
    [InlineData("text:select-page=\"next\"", new[] { "2", "3", "" })]
    [InlineData("text:select-page=\"previous\"", new[] { "", "1", "2" })]
    [InlineData("text:select-page=\"previous\" text:page-adjust=\"1\"", new[] { "", "2", "3" })]
    public void AnOdfPageNumberShowsNothingForAPageThatIsNotThere(string attributes, string[] expected)
    {
        Document document = Odt(attributes);
        Assert.Equal(expected, Footers(document));

        using MemoryStream saved = new();
        OdtFormat.Save(document, saved);
        saved.Position = 0;
        Assert.Equal(expected, Footers(OdtFormat.Load(saved)));
    }
}
