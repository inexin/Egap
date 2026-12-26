using System.Text.RegularExpressions;

using Egami.Pixels;

namespace Egap.Documents.Html.Tests;

/// <summary>What the HTML writer keeps of a document: styles, headers, fields, tables, pictures and notes.</summary>
public class HtmlSavingTests
{
    private static string Html(Document document, out IReadOnlyList<ConversionWarning> warnings) => HtmlFormat.ToHtml(document, out warnings);

    private static string Html(Document document) => HtmlFormat.ToHtml(document, out _);

    private static int Count(string html, string pattern) => Regex.Count(html, pattern);

    [Fact]
    public void StylesWhoseIdsCleanAlikeGetClassesOfTheirOwn()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        foreach ((string id, double size) in new[] { ("My Style", 10.0), ("My_Style", 20.0), ("標題", 30.0), ("正文", 40.0) })
        {
            ParagraphStyle style = document.Styles.AddParagraphStyle(id);
            style.RunFormat.Size = size;
            body.AddParagraph("text").Style = style;
        }

        string html = Html(document);

        string[] classes = [.. Regex.Matches(html, "<p class=\"([^\"]+)\"").Select(m => m.Groups[1].Value)];
        Assert.Equal(4, classes.Distinct().Count());
        foreach (string name in classes)
        {
            Assert.Equal(1, Count(html, "\\." + Regex.Escape(name) + " \\{"));
        }
    }

    private static Document Paged()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("Body");
        return document;
    }

    private static void Story(Section section, HeaderFooterKind kind, string text) => section.HeadersFooters.GetOrAdd(kind).AddParagraph(text);

    [Fact]
    public void FirstAndEvenPageHeadersAreWrittenAsPageRules()
    {
        Document document = Paged();
        Section section = document.Sections[0];
        section.PageSetup.DifferentFirstPage = true;
        document.Settings.EvenAndOddHeaders = true;
        Story(section, HeaderFooterKind.HeaderPrimary, "Primary");
        Story(section, HeaderFooterKind.HeaderFirst, "Letterhead");
        Story(section, HeaderFooterKind.HeaderEven, "Verso");
        Story(section, HeaderFooterKind.FooterPrimary, "Foot");

        string html = Html(document);

        Assert.Matches("@page :first \\{[^\n]*@top-center \\{ content: \"Letterhead\"", html);
        // The first page has no footer of its own, so it has none.
        Assert.Matches("@page :first \\{[^\n]*@bottom-center \\{ content: none", html);
        Assert.Matches("@page :left \\{[^\n]*@top-center \\{ content: \"Verso\"", html);
    }

    [Fact]
    public void LaterSectionsOwnPageSetupOrHeadersAreReported()
    {
        Document document = Paged();
        Section second = document.AddSection();
        second.PageSetup.PageWidth = 800;
        second.PageSetup.PageHeight = 600;
        second.Body.AddParagraph("Wide");

        Html(document, out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PageLayoutDropped);

        document = Paged();
        second = document.AddSection();
        second.Body.AddParagraph("More");
        Story(second, HeaderFooterKind.HeaderPrimary, "Chapter two");

        Html(document, out warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.PageLayoutDropped);
    }

    [Fact]
    public void SectionsAlikeAreNotReported()
    {
        Document document = Paged();
        document.AddSection().Body.AddParagraph("More");

        Html(document, out IReadOnlyList<ConversionWarning> warnings);

        Assert.DoesNotContain(warnings, w => w.Kind == ConversionWarningKind.PageLayoutDropped);
    }

    [Fact]
    public void HeaderTextAfterAFieldWithoutASeparatorIsKept()
    {
        Document document = Paged();
        Paragraph footer = document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Page ");
        foreach (string code in new[] { " PAGE ", " NUMPAGES " })
        {
            footer.Inlines.Add(new FieldStart(document));
            footer.Inlines.Add(new Run(document, code));
            footer.Inlines.Add(new FieldEnd(document));
            footer.AddRun(" end" + code.Trim().Length);
        }

        string html = Html(document);

        Assert.Contains("content: \"Page \" counter(page) \" end4\" counter(pages) \" end8\";", html, StringComparison.Ordinal);
    }

    private static Table Grid(Document document, int rows, int columns)
    {
        Table table = document.AddSection().Body.AddTable(rows, columns);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                table.Rows[r].Cells[c].Paragraphs.First().AddRun($"r{r}c{c}");
            }
        }

        return table;
    }

    [Fact]
    public void DeletedRowsAreLeftOutOfTheFinalViewAndMarkedInTheMarkupView()
    {
        Document document = new();
        Table table = Grid(document, 3, 2);
        table.Rows[0].Cells[0].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;
        table.Rows[0].Revision = new Revision(RevisionKind.Deletion, "Bob");

        string html = Html(document, out IReadOnlyList<ConversionWarning> warnings);

        Assert.DoesNotContain("r0c1", html, StringComparison.Ordinal);
        Assert.Equal(2, Count(html, "<tr"));
        // The row that continued a merge from the deleted row keeps its cell.
        Assert.Contains("r1c0", html, StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.ChangesAccepted);

        string marked = HtmlFormat.ToHtml(document, out _, new HtmlSaveOptions { RevisionView = RevisionView.Markup });

        Assert.Contains("<tr class=\"egap-row-deleted egap-author-1\" data-author=\"Bob\">", marked, StringComparison.Ordinal);
        Assert.Contains("tr.egap-row-deleted > * { text-decoration: line-through; }", marked, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowStartingAfterSkippedColumnsIsIndented()
    {
        Document document = new();
        Table table = Grid(document, 3, 2);
        table.Rows[1].Cells.RemoveAt(0);
        table.Rows[1].Format.GridBefore = 1;
        table.Rows[0].Cells[1].Format.VerticalMerge = VerticalMerge.Restart;
        table.Rows[1].Cells[0].Format.VerticalMerge = VerticalMerge.Continue;

        string html = Html(document);

        Assert.Matches("<tr><td style=\"border: none; padding: 0;?\"></td></tr>", html);
        Assert.Contains("rowspan=\"2\"", html, StringComparison.Ordinal);
    }

    private static (string Top, string Right, string Bottom, string Left)[] CellBorders(string html)
    {
        return [.. Regex.Matches(html, "<td[^>]*>").Select(m => (Has(m.Value, "top"), Has(m.Value, "right"), Has(m.Value, "bottom"), Has(m.Value, "left")))];

        static string Has(string cell, string side) => cell.Contains("border-" + side + ":", StringComparison.Ordinal) ? "x" : "";
    }

    [Fact]
    public void OuterBordersAreOnlyAtTheTablesEdge()
    {
        Document document = new();
        Table table = Grid(document, 2, 2);
        Border border = new(BorderStyle.Single, 1, DocumentColor.FromHex("000000"));
        table.Format.BorderTop = table.Format.BorderRight = table.Format.BorderBottom = table.Format.BorderLeft = border;

        Assert.Equal([("x", "", "", "x"), ("x", "x", "", ""), ("", "", "x", "x"), ("", "x", "x", "")], CellBorders(Html(document)));

        table.Format.BorderTop = table.Format.BorderRight = table.Format.BorderBottom = table.Format.BorderLeft = null;
        table.Format.BorderInsideHorizontal = table.Format.BorderInsideVertical = border;

        Assert.Equal([("", "x", "x", ""), ("", "", "x", "x"), ("x", "x", "", ""), ("x", "", "", "x")], CellBorders(Html(document)));
    }

    [Fact]
    public void TheTablesShadingFillsCellsWithoutTheirOwn()
    {
        Document document = new();
        Table table = Grid(document, 1, 2);
        table.Format.Shading = Shading.Solid(DocumentColor.FromHex("000080"));
        table.Rows[0].Cells[1].Format.Shading = Shading.Solid(DocumentColor.FromHex("FF0000"));

        string[] cells = [.. Regex.Matches(Html(document), "<td[^>]*>").Select(m => m.Value)];

        Assert.Contains("background-color: #000080", cells[0], StringComparison.Ordinal);
        Assert.Contains("background-color: #ff0000", cells[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ARightToLeftTableKeepsItsDirection()
    {
        Document document = new();
        Table table = Grid(document, 1, 2);
        table.Format.Bidi = true;
        table.Rows[0].Cells[1].Paragraphs.First().Format.Bidi = true;

        string html = Html(document);

        Assert.Contains("<table dir=\"rtl\"", html, StringComparison.Ordinal);
        Assert.Matches("<p[^>]* dir=\"ltr\"[^>]*>r0c0", html);
        Assert.Matches("<p[^>]* dir=\"rtl\"[^>]*>r0c1", html);
    }

    private static Picture Halves(Document document)
    {
        using Egami.Raster<Rgba8> raster = Egami.Raster.Create(20, 10, new Rgba8(255, 0, 0, 255));
        for (int y = 0; y < 10; y++)
        {
            for (int x = 10; x < 20; x++)
            {
                raster.SetPixel(x, y, new Rgba8(0, 0, 255, 255));
            }
        }

        using MemoryStream png = new();
        raster.Save(png, Egami.Formats.Png.PngFormat.Info);
        Picture picture = document.AddSection().Body.AddParagraph().AddPicture(new ImageData(png.ToArray(), "image/png"), 100, 100);
        picture.Crop = (0.5, 0, 0, 0);
        return picture;
    }

    private static void AssertBlueHalf(ReadOnlySpan<byte> bytes)
    {
        using Egami.Raster<Rgba8> raster = Egami.Raster.Load<Rgba8>(bytes.ToArray());
        Assert.Equal((10, 10), (raster.Width, raster.Height));
        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.GetPixel(0, 0));
    }

    [Fact]
    public void ACroppedPictureIsWrittenCut()
    {
        Document document = new();
        Halves(document);

        string html = Html(document);

        AssertBlueHalf(Convert.FromBase64String(Regex.Match(html, "base64,([^\"]+)\"").Groups[1].Value));
        Assert.Contains("width: 100pt; height: 100pt", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ACroppedPictureIsCutInWebArchivesAndBooks()
    {
        Document document = new();
        Halves(document);

        using MemoryStream mhtml = new();
        HtmlFormat.SaveMhtml(document, mhtml);
        Document archive = HtmlFormat.LoadMhtml(mhtml.ToArray(), out _);
        AssertBlueHalf(archive.Sections[0].Descendants<Picture>().First().Image.Bytes.Span);

        using MemoryStream epub = new();
        EpubFormat.Save(document, epub);
        Document book = EpubFormat.Load(new MemoryStream(epub.ToArray()));
        AssertBlueHalf(book.Sections.SelectMany(s => s.Descendants<Picture>()).First().Image.Bytes.Span);
    }

    [Fact]
    public void ACroppedLinkedPictureIsReported()
    {
        Document document = new();
        Picture picture = document.AddSection().Body.AddParagraph().AddPicture(new ImageData(ReadOnlyMemory<byte>.Empty, "image/png"), 100, 50);
        picture.SourceUrl = "https://example.com/a.png";
        picture.Crop = (0.25, 0, 0, 0);

        Html(document, out IReadOnlyList<ConversionWarning> warnings);

        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.FormattingDropped);
    }

    [Fact]
    public void TablesInFootnotesAreWritten()
    {
        Document document = new();
        Footnote note = document.AddSection().Body.AddParagraph("Text").AddFootnote("Before.");
        note.Story.AddTable(1, 1).Rows[0].Cells[0].Paragraphs.First().AddRun("in the table");

        string html = Html(document);

        Assert.Matches("<li id=\"fn1\">[\\s\\S]*Before\\.[\\s\\S]*<table[\\s\\S]*in the table[\\s\\S]*</table>[\\s\\S]*↩", html);
    }
}
