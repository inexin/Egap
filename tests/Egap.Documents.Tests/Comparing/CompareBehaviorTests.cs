using Egap.Documents.Comparing;

namespace Egap.Documents.Tests.Comparing;

/// <summary>Moves beside changed punctuation, joined sections, inherited headers, comment places and formatting.</summary>
public sealed class CompareBehaviorTests
{
    private const string Ten = "one two three four five six seven eight nine ten.";
    private const string Other = "alpha beta gamma delta epsilon zeta eta theta iota kappa.";

    [Fact]
    public void AMovedSentenceBeforeAWordWithOtherPunctuationIsAMove()
    {
        Document a = DocumentCompareTests.Make("Start here. one two three four five six, seven then.", "Middle text stays exactly as it was before.", "End.");
        Document b = DocumentCompareTests.Make("Start here.", "Middle text stays exactly as it was before.", "End. one two three four five six. seven then.");

        DocumentComparison comparison = DocumentCompare.Run(a, b);

        Assert.Contains(comparison.Changes, c => c.Kind == CompareChangeKind.Moved);
    }

    [Theory]
    [InlineData(CompareBase.Original, false)]
    [InlineData(CompareBase.Revised, false)]
    [InlineData(CompareBase.Original, true)]
    [InlineData(CompareBase.Revised, true)]
    public void ARemovedOrAddedSectionBreakBetweenJoinedParagraphsAcceptsAndRejects(CompareBase baseDocument, bool added)
    {
        Document two = new();
        two.AddSection().Body.AddParagraph(Ten);
        two.AddSection().Body.AddParagraph(Other);
        Document one = DocumentCompareTests.Make(Ten + " " + Other);

        (Document original, Document revised) = added ? (one, two) : (two, one);
        DocumentComparison comparison = DocumentCompare.Run(original, revised, new DocumentCompareOptions { Base = baseDocument });

        RoundTrip.Check(original, revised, comparison);
    }

    [Theory]
    [InlineData(CompareBase.Original, false)]
    [InlineData(CompareBase.Revised, false)]
    [InlineData(CompareBase.Original, true)]
    [InlineData(CompareBase.Revised, true)]
    public void AHeaderIsComparedWithTheOneASectionInherits(CompareBase baseDocument, bool ownInOriginal)
    {
        static Document Make(bool own)
        {
            Document document = new();
            Section first = document.AddSection();
            first.Body.AddParagraph("One.");
            first.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Annual report");
            Section second = document.AddSection();
            second.Body.AddParagraph("Two.");
            Section third = document.AddSection();
            third.Body.AddParagraph("Three.");
            if (own)
            {
                second.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Appendix");
                third.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("Notes");
            }

            return document;
        }

        static string Shown(Document document)
        {
            HeaderFooter? story = null;
            List<string> shown = [];
            foreach (Section section in document.Sections)
            {
                story = section.HeadersFooters[HeaderFooterKind.HeaderPrimary] ?? story;
                shown.Add(story?.GetText().TrimEnd('\r') ?? "");
            }

            return string.Join(", ", shown);
        }

        DocumentComparison comparison = DocumentCompare.Run(Make(ownInOriginal), Make(!ownInOriginal), new DocumentCompareOptions { Base = baseDocument });
        Document accepted = comparison.Document.Clone();
        accepted.Revisions.AcceptAll();
        Document rejected = comparison.Document.Clone();
        rejected.Revisions.RejectAll();

        const string Own = "Annual report, Appendix, Notes", Inherits = "Annual report, Annual report, Annual report";
        Assert.Equal(ownInOriginal ? Inherits : Own, Shown(accepted));
        Assert.Equal(ownInOriginal ? Own : Inherits, Shown(rejected));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ANewCommentStandsWhereItWas(bool withRange)
    {
        const string Text = "The seller pays the buyer. The buyer pays the bank.";
        Document a = DocumentCompareTests.Make(Text);
        Document b = DocumentCompareTests.Make(Text);
        Paragraph paragraph = b.Sections[0].Body.Paragraphs.First();
        int second = Text.LastIndexOf("pays", StringComparison.Ordinal);
        Comment comment = new(b, "A");
        comment.AddParagraph("Why?");
        paragraph.Inlines.Clear();
        paragraph.AddRun(Text[..second]);
        if (withRange)
        {
            paragraph.Inlines.Add(new CommentRangeStart(b, comment));
        }

        paragraph.AddRun("pays");
        if (withRange)
        {
            paragraph.Inlines.Add(new CommentRangeEnd(b, comment));
        }

        paragraph.Inlines.Add(comment);
        paragraph.AddRun(Text[(second + 4)..]);

        DocumentComparison comparison = DocumentCompare.Run(a, b, new DocumentCompareOptions { Base = CompareBase.Original });

        Paragraph result = comparison.Document.Sections[0].Body.Paragraphs.First();
        Comment placed = result.Inlines.OfType<Comment>().Single();
        string before = string.Concat(result.Inlines.Take(result.Inlines.IndexOf(placed)).OfType<Run>().Select(r => r.Text));
        Assert.Equal(Text[..(second + 4)], before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACommentInInsertedTextGoesWithTheWholeInsertion(bool reject)
    {
        Document a = DocumentCompareTests.Make("The clause applies.");
        Document b = DocumentCompareTests.Make("The clause applies.");
        Paragraph paragraph = b.Sections[0].Body.Paragraphs.First();
        Comment comment = new(b, "A");
        comment.AddParagraph("Why?");
        paragraph.Inlines.Clear();
        paragraph.AddRun("The clause applies with a long renewed and ");
        paragraph.Inlines.Add(new CommentRangeStart(b, comment));
        paragraph.AddRun("new");
        paragraph.Inlines.Add(new CommentRangeEnd(b, comment));
        paragraph.Inlines.Add(comment);
        paragraph.AddRun(" clause.");

        DocumentComparison comparison = DocumentCompare.Run(a, b, new DocumentCompareOptions { Base = CompareBase.Original });
        foreach (DocumentChange change in comparison.Changes.ToList())
        {
            if (reject)
            {
                change.Reject();
            }
            else
            {
                change.Accept();
            }
        }

        Document result = comparison.Document;
        Assert.Equal(reject ? "The clause applies." : "The clause applies with a long renewed and new clause.", string.Concat(result.Descendants<Run>().Where(r => r.GetAncestor<Comment>() is null).Select(r => r.Text)));
        Assert.Equal(0, result.Revisions.Count);
    }

    public static TheoryData<string> RunLooks => ["emphasis", "features", "highAnsi", "boldCs", "sizeCs", "kerning", "wordSpacing", "rightToLeft", "combine"];

    [Theory]
    [MemberData(nameof(RunLooks))]
    public void ARunFormattingChangeIsReported(string property)
    {
        Document a = DocumentCompareTests.Make("Some text here.");
        Document b = DocumentCompareTests.Make("Some text here.");
        RunFormat format = b.Sections[0].Body.Paragraphs.First().Inlines.OfType<Run>().First().Format;
        switch (property)
        {
            case "emphasis":
                format.Emphasis = EmphasisMark.Dot;
                break;
            case "features":
                format.Features = FontFeatures.Parse("liga=0");
                break;
            case "highAnsi":
                format.FontHighAnsi = "Courier New";
                break;
            case "boldCs":
                format.BoldComplexScript = true;
                break;
            case "sizeCs":
                format.SizeComplexScript = 30;
                break;
            case "kerning":
                format.Kerning = 14;
                break;
            case "wordSpacing":
                format.WordSpacing = 2;
                break;
            case "rightToLeft":
                format.RightToLeft = true;
                break;
            default:
                format.CombineUpright = true;
                break;
        }

        DocumentComparison comparison = DocumentCompare.Run(a, b);

        Assert.Equal(CompareChangeKind.Formatted, Assert.Single(comparison.Changes).Kind);
    }

    public static TheoryData<string> ParagraphLooks => ["widow", "between", "mirror", "lineNumbers", "autoBefore", "frame"];

    [Theory]
    [MemberData(nameof(ParagraphLooks))]
    public void AParagraphFormattingChangeIsReported(string property)
    {
        Document a = DocumentCompareTests.Make("Some text here.");
        Document b = DocumentCompareTests.Make("Some text here.");
        ParagraphFormat format = b.Sections[0].Body.Paragraphs.First().Format;
        switch (property)
        {
            case "widow":
                format.WidowControl = false;
                break;
            case "between":
                format.BorderBetween = new Border(BorderStyle.Single, 1, DocumentColor.Auto);
                break;
            case "mirror":
                format.MirrorIndents = true;
                break;
            case "lineNumbers":
                format.SuppressLineNumbers = true;
                break;
            case "autoBefore":
                format.SpaceBeforeAuto = true;
                break;
            default:
                format.Frame = new FramePosition { DropCap = DropCap.Drop };
                break;
        }

        DocumentComparison comparison = DocumentCompare.Run(a, b);

        Assert.True(comparison.Changes.Count > 0);
    }
}
