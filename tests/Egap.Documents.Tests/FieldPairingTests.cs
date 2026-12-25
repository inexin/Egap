using System.Text;

namespace Egap.Documents.Tests;

/// <summary>How field starts and ends are paired: what is a field, and the work it takes to find them.</summary>
public class FieldPairingTests
{
    [Fact]
    public void StartsWithoutEndsAreLookedForOnceAndNotEachToTheStorysEnd()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        for (int i = 0; i < 4000; i++)
        {
            paragraph.Inlines.Add(new FieldStart(document));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(document.GetFields());
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);
    }

    [Fact]
    public void AnEndAddedAfterALookThatFoundNoneIsSeen()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        FieldStart start = paragraph.Inlines.Add(new FieldStart(document));
        paragraph.AddRun("PAGE");
        Assert.Null(start.GetField());
        Assert.Null(start.GetField());

        paragraph.Inlines.Add(new FieldEnd(document));

        Assert.Equal(FieldKind.Page, start.GetField()!.Kind);
        Assert.Single(document.GetFields());
    }

    [Fact]
    public void FieldsNestedFarPastWordsLimitAreNotFields()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        List<FieldStart> starts = [];
        for (int i = 0; i < 100; i++)
        {
            starts.Add(paragraph.Inlines.Add(new FieldStart(document)));
        }

        for (int i = 0; i < 100; i++)
        {
            paragraph.Inlines.Add(new FieldEnd(document));
        }

        // The innermost 65: a field and up to 64 levels inside it.
        Assert.Equal(starts.Skip(35), document.GetFields().Select(f => f.Start));
        Assert.Null(starts[0].GetField());
        Assert.NotNull(starts[99].GetField());
    }

    [Theory]
    [InlineData(" DOCPROPERTY \"Company\" ", FieldKind.DocProperty)]
    [InlineData("=1+2", FieldKind.Formula)]
    [InlineData("  if\\x", FieldKind.If)]
    [InlineData("", FieldKind.Unknown)]
    [InlineData("PAGEANDSOMETHINGMUCHLONGERTHANANYKEYWORD", FieldKind.Unknown)]
    public void KindIsReadFromTheFirstWord(string code, FieldKind kind)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        FieldStart start = paragraph.Inlines.Add(new FieldStart(document));
        foreach (char c in code)
        {
            paragraph.AddRun(c.ToString());
        }

        paragraph.Inlines.Add(new FieldEnd(document));

        Assert.Equal(kind, start.GetField()!.Kind);
        Assert.Equal(kind, Field.KindOf(code));
    }
}
