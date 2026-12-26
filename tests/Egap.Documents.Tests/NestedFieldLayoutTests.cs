namespace Egap.Documents.Tests;

/// <summary>Layout of fields within a field's code.</summary>
public sealed class NestedFieldLayoutTests
{
    private static double Where(bool separated)
    {
        Document document = new();
        Paragraph p = document.AddSection().Body.AddParagraph("x");
        p.Inlines.Add(new FieldStart(document));
        p.Inlines.Add(new Run(document, "= "));
        p.Inlines.Add(new FieldStart(document));
        p.Inlines.Add(new Run(document, "PAGE"));
        if (separated)
        {
            p.Inlines.Add(new FieldSeparator(document));
            p.Inlines.Add(new Run(document, "1"));
        }

        p.Inlines.Add(new FieldEnd(document));
        p.Inlines.Add(new Run(document, " + 1"));
        p.Inlines.Add(new FieldSeparator(document));
        p.Inlines.Add(new Run(document, "2"));
        p.Inlines.Add(new FieldEnd(document));
        Run after = new(document, "z");
        p.Inlines.Add(after);
        return document.Layout().GetTextRects(after)[0].Bounds.X;
    }

    [Fact]
    public void AFieldInAFieldsCodeShowsNothing() => Assert.Equal(Where(false), Where(true), 0.01);
}
