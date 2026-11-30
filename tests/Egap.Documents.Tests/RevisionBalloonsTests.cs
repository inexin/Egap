using Egami.Fonts.Layout;
using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>
/// Tracked changes in balloons, part 1: deleted text out of the line with an anchor where it was, the simple view, the
/// document's revision view, and Word's marks (as its PDF export with markup draws them).
/// </summary>
public class RevisionBalloonsTests
{
    private static readonly FontSettings Fonts = new() { UseSystemFonts = false };
    private static readonly Rgba8 Red = new(0xD1, 0x34, 0x38, 255);
    private static readonly Rgba8 Blue = new(0x00, 0x78, 0xD4, 255);
    private static readonly Rgba8 Green = new(0x2C, 0x62, 0x34, 255);

    private static LayoutOptions View(RevisionView view, RevisionBalloons balloons = RevisionBalloons.Inline)
    {
        return new LayoutOptions { Fonts = Fonts, RevisionView = view, RevisionBalloons = balloons };
    }

    /// <summary>"Keep " + inserted "new " by Ann + deleted "old " by Bob + "end", and a second, plain paragraph.</summary>
    private static (Document Document, Paragraph Changed) Sample()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph changed = body.AddParagraph("Keep ");
        changed.AddRun("new ").Revision = new Revision(RevisionKind.Insertion, "Ann");
        changed.AddRun("old ").Revision = new Revision(RevisionKind.Deletion, "Bob");
        changed.AddRun("end");
        body.AddParagraph("Plain");
        return (document, changed);
    }

    private static List<LineBox> Lines(DocumentLayout layout, Paragraph paragraph)
    {
        return [.. layout.FindBoxes(paragraph).Select(b => b.Box).OfType<LineBox>()];
    }

    private static string Text(DocumentLayout layout, Paragraph paragraph)
    {
        return string.Concat(Lines(layout, paragraph).Select(l => l.Text));
    }

    private static TextStyle StyleOf(DocumentLayout layout, Paragraph paragraph, string text)
    {
        foreach (LineBox line in Lines(layout, paragraph))
        {
            int at = line.Content.Text.Text.IndexOf(text, StringComparison.Ordinal);
            if (at >= 0)
            {
                LayoutRun run = line.Line.Runs.First(r => r.Start <= at && at < r.Start + r.Length);
                return line.Content.Text.GetStyle(run.StyleIndex);
            }
        }

        throw new InvalidOperationException($"'{text}' is not laid out.");
    }

    [Fact]
    public void RevisionBalloonsTakeDeletedTextOutOfTheLineAndAnchorIt()
    {
        (Document document, Paragraph changed) = Sample();

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        Assert.Equal("Keep new end", Text(layout, changed));
        Assert.Equal(TextDecorationLines.Underline, StyleOf(layout, changed, "new").Decoration!.Lines);
        PageRevisionAnchor anchor = Assert.Single(layout.Pages[0].RevisionAnchors);
        Assert.Equal("old ", anchor.Anchor.Text);
        Assert.Equal(RevisionKind.Deletion, anchor.Anchor.Revision!.Kind);
        Assert.Equal(Blue, anchor.Anchor.Color);
        Assert.False(anchor.Anchor.PointsUp);

        // The anchor is where the deleted text was: after "Keep new ", before "end", on the line's baseline.
        LineBox line = Assert.Single(Lines(layout, changed));
        Assert.Same(line, anchor.Line);
        Assert.Equal(line.Baseline, anchor.Baseline);
        double end = line.Bounds.X + LayoutInteraction.CaretX(line.Line, "Keep new ".Length);
        Assert.Equal(end, anchor.X, 3);
        Assert.True(anchor.X > line.Bounds.X);
    }

    [Fact]
    public void LinesBreakAsIfTheDeletedTextWereNotThere()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("The start of a long paragraph that runs over several lines. ");
        paragraph.AddRun(string.Concat(Enumerable.Repeat("Deleted words that would take lines of their own. ", 8))).Revision = new Revision(RevisionKind.Deletion, "Ann");
        paragraph.AddRun(string.Concat(Enumerable.Repeat("The rest of the paragraph goes on after the deletion. ", 6)));

        DocumentLayout balloons = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));
        DocumentLayout final = document.Layout(View(RevisionView.Final));
        DocumentLayout inline = document.Layout(View(RevisionView.Markup));

        Assert.Equal(Lines(final, paragraph).Select(l => l.Text), Lines(balloons, paragraph).Select(l => l.Text));
        Assert.True(Lines(inline, paragraph).Count > Lines(balloons, paragraph).Count);
        PageRevisionAnchor anchor = Assert.Single(balloons.Pages[0].RevisionAnchors);
        Assert.StartsWith("Deleted words", anchor.Anchor.Text, StringComparison.Ordinal);
        Assert.Equal(8 * "Deleted words that would take lines of their own. ".Length, anchor.Anchor.Text.Length);
    }

    [Fact]
    public void ADeletedParagraphIsOneBalloonEndingInAPilcrow()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("First");
        Paragraph gone = body.AddParagraph();
        Revision deletion = new(RevisionKind.Deletion, "Ann");
        gone.AddRun("Deleted ").Revision = deletion;
        gone.AddRun("paragraph").Revision = deletion;
        gone.MarkRevision = deletion;
        body.AddParagraph("Last");

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        PageRevisionAnchor anchor = Assert.Single(layout.Pages[0].RevisionAnchors);
        Assert.Equal("Deleted paragraph¶", anchor.Anchor.Text);
        Assert.Same(gone, anchor.Line.Node);
    }

    [Fact]
    public void DeletionsOnOneLineEachHaveAnAnchorInOrder()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("One ");
        paragraph.AddRun("two ").Revision = new Revision(RevisionKind.Deletion, "Ann");
        paragraph.AddRun("three ");
        paragraph.AddRun("four ").Revision = new Revision(RevisionKind.Deletion, "Ann");
        paragraph.AddRun("five");
        paragraph.AddRun(" six").Revision = new Revision(RevisionKind.Deletion, "Ann");

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        Assert.Equal("One three five", Text(layout, paragraph));
        IReadOnlyList<PageRevisionAnchor> anchors = layout.Pages[0].RevisionAnchors;
        Assert.Equal(["two ", "four ", " six"], anchors.Select(a => a.Anchor.Text));
        Assert.True(anchors[0].X < anchors[1].X && anchors[1].X < anchors[2].X);
    }

    [Fact]
    public void FormatChangesGetAnAnchorInsteadOfADottedUnderline()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("plain ");
        FormatRevision change = new("Ann", null, new RunFormat());
        Run bold = paragraph.AddRun("bold ");
        bold.Format.Bold = true;
        bold.FormatRevision = change;
        Run more = paragraph.AddRun("still");
        more.Format.Bold = true;
        more.FormatRevision = change;
        paragraph.AddRun(" gone").Revision = new Revision(RevisionKind.Deletion, "Ann");

        DocumentLayout formatting = document.Layout(View(RevisionView.Markup, RevisionBalloons.Formatting));
        DocumentLayout inline = document.Layout(View(RevisionView.Markup));

        // Formatting balloons: the change shows in a balloon, anchored where it starts (one for both runs, tip up); the
        // deletion stays in the line, struck through.
        Assert.Null(StyleOf(formatting, paragraph, "bold").Decoration);
        PageRevisionAnchor anchor = Assert.Single(formatting.Pages[0].RevisionAnchors);
        Assert.Same(change, anchor.Anchor.Format);
        Assert.True(anchor.Anchor.PointsUp);
        Assert.Equal(Red, anchor.Anchor.Color);
        Assert.Equal(TextDecorationLines.LineThrough, StyleOf(formatting, paragraph, "gone").Decoration!.Lines);
        Assert.Equal("plain bold still gone", Text(formatting, paragraph));

        Assert.Equal(TextDecorationStyle.Dotted, StyleOf(inline, paragraph, "bold").Decoration!.Style);
        Assert.Empty(inline.Pages[0].RevisionAnchors);
    }

    [Fact]
    public void AParagraphFormatChangeIsAnchoredAtItsStart()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("Centred");
        paragraph.Format.Alignment = ParagraphAlignment.Center;
        paragraph.FormatRevision = new FormatRevision("Ann", null, new ParagraphFormat());

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        PageRevisionAnchor anchor = Assert.Single(layout.Pages[0].RevisionAnchors);
        Assert.Same(paragraph, anchor.Anchor.Node);
        Assert.Equal(0, anchor.Anchor.Index);
    }

    [Fact]
    public void MovesAreGreenWithADoubleLineAndAnchoredAtBothEnds()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph().AddRun("Moved here.").Revision = new Revision(RevisionKind.MoveTo, "Ann") { MoveName = "move1" };
        body.AddParagraph("Middle");
        Paragraph source = body.AddParagraph();
        source.AddRun("Moved here.").Revision = new Revision(RevisionKind.MoveFrom, "Ann") { MoveName = "move1" };
        Paragraph destination = (Paragraph)body.Blocks[0];

        DocumentLayout inline = document.Layout(View(RevisionView.Markup));
        DocumentLayout balloons = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        TextStyle to = StyleOf(inline, destination, "Moved");
        TextStyle from = StyleOf(inline, source, "Moved");
        Assert.Equal(Green, to.Color);
        Assert.Equal((TextDecorationLines.Underline, TextDecorationStyle.Double), (to.Decoration!.Lines, to.Decoration.Style));
        Assert.Equal(Green, from.Color);
        Assert.Equal((TextDecorationLines.LineThrough, TextDecorationStyle.Double), (from.Decoration!.Lines, from.Decoration.Style));

        Assert.Equal("​", Text(balloons, source));
        IReadOnlyList<PageRevisionAnchor> anchors = balloons.Pages[0].RevisionAnchors;
        Assert.Equal(2, anchors.Count);
        Assert.Equal((RevisionKind.MoveTo, "", false), (anchors[0].Anchor.Revision!.Kind, anchors[0].Anchor.Text, anchors[0].Anchor.PointsUp));
        Assert.Equal((RevisionKind.MoveFrom, "Moved here.", true), (anchors[1].Anchor.Revision!.Kind, anchors[1].Anchor.Text, anchors[1].Anchor.PointsUp));
        Assert.All(anchors, a => Assert.Equal(Green, a.Anchor.Color));
    }

    [Fact]
    public void AnchorMarksAreDrawnBelowTheLineInTheAuthorsColour()
    {
        (Document document, Paragraph changed) = Sample();
        foreach (Run run in changed.Runs)
        {
            run.Format.Size = 30;
        }

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));
        Egami.Raster<Rgba8> page = layout.Pages[0].Render(288);
        PageRevisionAnchor anchor = Assert.Single(layout.Pages[0].RevisionAnchors);

        // Tip down, 3 pt below the baseline: the triangle fills the 3 points above that line, at the anchor.
        Rgba8 middle = page.GetPixel((int)Math.Round(anchor.X * 4), (int)Math.Round((anchor.Baseline + 1.5) * 4));
        Assert.Equal(Blue, middle);
    }

    [Fact]
    public void SimpleShowsTheFinalTextWithChangeBars()
    {
        (Document document, Paragraph changed) = Sample();
        Paragraph plain = (Paragraph)document.Sections[0].Body.Blocks[1];
        Paragraph deletedOnly = document.Sections[0].Body.AddParagraph("Only ");
        deletedOnly.AddRun("deleted").Revision = new Revision(RevisionKind.Deletion, "Ann");

        DocumentLayout layout = document.Layout(View(RevisionView.Simple, RevisionBalloons.Revisions));

        Assert.Equal("Keep new end", Text(layout, changed));
        Assert.Null(StyleOf(layout, changed, "new").Decoration);
        Assert.Empty(layout.Pages[0].RevisionAnchors);
        Egami.Raster<Rgba8> page = layout.Pages[0].Render(72);
        LayoutRect line = Lines(layout, changed)[0].Bounds;
        Assert.True(RevisionViewTests.DarkAt(page, line.X - 36, line), "a bar beside the changed line");
        Assert.True(RevisionViewTests.DarkAt(page, line.X - 36, Lines(layout, deletedOnly)[0].Bounds), "a bar where text was deleted");
        Assert.False(RevisionViewTests.DarkAt(page, line.X - 36, Lines(layout, plain)[0].Bounds), "no bar beside the plain line");
    }

    [Fact]
    public void ABarCoversTheChangedParagraphsSpaceAfterAndNotHiddenChanges()
    {
        (Document document, Paragraph changed) = Sample();
        changed.Format.SpaceAfter = 20;
        Paragraph centred = document.Sections[0].Body.AddParagraph("Centred");
        centred.Format.Alignment = ParagraphAlignment.Center;
        centred.FormatRevision = new FormatRevision("Ann", null, new ParagraphFormat());

        DocumentLayout layout = document.Layout(View(RevisionView.Markup));
        LayoutRect line = Lines(layout, changed)[0].Bounds;
        LayoutRect after = new(line.X, line.Bottom + 4, line.Width, 12);
        Assert.True(RevisionViewTests.DarkAt(layout.Pages[0].Render(72), line.X - 36, after), "the bar runs on over the space after");
        Assert.True(RevisionViewTests.DarkAt(layout.Pages[0].Render(72), line.X - 36, Lines(layout, centred)[0].Bounds), "a formatting change is barred");

        // Word bars only the changes its markup shows.
        document.Settings.MarkupVisibility = new MarkupVisibility { Formatting = false };
        DocumentLayout hidden = document.Layout(View(RevisionView.Markup));
        Assert.False(RevisionViewTests.DarkAt(hidden.Pages[0].Render(72), line.X - 36, Lines(hidden, centred)[0].Bounds), "a hidden formatting change is not");
    }

    [Fact]
    public void AnInsertedRowIsBarredToBelowItsBottom()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Table table = body.AddTable(3, 2);
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 2; c++)
            {
                Paragraph cell = (Paragraph)table.Rows[r].Cells[c].Blocks[0];
                cell.Format.SpaceAfter = 0;
                cell.AddRun("Row " + r).Revision = r == 1 ? new Revision(RevisionKind.Insertion, "Ann") : null;
            }
        }

        table.Rows[1].Revision = new Revision(RevisionKind.Insertion, "Ann");

        DocumentLayout layout = document.Layout(View(RevisionView.Markup));
        RowBox[] rows = [.. layout.Pages[0].Boxes.SelectMany(b => b.Descendants()).OfType<RowBox>()];
        Egami.Raster<Rgba8> page = layout.Pages[0].Render(72);
        double x = rows[1].Bounds.X - 36;
        Assert.False(RevisionViewTests.DarkAt(page, x, new LayoutRect(0, rows[0].Bounds.Y, 1, 4)), "no bar beside the row above");
        Assert.True(RevisionViewTests.DarkAt(page, x, new LayoutRect(0, rows[1].Bounds.Bottom + 1, 1, 4)), "Word's bar runs on 7.2 points below the row");
        Assert.False(RevisionViewTests.DarkAt(page, x, new LayoutRect(0, rows[1].Bounds.Bottom + 9, 1, 2)), "and stops there");
    }

    [Fact]
    public void TheDocumentsRevisionViewHidesFormattingMarks()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("plain ");
        Run bold = paragraph.AddRun("bold");
        bold.Format.Bold = true;
        bold.FormatRevision = new FormatRevision("Ann", null, new RunFormat());
        paragraph.AddRun(" gone").Revision = new Revision(RevisionKind.Deletion, "Ann");
        document.Settings.MarkupVisibility = new MarkupVisibility { Formatting = false };

        DocumentLayout inline = document.Layout(View(RevisionView.Markup));
        DocumentLayout balloons = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        Assert.Null(StyleOf(inline, paragraph, "bold").Decoration);
        Assert.Equal(TextDecorationLines.LineThrough, StyleOf(inline, paragraph, "gone").Decoration!.Lines);
        PageRevisionAnchor anchor = Assert.Single(balloons.Pages[0].RevisionAnchors);
        Assert.Equal(" gone", anchor.Anchor.Text);
    }

    [Fact]
    public void TheDocumentsRevisionViewHidesInsertionsAndDeletionsButKeepsTheBars()
    {
        (Document document, Paragraph changed) = Sample();
        document.Settings.MarkupVisibility = new MarkupVisibility { InsertionsAndDeletions = false };

        DocumentLayout layout = document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions));

        Assert.Equal("Keep new end", Text(layout, changed));
        TextStyle inserted = StyleOf(layout, changed, "new");
        Assert.Null(inserted.Decoration);
        Assert.NotEqual(Red, inserted.Color);
        Assert.Empty(layout.Pages[0].RevisionAnchors);
        LayoutRect line = Lines(layout, changed)[0].Bounds;
        Assert.True(RevisionViewTests.DarkAt(layout.Pages[0].Render(72), line.X - 36, line), "the change bar stays");

        // Setting the view again lays the paragraphs out again.
        document.Settings.MarkupVisibility = MarkupVisibility.All;
        Assert.Equal("Keep new end", Text(document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions)), changed));
        Assert.Single(document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions)).Pages[0].RevisionAnchors);
    }

    [Fact]
    public void SwitchingBalloonsBuildsParagraphsAgain()
    {
        (Document document, Paragraph changed) = Sample();

        Assert.Equal("Keep new old end", Text(document.Layout(View(RevisionView.Markup)), changed));
        Assert.Equal("Keep new end", Text(document.Layout(View(RevisionView.Markup, RevisionBalloons.Revisions)), changed));
        Assert.Equal("Keep new old end", Text(document.Layout(View(RevisionView.Markup, RevisionBalloons.Formatting)), changed));
        Assert.Equal("Keep new end", Text(document.Layout(View(RevisionView.Final, RevisionBalloons.Revisions)), changed));
    }

    [Fact]
    public void ThePdfExportsBalloonsWinOverTheLayouts()
    {
        (Document document, _) = Sample();

        Assert.Contains("Keep new end", Export(RevisionBalloons.Revisions, RevisionBalloons.Inline), StringComparison.Ordinal);
        Assert.Contains("Keep new end", Export(RevisionBalloons.Inline, RevisionBalloons.Revisions), StringComparison.Ordinal);
        Assert.Contains("Keep new old end", Export(RevisionBalloons.Formatting, RevisionBalloons.Revisions), StringComparison.Ordinal);
        Assert.Contains("Keep new end", Export(RevisionBalloons.Inline, RevisionBalloons.Inline, RevisionView.Simple), StringComparison.Ordinal);

        string Export(RevisionBalloons export, RevisionBalloons layout, RevisionView view = RevisionView.Markup)
        {
            using MemoryStream stream = new();
            document.SaveAsPdf(stream, new PdfExportOptions
            {
                Layout = new LayoutOptions { Fonts = Fonts, RevisionBalloons = layout },
                RevisionView = view,
                RevisionBalloons = export,
            });
            using PdfDocument pdf = PdfDocument.Open(stream.ToArray());
            return pdf.Pages[0].ExtractText();
        }
    }
}
