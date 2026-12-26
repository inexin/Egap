using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Carets, hit testing and selections on text the page draws turned or scaled.</summary>
public sealed class TurnedTextInteractionTests
{
    private static readonly LayoutOptions Isolated = new() { Fonts = new FontSettings { UseSystemFonts = false } };

    [Fact]
    public void TheCaretAndSelectionOfTurnedTextAreTurnedWithIt()
    {
        Document document = new();
        Paragraph anchor = document.AddSection().Body.AddParagraph("");
        Shape shape = anchor.Inlines.Add(new Shape(document, ShapeKind.Rectangle, 60, 200));
        shape.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, HorizontalOffset = 100, VerticalOffset = 200, Wrap = WrapMode.InFrontOfText };
        shape.TextOrientation = 90;
        Paragraph inside = shape.AddTextBox().AddParagraph("Turned words");

        DocumentLayout layout = document.Layout(Isolated);
        LayoutRect frame = new(100, 200, 60, 200);
        PageRect caret = layout.GetCaret(new DocumentPosition(inside, 6))!.Value;
        PageRect selected = Assert.Single(layout.GetSelectionRects(new DocumentPosition(inside, 0), new DocumentPosition(inside, 6)));

        foreach (LayoutRect shown in new[] { caret.Bounds, selected.Bounds })
        {
            Assert.InRange(shown.X, frame.X, frame.Right);
            Assert.InRange(shown.Bottom, frame.Y, frame.Bottom);
        }

        Assert.True(caret.Bounds.Width > caret.Bounds.Height);
        Assert.True(selected.Bounds.Height > selected.Bounds.Width);
        DocumentPosition hit = layout.HitTest(caret.Page, caret.Bounds.X + (caret.Bounds.Width / 2), caret.Bounds.Y + 0.5)!.Value;
        Assert.Equal((inside, 6), (hit.Paragraph, hit.Index));
    }

    [Fact]
    public void TheCaretOfScaledTextIsWhereTheTextShows()
    {
        Document document = new();
        ContentControl group = new(document) { Box = new BoxStyle(), Paging = new GroupPaging { ScaleToFit = true } };
        document.AddSection().Body.Blocks.Add(group);
        for (int i = 0; i < 80; i++)
        {
            group.AddParagraph("line of text");
        }

        Paragraph last = group.AddParagraph("last");
        DocumentLayout layout = document.Layout(Isolated);
        PageRect caret = layout.GetCaret(new DocumentPosition(last, 2))!.Value;

        Assert.Single(layout.Pages);
        Assert.InRange(caret.Bounds.Bottom, 72, 792 - 72 + 0.5);
        DocumentPosition hit = layout.HitTest(caret.Page, caret.Bounds.X, caret.Bounds.Y + (caret.Bounds.Height / 2))!.Value;
        Assert.Equal((last, 2), (hit.Paragraph, hit.Index));
    }
}
