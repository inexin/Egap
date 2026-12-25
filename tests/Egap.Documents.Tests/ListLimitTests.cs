namespace Egap.Documents.Tests;

/// <summary>List labels stay short and count without overflowing.</summary>
public class ListLimitTests
{
    private static (Document Document, List List) NumberedList(int paragraphs)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List list = document.Lists.AddNumbered();
        for (int i = 0; i < paragraphs; i++)
        {
            body.AddParagraph("x").SetList(list, 0);
        }

        return (document, list);
    }

    [Fact]
    public void ALabelFromALongLevelTextIsCutShort()
    {
        (Document document, List list) = NumberedList(2);
        ListLevel level = list.Definition.Levels[0];
        level.NumberStyle = NumberStyle.UpperLetter;
        level.StartAt = 30000;
        level.LevelText = string.Concat(Enumerable.Repeat("%1", 2000));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(1024, document.Sections[0].Body.Paragraphs.First().ListLabel!.Text.Length);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);

        level.NumberStyle = NumberStyle.Bullet;
        Assert.Equal(1024, document.Sections[0].Body.Paragraphs.First().ListLabel!.Text.Length);
    }

    [Fact]
    public void AListStartingAtTheLargestNumberStaysThere()
    {
        (Document document, List list) = NumberedList(3);
        list.Definition.Levels[0].StartAt = int.MaxValue;
        list.Definition.Levels[0].NumberStyle = NumberStyle.Ordinal;
        list.Definition.Levels[0].LevelText = "%1";

        Assert.All(document.Sections[0].Body.Paragraphs, p => Assert.Equal("2147483647th", p.ListLabel!.Text));
    }
}
