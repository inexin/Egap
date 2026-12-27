using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Documents.Reports;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>PDF files appended to documents as pages with their form fields and links, and letterheads behind the text.</summary>
public sealed class PdfAppendTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    /// <summary>
    /// A form of two pages: page 1 is 400 × 300 with a text field "name" at (50, 100) and links to page 2 and to a web
    /// address; page 2 is 300 × 500 with a text field "city".
    /// </summary>
    private static byte[] Form()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage first = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 400, 300));
        PdfPage second = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 300, 500));
        pdf.Form.AddTextField("name", 0, new PdfRectangle(50, 100, 250, 130));
        pdf.Form.AddTextField("city", 1, new PdfRectangle(50, 400, 250, 430));
        first.Annotations.Add(new PdfLinkAnnotation(new PdfRectangle(50, 200, 150, 220), PdfDestination.ToPage(second)));
        first.Annotations.Add(new PdfLinkAnnotation(new PdfRectangle(200, 200, 300, 220), new PdfUriAction("https://example.com/")));
        using MemoryStream stream = new();
        pdf.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A page of <paramref name="width"/> × <paramref name="height"/> that says <paramref name="word"/> near its top left.</summary>
    private static byte[] Paper(string word, double width = 612, double height = 792)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference font = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") });
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, width, height));
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        string content = FormattableString.Invariant($"BT /F1 20 Tf 20 {height - 40} Td ({word}) Tj ET");
        page.SetContent(PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(content)));
        using MemoryStream stream = new();
        pdf.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Save(Document document, PdfExportOptions? options = null)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, (options ?? new PdfExportOptions()) with { Layout = options?.Layout ?? Isolated });
        return stream.ToArray();
    }

    private static Document Letter(string text = "Dear reader,")
    {
        Document document = new();
        document.AddSection().Body.AddParagraph(text);
        return document;
    }

    private static List<PdfStream> Forms(PdfPage page) =>
        [.. (page.Resources as PdfDictionary)?.Get<PdfDictionary>("XObject")?.Entries.Select(e => e.Value.Resolve()).OfType<PdfStream>()
            .Where(s => s.Dictionary.GetName("Subtype")?.Value == "Form") ?? []];

    [Fact]
    public void EachPageGetsASectionOfItsSize()
    {
        Document document = Letter();
        DocumentBuilder builder = new(document);

        IReadOnlyList<Section> sections = builder.AppendPdf(Form());

        Assert.Equal(2, sections.Count);
        Assert.Equal((400.0, 300.0, PageOrientation.Landscape), (sections[0].PageSetup.PageWidth!.Value, sections[0].PageSetup.PageHeight!.Value, sections[0].PageSetup.Orientation!.Value));
        Assert.Equal((300.0, 500.0, PageOrientation.Portrait), (sections[1].PageSetup.PageWidth!.Value, sections[1].PageSetup.PageHeight!.Value, sections[1].PageSetup.Orientation!.Value));
        Assert.All(sections, s => Assert.Equal(0, s.PageSetup.MarginTop));
        Assert.Equal(3, document.Sections.Count);

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Equal(3, pdf.Pages.Count);
        Assert.Equal(new PdfRectangle(0, 0, 400, 300), pdf.Pages[1].MediaBox);
        Assert.Equal(new PdfRectangle(0, 0, 300, 500), pdf.Pages[2].MediaBox);
        Assert.Single(Forms(pdf.Pages[1]));
    }

    [Fact]
    public void AnEmptyDocumentStartsWithTheAppendedPages()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph();

        new DocumentBuilder(document).AppendPdf(Form(), new PdfAppendOptions { Pages = PdfPageRange.Parse("2") });

        Section only = Assert.Single(document.Sections);
        Assert.Equal(300, only.PageSetup.PageWidth);
        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void FieldsStayFillable()
    {
        Document document = Letter();
        new DocumentBuilder(document).AppendPdf(Form());

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Equal(["name", "city"], pdf.Form.Select(f => f.FullName));
        PdfWidgetAnnotation name = pdf.Form[0].Widgets[0];
        Assert.Equal(pdf.Pages[1], name.Page);
        Assert.Equal(50, name.Rectangle.Left, 3);
        Assert.Equal(100, name.Rectangle.Bottom, 3);
        Assert.Equal(pdf.Pages[2], pdf.Form[1].Widgets[0].Page);

        // The appended page's form leaves the fields out, so they are not drawn twice.
        Assert.All(Forms(pdf.Pages[1]), f => Assert.Null(f.Dictionary.Get<PdfDictionary>("Resources")?.Get<PdfDictionary>("XObject")?.Get("EgAp0")));

        ((PdfTextField)pdf.Form[0]).Value = "Ada";
        using MemoryStream filled = new();
        pdf.Save(filled);
        using PdfDocument reopened = PdfDocument.Open(filled.ToArray());
        Assert.Equal("Ada", ((PdfTextField)reopened.Form.Single(f => f.FullName == "name")).Value);
    }

    [Fact]
    public void ATakenFieldNameIsRenamedWithAWarning()
    {
        List<LayoutWarning> warnings = [];
        Document document = Letter();
        DocumentBuilder builder = new(document);
        byte[] form = Form();
        builder.AppendPdf(form, new PdfAppendOptions { Pages = PdfPageRange.Parse("1") });
        builder.AppendPdf(Form(), new PdfAppendOptions { Pages = PdfPageRange.Parse("1") });

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions { Layout = new LayoutOptions { Fonts = Isolated.Fonts, OnWarning = warnings.Add } }));

        Assert.Equal(["name", "name_2"], pdf.Form.Select(f => f.FullName));
        LayoutWarning warning = Assert.Single(warnings, w => w.Kind == LayoutWarningKind.PdfPictureFieldsRenamed);
        Assert.Contains("name_2", warning.Message, StringComparison.Ordinal);
        Assert.IsType<Picture>(warning.Node);
    }

    [Fact]
    public void LinksLeadToTheAppendedPages()
    {
        Document document = Letter();
        new DocumentBuilder(document).AppendPdf(Form());

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        PdfLinkAnnotation[] links = [.. pdf.Pages[1].Annotations.OfType<PdfLinkAnnotation>()];
        Assert.Equal(2, links.Length);
        Assert.Equal(pdf.Pages[2].Reference, links[0].Destination!.PageReference);
        Assert.Equal(new PdfRectangle(50, 200, 150, 220), links[0].Rectangle);
        Assert.Equal("https://example.com/", Assert.IsType<PdfUriAction>(links[1].Action).Uri);
    }

    [Fact]
    public void ALinkToAPageLeftOutIsDropped()
    {
        Document document = Letter();
        new DocumentBuilder(document).AppendPdf(Form(), new PdfAppendOptions { Pages = PdfPageRange.Parse("1") });

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        PdfLinkAnnotation link = Assert.Single(pdf.Pages[1].Annotations.OfType<PdfLinkAnnotation>());
        Assert.IsType<PdfUriAction>(link.Action);
    }

    [Fact]
    public void FlatteningDrawsTheFieldsAndKeepsNoForm()
    {
        Document document = Letter();
        new DocumentBuilder(document).AppendPdf(Form(), new PdfAppendOptions { KeepFormFields = false, KeepLinks = false });

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Empty(pdf.Form);
        Assert.All(pdf.Pages, p => Assert.Empty(p.Annotations));
    }

    [Fact]
    public void APagePlacedTwiceHasItsFieldsOnce()
    {
        Document document = Letter();
        DocumentBuilder builder = new(document);
        byte[] form = Form();
        builder.AppendPdf(form, new PdfAppendOptions { Pages = PdfPageRange.Parse("1") });
        builder.AppendPdf(form, new PdfAppendOptions { Pages = PdfPageRange.Parse("1") });

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        PdfField name = Assert.Single(pdf.Form);
        Assert.Equal(pdf.Pages[1], Assert.Single(name.Widgets).Page);
        Assert.Equal(2, Forms(pdf.Pages[2]).Count + Forms(pdf.Pages[1]).Count);
    }

    [Fact]
    public void TaggedOutputTagsTheFieldsAndLinks()
    {
        Document document = Letter();
        document.Properties.Title = "Application";
        new DocumentBuilder(document).AppendPdf(Form(), new PdfAppendOptions { Description = "Application form, page {0}" });

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions { UniversalAccessibility = true, Language = "en" }));

        PdfStructureElement[] all = [.. pdf.Structure.Root!.DescendantsAndSelf()];
        Assert.Equal(2, all.Count(e => e.Type == PdfStructureType.Form));
        Assert.Contains(all, e => e.Type == PdfStructureType.Link);
        Assert.Contains(all, e => e.AlternateText == "Application form, page 2");
        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void PdfAKeepsTheFieldsFillable()
    {
        Document document = Letter();
        new DocumentBuilder(document).AppendPdf(Form());

        using PdfDocument pdf = PdfDocument.Open(Save(document, new PdfExportOptions { Conformance = PdfAConformance.PdfA2b }));

        Assert.Equal(["name", "city"], pdf.Form.Select(f => f.FullName));
        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA2b);
        Assert.True(report.Succeeded, string.Join(", ", report.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void ALetterheadGoesBehindTheTextOfEveryPage()
    {
        Document document = Letter();
        Section section = document.Sections[0];
        section.Body.AddParagraph().AddBreak(BreakKind.Page);
        section.Body.AddParagraph("Second page");

        section.SetLetterhead(PdfLetterhead.From(Paper("ACME")));

        Assert.NotEqual(true, section.PageSetup.DifferentFirstPage);
        Picture picture = Assert.Single(section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.Descendants<Picture>());
        Assert.Equal((612.0, 792.0), (picture.Width, picture.Height));
        Assert.Equal(WrapMode.BehindText, picture.Floating!.Wrap);

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Equal(2, pdf.Pages.Count);
        foreach (PdfPage page in pdf.Pages)
        {
            Assert.Single(Forms(page));
            PdfTextWord acme = page.GetText().Lines.SelectMany(l => l.Words).Single(w => w.Text.StartsWith("ACME", StringComparison.Ordinal));
            Assert.Equal(20, acme.Box.Left, 1);
        }

        // Behind: the form is drawn before the body's text.
        List<string> operators = [.. pdf.Pages[0].GetContent().Select(o => o.Operator)];
        int form = operators.IndexOf("Do"), text = operators.FindIndex(o => o is "Tj" or "TJ");
        Assert.InRange(form, 0, text);
    }

    [Fact]
    public void ALetterheadCanDifferOnTheFirstPage()
    {
        Document document = Letter();
        Section section = document.Sections[0];
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Page footer");
        section.Body.AddParagraph().AddBreak(BreakKind.Page);
        section.Body.AddParagraph("Second page");

        section.SetLetterhead(new PdfLetterhead(ImageData.FromPdf(Paper("FIRST")), ImageData.FromPdf(Paper("OTHERS"))));

        Assert.True(section.PageSetup.DifferentFirstPage);
        Assert.NotNull(section.HeadersFooters[HeaderFooterKind.FooterFirst]);
        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Contains("FIRST", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Page footer", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("OTHERS", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);
        Assert.DoesNotContain("FIRST", pdf.Pages[1].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ALetterheadDoesNotMoveTheText()
    {
        static double TopOfText(Document document)
        {
            using PdfDocument pdf = PdfDocument.Open(Save(document));
            return pdf.Pages[0].GetText().Lines.SelectMany(l => l.Words).Single(w => w.Text.StartsWith("Dear", StringComparison.Ordinal)).Box.Top;
        }

        double before = TopOfText(Letter());
        Document document = Letter();
        document.Sections[0].SetLetterhead(PdfLetterhead.From(Paper("ACME")));

        Assert.Equal(before, TopOfText(document), 1);
    }

    [Fact]
    public void ALaterSectionKeepsTheHeaderItShowsAndOneLetterhead()
    {
        Document document = Letter();
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Running head");
        document.AddSection().Body.AddParagraph("Annex");
        PdfLetterhead letterhead = PdfLetterhead.From(Paper("ACME"));

        document.Sections[0].SetLetterhead(letterhead);
        document.Sections[1].SetLetterhead(letterhead);
        document.Sections[1].SetLetterhead(letterhead);

        HeaderFooter own = document.Sections[1].HeadersFooters[HeaderFooterKind.HeaderPrimary]!;
        Assert.Single(own.Descendants<Picture>());
        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.All(pdf.Pages, page =>
        {
            Assert.Contains("Running head", page.ExtractText(), StringComparison.Ordinal);
            Assert.Single(Forms(page));
        });
    }

    [Fact]
    public void ALaterSectionWithABlankFirstPageKeepsItBlank()
    {
        Document document = Letter();
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Running head");
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.FooterPrimary).AddParagraph("Running foot");
        Section later = document.AddSection();
        later.PageSetup.DifferentFirstPage = true;
        later.Body.AddParagraph("Annex");

        document.Sections[0].SetLetterhead(new PdfLetterhead(ImageData.FromPdf(Paper("FIRST")), ImageData.FromPdf(Paper("OTHERS"))));

        using PdfDocument pdf = PdfDocument.Open(Save(document));
        string annex = pdf.Pages[^1].ExtractText();
        Assert.Contains("Annex", annex, StringComparison.Ordinal);
        Assert.DoesNotContain("Running", annex, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DocumentFormatKind.Docx)]
    [InlineData(DocumentFormatKind.Odt)]
    public void ALetterheadSurvivesAsAHeaderPdfPicture(DocumentFormatKind format)
    {
        Document document = Letter();
        document.Sections[0].SetLetterhead(PdfLetterhead.From(Paper("ACME")));

        using MemoryStream saved = new();
        if (format == DocumentFormatKind.Docx)
        {
            document.SaveAsDocx(saved);
        }
        else
        {
            OdtFormat.Save(document, saved);
        }

        saved.Position = 0;
        Document read = Document.Load(saved);
        Picture picture = Assert.Single(read.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.Descendants<Picture>());
        Assert.Equal(612, picture.Width, 1);
        Assert.Equal(792, picture.Height, 1);
        Assert.Equal(WrapMode.BehindText, picture.Floating!.Wrap);

        // The page stays a PDF, so a PDF export of the file read back still draws it as vectors with its text.
        Assert.True(picture.IsPdfPage);
        using PdfDocument pdf = PdfDocument.Open(Save(read));
        Assert.Contains("ACME", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Single(Forms(pdf.Pages[0]));
    }

    [Fact]
    public void ReportsTakeALetterhead()
    {
        byte[] paper = Paper("ACME", 595.28, 841.89);
        Document document = Report.Create(r => r.Page(p =>
        {
            p.Letterhead(PdfLetterhead.From(paper));
            p.Size(PdfPageSize.A4);
            p.Content().Text("Body");
        }), Isolated);

        Picture picture = Assert.Single(document.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.Descendants<Picture>());
        Assert.Equal(PdfPageSize.A4.Width, picture.Width, 2);
        using PdfDocument pdf = PdfDocument.Open(Save(document));
        Assert.Contains("ACME", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void HelpersCheckTheirPages()
    {
        byte[] paper = Paper("ACME");
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfLetterhead.From(paper, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfLetterhead.From(paper, 1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DocumentBuilder(Letter()).AppendPdf(paper, new PdfAppendOptions { Pages = PdfPageRange.Parse("3") }));
    }
}
