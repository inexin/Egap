using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>Tracked changes in balloons in the PDF's margin pane, beside the comments, as Word prints markup.</summary>
public sealed class MarginPaneTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly DateTimeOffset When = new(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);

    /// <summary>An A4 page: a deletion by Ann, a bold run by Ann, a centred paragraph by Ben, and a plain second page.</summary>
    private static Document Changed(bool secondPage = true)
    {
        Document document = new();
        document.Properties.Title = "Markup";
        document.Styles.DefaultRunFormat.Language = "en-US";
        Section section = document.AddSection();
        section.PageSetup.PageWidth = 595.3;
        section.PageSetup.PageHeight = 841.9;
        section.PageSetup.MarginRight = 72;
        Paragraph first = section.Body.AddParagraph("Several members asked for a ");
        first.AddRun("much ").Revision = new Revision(RevisionKind.Deletion, "Ann", When);
        Run clearer = first.AddRun("clearer");
        clearer.Format.Bold = true;
        clearer.FormatRevision = new FormatRevision("Ann", When, new RunFormat());
        first.AddRun(" breakdown.");
        Paragraph centred = section.Body.AddParagraph("Centred.");
        centred.Format.Alignment = ParagraphAlignment.Center;
        centred.FormatRevision = new FormatRevision("Ben", When, new ParagraphFormat());
        if (secondPage)
        {
            Paragraph plain = section.Body.AddParagraph("A page without changes.");
            plain.Format.PageBreakBefore = true;
        }

        return document;
    }

    private static PdfDocument Export(Document document, PdfExportOptions options)
    {
        using MemoryStream stream = new();
        document.SaveAsPdf(stream, options with { Layout = Isolated });
        return PdfDocument.Open(stream.ToArray());
    }

    private static PdfExportOptions Balloons(RevisionBalloons balloons = RevisionBalloons.Revisions, PdfCommentMode comments = PdfCommentMode.None)
    {
        return new PdfExportOptions { RevisionView = RevisionView.Markup, RevisionBalloons = balloons, Comments = comments };
    }

    private static string Words(PdfPage page)
    {
        return string.Join(' ', page.ExtractText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void DeletionsAndFormattingChangesGetBalloonsInWordsWords()
    {
        using PdfDocument pdf = Export(Changed(), Balloons());

        string text = Words(pdf.Pages[0]);
        Assert.Contains("Deleted: much", text, StringComparison.Ordinal);
        Assert.Contains("Formatted: Font: Bold", text, StringComparison.Ordinal);
        Assert.Contains("Formatted: Centered", text, StringComparison.Ordinal);
        Assert.DoesNotContain("much clearer", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyPagesWithBalloonsShrinkByWordsRule()
    {
        using PdfDocument pdf = Export(Changed(), Balloons());

        // Word's scale for A4 with a 72 pt right margin: 595.3 / (595.3 − 72 + 266.45) = 0.7537, from the left edge.
        double scale = 595.3 / (595.3 - 72 + MarginPane.PaneWidth);
        PdfTextLine changed = pdf.Pages[0].GetText().Lines.First(l => l.Text.Contains("Several", StringComparison.Ordinal));
        Assert.Equal(72 * scale, changed.Box.Left, 1);
        PdfTextLine plain = pdf.Pages[1].GetText().Lines.First(l => l.Text.Contains("without", StringComparison.Ordinal));
        Assert.Equal(72, plain.Box.Left, 1);
    }

    [Fact]
    public void FormattingBalloonsLeaveDeletionsInTheText()
    {
        using PdfDocument pdf = Export(Changed(false), Balloons(RevisionBalloons.Formatting));

        string text = Words(pdf.Pages[0]);
        Assert.Contains("much clearer", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Deleted:", text, StringComparison.Ordinal);
        Assert.Contains("Formatted: Font: Bold", text, StringComparison.Ordinal);
    }

    [Fact]
    public void InlineBalloonsWithoutCommentsPrintNoPane()
    {
        using PdfDocument pdf = Export(Changed(false), Balloons(RevisionBalloons.Inline));

        Assert.DoesNotContain("Formatted", Words(pdf.Pages[0]), StringComparison.Ordinal);
        PdfTextLine line = pdf.Pages[0].GetText().Lines.First(l => l.Text.Contains("Several", StringComparison.Ordinal));
        Assert.Equal(72, line.Box.Left, 1);
    }

    [Fact]
    public void CommentsAndChangesShareOneStackInAnchorOrder()
    {
        Document document = Changed(false);
        Paragraph first = (Paragraph)document.Sections[0].Body.Blocks[0];
        Comment comment = new(document, "Ben", When) { Initials = "BB" };
        comment.AddParagraph("Which draft?");
        first.Inlines.Insert(0, new CommentRangeStart(document, comment));
        first.Inlines.Insert(2, new CommentRangeEnd(document, comment));
        first.Inlines.Insert(3, comment);
        comment.AddReply("Ann", "The April one.", When);

        using PdfDocument pdf = Export(document, Balloons(comments: PdfCommentMode.Margin));

        string text = Words(pdf.Pages[0]);
        int commented = text.IndexOf("Commented [BB1]: Which draft?", StringComparison.Ordinal);
        int reply = text.IndexOf("Commented [2R1]: The April one.", StringComparison.Ordinal);
        int deleted = text.IndexOf("Deleted: much", StringComparison.Ordinal);
        int centred = text.IndexOf("Formatted: Centered", StringComparison.Ordinal);
        Assert.True(commented >= 0 && reply > commented && deleted > reply && centred > deleted, text);
    }

    [Fact]
    public void MovesAreNumberedAndSaySourceAndDestination()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("First. ").AddRun("Moved words.").Revision = new Revision(RevisionKind.MoveTo, "Ann", When) { MoveName = "move1" };
        body.AddParagraph("Second. ").AddRun("Moved words.").Revision = new Revision(RevisionKind.MoveFrom, "Ann", When) { MoveName = "move1" };

        using PdfDocument pdf = Export(document, Balloons());

        string text = Words(pdf.Pages[0]);
        Assert.Contains("Moved (insertion) [1]", text, StringComparison.Ordinal);
        Assert.Contains("Moved up [1]: Moved words.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeletedRowLeavesTheTableAndShowsItsFirstCell()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Table table = body.AddTable(3, 2);
        string[,] cells = { { "Item", "Cost" }, { "Premises", "18,000" }, { "Catering", "650" } };
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 2; c++)
            {
                Run run = ((Paragraph)table.Rows[r].Cells[c].Blocks[0]).AddRun(cells[r, c]);
                if (r == 1)
                {
                    run.Revision = new Revision(RevisionKind.Deletion, "Ann", When);
                }
            }
        }

        table.Rows[1].Revision = new Revision(RevisionKind.Deletion, "Ann", When);

        using PdfDocument pdf = Export(document, Balloons());

        string text = Words(pdf.Pages[0]);
        Assert.Contains("Deleted: Premises", text, StringComparison.Ordinal);
        Assert.DoesNotContain("18,000", text, StringComparison.Ordinal);
        Assert.Contains("Catering", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeletedParagraphTakesNoRoom()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Before.");
        Paragraph gone = body.AddParagraph();
        gone.AddRun("All of this goes.").Revision = new Revision(RevisionKind.Deletion, "Ann", When);
        gone.MarkRevision = new Revision(RevisionKind.Deletion, "Ann", When);
        Paragraph after = body.AddParagraph("After.");

        DocumentLayout plain = new Document().Also(d => { d.AddSection().Body.AddParagraph("Before."); d.Sections[0].Body.AddParagraph("After."); }).Layout(Isolated);
        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = Isolated.Fonts, RevisionView = RevisionView.Markup, RevisionBalloons = RevisionBalloons.Revisions });

        double expected = plain.Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<LineBox>().Last().Bounds.Y;
        LineBox line = layout.FindBoxes(after).Select(b => b.Box).OfType<LineBox>().Single();
        Assert.Equal(expected, line.Bounds.Y, 1);
        PageRevisionAnchor anchor = Assert.Single(layout.Pages[0].RevisionAnchors);
        Assert.Equal("All of this goes.¶", anchor.Anchor.Text);
    }

    [Fact]
    public void ChangesThatDoNotFitGoToAListOfCommentsAndChanges()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 40; i++)
        {
            Paragraph paragraph = body.AddParagraph("Line " + i + " ");
            paragraph.AddRun("a deleted phrase long enough to wrap over several lines in the balloon beside the page, number " + i + ".").Revision = new Revision(RevisionKind.Deletion, "Ann", When);
            Comment comment = new(document, "Ben", When);
            comment.AddParagraph("Comment " + i + ", long enough to take a few lines in its balloon in the pane beside the page.");
            paragraph.Inlines.Add(comment);
        }

        using PdfDocument pdf = Export(document, Balloons(comments: PdfCommentMode.Margin));

        string last = Words(pdf.Pages[^1]);
        Assert.Contains("Comments and Changes", last, StringComparison.Ordinal);
        string all = string.Join(' ', Enumerable.Range(0, pdf.Pages.Count).Select(p => Words(pdf.Pages[p])));
        Assert.All(Enumerable.Range(0, 40), i => Assert.Contains("number " + i + ".", all, StringComparison.Ordinal));
    }

    [Fact]
    public void ACrowdedPageKeepsTheFirstBalloonBesideEachLineAsWordDoes()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 12; i++)
        {
            Paragraph paragraph = body.AddParagraph("Line " + i + " ");
            for (int w = 0; w < 6; w++)
            {
                paragraph.AddRun("gone" + i + "x" + w + " ").Revision = new Revision(RevisionKind.Deletion, "Ann", When);
                paragraph.AddRun("kept ");
            }
        }

        using PdfDocument pdf = Export(document, Balloons());

        string first = Words(pdf.Pages[0]);
        Assert.All(Enumerable.Range(0, 12), i => Assert.Contains("Deleted: gone" + i + "x0", first, StringComparison.Ordinal));
        Assert.DoesNotContain("x1", first, StringComparison.Ordinal);
        string list = string.Join(' ', Enumerable.Range(1, pdf.Pages.Count - 1).Select(p => Words(pdf.Pages[p])));
        Assert.StartsWith("Changes", list, StringComparison.Ordinal);
        Assert.Contains("Deleted: gone0x1", list, StringComparison.Ordinal);
        Assert.True(list.IndexOf("gone0x5", StringComparison.Ordinal) < list.IndexOf("gone1x1", StringComparison.Ordinal), "listed in the order of the page");
    }

    [Fact]
    public void ChangeBalloonsAreArtifactsAndCommentBalloonsNotesInPdfUa()
    {
        Document document = Changed(false);
        Comment comment = new(document, "Ben", When);
        comment.AddParagraph("A note.");
        ((Paragraph)document.Sections[0].Body.Blocks[0]).Inlines.Add(comment);

        using PdfDocument pdf = Export(document, Balloons(comments: PdfCommentMode.Margin) with { UniversalAccessibility = true });

        PdfStructureElement[] notes = [.. pdf.Structure.Root!.DescendantsAndSelf().Where(e => e.Type == PdfStructureType.Note)];
        Assert.Single(notes);
        PdfAReport ua = PdfAConverter.CheckUniversalAccessibility(pdf);
        Assert.True(ua.Succeeded, string.Join("\n", ua.Unmet.Select(i => i.Clause + " " + i.Description)));
    }

    [Fact]
    public void FormFieldsAndBalloonsDoNotMix()
    {
        Assert.Throws<ArgumentException>(() => Export(Changed(false), Balloons() with { FormFields = true }));
    }

    [Fact]
    public void BalloonsStackAtTheirLinesWithWordsGap()
    {
        double[] tops = MarginPane.Stack([(15, 100), (15, 100), (15, 300)], 0, 842, 1.2);
        Assert.Equal([100, 116.2, 300], tops);
    }
}

file static class DocumentExtensions
{
    public static Document Also(this Document document, Action<Document> action)
    {
        action(document);
        return document;
    }
}
