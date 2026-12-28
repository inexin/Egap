using System.Diagnostics;
using System.Globalization;
using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Docx;
using Egap.Documents.Pdf;
using Egap.Documents.Tests.Pdf.Synthetic;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Model;

/// <summary>PDF to the flow model on pages unlike the usual: odd markers, annotations, turned scans, furniture, spans and sizes.</summary>
public sealed class PdfToDocumentCasesTests
{
    private static readonly SolidPaint Ink = new(new RgbaF32(0, 0, 0, 1));

    [Theory]
    [InlineData("\u0967.\u0968")]
    [InlineData("\u06F1.\u06F2")]
    [InlineData("1.20240101123")]
    [InlineData("1.2.3.4.5.6.7.8.9.10")]
    public void AMarkerThatIsNoListNumberStaysText(string marker)
    {
        Assert.Null(ListBuilder.Parse(marker, true));
    }

    [Theory]
    [InlineData("3.1 3.2", "3.1 3.2")]
    [InlineData("2.3.1 2.3.2 2.4", "2.3.1 2.3.2 2.4")]
    [InlineData("3.1 3.2 4. 4.1", "3.1 3.2 4. 4.1")]
    [InlineData("3.1 4.1 4.2", "3.1 4.1 4.2")]
    [InlineData("3. 3.1 3.2 4. 4.1", "3. 3.1 3.2 4. 4.1")]
    public void ClauseNumbersReadAsWritten(string markers, string labels)
    {
        Document document = new();
        Section section = document.AddSection();
        ListBuilder lists = new(document);
        foreach (string marker in markers.Split(' '))
        {
            Paragraph paragraph = section.Body.AddParagraph("Clause");
            lists.Add(paragraph, ListBuilder.Parse(marker, true)!.Value, 0, 0, 36);
        }

        Assert.Equal(labels.Split(' '), section.Body.Paragraphs.Select(p => p.ListLabel!.Text));
    }

    [Fact]
    public void AClauseNumberAfterBulletsStartsAListOfItsOwn()
    {
        Document document = new();
        Section section = document.AddSection();
        ListBuilder lists = new(document);
        foreach (string marker in (string[])["\u2022", "\u2022", "1.1"])
        {
            Paragraph paragraph = section.Body.AddParagraph("Clause");
            lists.Add(paragraph, ListBuilder.Parse(marker, true)!.Value, 0, 0, 36);
        }

        Assert.Equal("1.1", section.Body.Paragraphs.Last().ListLabel!.Text);
    }

    [Fact]
    public void NumbersThatStandInARunningHeaderAreNotPageNumbers()
    {
        using PdfDocument pdf = Pages(6, (canvas, page) =>
        {
            Draw(canvas, "Journal of Testing, Vol. 3, No. 4", 72, 30);
            BodyText(canvas, page);
            Draw(canvas, (56 + page).ToString(CultureInfo.InvariantCulture), 290, 800);
        });

        Section section = Assert.Single(Convert(pdf).Sections);

        Assert.Equal(57, section.PageSetup.PageNumberStart);
        Assert.Contains("Vol. 3, No. 4", section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ANewHeaderOnBlankPagesLeavesTheHeaderBeforeIt()
    {
        using PdfDocument pdf = Pages(10, (canvas, page) =>
        {
            Draw(canvas, page <= 6 ? "Chapter One" : "Notes", 72, 30);
            if (page <= 6)
            {
                BodyText(canvas, page);
            }
        });

        Document model = Convert(pdf);

        Assert.True(model.Sections.Count > 1);
        Assert.Contains("Chapter One", model.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText(), StringComparison.Ordinal);
        Assert.Contains("Notes", model.Sections[^1].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public void ASectionThatOpensOnABlankPageNumbersFromItsFirstPageOfText()
    {
        using PdfDocument pdf = Pages(10, (canvas, page) =>
        {
            Draw(canvas, "Annual report", 72, 30);
            Draw(canvas, page <= 4 ? new string('i', page) : (page - 4).ToString(CultureInfo.InvariantCulture), 290, 800);
            if (page != 5)
            {
                BodyText(canvas, page);
            }
        });

        Document model = Convert(pdf);

        Assert.Equal(2, model.Sections.Count);
        Assert.Equal(2, model.Sections[1].PageSetup.PageNumberStart);
    }

    [Fact]
    public void PagesWithoutAHeaderDoNotShowTheOneBefore()
    {
        using PdfDocument pdf = PdfDocument.Create();
        for (int page = 0; page < 4; page++)
        {
            // The last page is turned and has no header.
            PdfPage added = pdf.Pages.AddBlank(page < 3 ? new PdfRectangle(0, 0, 595, 842) : new PdfRectangle(0, 0, 842, 595));
            using PdfCanvas canvas = new(added);
            if (page < 3)
            {
                Draw(canvas, "Annual report", 72, 30);
            }

            BodyText(canvas, page);
        }

        Document model = Convert(pdf);

        Assert.True(model.Sections.Count > 1);
        HeaderFooter? header = model.Sections[^1].HeadersFooters[HeaderFooterKind.HeaderPrimary];
        Assert.NotNull(header);
        Assert.Equal(string.Empty, header.GetText().Trim());
    }

    [Fact]
    public void TextTypedOnThePageIsKept()
    {
        using PdfDocument pdf = Annotated([Line("Signed by the board.", 100)], 0,
            height => Annotation("FreeText", new PdfRectangle(72, height - 215, 260, height - 190), "Approved, J. Smith"));

        Document model = Convert(pdf);

        Assert.Contains(model.Descendants<Shape>(), s => s.TextBox!.GetText().Contains("Approved, J. Smith", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APageWithoutParagraphsKeepsItsCommentsAndValues(bool table)
    {
        Action<PdfCanvas> draw = table ? RuledTable : _ => { };
        using PdfDocument pdf = Annotated([draw], 0,
            height => Annotation("Text", new PdfRectangle(90, height - 110, 100, height - 100), "Check this row"),
            height => Field(new PdfRectangle(220, height - 140, 340, height - 125), "Ada Lovelace"));

        Document model = Convert(pdf);

        Assert.Equal("Check this row", Assert.Single(model.Descendants<Comment>()).Story.GetText().Trim());
        Assert.Contains("Ada Lovelace", string.Join(" ", model.Sections.Select(s => s.Body.GetText())), StringComparison.Ordinal);
        DocxFormat.Save(model, new MemoryStream());
    }

    [Fact]
    public void LineBreaksAndEmojiInCommentsAndValuesAreKept()
    {
        using PdfDocument pdf = Annotated([Line("Where to send it.", 100)], 0,
            height => Annotation("Text", new PdfRectangle(90, height - 110, 100, height - 100), "First point\rSecond \U0001F44D"),
            height => Field(new PdfRectangle(120, height - 240, 300, height - 200), "12 Main Street\r\nSpringfield"));

        Document model = Convert(pdf);

        List<Paragraph> comment = [.. Assert.Single(model.Descendants<Comment>()).Story.Blocks.OfType<Paragraph>()];
        Assert.Equal(["First point", "Second \U0001F44D"], comment.Select(p => p.GetText().Trim()));
        Paragraph value = Assert.Single(model.Descendants<Shape>()).TextBox!.Blocks.OfType<Paragraph>().Single();
        Assert.Single(value.Inlines.OfType<Break>());
        Assert.Equal(["12 Main Street", "Springfield"], value.Runs.Select(r => r.Text));
    }

    [Theory]
    [InlineData(PdfToDocumentMode.Flow)]
    [InlineData(PdfToDocumentMode.Exact)]
    public void ATurnedScanStandsAsThePageShowsIt(PdfToDocumentMode mode)
    {
        using PdfDocument pdf = Annotated([canvas =>
        {
            using Raster<Rgba8> scan = Raster.Create<Rgba8>(60, 80, new Rgba8(240, 240, 230, 255));
            canvas.DrawImage(scan, new RectF(0, 0, 595, 842));
        }], 90);

        Documents.Picture picture = Assert.Single(Convert(pdf, new PdfToDocumentOptions { Mode = mode }).Descendants<Documents.Picture>());

        using Raster<Rgb8> raster = Raster.Load<Rgb8>(picture.Image.Bytes.ToArray());
        Assert.True(raster.Width > raster.Height, $"{raster.Width} x {raster.Height}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHeaderThatDiffersLeavesTheFooterOnEveryPage(bool alternating)
    {
        using PdfDocument pdf = Pages(6, (canvas, page) =>
        {
            if (alternating)
            {
                Draw(canvas, page % 2 == 1 ? "Chapter title" : "Book title", 72, 30);
            }
            else if (page > 1)
            {
                Draw(canvas, "Book title", 72, 30);
            }

            BodyText(canvas, page);
            Draw(canvas, page.ToString(CultureInfo.InvariantCulture), 295, 810);
        });

        Section section = Convert(pdf).Sections[0];

        HeaderFooter other = section.HeadersFooters[alternating ? HeaderFooterKind.FooterEven : HeaderFooterKind.FooterFirst]!;
        Assert.Contains(other.Descendants<FieldStart>(), f => f.GetField()!.Kind == FieldKind.Page);
    }

    [Fact]
    public void OnlyNumbersThatCountBecomeFields()
    {
        using PdfDocument pdf = Pages(4, (canvas, page) =>
        {
            Draw(canvas, "Volume 1 of the series", 72, 30);
            BodyText(canvas, page);
            Draw(canvas, $"Page {page} of 4", 270, 810);
        });

        Section section = Convert(pdf).Sections[0];

        Assert.Empty(section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.Descendants<FieldStart>());
        Assert.Equal([FieldKind.Page, FieldKind.NumPages], section.HeadersFooters[HeaderFooterKind.FooterPrimary]!.Descendants<FieldStart>().Select(f => f.GetField()!.Kind));
    }

    [Fact]
    public void ASecondHeaderLineBesideAnotherBlockIsKept()
    {
        using PdfDocument pdf = Pages(4, (canvas, page) =>
        {
            Draw(canvas, "Acme Corporation, the makers of all things", 72, 30);
            Draw(canvas, "12 main street, springfield, the north", 72, 41);
            Draw(canvas, page.ToString(CultureInfo.InvariantCulture), 520, 30);
            BodyText(canvas, page);
        });

        Section section = Convert(pdf).Sections[0];

        Assert.Contains("springfield", section.HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1000, 1000)]
    [InlineData(1, 1000)]
    public void ATaggedTableWithHugeSpansIsReadFromTheLayout(int rowSpan, int columnSpan)
    {
        using PdfDocument pdf = PdfDocument.Open(SyntheticScenes.Tables(tagged: true).Save());
        PdfStructureElement row = Elements(pdf.Structure.Root!).First(e => e.Type.Name == "TR");
        row.Elements.Last().AddAttributes("Table", new PdfDictionary { ["RowSpan"] = new PdfInteger(rowSpan), ["ColSpan"] = new PdfInteger(columnSpan) });

        TagResult result = TagReader.Read(TagIndex.Read(pdf)!, pdf.Pages[0], PageReader.Read(pdf, 0));

        Assert.Null(result.Draft);
        Assert.Contains("span", result.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ARowSpanEndsWithTheTable()
    {
        using PdfDocument pdf = PdfDocument.Open(SyntheticScenes.Tables(tagged: true).Save());
        PdfStructureElement row = Elements(pdf.Structure.Root!).First(e => e.Type.Name == "TR");
        row.Elements.Last().AddAttributes("Table", new PdfDictionary { ["RowSpan"] = new PdfInteger(1000) });

        PageDraft draft = TagReader.Read(TagIndex.Read(pdf)!, pdf.Pages[0], PageReader.Read(pdf, 0)).Draft!;

        TableDraft table = draft.Tables.OrderBy(t => t.Order).First();
        Assert.True(table.Cells.Max(c => c.RowSpan) <= table.Rows && table.Rows < 100);
    }

    [Fact]
    public void ASentenceCarriesOnPastANoteAtTheFootOfThePage()
    {
        using PdfDocument pdf = Pages(2, (canvas, page) =>
        {
            if (page == 1)
            {
                for (int i = 0; i < 5; i++)
                {
                    Draw(canvas, "The committee met in the spring and agreed on the plan for the year ahead,", 72, 700 + (i * 12));
                }

                canvas.DrawText("1 See the annex.", new Vector2(72, 790), SyntheticDocument.FontOf("Liberation Serif", 7), Ink);
            }
            else
            {
                Draw(canvas, "which the members then signed without a single change to its wording.", 72, 80);
            }
        });

        Document model = Convert(pdf);

        Assert.DoesNotContain(model.Descendants<Paragraph>(), p => p.GetText().Contains("annex", StringComparison.Ordinal)
            && p.GetText().Contains("which the members", StringComparison.Ordinal));
        Assert.Contains(model.Descendants<Paragraph>(), p => p.GetText().Contains("year ahead, which the members", StringComparison.Ordinal));
    }

    [Fact]
    public void ANoteWhoseTextHoldsAMarkerIsFollowedByThatNote()
    {
        // Each note's text ends with the next one's raised marker.
        System.Text.StringBuilder content = new();
        for (int i = 0; i < 6; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 72 {700 - (i * 12)} Td (The committee met in the spring and agreed on the plan.) Tj ET\n");
        }

        content.Append("BT /F1 10 Tf 72 610 Td (Terms apply) Tj /F1 5 Tf 4 Ts (1) Tj ET\n");
        content.Append("BT /F1 8 Tf 0 Ts 72 200 Td (1 The first note, see also) Tj /F1 5 Tf 4 Ts (2) Tj ET\n");
        content.Append("BT /F1 8 Tf 0 Ts 72 160 Td (2 The second note, see also) Tj /F1 5 Tf 4 Ts (3) Tj ET\n");
        content.Append("BT /F1 8 Tf 0 Ts 72 120 Td (3 The third note.) Tj ET\n");
        using PdfDocument pdf = RawPdf.Page(content.ToString());

        Document model = Convert(pdf);
        List<Footnote> notes = [.. model.Descendants<Footnote>()];
        Assert.Equal(3, notes.Count);
        Assert.All(notes, n => Assert.Empty(n.Story.Descendants<Footnote>()));
        DocxFormat.Save(model, new MemoryStream());
    }

    [Fact]
    public void TextUnderAnEnormousMatrixConverts()
    {
        string scale = string.Concat(Enumerable.Repeat("1000000000 0 0 1000000000 0 0 cm\n", 18));
        using PdfDocument pdf = RawPdf.Page(scale + "BT /F1 1 Tf 0 0 Td (A) Tj ET");

        Document model = Convert(pdf);

        Assert.All(model.Descendants<Run>(), r => Assert.True(r.Format.Size is null or <= 1638));
    }

    [Fact]
    public void ACodeIndentIsBounded()
    {
        using PdfDocument pdf = RawPdf.Page("BT /F1 1 Tf 0 700 Td (x) Tj ET BT /F1 1 Tf 9000 698 Td (y) Tj ET", 10000);
        List<PageLine> lines = [.. PageReader.Read(pdf, 0).Lines.OrderBy(l => l.Box.Top)];
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        RunWriter writer = new(document, _ => null, (_, _) => false);

        writer.Write(paragraph, lines, RunWriter.Dominant(lines), breaks: true);

        Assert.InRange(paragraph.GetText().Count(c => c == ' '), 1, 200);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyBarsDoNotSlowEveryGlyph()
    {
        // 120,000 different thin bars along one line, and 40,000 characters.
        System.Text.StringBuilder content = new();
        for (int i = 0; i < 120000; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"{9 + (i % 997 * 0.01)} 697 {3 + (i / 997 * 0.01)} 1 re f\n");
        }

        for (int i = 0; i < 400; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 4 Tf 9 {700 - (i % 2 * 0.001)} Td ({new string('a', 100)}) Tj ET\n");
        }

        using PdfDocument pdf = RawPdf.Page(content.ToString());
        Stopwatch watch = Stopwatch.StartNew();

        Convert(pdf);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AShortPageDoesNotNarrowTheText(int pageCount)
    {
        using PdfDocument pdf = Pages(pageCount, (canvas, page) =>
        {
            if (page == 1 && pageCount == 2)
            {
                for (int i = 0; i < 50; i++)
                {
                    Draw(canvas, "The committee met in the spring and agreed on the plan for the year ahead, and then met again.", 72, 80 + (i * 13));
                }
            }
            else
            {
                Draw(canvas, "Kind regards,", 72, 80);
                Draw(canvas, "John Smith", 72, 100);
            }
        });

        PageSetup setup = Convert(pdf).Sections[0].PageSetup;

        Assert.InRange(setup.PageWidth!.Value - setup.MarginLeft!.Value - setup.MarginRight!.Value, 300, 600);
        Assert.InRange(setup.MarginBottom!.Value, 0, 108);
    }

    private static Document Convert(PdfDocument pdf, PdfToDocumentOptions? options = null)
    {
        return PdfToDocument.Convert(pdf, options, TestContext.Current.CancellationToken);
    }

    private static IEnumerable<PdfStructureElement> Elements(PdfStructureElement element)
    {
        return element.Elements.SelectMany(Elements).Prepend(element);
    }

    private static void Draw(PdfCanvas canvas, string text, float x, float y)
    {
        canvas.DrawText(text, new Vector2(x, y), SyntheticDocument.Body, Ink);
    }

    private static Action<PdfCanvas> Line(string text, float y)
    {
        return canvas => Draw(canvas, text, 72, y);
    }

    private static void BodyText(PdfCanvas canvas, int page)
    {
        for (int i = 0; i < 40; i++)
        {
            Draw(canvas, $"Line {i + 1} of the body of page {(char)('A' + page)}, which runs on across the width of the text.", 72, 90 + (i * 15));
        }
    }

    private static void RuledTable(PdfCanvas canvas)
    {
        Stroke rule = new(0.75f);
        for (int i = 0; i <= 3; i++)
        {
            canvas.DrawLine(new Vector2(72, 90 + (i * 30)), new Vector2(372, 90 + (i * 30)), rule, Ink);
        }

        for (int i = 0; i <= 2; i++)
        {
            canvas.DrawLine(new Vector2(72 + (i * 150), 90), new Vector2(72 + (i * 150), 180), rule, Ink);
        }

        for (int i = 0; i < 3; i++)
        {
            Draw(canvas, "Item", 80, 108 + (i * 30));
            if (i != 1)
            {
                Draw(canvas, "Value", 230, 108 + (i * 30));
            }
        }
    }

    private static PdfDocument Pages(int count, Action<PdfCanvas, int> draw)
    {
        return Annotated([.. Enumerable.Range(1, count).Select(n => (Action<PdfCanvas>)(c => draw(c, n)))], 0);
    }

    private static PdfDictionary Annotation(string subtype, PdfRectangle rect, string contents)
    {
        PdfDictionary annotation = new();
        annotation.Set("Type", (PdfName)"Annot");
        annotation.Set("Subtype", (PdfName)subtype);
        annotation.Set("Rect", rect.ToArray());
        annotation.Set("Contents", PdfString.FromText(contents));
        return annotation;
    }

    private static PdfDictionary Field(PdfRectangle rect, string value)
    {
        PdfDictionary field = Annotation("Widget", rect, "");
        field.Set("FT", (PdfName)"Tx");
        field.Set("Ff", new PdfInteger(4096));
        field.Set("T", PdfString.FromText("field"));
        field.Set("V", PdfString.FromText(value));
        return field;
    }

    /// <summary>A PDF of A4 pages turned by <paramref name="rotate"/>, with annotations on the first.</summary>
    private static PdfDocument Annotated(Action<PdfCanvas>[] pages, int rotate, params Func<double, PdfDictionary>[] annotations)
    {
        using PdfDocument created = PdfDocument.Create();
        foreach (Action<PdfCanvas> draw in pages)
        {
            PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 595, 842));
            using (PdfCanvas canvas = new(page))
            {
                draw(canvas);
            }

            if (rotate != 0)
            {
                page.Dictionary.Set("Rotate", new PdfInteger(rotate));
            }
        }

        if (annotations.Length > 0)
        {
            List<PdfReference> added = [.. annotations.Select(a => created.Objects.Add(a(842)))];
            created.Pages[0].Dictionary.Set("Annots", new PdfArray([.. added]));
            PdfDictionary form = new();
            form.Set("Fields", new PdfArray([.. added]));
            created.Catalog.Set("AcroForm", form);
        }

        MemoryStream saved = new();
        created.Save(saved);
        saved.Position = 0;
        return PdfDocument.Open(saved);
    }
}
