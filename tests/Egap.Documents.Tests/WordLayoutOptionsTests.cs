using System.IO.Compression;
using System.Xml.Linq;

using Egami.Fonts.Layout;

using Egap.Documents.Docx;
using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Word's mirrored indents, hyphens at the foot of a page, the line grid in notes and text boxes, and word wrap.</summary>
public class WordLayoutOptionsTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private const string Words = "Characteristically, international organizations communicate responsibilities "
        + "comprehensively, and representatives understand extraordinarily complicated administrative considerations "
        + "independently of institutionalized bureaucratic interpretations. ";

    /// <summary>Two mirrored paragraphs, the second on page 2, and their left edges on pages 1 and 2.</summary>
    private static (double Odd, double Even) MirrorEdges(int mode, bool? doNotFlip, bool mirror = true)
    {
        Document document = new();
        document.Settings.CompatibilityMode = mode;
        if (doNotFlip is { } flag)
        {
            document.Settings.WordCompatibility.DoNotFlipMirrorIndents = flag;
        }

        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph("odd page");
        Paragraph second = body.AddParagraph("even page");
        second.Format.PageBreakBefore = true;
        foreach (Paragraph paragraph in new[] { first, second })
        {
            paragraph.Format.LeftIndent = 72;
            paragraph.Format.MirrorIndents = mirror;
        }

        DocumentLayout layout = document.Layout(Isolated);
        return (FirstLine(layout, first).Bounds.X, FirstLine(layout, second).Bounds.X);
    }

    private static LineBox FirstLine(DocumentLayout layout, Paragraph paragraph)
    {
        return layout.FindBoxes(paragraph).Select(b => b.Box).OfType<LineBox>().First();
    }

    [Fact]
    public void MirroredIndentsSwapOnEvenPagesFromWord2013()
    {
        (double plainOdd, double plainEven) = MirrorEdges(15, null, mirror: false);
        Assert.Equal(plainOdd, plainEven, 3);

        (double odd, double even) = MirrorEdges(15, null);
        Assert.Equal(plainOdd, odd, 3);
        Assert.Equal(plainOdd - 72, even, 3);
    }

    [Fact]
    public void MirroredIndentsSwapOnOddPagesInOlderModesUnlessTheFlagIsOn()
    {
        (double plain, _) = MirrorEdges(14, null, mirror: false);

        (double odd, double even) = MirrorEdges(14, false);
        Assert.Equal(plain - 72, odd, 3);
        Assert.Equal(plain, even, 3);

        (odd, even) = MirrorEdges(14, true);
        Assert.Equal(plain, odd, 3);
        Assert.Equal(plain - 72, even, 3);
    }

    [Fact]
    public void MirrorFlagGoesThroughDocx()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("x");
        document.Settings.WordCompatibility.DoNotFlipMirrorIndents = false;
        document.Settings.WordCompatibility.AllowHyphenationAtTrackBottom = true;
        document.Settings.WordCompatibility.UseWord2013TrackBottomHyphenation = false;

        WordCompatibility read = DocxFormat.Load(new MemoryStream(Save(document))).Settings.WordCompatibility;

        Assert.False(read.DoNotFlipMirrorIndents);
        Assert.True(read.AllowHyphenationAtTrackBottom);
        Assert.False(read.UseWord2013TrackBottomHyphenation);
        Assert.DoesNotContain("doNotFlipMirrorIndents", read.OtherSettings.Keys);
        Assert.DoesNotContain("allowHyphenationAtTrackBottom", read.OtherSettings.Keys);
    }

    [Fact]
    public void TrackBottomFlagsFollowTheMode()
    {
        Document document = new();
        WordCompatibility compat = document.Settings.WordCompatibility;
        Assert.True(compat.UseWord2013TrackBottomHyphenation);
        Assert.False(compat.AllowHyphenationAtTrackBottom);
    }

    /// <summary>A narrow hyphenated column that runs over a page, pushed down by <paramref name="shift"/> points.</summary>
    private static (Document Document, Paragraph Paragraph) Column(double shift)
    {
        Document document = new();
        document.Settings.AutoHyphenation = true;
        document.Settings.HyphenationZone = 0;
        document.Styles.DefaultRunFormat.Language = "en-US";
        Body body = document.AddSection().Body;
        Paragraph paragraph = body.AddParagraph(string.Concat(Enumerable.Repeat(Words, 14)));
        paragraph.Format.RightIndent = 300;
        paragraph.Format.SpaceBefore = shift;
        paragraph.Format.WidowControl = false;
        return (document, paragraph);
    }

    private static List<LineBox> PageLines(DocumentLayout layout, Paragraph paragraph, int page)
    {
        return [.. layout.FindBoxes(paragraph).Where(b => b.Page == layout.Pages[page]).Select(b => b.Box).OfType<LineBox>()];
    }

    private static bool Hyphenated(LineBox line)
    {
        string text = line.Content.Text.Text;
        int end = line.Line.Start + line.Line.Length;
        return end < text.Length && char.IsLetter(text[end - 1]) && char.IsLetter(text[end]);
    }

    /// <summary>The first push-down that leaves page 1 ending in a hyphenated line when Word allows that.</summary>
    private static double HyphenAtFoot()
    {
        for (double shift = 0; shift < 30; shift += 1)
        {
            (Document document, Paragraph paragraph) = Column(shift);
            document.Settings.WordCompatibility.AllowHyphenationAtTrackBottom = true;
            DocumentLayout layout = document.Layout(Isolated);
            if (Hyphenated(PageLines(layout, paragraph, 0)[^1]))
            {
                return shift;
            }
        }

        throw new InvalidOperationException("No page ends in a hyphen.");
    }

    [Fact]
    public void Word2013MovesAHyphenatedLastLineToTheNextPage()
    {
        double shift = HyphenAtFoot();
        (Document allowed, Paragraph a) = Column(shift);
        allowed.Settings.WordCompatibility.AllowHyphenationAtTrackBottom = true;
        int allowedLines = PageLines(allowed.Layout(Isolated), a, 0).Count;

        (Document moved, Paragraph m) = Column(shift);
        DocumentLayout layout = moved.Layout(Isolated);
        List<LineBox> lines = PageLines(layout, m, 0);

        Assert.Equal(allowedLines - 1, lines.Count);
        Assert.True(Hyphenated(PageLines(layout, m, 1)[0]));
    }

    [Fact]
    public void OlderTrackBottomRuleRebreaksTheLastLineBeforeTheWord()
    {
        double shift = HyphenAtFoot();
        (Document allowed, Paragraph a) = Column(shift);
        allowed.Settings.WordCompatibility.AllowHyphenationAtTrackBottom = true;
        List<LineBox> allowedLines = PageLines(allowed.Layout(Isolated), a, 0);

        (Document rebroken, Paragraph r) = Column(shift);
        rebroken.Settings.WordCompatibility.UseWord2013TrackBottomHyphenation = false;
        List<LineBox> lines = PageLines(rebroken.Layout(Isolated), r, 0);

        Assert.Equal(allowedLines.Count, lines.Count);
        Assert.False(Hyphenated(lines[^1]));
        Assert.True(lines[^1].Line.Length < allowedLines[^1].Line.Length);
    }

    [Fact]
    public void OlderModesLeaveHyphensAtTheFoot()
    {
        double shift = HyphenAtFoot();
        (Document document, Paragraph paragraph) = Column(shift);
        document.Settings.CompatibilityMode = 14;

        Assert.True(Hyphenated(PageLines(document.Layout(Isolated), paragraph, 0)[^1]));
    }

    private static Document GridDocument(DocumentGridType? type)
    {
        Document document = new();
        Section section = document.AddSection();
        section.PageSetup.DocumentGrid = type;
        section.PageSetup.GridLinePitch = 18;
        section.Body.AddParagraph("Body");
        return document;
    }

    private static void Tight(Paragraph paragraph)
    {
        paragraph.Format.LineSpacing = 1;
        paragraph.Format.SpaceAfter = 0;
        paragraph.Format.SpaceBefore = 0;
    }

    private static double[] Gaps(DocumentLayout layout, IEnumerable<Paragraph> paragraphs)
    {
        double[] baselines = [.. paragraphs.SelectMany(p => layout.FindBoxes(p)).Select(b => b.Box).OfType<LineBox>().Select(l => l.Baseline)];
        return [.. baselines.Skip(1).Zip(baselines, (b, a) => Math.Round(b - a, 3))];
    }

    private static double[] NoteGaps(DocumentGridType? type)
    {
        Document document = GridDocument(type);
        Footnote note = document.Sections[0].Body.Paragraphs.First().AddFootnote("one");
        note.AddParagraph("two");
        note.AddParagraph("three");
        foreach (Paragraph paragraph in note.Story.Paragraphs)
        {
            Tight(paragraph);
        }

        return Gaps(document.Layout(Isolated), note.Story.Paragraphs);
    }

    [Fact]
    public void NotesSnapToTheLineGrid()
    {
        Assert.All(NoteGaps(DocumentGridType.Lines), g => Assert.Equal(18, g, 3));
        Assert.All(NoteGaps(null), g => Assert.True(g < 17, $"{g}"));
    }

    private static double[] TextBoxGaps(DocumentGridType? type)
    {
        Document document = GridDocument(type);
        Shape shape = document.Sections[0].Body.Paragraphs.First().Inlines.Add(new Shape(document, ShapeKind.Rectangle, 200, 200));
        TextBoxStory story = shape.AddTextBox();
        foreach (string text in new[] { "one", "two", "three" })
        {
            Tight(story.AddParagraph(text));
        }

        return Gaps(document.Layout(Isolated), story.Paragraphs);
    }

    [Fact]
    public void TextBoxesSnapToTheLineGrid()
    {
        Assert.All(TextBoxGaps(DocumentGridType.Lines), g => Assert.Equal(18, g, 3));
        Assert.All(TextBoxGaps(null), g => Assert.True(g < 17, $"{g}"));
    }

    [Fact]
    public void HeadersKeepTheirOwnLineHeights()
    {
        Document document = GridDocument(DocumentGridType.Lines);
        HeaderFooter header = document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary);
        foreach (string text in new[] { "one", "two", "three" })
        {
            Tight(header.AddParagraph(text));
        }

        Assert.All(Gaps(document.Layout(Isolated), header.Paragraphs), g => Assert.True(g < 17, $"{g}"));
    }

    [Theory]
    [InlineData(WordBreak.BreakAll, "0")]
    [InlineData(WordBreak.Normal, null)]
    public void WordWrapGoesThroughDocx(WordBreak value, string? written)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("text");
        paragraph.Format.WordBreak = value;

        byte[] docx = Save(document);

        XElement wrap = Part(docx, "word/document.xml").Descendants(W + "wordWrap").Single();
        Assert.Equal(written, (string?)wrap.Attribute(W + "val"));
        Assert.Equal(value, DocxFormat.Load(new MemoryStream(docx)).Sections[0].Body.Paragraphs.First().Format.WordBreak);
    }

    private static byte[] Save(Document document)
    {
        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        return stream.ToArray();
    }

    private static XElement Part(byte[] docx, string name)
    {
        using ZipArchive zip = new(new MemoryStream(docx));
        using Stream stream = zip.GetEntry(name)!.Open();
        return XElement.Load(stream);
    }
}
