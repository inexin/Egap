using System.Globalization;
using System.Xml.Linq;

using Egap.Documents.Layout;
using Egap.Documents.NumberFormats;
using Egap.Documents.OfficeMath;
using Egap.Documents.Rtf;

namespace Egap.Documents.Tests;

/// <summary>How feature lists, tracked colours, table style text, month names and equations are read and written.</summary>
public sealed class EquationAndFormatReadingTests
{
    private const string Ns = "xmlns=\"http://www.w3.org/1998/Math/MathML\"";

    private static MathNode Read(string content) => MathMLReader.Read(XElement.Parse($"<math {Ns}>{content}</math>"));

    [Theory]
    [InlineData("liga=0, \n tnum")]
    [InlineData("liga=0\ntnum")]
    [InlineData("\t-liga\r\n+tnum ")]
    public void AFeatureListMayBeSpreadOverLinesAndTabs(string text)
    {
        FontFeatures features = FontFeatures.Parse(text);

        Assert.Equal([("liga", 0), ("tnum", 1)], features);
    }

    [Fact]
    public void BlankFeatureTextIsAnEmptySet() => Assert.Empty(FontFeatures.Parse("\t\n"));

    [Fact]
    public void ATrackedThemeColourIsNamedAsItShows()
    {
        Document document = new();
        Run run = document.AddSection().Body.AddParagraph().AddRun("text");
        DocumentColor color = DocumentColor.FromTheme(ThemeColor.Accent1, shade: 0.25, stored: new Egami.Pixels.Rgba8(47, 84, 150, 255));
        run.Format.Color = color;
        run.FormatRevision = new FormatRevision("Ann", null, new RunFormat());
        Egami.Pixels.Rgba8 shown = color.Resolve(document.Theme, default);

        string text = FormatChangeDescriber.Describe(run, run.FormatRevision);

        Assert.Contains($"RGB({shown.R},{shown.G},{shown.B})", text.Replace(" ", "", StringComparison.Ordinal).Replace(';', ','), StringComparison.Ordinal);
    }

    [Fact]
    public void TextInAContentControlInACellTakesTheTableStyle()
    {
        Document document = new();
        TableStyle style = document.Styles.AddTableStyle("Headed");
        style[TableStyleRegion.FirstRow].RunFormat.Bold = true;
        style.ParagraphFormat.SpaceAfter = 0;
        Table table = document.AddSection().Body.AddTable(2, 1);
        table.Style = style;
        ContentControl control = table.Rows[0].Cells[0].Blocks.Add(new ContentControl(document));
        Paragraph paragraph = control.Blocks.Add(new ContentControl(document)).AddParagraph();
        Run run = paragraph.AddRun("h");

        Assert.True(run.GetEffectiveFormat().Bold);
        Assert.Equal(0, paragraph.GetEffectiveFormat().SpaceAfter);
    }

    [Theory]
    [InlineData("fa-IR")]
    [InlineData("ar-SA")]
    public void MonthNamesAreThoseOfTheDatesCalendar(string name)
    {
        CultureInfo culture = CultureInfo.GetCultureInfo(name);
        DateTimeFormatInfo gregorian = (DateTimeFormatInfo)culture.DateTimeFormat.Clone();
        gregorian.Calendar = culture.OptionalCalendars.OfType<GregorianCalendar>().OrderBy(c => c.CalendarType == GregorianCalendarTypes.Localized ? 0 : 1).First();

        // 15 March 2023.
        string text = NumberFormatter.Format(FormatParser.Parse("mmmm")[0], 45000, culture, date1904: false);

        Assert.Equal(gregorian.MonthNames[2], text);
    }

    [Theory]
    [InlineData("<mo>(</mo><mi>x</mi><mo separator=\"true\">,</mo><mi>y</mi><mo separator=\"true\">;</mo><mi>z</mi><mo>)</mo>")]
    [InlineData("<mfenced separators=\",;\"><mi>x</mi><mi>y</mi><mi>z</mi></mfenced>")]
    public void DifferentSeparatorsStayAsWritten(string content)
    {
        Assert.Equal("(x,y;z)", UnicodeMath.Write(Read(content)).Replace(" ", "", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryPairOfMultiscriptsIsRead()
    {
        string text = UnicodeMath.Write(Read("<mmultiscripts><mi>R</mi><mi>i</mi><none/><none/><mi>j</mi><mi>k</mi><mi>l</mi><mprescripts/><mi>a</mi><mi>b</mi><mi>c</mi><mi>d</mi></mmultiscripts>"));

        Assert.All("Rijklabcd", c => Assert.Contains(c, text));
    }

    [Theory]
    [InlineData("box", "box")]
    [InlineData("updiagonalstrike", "updiagonalstrike")]
    [InlineData("top bottom horizontalstrike", "top bottom horizontalstrike")]
    [InlineData("circle downdiagonalstrike verticalstrike", "box verticalstrike downdiagonalstrike")]
    public void AnEnclosureKeepsItsNotation(string notation, string written)
    {
        MathNode tree = Read($"<menclose notation=\"{notation}\"><mi>x</mi></menclose>");

        XElement math = MathMLWriter.Write(tree);

        Assert.Equal(written, (string?)math.Descendants().Single(e => e.Name.LocalName == "menclose").Attribute("notation"));
    }

    [Theory]
    [InlineData("Infinity", null)]
    [InlineData("1E30", 1638f)]
    [InlineData("0.001", 1f)]
    public void AnEquationsSizeStaysWithinWordsRange(string value, float? expected)
    {
        Document document = new();
        Island island = new(document, IslandKind.Math, "docx", $"<m:oMath xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><m:r><w:rPr><w:sz w:val=\"{value}\"/></w:rPr><m:t>x</m:t></m:r></m:oMath>");
        document.AddSection().Body.AddParagraph().Inlines.Add(island);

        float? size = MathRendering.RunSize(MathIslands.Tree(island)!);

        Assert.Equal(expected, size);
    }

    [Theory]
    [InlineData(@"f\rquote (x)", "f’(x)")]
    [InlineData(@"a\endash b\emdash c\bullet \lquote d", "a–b—c•‘d")]
    public void RtfEquationsKeepSpecialCharacters(string body, string expected)
    {
        Document document = RtfFormat.Parse(@"{\rtf1\ansi {\mmath{\*\moMath{\mr " + body + @"}}}\par}", out _);

        Assert.Equal(expected, document.Descendants<Island>().Single().Text);
    }
}
