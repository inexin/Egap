using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Word's symbol fonts shown with Unicode characters where the font is not there.</summary>
public sealed class SymbolFontTests
{
    [Theory]
    [InlineData("Wingdings 2", '\uF052', "\u2611")]
    [InlineData("Wingdings 2", '\uF0A3', "\u25A1")]
    [InlineData("Wingdings 3", '\uF075', "\u25B6")]
    [InlineData("Webdings", '\uF06E', "\u2B24")]
    [InlineData("Webdings", '\uF021', "\U0001F577")]
    [InlineData("Wingdings", '\uF0FC', "\u2713")]
    public void EachSymbolFontHasItsOwnCharacters(string font, char code, string expected)
    {
        Assert.Equal(expected, SymbolFonts.Map(code.ToString(), font));
    }

    [Fact]
    public void APositionAfterACharacterOfTwoUnitsKeepsItsPlaceInTheRun()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("");
        Run run = paragraph.AddRun("a\uF021bc");
        run.Format.FontAscii = run.Format.FontHighAnsi = "Webdings";
        DocumentLayout layout = document.Layout(new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } });

        // In the laid-out text the symbol takes two units, so "b" is at index 3 and is the run's character 2.
        Assert.Equal((run, 2), LayoutInteraction.Locate(layout, new DocumentPosition(paragraph, 3)));
    }
}
