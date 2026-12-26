using System.Diagnostics;

using Egami.Fonts.Layout;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Where paragraphs, their lines, footnotes and floating objects break across columns and pages.</summary>
public sealed class ParagraphBreakingTests
{
    private const string Words = "Internationalization characteristically overwhelmingly establishes responsibilities everywhere. ";

    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    private static readonly ImageData Pixel = new(new byte[] { 1 }, "image/png");

    /// <summary>A section whose body holds <paramref name="lines"/> lines of 20 points.</summary>
    private static (Document Document, Section Section) Lines(int lines)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.PageHeight = 72 + 72 + (lines * 20) + 1;
        return (document, section);
    }

    private static Paragraph Add(Section section, string text = "x")
    {
        Paragraph paragraph = section.Body.AddParagraph(text);
        paragraph.Format.LineSpacingRule = LineSpacingRule.Exactly;
        paragraph.Format.LineSpacing = 20;
        paragraph.Format.SpaceAfter = 0;
        return paragraph;
    }

    private static int[] PagesOfLines(DocumentLayout layout, Paragraph paragraph) =>
        [.. layout.FindBoxes(paragraph).Where(b => b.Box is LineBox).Select(b => IndexOf(layout, b.Page))];

    private static int IndexOf(DocumentLayout layout, PageLayout page) => layout.Pages.ToList().IndexOf(page);

    private static void AssertContiguous(DocumentLayout layout, Paragraph paragraph)
    {
        LineBox[] lines = [.. layout.FindBoxes(paragraph).Select(b => b.Box).OfType<LineBox>()];
        for (int i = 1; i < lines.Length; i++)
        {
            Assert.Equal(lines[i - 1].Line.End, lines[i].Line.Start);
        }
    }

    [Fact]
    public void AThreeLineParagraphWithRoomForTwoMovesWhole()
    {
        (Document document, Section section) = Lines(10);
        for (int i = 0; i < 8; i++)
        {
            Add(section);
        }

        Paragraph three = Add(section, "a\vb\vc");

        Assert.Equal([1, 1, 1], PagesOfLines(document.Layout(Isolated), three));
    }

    [Fact]
    public void KeepWithNextHoldsAChainTogether()
    {
        (Document document, Section section) = Lines(10);
        for (int i = 0; i < 8; i++)
        {
            Add(section);
        }

        Paragraph first = Add(section);
        Paragraph second = Add(section);
        first.Format.KeepWithNext = second.Format.KeepWithNext = true;
        Add(section);

        Assert.Equal([1], PagesOfLines(document.Layout(Isolated), first));
    }

    [Fact]
    public void AFloatingObjectGoesOnWithItsParagraph()
    {
        (Document document, Section section) = Lines(10);
        for (int i = 0; i < 9; i++)
        {
            Add(section);
        }

        Paragraph anchor = Add(section, "a\vb\vc");
        anchor.Format.KeepTogether = true;
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 40, 40));
        picture.Floating = new FloatingPlacement { VerticalAnchor = VerticalAnchor.Paragraph, Wrap = WrapMode.InFrontOfText };

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(1, IndexOf(layout, Assert.Single(layout.FindBoxes(picture)).Page));
    }

    [Fact]
    public void ADropCapThatDoesNotFitGoesOnWithItsParagraph()
    {
        (Document document, Section section) = Lines(10);
        for (int i = 0; i < 9; i++)
        {
            Add(section);
        }

        Paragraph cap = Add(section, "W");
        cap.Format.Frame = new FramePosition { DropCap = DropCap.Drop, Height = 60, HeightRule = RowHeightRule.Exactly };
        Paragraph text = Add(section, "a\vb\vc");

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(1, IndexOf(layout, layout.FindBoxes(cap)[0].Page));
        Assert.Equal([1, 1, 1], PagesOfLines(layout, text));
    }

    [Fact]
    public void LinesBesideAFloatLeaveRoomForTheirFootnotes()
    {
        (Document document, Section section) = Lines(10);
        Paragraph anchor = Add(section);
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 200, 100));
        picture.Floating = new FloatingPlacement { VerticalAnchor = VerticalAnchor.Paragraph, HorizontalAnchor = HorizontalAnchor.Column, Wrap = WrapMode.Square };
        Paragraph noted = Add(section, "");
        for (int i = 0; i < 12; i++)
        {
            noted.AddRun("word word word word word word word word word word");
        }

        noted.AddFootnote("note<br>note<br>note".Replace("<br>", "\v", StringComparison.Ordinal));
        for (int i = 0; i < 12; i++)
        {
            noted.AddRun(" word word word word word word word word word word");
        }

        DocumentLayout layout = document.Layout(Isolated);

        foreach (PageLayout page in layout.Pages)
        {
            double notes = page.Boxes.OfType<AreaBox>().Where(a => a.Area == PageArea.Notes).Select(a => a.Bounds.Y).FirstOrDefault(double.MaxValue);
            Assert.All(page.BodyLines, line => Assert.True(line.Bounds.Bottom <= notes + 0.01, $"{line.Bounds.Bottom} over {notes}"));
        }
    }

    [Fact]
    public void ReplayedLinesKeepTheWidthsTheyWereBrokenAt()
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.EqualColumnWidths = false;
        section.PageSetup.Columns = [new TextColumn(300, 18), new TextColumn(150, 0)];
        Paragraph anchor = section.Body.AddParagraph("x");
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 60, 60));
        picture.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, HorizontalOffset = 390, VerticalOffset = 72, Wrap = WrapMode.Square };
        Paragraph long_ = section.Body.AddParagraph(string.Concat(Enumerable.Repeat(Words, 40)));

        AssertContiguous(document.Layout(Isolated), long_);
    }

    [Fact]
    public void LinesRebrokenAtASecondPageKeepTheirPlaces()
    {
        for (int shift = 0; shift < 40; shift += 3)
        {
            Document document = new();
            document.Settings.AutoHyphenation = true;
            document.Settings.HyphenationZone = 0;
            document.Settings.WordCompatibility.UseWord2013TrackBottomHyphenation = false;
            document.Styles.DefaultRunFormat.Language = "en-US";
            Paragraph paragraph = document.AddSection().Body.AddParagraph(string.Concat(Enumerable.Repeat(Words, 60)));
            paragraph.Format.RightIndent = 300;
            paragraph.Format.SpaceBefore = shift;

            AssertContiguous(document.Layout(Isolated), paragraph);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyBreaksInAParagraphLayOutInTimeInStepWithTheirNumber()
    {
        static TimeSpan Time(int breaks)
        {
            Document document = new();
            Section section = document.AddSection();
            section.PageSetup.ColumnCount = 40;
            Paragraph paragraph = section.Body.AddParagraph("");
            for (int i = 0; i < breaks; i++)
            {
                paragraph.Inlines.Add(new Break(document, BreakKind.Column));
            }

            Stopwatch watch = Stopwatch.StartNew();
            document.Layout(Isolated);
            return watch.Elapsed;
        }

        Time(500);
        TimeSpan few = Time(8000);
        TimeSpan many = Time(64000);

        Assert.True(many < few * 24, $"{few} then {many}");
    }

    [Theory]
    [InlineData(18, 0, 36)]
    [InlineData(36, -18, 72)]
    [InlineData(40, 0, 72)]
    [InlineData(-18, 0, 0)]
    public void DefaultTabStopsAreCountedFromTheMargin(double indent, double firstLine, double expected)
    {
        Document document = new();
        Section section = document.AddSection();
        Paragraph paragraph = section.Body.AddParagraph(firstLine < 0 ? "A\tB\tC" : "A\tB");
        paragraph.Format.LeftIndent = indent;
        paragraph.Format.FirstLineIndent = firstLine;

        DocumentLayout layout = document.Layout(Isolated);
        LineBox line = Assert.Single(layout.Pages[0].BodyLines);
        LayoutRun after = line.Line.Runs.Last(r => r.Glyphs is { Count: > 0 });

        // The hanging indent is a stop of its own, so there the stop looked at is the one after it.
        double margin = section.PageSetup.MarginLeft ?? 72;
        Assert.Equal(expected, line.Bounds.X + after.X - margin, 1);
    }

    [Fact]
    public void ADeletedParagraphMarkKeepsTheTextThatIsNotDeleted()
    {
        Document document = new();
        Section section = document.AddSection();
        Paragraph paragraph = section.Body.AddParagraph("");
        paragraph.AddHyperlink("kept text", "https://example.org/");
        paragraph.MarkRevision = new Revision(RevisionKind.Deletion, "a");
        section.Body.AddParagraph("next");

        DocumentLayout layout = document.Layout(new LayoutOptions
        {
            Fonts = new FontSettings { UseSystemFonts = false },
            RevisionView = RevisionView.Markup,
            RevisionBalloons = RevisionBalloons.Revisions,
        });

        LineBox[] lines = [.. layout.Pages[0].BodyLines];
        Assert.True(lines[0].Bounds.Height > 0);
        Assert.True(lines[1].Bounds.Y >= lines[0].Bounds.Bottom - 0.01);
    }

    [Fact]
    public void AFloatThatLeavesNoRoomDoesNotGoOnForEver()
    {
        (Document document, Section section) = Lines(10);
        Add(section);
        Paragraph anchor = Add(section, "text");
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 612, 344));
        picture.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, Wrap = WrapMode.Square };
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));

        DocumentLayout layout = document.Layout(Isolated, limit.Token);

        // The picture goes on with its paragraph once, and the text goes on from there: no page is left empty.
        Assert.Equal(3, layout.Pages.Count);
        Assert.Equal([2], PagesOfLines(layout, anchor));
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(4, true)]
    public void AKeptChainThatNeedsNotGoOnStaysWhereItIs(int kept, bool broken)
    {
        (Document document, Section section) = Lines(10);
        for (int i = 0; i < 6; i++)
        {
            Add(section);
        }

        // A chain longer than a page, and one that a page break ends.
        Paragraph[] chain = [.. Enumerable.Range(0, kept).Select(_ => Add(section))];
        foreach (Paragraph paragraph in chain)
        {
            paragraph.Format.KeepWithNext = true;
        }

        if (broken)
        {
            chain[0].Inlines.Add(new Break(document, BreakKind.Page));
        }

        Add(section);

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(0, PagesOfLines(layout, chain[0])[0]);
    }

    [Fact]
    public void AFloatOnAPageOfItsOwnStaysThere()
    {
        (Document document, Section section) = Lines(10);
        Paragraph anchor = Add(section, "text");
        Picture picture = anchor.Inlines.Add(new Picture(document, Pixel, 612, 344));
        picture.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, Wrap = WrapMode.Square };

        DocumentLayout layout = document.Layout(Isolated);

        Assert.Equal(2, layout.Pages.Count);
        Assert.Equal(0, IndexOf(layout, Assert.Single(layout.FindBoxes(picture)).Page));
    }
}
