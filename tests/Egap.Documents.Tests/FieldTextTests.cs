namespace Egap.Documents.Tests;

/// <summary>What Find and Replace, field updates and layout make of field codes and unusual switch values.</summary>
public sealed class FieldTextTests
{
    [Fact]
    public void FindAndReplaceLeaveFieldCodesAlone()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph paragraph = body.AddParagraph("Page date ");
        Field page = paragraph.AddField("PAGE \\* MERGEFORMAT", "page 1");
        Field date = paragraph.AddField("DATE", "today");

        Assert.Equal(["Page", "page"], document.Find("page").Select(m => m.Value));
        Assert.Equal(1, document.Replace("date", "day"));
        Assert.Equal(2, document.Replace("page", "Side"));
        Assert.Equal(0, document.Replace("MERGEFORMAT", "x"));
        Assert.Contains("PAGE", page.Start.GetField()!.Code, StringComparison.Ordinal);
        Assert.Equal("Side 1", page.Start.GetField()!.Result);
        Assert.Contains("DATE", date.Start.GetField()!.Code, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeThatRunsOnIntoTheNextParagraphIsLeftOut()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph("alpha ");
        first.Inlines.Add(new FieldStart(document));
        first.AddRun("IF alpha ");
        Paragraph second = body.AddParagraph("alpha");
        second.Inlines.Add(new FieldSeparator(document));
        second.AddRun("alpha");
        second.Inlines.Add(new FieldEnd(document));
        second.AddRun(" alpha");

        Assert.Equal(3, document.Find("alpha").Count);
        Assert.Equal(2, second.Replace("alpha", "beta"));
        Assert.Equal(1, first.Replace("alpha", "beta"));
        Assert.Equal(0, first.Replace("IF", "x"));
    }
}
