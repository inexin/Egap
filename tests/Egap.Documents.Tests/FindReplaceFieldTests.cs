namespace Egap.Documents.Tests;

/// <summary>Find and Replace around fields.</summary>
public class FindReplaceFieldTests
{
    [Fact]
    public void TheCodeOfAFieldThatEndsInALaterSectionIsLeftAlone()
    {
        Document document = new();
        Paragraph first = document.AddSection().Body.AddParagraph();
        first.Inlines.Add(new FieldStart(document));
        first.AddRun(" INDEX \\c \"2\" ");
        first.Inlines.Add(new FieldSeparator(document));
        Paragraph second = document.AddSection().Body.AddParagraph();
        second.AddRun("entry 2");
        second.Inlines.Add(new FieldEnd(document));

        Assert.Single(document.Find("2"));
        Assert.Empty(document.Find("INDEX"));
        Assert.Equal(1, document.Replace("2", "3"));
        Assert.Equal([" INDEX \\c \"2\" ", "entry 3"], document.Descendants<Run>().Select(r => r.Text));
    }

    [Fact]
    public void ReplacingInManyParagraphsWithFieldsReadsTheStoryOnce()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < 4000; i++)
        {
            Paragraph paragraph = body.AddParagraph("the ");
            paragraph.Inlines.Add(new FieldStart(document));
            paragraph.AddRun("REF mark");
            paragraph.Inlines.Add(new FieldEnd(document));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int replaced = document.Replace("the", "a");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(4000, replaced);
        Assert.True(allocated < 100_000_000, $"{allocated} bytes allocated");
    }
}
