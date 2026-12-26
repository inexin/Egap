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


    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-30)]
    public void TextRectanglesHitsAndLinksOfARotatedShapeAreWhereItsTextIsDrawn(double degrees)
    {
        (DocumentLayout upright, Paragraph uprightText, Hyperlink uprightLink) = Lay(0);
        (DocumentLayout layout, Paragraph inside, Hyperlink link) = Lay(degrees);

        LayoutRect expected = Turned(Assert.Single(upright.GetTextRects(uprightLink)).Bounds);
        LayoutRect actual = Assert.Single(layout.GetTextRects(link)).Bounds;
        Assert.Equal(expected.X, actual.X, 0.01);
        Assert.Equal(expected.Y, actual.Y, 0.01);
        Assert.Equal(expected.Width, actual.Width, 0.01);
        Assert.Equal(expected.Height, actual.Height, 0.01);

        PageRect caret = layout.GetCaret(new DocumentPosition(inside, 3))!.Value;
        LayoutRect turnedCaret = Turned(upright.GetCaret(new DocumentPosition(uprightText, 3))!.Value.Bounds);
        Assert.Equal(turnedCaret.X, caret.Bounds.X, 0.01);
        Assert.Equal(turnedCaret.Y, caret.Bounds.Y, 0.01);
        DocumentPosition hit = layout.HitTest(caret.Page, caret.Bounds.X + (caret.Bounds.Width / 2), caret.Bounds.Y + (caret.Bounds.Height / 2))!.Value;
        Assert.Equal((inside, 3), (hit.Paragraph, hit.Index));

        // The bounds of a rectangle turned about the middle of the shape's frame, clockwise as the page is drawn.
        LayoutRect Turned(LayoutRect r)
        {
            (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
            double x = r.X + (r.Width / 2) - 200, y = r.Y + (r.Height / 2) - 230;
            double width = Math.Abs(r.Width * cos) + Math.Abs(r.Height * sin), height = Math.Abs(r.Width * sin) + Math.Abs(r.Height * cos);
            return new LayoutRect(200 + (x * cos) - (y * sin) - (width / 2), 230 + (x * sin) + (y * cos) - (height / 2), width, height);
        }
    }

    [Fact]
    public void TextAShapeDrawsUprightKeepsItsUprightRectangles()
    {
        // A shape read from DOCX is drawn from its markup, which turns the outline and leaves the text upright.
        (Document made, _) = RotatedShape(90);
        using MemoryStream stream = new();
        DocxFormat.Save(made, stream);
        stream.Position = 0;
        Document document = Document.Load(stream);
        Paragraph inside = document.Descendants<Shape>().Single().TextBox!.Descendants<Paragraph>().Single();

        DocumentLayout layout = document.Layout(Isolated);
        LayoutRect selected = Assert.Single(layout.GetSelectionRects(new DocumentPosition(inside, 0), new DocumentPosition(inside, 6))).Bounds;

        Assert.Equal(90, document.Descendants<Shape>().Single().Rotation);
        Assert.True(selected.Width > selected.Height);
        LineBox line = Assert.IsType<LineBox>(layout.FindBoxes(inside).First(b => b.Box is LineBox).Box);
        Assert.Equal(line.Bounds.Y, selected.Y, 0.01);
    }

    private static (Document Document, Hyperlink Link) RotatedShape(double degrees)
    {
        Document document = new();
        Paragraph anchor = document.AddSection().Body.AddParagraph("");
        Shape shape = anchor.Inlines.Add(new Shape(document, ShapeKind.Rectangle, 200, 60));
        shape.Floating = new FloatingPlacement { HorizontalAnchor = HorizontalAnchor.Page, VerticalAnchor = VerticalAnchor.Page, HorizontalOffset = 100, VerticalOffset = 200, Wrap = WrapMode.InFrontOfText };
        shape.Rotation = degrees;
        Hyperlink link = shape.AddTextBox().AddParagraph("In a ").AddHyperlink("turned shape", "https://example.com");
        return (document, link);
    }

    private static (DocumentLayout Layout, Paragraph Text, Hyperlink Link) Lay(double degrees)
    {
        (Document document, Hyperlink link) = RotatedShape(degrees);
        return (document.Layout(Isolated), link.Ancestors().OfType<Paragraph>().First(), link);
    }
}
