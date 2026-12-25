using System.Diagnostics;

using Egap.Documents.Comparing;

namespace Egap.Documents.Tests.Comparing;

/// <summary>Repetitive and unusual documents: the comparison's work stays bounded and its result stays right.</summary>
public sealed class CompareLimitsTests
{
    private const string Staying = "The committee met on Tuesday evening in the big hall downtown, with every member present and on time.";

    [Fact]
    public void MovedWordsEndWhereTheirPunctuationDiffers()
    {
        Document original = DocumentCompareTests.Make($"Alpha beta gamma delta epsilon zeta eta theta, iota kappa lambda. {Staying}");
        Document revised = DocumentCompareTests.Make($"{Staying} Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda.");

        DocumentComparison comparison = RoundTrip.Check(original, revised);

        Assert.Contains(comparison.Changes, c => c.Kind == CompareChangeKind.Moved && c.OldText.EndsWith("zeta eta theta", StringComparison.Ordinal));
    }

    [Fact]
    public void MoveSearchGivesUpWithAWarningAndTheResultStillHolds()
    {
        const string Moving = "The budget was agreed after a long debate.";
        Document original = DocumentCompareTests.Make($"{Moving} {Staying}");
        Document revised = DocumentCompareTests.Make($"{Staying} {Moving}");

        DocumentComparison comparison = RoundTrip.Check(original, revised, new DocumentCompareOptions { MoveWorkLimit = -1_000_000 });

        Assert.DoesNotContain(comparison.Changes, c => c.Kind == CompareChangeKind.Moved);
        Assert.Contains(comparison.Warnings, w => w.Kind == DocumentCompareWarningKind.EditLimitReached);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RepeatedWordsAreSearchedForMovesInBoundedTime()
    {
        const string Anchor = "Anchor paragraph that stays where it is.";
        Document original = DocumentCompareTests.Make(string.Concat(Enumerable.Repeat("0, ", 2000)), Anchor);
        Document revised = DocumentCompareTests.Make(Anchor, string.Concat(Enumerable.Repeat("0 ", 2000)));

        Stopwatch clock = Stopwatch.StartNew();
        RoundTrip.Check(original, revised);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RepeatedEmptyParagraphsAreSearchedForMovesInBoundedTime()
    {
        string[] empty = [.. Enumerable.Repeat("", 1500)];
        string[] distinct = [.. Enumerable.Range(0, 2000).Select(i => $"Paragraph number {i}")];
        Document original = DocumentCompareTests.Make([.. empty, .. distinct]);
        Document revised = DocumentCompareTests.Make([.. distinct, .. empty]);

        Stopwatch clock = Stopwatch.StartNew();
        RoundTrip.Check(original, revised);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void FieldStartsWithNoEndAreComparedInBoundedTime()
    {
        Document original = DocumentCompareTests.Make("");
        Paragraph paragraph = original.Sections[0].Body.Paragraphs.First();
        for (int i = 0; i < 30_000; i++)
        {
            paragraph.Inlines.Add(new FieldStart(original));
        }

        Document revised = DocumentCompareTests.Make("Other text.");

        Stopwatch clock = Stopwatch.StartNew();
        DocumentCompare.Run(original, revised);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}");
    }

    [Fact]
    public void FieldsAfterAnUnfinishedOneAreStillOneToken()
    {
        static Document Make(string result)
        {
            Document document = DocumentCompareTests.Make("Total: ");
            Paragraph paragraph = document.Sections[0].Body.Paragraphs.First();
            paragraph.Inlines.Add(new FieldStart(document));
            paragraph.AddField("PAGE", result);
            return document;
        }

        DocumentComparison comparison = DocumentCompare.Run(Make("1"), Make("2"));

        DocumentChange change = Assert.Single(comparison.Changes);
        Assert.Equal(CompareChangeKind.Replaced, change.Kind);
    }

    [Theory]
    [InlineData(CompareBase.Revised)]
    [InlineData(CompareBase.Original)]
    public void ASectionBreakInsideAParagraphIsTracked(CompareBase baseDocument)
    {
        const string First = "one two three four five six seven eight nine ten";
        const string Second = "eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty";
        Document original = DocumentCompareTests.Make($"{First} {Second}", "The closing paragraph stays.");
        Document revised = DocumentCompareTests.Make(First);
        Section next = revised.AddSection();
        next.Body.AddParagraph(Second);
        next.Body.AddParagraph("The closing paragraph stays.");

        foreach ((Document a, Document b) in new[] { (original, revised), (revised, original) })
        {
            DocumentComparison comparison = DocumentCompare.Run(a, b, new DocumentCompareOptions { Base = baseDocument });

            Document accepted = comparison.Document.Clone();
            accepted.Revisions.AcceptAll();
            Document rejected = comparison.Document.Clone();
            rejected.Revisions.RejectAll();
            RoundTrip.Check(a, b, comparison);
            Assert.Equal(b.Sections.Count, accepted.Sections.Count);
            Assert.Equal(a.Sections.Count, rejected.Sections.Count);
        }
    }

    [Fact]
    public void OverlappingCommentRangesKeepTheTextOnce()
    {
        Document document = DocumentCompareTests.Make("");
        Paragraph paragraph = document.Sections[0].Body.Paragraphs.First();
        List<Comment> comments = [];
        for (int i = 0; i < 100; i++)
        {
            Comment comment = new(document, "Reviewer");
            comment.AddParagraph($"Note {i}");
            comments.Add(comment);
            paragraph.Inlines.Add(new CommentRangeStart(document, comment));
        }

        paragraph.AddRun(string.Concat(Enumerable.Repeat("word ", 20_000)));
        foreach (Comment comment in comments.Take(50))
        {
            // Half the ranges end; the others have no end.
            paragraph.Inlines.Add(new CommentRangeEnd(document, comment.Id));
        }

        foreach (Comment comment in comments)
        {
            paragraph.Inlines.Add(comment);
        }

        Document other = document.Clone();
        DocumentCompareOptions options = new() { Base = CompareBase.Original };
        long before = GC.GetAllocatedBytesForCurrentThread();
        DocumentComparison comparison = DocumentCompare.Run(document, other, options);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(comparison.HasChanges);
        Assert.Equal(100, comparison.Document.Descendants<Comment>().Count());
        Assert.True(allocated < 30_000_000, $"{allocated:N0} bytes");
    }

    private static Document WithNote(string note)
    {
        Document document = DocumentCompareTests.Make("Text");
        Footnote footnote = new(document);
        footnote.Story.AddParagraph(note);
        document.Sections[0].Body.Paragraphs.First().Inlines.Add(footnote);
        return document;
    }

    private static Document WithTextBox(string text)
    {
        Document document = DocumentCompareTests.Make("Text");
        Shape shape = new(document, ShapeKind.Rectangle, 100, 50);
        shape.AddTextBox().AddParagraph(text);
        document.Sections[0].Body.Paragraphs.First().Inlines.Add(shape);
        return document;
    }

    [Theory]
    [InlineData(CompareBase.Revised)]
    [InlineData(CompareBase.Original)]
    public void NoteAndTextBoxChangesAreFoundWithoutFormatting(CompareBase baseDocument)
    {
        DocumentCompareOptions options = new() { Formatting = false, Base = baseDocument };

        Assert.True(RoundTrip.CheckStories(WithNote("pay 100"), WithNote("pay 900"), options).HasChanges);
        Assert.True(RoundTrip.CheckStories(WithTextBox("pay 100"), WithTextBox("pay 900"), options).HasChanges);
    }

    private static Picture NewPicture(Document document, byte value) =>
        new(document, new ImageData(new byte[] { 0x89, 0x50, 0x4E, 0x47, value }, "image/png"), 40, 40);

    private static Document WithLink(byte picture, bool bold = false, string text = "the link", bool control = false)
    {
        Document document = DocumentCompareTests.Make("See ");
        Paragraph paragraph = document.Sections[0].Body.Paragraphs.First();
        CompositeInline link = control ? new InlineContentControl(document) : new Hyperlink(document) { Address = "https://example.com/" };
        link.Inlines.Add(NewPicture(document, picture));
        link.AddRun(text).Format.Bold = bold;
        paragraph.Inlines.Add(link);
        return document;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherPictureInACompositeIsAChange(bool control)
    {
        DocumentComparison comparison = RoundTrip.Check(WithLink(1, control: control), WithLink(2, control: control));

        Assert.True(comparison.HasChanges);
        Document rejected = comparison.Document.Clone();
        rejected.Revisions.RejectAll();
        Assert.Equal(1, rejected.Descendants<Picture>().Single().Image.Bytes.Span[^1]);
    }

    [Theory]
    [InlineData(CompareBase.Revised)]
    [InlineData(CompareBase.Original)]
    public void FormattingInsideALinkIsCompared(CompareBase baseDocument)
    {
        DocumentComparison comparison = RoundTrip.CheckFormatting(WithLink(1), WithLink(1, bold: true), new DocumentCompareOptions { Base = baseDocument });

        Assert.Contains(comparison.Changes, c => c.Kind == CompareChangeKind.Formatted);
    }
}
