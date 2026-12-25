using Egap.Documents.Layout;

using Xunit;

namespace Egap.Documents.Tests;

/// <summary>Carets and text rectangles in right-to-left text are where the text is.</summary>
public class RightToLeftCaretTests
{
    private const string Word = "אבגד";

    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void CaretsGoLeftThroughRightToLeftText()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph(Word);

        DocumentLayout layout = document.Layout(Isolated);
        double[] carets = [.. Enumerable.Range(0, Word.Length + 1).Select(i => layout.GetCaret(new DocumentPosition(paragraph, i))!.Value.Bounds.X)];

        for (int i = 1; i < carets.Length; i++)
        {
            Assert.True(carets[i] < carets[i - 1], $"caret {i} is at {carets[i]}, the one before at {carets[i - 1]}");
        }
    }

    [Fact]
    public void ALinksRectangleCoversItsOwnWord()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph(Word + " ");
        Hyperlink link = paragraph.AddHyperlink(Word, "https://example.com/");
        paragraph.AddRun(" " + Word);

        DocumentLayout layout = document.Layout(Isolated);
        LayoutRect rect = Assert.Single(layout.GetTextRects(link)).Bounds;
        LayoutRect first = layout.GetCaret(new DocumentPosition(paragraph, 0))!.Value.Bounds;
        LayoutRect last = layout.GetCaret(new DocumentPosition(paragraph, (Word.Length * 3) + 2))!.Value.Bounds;

        // Three words of the same length: the link is the middle one.
        Assert.True(rect.Width > 10, $"the link is {rect.Width} wide");
        Assert.Equal((first.X + last.X) / 2, rect.X + (rect.Width / 2), 1.0);
    }
}
