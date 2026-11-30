using System.Globalization;

namespace Egap.Documents.Tests;

/// <summary>
/// Word's text for formatting changes. The nb-NO strings are Word 365's own (Revision.FormatDescription of the same change made
/// in a DOCX, with Word set to centimetres, and the balloons of its PDF export with markup), including its two spaces before
/// lengths. The en-US strings are Word's with its measurement unit set to inches, with the decimal point of en-US.
/// </summary>
public class FormatChangeDescriberTests
{
    private static readonly FormatDescriptionOptions Norwegian = new() { Culture = CultureInfo.GetCultureInfo("nb-NO") };
    private static readonly FormatDescriptionOptions American = new() { Culture = CultureInfo.GetCultureInfo("en-US") };

    private static string Run(Action<RunFormat> change, Action<RunFormat>? before = null, FormatDescriptionOptions? options = null)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        RunFormat format = new();
        change(format);
        Run run = paragraph.AddRun("text", format);
        RunFormat old = new();
        before?.Invoke(old);
        FormatRevision revision = new("Ann", null, old);
        run.FormatRevision = revision;
        return FormatChangeDescriber.Describe(run, revision, options ?? Norwegian);
    }

    private static string Para(Action<ParagraphFormat> change, Action<ParagraphFormat>? before = null, FormatDescriptionOptions? options = null)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("text");
        change(paragraph.Format);
        ParagraphFormat old = new();
        before?.Invoke(old);
        FormatRevision revision = new("Ann", null, old);
        paragraph.FormatRevision = revision;
        return FormatChangeDescriber.Describe(paragraph, revision, options ?? Norwegian);
    }

    [Theory]
    [InlineData("bold", "Formatted: Font: Bold")]
    [InlineData("italic", "Formatted: Font: Italic")]
    [InlineData("font", "Formatted: Font: (Default) Courier New")]
    [InlineData("font latin", "Formatted: Font: Arial")]
    [InlineData("size", "Formatted: Font: 16 pt")]
    [InlineData("dark red", "Formatted: Font color: Dark Red")]
    [InlineData("underline", "Formatted: Underline")]
    [InlineData("highlight", "Formatted: Highlight")]
    [InlineData("all caps", "Formatted: All caps")]
    [InlineData("strike", "Formatted: Strikethrough")]
    [InlineData("double strike", "Formatted: Double strikethrough")]
    [InlineData("small caps", "Formatted: Small caps")]
    [InlineData("superscript", "Formatted: Superscript")]
    [InlineData("subscript", "Formatted: Subscript")]
    [InlineData("scale", "Formatted: Character scale: 150%")]
    [InlineData("kerning", "Formatted: Kern at 12 pt")]
    [InlineData("language", "Formatted: German (Germany)")]
    [InlineData("norwegian", "Formatted: Norwegian (Bokmål)")]
    [InlineData("danish", "Formatted: Danish")]
    [InlineData("chinese", "Formatted: Chinese (Simplified, Mainland China)")]
    [InlineData("shading", "Formatted: Pattern: Clear (Yellow)")]
    [InlineData("outline", "Formatted: Outline")]
    [InlineData("shadow", "Formatted: Shadow")]
    [InlineData("emboss", "Formatted: Emboss")]
    [InlineData("double underline", "Formatted: Double underline")]
    [InlineData("wave heavy", "Formatted: Wave Heavy underline")]
    [InlineData("dot-dash", "Formatted: Dot-dash underline")]
    [InlineData("red", "Formatted: Font color: Red")]
    [InlineData("auto", "Formatted: Font color: Auto")]
    [InlineData("gray 15", "Formatted: Font color: Gray-15%")]
    [InlineData("lavender", "Formatted: Font color: Lavender")]
    public void ARunChangeIsDescribedAsWordDoes(string change, string expected)
    {
        Action<RunFormat> apply = change switch
        {
            "bold" => f => f.Bold = true,
            "italic" => f => f.Italic = true,
            "font" => f => f.FontName = "Courier New",
            "font latin" => f => f.FontAscii = f.FontHighAnsi = "Arial",
            "size" => f => f.Size = 16,
            "dark red" => f => f.Color = DocumentColor.FromHex("C00000"),
            "underline" => f => f.Underline = UnderlineStyle.Single,
            "highlight" => f => f.Highlight = HighlightColor.Yellow,
            "all caps" => f => f.AllCaps = true,
            "strike" => f => f.Strikethrough = true,
            "double strike" => f => f.DoubleStrikethrough = true,
            "small caps" => f => f.SmallCaps = true,
            "superscript" => f => f.VerticalPosition = VerticalTextPosition.Superscript,
            "subscript" => f => f.VerticalPosition = VerticalTextPosition.Subscript,
            "scale" => f => f.Scale = 150,
            "kerning" => f => f.Kerning = 12,
            "language" => f => f.Language = "de-DE",
            "norwegian" => f => f.Language = "nb-NO",
            "danish" => f => f.Language = "da-DK",
            "chinese" => f => f.Language = "zh-CN",
            "shading" => f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("FFFF00")),
            "outline" => f => f.Outline = true,
            "shadow" => f => f.Shadow = true,
            "emboss" => f => f.Emboss = true,
            "double underline" => f => f.Underline = UnderlineStyle.Double,
            "wave heavy" => f => f.Underline = UnderlineStyle.WavyHeavy,
            "dot-dash" => f => f.Underline = UnderlineStyle.DotDash,
            "red" => f => f.Color = DocumentColor.FromHex("FF0000"),
            "auto" => f => f.Color = DocumentColor.Auto,
            "gray 15" => f => f.Color = DocumentColor.FromHex("D9D9D9"),
            "lavender" => f => f.Color = DocumentColor.FromHex("CC99FF"),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Action<RunFormat>? before = change == "auto" ? f => f.Color = DocumentColor.FromHex("FF0000") : null;

        Assert.Equal(expected, Run(apply, before));
        Assert.Equal(expected, Run(apply, before, American));
    }

    [Fact]
    public void TurningARunPropertyOffSaysNot()
    {
        Assert.Equal("Formatted: Font: Not Bold", Run(f => f.Bold = false, f => f.Bold = true));
        Assert.Equal("Formatted: Font: Not Italic", Run(f => f.Italic = false, f => f.Italic = true));
        Assert.Equal("Formatted: No underline", Run(f => f.Underline = UnderlineStyle.None, f => f.Underline = UnderlineStyle.Single));
        Assert.Equal("Formatted: Not All caps", Run(f => f.AllCaps = false, f => f.AllCaps = true));
        Assert.Equal("Formatted: Not Hidden", Run(f => f.Hidden = false, f => f.Hidden = true));
        Assert.Equal("Formatted: Font: 9 pt", Run(f => f.Size = 9, f => f.Size = 14));
    }

    [Fact]
    public void SpacingAndPositionHaveTheirPointsWithWordsTwoSpaces()
    {
        Assert.Equal("Formatted: Expanded by  1,5 pt", Run(f => f.Spacing = 1.5));
        Assert.Equal("Formatted: Condensed by  0,5 pt", Run(f => f.Spacing = -0.5));
        Assert.Equal("Formatted: Raised by  3 pt", Run(f => f.Position = 3));
        Assert.Equal("Formatted: Lowered by  2 pt", Run(f => f.Position = -2));
        Assert.Equal("Formatted: Expanded by  1.5 pt", Run(f => f.Spacing = 1.5, options: American));
        Assert.Equal("Formatted: Condensed by  0.5 pt", Run(f => f.Spacing = -0.5, options: American));
    }

    [Fact]
    public void ACustomColourHasItsRedGreenAndBlueWithTheListSeparator()
    {
        Assert.Equal("Formatted: Font color: Custom Color(RGB(18;52;86))", Run(f => f.Color = DocumentColor.FromHex("123456")));
        Assert.Equal("Formatted: Font color: Custom Color(RGB(18,52,86))", Run(f => f.Color = DocumentColor.FromHex("123456"), options: American));
        Assert.Equal("Formatted: Font color: Custom Color(RGB(191;191;191))", Run(f => f.Color = DocumentColor.FromHex("BFBFBF")));
    }

    [Fact]
    public void ARunBorderHasNoSideName()
    {
        Assert.Equal("Formatted: Border: : (Single solid line,  0,5 pt Line width)", Run(f => f.Border = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"))));
    }

    [Fact]
    public void SeveralRunChangesComeInWordsOrder()
    {
        Assert.Equal("Formatted: Font: 14 pt, Bold, Italic, Underline, Font color: Blue", Run(f =>
        {
            f.Bold = true;
            f.Italic = true;
            f.Size = 14;
            f.Color = DocumentColor.FromHex("0070C0");
            f.Underline = UnderlineStyle.Single;
        }));

        Assert.Equal(
            "Formatted: Font: Courier New, 13 pt, Bold, Italic, Underline, Font color: Red, French (France), Strikethrough, Superscript, Small caps, Expanded by  1 pt, Raised by  2 pt, Pattern: Clear (Gray-15%), Highlight",
            Run(f =>
            {
                f.FontAscii = f.FontHighAnsi = "Courier New";
                f.Size = 13;
                f.Bold = true;
                f.Italic = true;
                f.Underline = UnderlineStyle.Single;
                f.Color = DocumentColor.FromHex("FF0000");
                f.Strikethrough = true;
                f.SmallCaps = true;
                f.Spacing = 1;
                f.Position = 2;
                f.Language = "fr-FR";
                f.Highlight = HighlightColor.Yellow;
                f.VerticalPosition = VerticalTextPosition.Superscript;
                f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("D9D9D9"));
            }));

        Assert.Equal("Formatted: Font: Not Bold, Not Italic, No underline, Not All caps", Run(
            f => { f.Bold = false; f.Italic = false; f.Underline = UnderlineStyle.None; f.AllCaps = false; },
            f => { f.Bold = true; f.Italic = true; f.Underline = UnderlineStyle.Single; f.AllCaps = true; }));
    }

    [Fact]
    public void ACharacterStyleIsNamed()
    {
        Document document = new();
        var strong = (CharacterStyle)document.Styles.AddBuiltIn(BuiltInStyle.Strong);
        Run run = document.AddSection().Body.AddParagraph().AddRun("strong words");
        run.Style = strong;
        FormatRevision revision = new("Ann", null, new RunFormat()) { StyleChanged = true };

        Assert.Equal("Formatted: Strong", FormatChangeDescriber.Describe(run, revision, Norwegian));
    }

    [Theory]
    [InlineData("centered", "Formatted: Centered")]
    [InlineData("justified", "Formatted: Justified")]
    [InlineData("right", "Formatted: Right")]
    [InlineData("left", "Formatted: Left")]
    [InlineData("distributed", "Formatted: Distributed")]
    [InlineData("before and after", "Formatted: Space Before:  18 pt, After:  18 pt")]
    [InlineData("before", "Formatted: Space Before:  6 pt")]
    [InlineData("after", "Formatted: Space After:  0 pt")]
    [InlineData("double", "Formatted: Line spacing:  Double")]
    [InlineData("single", "Formatted: Line spacing:  single")]
    [InlineData("exactly", "Formatted: Line spacing:  Exactly 14 pt")]
    [InlineData("at least", "Formatted: Line spacing:  At least 16 pt")]
    [InlineData("keep with next", "Formatted: Keep with next")]
    [InlineData("keep together", "Formatted: Keep lines together")]
    [InlineData("not keep with next", "Formatted: Don't keep with next")]
    [InlineData("widow off", "Formatted: No widow/orphan control")]
    [InlineData("contextual", "Formatted: Don't add space between paragraphs of the same style")]
    [InlineData("outline level", "Formatted: Level 2")]
    [InlineData("no hyphenation", "Formatted: Don't hyphenate")]
    [InlineData("page break", "Formatted: Page break before")]
    [InlineData("shading", "Formatted: Pattern: Clear (Yellow)")]
    [InlineData("shading solid", "Formatted: Pattern: Solid (100%) (Black)")]
    [InlineData("auto space", "Formatted")]
    [InlineData("right to left", "Formatted")]
    public void AParagraphChangeIsDescribedAsWordDoes(string change, string expected)
    {
        Action<ParagraphFormat> apply = change switch
        {
            "centered" => f => f.Alignment = ParagraphAlignment.Center,
            "justified" => f => f.Alignment = ParagraphAlignment.Justify,
            "right" => f => f.Alignment = ParagraphAlignment.Right,
            "left" => f => f.Alignment = ParagraphAlignment.Left,
            "distributed" => f => f.Alignment = ParagraphAlignment.Distribute,
            "before and after" => f => { f.SpaceBefore = 18; f.SpaceAfter = 18; }
            ,
            "before" => f => f.SpaceBefore = 6,
            "after" => f => f.SpaceAfter = 0,
            "double" => f => { f.LineSpacing = 2; f.LineSpacingRule = LineSpacingRule.Multiple; }
            ,
            "single" => f => { f.LineSpacing = 1; f.LineSpacingRule = LineSpacingRule.Multiple; }
            ,
            "exactly" => f => { f.LineSpacing = 14; f.LineSpacingRule = LineSpacingRule.Exactly; }
            ,
            "at least" => f => { f.LineSpacing = 16; f.LineSpacingRule = LineSpacingRule.AtLeast; }
            ,
            "keep with next" => f => f.KeepWithNext = true,
            "keep together" => f => f.KeepTogether = true,
            "not keep with next" => f => f.KeepWithNext = false,
            "widow off" => f => f.WidowControl = false,
            "contextual" => f => f.ContextualSpacing = true,
            "outline level" => f => f.OutlineLevel = 1,
            "no hyphenation" => f => f.SuppressAutoHyphens = true,
            "page break" => f => f.PageBreakBefore = true,
            "shading" => f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("FFFF00")),
            "shading solid" => f => f.Shading = new Shading(ShadingPattern.Solid, DocumentColor.Auto, DocumentColor.FromHex("000000")),
            "auto space" => f => f.SpaceBeforeAuto = true,
            "right to left" => f => f.Bidi = true,
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Action<ParagraphFormat>? before = change switch
        {
            "justified" => f => f.Alignment = ParagraphAlignment.Left,
            "left" => f => f.Alignment = ParagraphAlignment.Center,
            "after" => f => f.SpaceAfter = 8,
            "single" => f => { f.LineSpacing = 2; f.LineSpacingRule = LineSpacingRule.Multiple; }
            ,
            "not keep with next" => f => f.KeepWithNext = true,
            _ => null,
        };

        Assert.Equal(expected, Para(apply, before));
        Assert.Equal(expected, Para(apply, before, American));
    }

    [Fact]
    public void LineSpacingInLinesHasTheCulturesDecimalSeparator()
    {
        Assert.Equal("Formatted: Line spacing:  1,5 lines", Para(f => { f.LineSpacing = 1.5; f.LineSpacingRule = LineSpacingRule.Multiple; }));
        Assert.Equal("Formatted: Line spacing:  1.5 lines", Para(f => { f.LineSpacing = 1.5; f.LineSpacingRule = LineSpacingRule.Multiple; }, options: American));
        Assert.Equal("Formatted: Line spacing:  Multiple 1,15 li", Para(f => { f.LineSpacing = 1.15; f.LineSpacingRule = LineSpacingRule.Multiple; }));
        Assert.Equal("Formatted: Line spacing:  Multiple 1.15 li", Para(f => { f.LineSpacing = 1.15; f.LineSpacingRule = LineSpacingRule.Multiple; }, options: American));
    }

    [Fact]
    public void IndentsAreInCentimetresOrInches()
    {
        Assert.Equal("Formatted: Indent: Left:  1,27 cm, First line:  0,63 cm", Para(f => { f.LeftIndent = 36; f.FirstLineIndent = 18; }));
        Assert.Equal("Formatted: Indent: Left:  0.5\", First line:  0.25\"", Para(f => { f.LeftIndent = 36; f.FirstLineIndent = 18; }, options: American));
        Assert.Equal("Formatted: Indent: Left:  2,54 cm", Para(f => f.LeftIndent = 72));
        Assert.Equal("Formatted: Indent: Left:  1\"", Para(f => f.LeftIndent = 72, options: American));
        Assert.Equal("Formatted: Right:  1,27 cm", Para(f => f.RightIndent = 36));
        Assert.Equal("Formatted: Right:  0.5\"", Para(f => f.RightIndent = 36, options: American));
        Assert.Equal("Formatted: Indent: First line:  1,27 cm", Para(f => f.FirstLineIndent = 36));
        Assert.Equal("Formatted: Indent: Left:  0 cm", Para(f => f.LeftIndent = 0, f => f.LeftIndent = 36));
        Assert.Equal("Formatted: Indent: Left:  0\"", Para(f => f.LeftIndent = 0, f => f.LeftIndent = 36, American));
    }

    [Fact]
    public void AHangingIndentsLeftIsWhereTheHangingLinesStart()
    {
        Assert.Equal("Formatted: Indent: Left:  0,63 cm, Hanging:  0,63 cm", Para(f => { f.LeftIndent = 36; f.FirstLineIndent = -18; }));
        Assert.Equal("Formatted: Indent: Left:  0.25\", Hanging:  0.25\"", Para(f => { f.LeftIndent = 36; f.FirstLineIndent = -18; }, options: American));
    }

    [Fact]
    public void TabStopsAreListedWithTheirAlignmentAndRemovedOnesAfter()
    {
        Action<ParagraphFormat> two = f => f.TabStops = [new TabStop(144, TabAlignment.Right), new TabStop(288, TabAlignment.Decimal)];
        Assert.Equal("Formatted: Tab stops:  5,08 cm, Right +  10,16 cm, Decimal aligned", Para(two));
        Assert.Equal("Formatted: Tab stops:  2\", Right +  4\", Decimal aligned", Para(two, options: American));

        Action<ParagraphFormat> moved = f => f.TabStops = [new TabStop(108, TabAlignment.Left)];
        Action<ParagraphFormat> was = f => f.TabStops = [new TabStop(72, TabAlignment.Left)];
        Assert.Equal("Formatted: Tab stops:  3,81 cm, Left + Not at  2,54 cm", Para(moved, was));
        Assert.Equal("Formatted: Tab stops:  1.5\", Left + Not at  1\"", Para(moved, was, American));

        Action<ParagraphFormat> leader = f => f.TabStops = [new TabStop(216, TabAlignment.Center, TabLeader.Dot)];
        Assert.Equal("Formatted: Tab stops:  7,62 cm, Centered,Leader: …", Para(leader));
        Assert.Equal("Formatted: Tab stops:  3\", Centered,Leader: …", Para(leader, options: American));
    }

    [Fact]
    public void BordersNameTheirSideStyleColourAndWidth()
    {
        Assert.Equal("Formatted: Border: Bottom: (Single solid line,  0,5 pt Line width)", Para(f => f.BorderBottom = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"))));
        Border red = new(BorderStyle.Single, 1.5, DocumentColor.FromHex("FF0000"));
        Assert.Equal(
            "Formatted: Border: Top: (Single solid line, Red,  1,5 pt Line width), Bottom: (Single solid line, Red,  1,5 pt Line width), Left: (Single solid line, Red,  1,5 pt Line width), Right: (Single solid line, Red,  1,5 pt Line width)",
            Para(f => f.BorderTop = f.BorderBottom = f.BorderLeft = f.BorderRight = red));
        Assert.Equal("Formatted: Border: Top: (Single solid line, Auto,  0,5 pt Line width)", Para(f => f.BorderTop = new Border(BorderStyle.Single, 0.5)));
        Assert.Equal("Formatted: Border: Top: (Double solid lines, Blue,  0,75 pt Line width)", Para(f => f.BorderTop = new Border(BorderStyle.Double, 0.75, DocumentColor.FromHex("0070C0"))));
        Assert.Equal("Formatted: Border: Top: (Dotted,  1 pt Line width)", Para(f => f.BorderTop = new Border(BorderStyle.Dotted, 1, DocumentColor.FromHex("000000"))));
        Assert.Equal(
            "Formatted: Border: Top: (Dashed (large gap), Green,  2,25 pt Line width, From text:  4 pt Border spacing: )",
            Para(f => f.BorderTop = new Border(BorderStyle.Dashed, 2.25, DocumentColor.FromHex("00B050"), 4)));
        Assert.Equal(
            "Formatted: Border: Top: (Dashed (large gap), Green,  2.25 pt Line width, From text:  4 pt Border spacing: )",
            Para(f => f.BorderTop = new Border(BorderStyle.Dashed, 2.25, DocumentColor.FromHex("00B050"), 4), options: American));
        Assert.Equal("Formatted: Border: Top: (Thick,  3 pt Line width)", Para(f => f.BorderTop = new Border(BorderStyle.Thick, 3, DocumentColor.FromHex("000000"))));
        Assert.Equal("Formatted: Border: Top: (Shadowed Single solid line,  0,5 pt Line width)", Para(f => f.BorderTop = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"), 0, true)));
    }

    [Fact]
    public void PatternsNameTheirColours()
    {
        Assert.Equal("Formatted: Pattern: 10% (Black Foreground, White Background)", Para(f => f.Shading = new Shading(ShadingPattern.Percent, DocumentColor.FromHex("FFFFFF"), DocumentColor.FromHex("000000"), 10)));
        Assert.Equal("Formatted: Pattern: Clear (Custom Color(RGB(18;52;86)))", Para(f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("123456"))));
    }

    [Fact]
    public void SeveralParagraphChangesComeInWordsOrder()
    {
        Action<ParagraphFormat> all = f =>
        {
            f.Alignment = ParagraphAlignment.Center;
            f.LeftIndent = 36;
            f.RightIndent = 18;
            f.FirstLineIndent = -18;
            f.SpaceBefore = 12;
            f.SpaceAfter = 6;
            f.LineSpacing = 1.5;
            f.LineSpacingRule = LineSpacingRule.Multiple;
            f.KeepWithNext = true;
            f.KeepTogether = true;
            f.WidowControl = false;
            f.TabStops = [new TabStop(144, TabAlignment.Left)];
            f.BorderBottom = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"));
            f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("D9D9D9"));
            f.OutlineLevel = 0;
        };

        Assert.Equal(
            "Formatted: Centered, Level 1, Indent: Left:  0,63 cm, Hanging:  0,63 cm, Right:  0,63 cm, Space Before:  12 pt, After:  6 pt, Line spacing:  1,5 lines, No widow/orphan control, Keep with next, Keep lines together, Border: Bottom: (Single solid line,  0,5 pt Line width), Pattern: Clear (Gray-15%), Tab stops:  5,08 cm, Left",
            Para(all));
        Assert.Equal(
            "Formatted: Centered, Level 1, Indent: Left:  0.25\", Hanging:  0.25\", Right:  0.25\", Space Before:  12 pt, After:  6 pt, Line spacing:  1.5 lines, No widow/orphan control, Keep with next, Keep lines together, Border: Bottom: (Single solid line,  0.5 pt Line width), Pattern: Clear (Gray-15%), Tab stops:  2\", Left",
            Para(all, options: American));
    }

    [Fact]
    public void ParagraphStylesAreNamedAsWordShowsThem()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph heading = body.AddParagraph("Heading");
        heading.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading2);
        FormatRevision restyled = new("Ann", null, new ParagraphFormat()) { StyleChanged = true };
        Assert.Equal("Formatted: Heading 2", FormatChangeDescriber.Describe(heading, restyled, Norwegian));

        Paragraph centred = body.AddParagraph("Heading with direct formatting");
        centred.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Heading1);
        centred.Format.Alignment = ParagraphAlignment.Center;
        Assert.Equal("Formatted: Heading 1, Centered", FormatChangeDescriber.Describe(centred, restyled, Norwegian));

        Paragraph title = body.AddParagraph("A title");
        title.Style = (ParagraphStyle)document.Styles.AddBuiltIn(BuiltInStyle.Title);
        Assert.Equal("Formatted: Title", FormatChangeDescriber.Describe(title, restyled, Norwegian));
    }

    [Fact]
    public void ListsAreDescribedWithTheirLevelNumberingAndPositions()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List numbered = document.Lists.AddNumbered();
        List bulleted = document.Lists.AddBulleted();
        FormatRevision added = new("Ann", null, new ParagraphFormat());

        Paragraph first = body.AddParagraph("one");
        first.SetList(numbered);
        Assert.Equal(
            "Formatted: Numbered + Level: 1 + Numbering Style: 1, 2, 3, … + Start at: 1 + Alignment: Left + Aligned at:  0,63 cm + Indent at:  1,27 cm",
            FormatChangeDescriber.Describe(first, added, Norwegian));
        Assert.Equal(
            "Formatted: Numbered + Level: 1 + Numbering Style: 1, 2, 3, … + Start at: 1 + Alignment: Left + Aligned at:  0.25\" + Indent at:  0.5\"",
            FormatChangeDescriber.Describe(first, added, American));

        Paragraph second = body.AddParagraph("two");
        second.SetList(numbered, 1);
        Assert.Equal(
            "Formatted: Numbered + Level: 2 + Numbering Style: a, b, c, … + Start at: 1 + Alignment: Left + Aligned at:  1,9 cm + Indent at:  2,54 cm",
            FormatChangeDescriber.Describe(second, added, Norwegian));

        Paragraph third = body.AddParagraph("three");
        third.SetList(numbered, 2);
        Assert.Equal(
            "Formatted: Numbered + Level: 3 + Numbering Style: i, ii, iii, … + Start at: 1 + Alignment: Right + Aligned at:  3,49 cm + Indent at:  3,81 cm",
            FormatChangeDescriber.Describe(third, added, Norwegian));

        Paragraph bullet = body.AddParagraph("bullet");
        bullet.SetList(bulleted);
        Assert.Equal("Formatted: Bulleted + Level: 1 + Aligned at:  0,63 cm + Indent at:  1,27 cm", FormatChangeDescriber.Describe(bullet, added, Norwegian));
        Assert.Equal("Formatted: Bulleted + Level: 1 + Aligned at:  0.25\" + Indent at:  0.5\"", FormatChangeDescriber.Describe(bullet, added, American));

        Paragraph bullet2 = body.AddParagraph("bullet two");
        bullet2.SetList(bulleted, 1);
        Assert.Equal("Formatted: Bulleted + Level: 2 + Aligned at:  1,9 cm + Indent at:  2,54 cm", FormatChangeDescriber.Describe(bullet2, added, Norwegian));

        Paragraph removed = body.AddParagraph("no longer listed");
        FormatRevision unlisted = new("Ann", null, new ParagraphFormat { List = numbered, ListLevel = 0 });
        Assert.Equal("Formatted:  No bullets or numbering", FormatChangeDescriber.Describe(removed, unlisted, Norwegian));

        // Only the level changed: Word names nothing.
        FormatRevision level = new("Ann", null, new ParagraphFormat { List = numbered, ListLevel = 0 });
        Assert.Equal("Formatted", FormatChangeDescriber.Describe(second, level, Norwegian));
    }

    [Fact]
    public void RunPropertiesTurnedOffAreNamedAsWordNamesThem()
    {
        Assert.Equal("Formatted: Not Strikethrough", Run(f => f.Strikethrough = false, f => f.Strikethrough = true));
        Assert.Equal("Formatted: Not Double strikethrough", Run(f => f.DoubleStrikethrough = false, f => f.DoubleStrikethrough = true));
        Assert.Equal("Formatted: Not Small caps", Run(f => f.SmallCaps = false, f => f.SmallCaps = true));
        Assert.Equal("Formatted: Not Outline", Run(f => f.Outline = false, f => f.Outline = true));
        Assert.Equal("Formatted: Not Shadow", Run(f => f.Shadow = false, f => f.Shadow = true));
        Assert.Equal("Formatted: Not Emboss", Run(f => f.Emboss = false, f => f.Emboss = true));
        Assert.Equal("Formatted: Engrave", Run(f => f.Imprint = true));
        Assert.Equal("Formatted: Not Engrave", Run(f => f.Imprint = false, f => f.Imprint = true));
        Assert.Equal("Formatted: Hidden", Run(f => f.Hidden = true));
        Assert.Equal("Formatted: Not Highlight", Run(f => f.Highlight = HighlightColor.None, f => f.Highlight = HighlightColor.Yellow));
        Assert.Equal("Formatted", Run(f => f.Kerning = 0, f => f.Kerning = 12));
        Assert.Equal("Formatted: Not Superscript/ Subscript", Run(f => f.VerticalPosition = VerticalTextPosition.Baseline, f => f.VerticalPosition = VerticalTextPosition.Superscript));
        Assert.Equal("Formatted: Not Superscript/ Subscript", Run(f => f.VerticalPosition = VerticalTextPosition.Baseline, f => f.VerticalPosition = VerticalTextPosition.Subscript));
        Assert.Equal("Formatted: Not Expanded by / Condensed by ", Run(f => f.Spacing = 0, f => f.Spacing = 2));
        Assert.Equal("Formatted: Not Raised by / Lowered by ", Run(f => f.Position = 0, f => f.Position = 3));
        Assert.Equal("Formatted: Character scale: 100%", Run(f => f.Scale = 100, f => f.Scale = 150));
        Assert.Equal("Formatted: Pattern: Clear", Run(f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.Auto), f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("FFFF00"))));
        Assert.Equal("Formatted: Border: : (No border)", Run(f => f.Border = new Border(BorderStyle.None), f => f.Border = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"))));
    }

    [Fact]
    public void EveryRunPropertyComesInWordsOrder()
    {
        Assert.Equal(
            "Formatted: Font: Arial, Dotted underline, Font color: Blue, German (Germany), Strikethrough, Subscript, Shadow, Outline, Emboss, Small caps, Hidden, Character scale: 90%, Condensed by  1 pt, Lowered by  3 pt, Kern at 14 pt, Border: : (Single solid line, Red,  0,5 pt Line width), Highlight",
            Run(f =>
            {
                f.FontAscii = f.FontHighAnsi = "Arial";
                f.Strikethrough = true;
                f.DoubleStrikethrough = false;
                f.Shadow = true;
                f.Outline = true;
                f.Emboss = true;
                f.SmallCaps = true;
                f.Hidden = true;
                f.Scale = 90;
                f.Kerning = 14;
                f.Border = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("FF0000"));
                f.Highlight = HighlightColor.Yellow;
                f.Underline = UnderlineStyle.Dotted;
                f.Spacing = -1;
                f.Position = -3;
                f.VerticalPosition = VerticalTextPosition.Subscript;
                f.Language = "de-DE";
                f.Color = DocumentColor.FromHex("0070C0");
            }));
        Assert.Equal("Formatted: Engrave, Not Small caps, All caps, Hidden", Run(f => { f.AllCaps = true; f.Hidden = true; f.Imprint = true; f.SmallCaps = false; }, f => f.SmallCaps = true));
    }

    [Theory]
    [InlineData("F3F3F3", "Gray-5%")]
    [InlineData("E0E0E0", "Gray-12.5%")]
    [InlineData("CCCCCC", "Gray-20%")]
    [InlineData("A0A0A0", "Gray-37.5%")]
    [InlineData("606060", "Gray-62.5%")]
    [InlineData("0C0C0C", "Gray-95%")]
    [InlineData("666699", "Blue-Gray")]
    [InlineData("0066CC", "Ocean Blue")]
    [InlineData("CCCCFF", "Ice Blue")]
    [InlineData("FF8080", "Coral")]
    [InlineData("D8D8D8", "Custom Color(RGB(216;216;216))")]
    [InlineData("7F7F7F", "Custom Color(RGB(127;127;127))")]
    public void GreysAndOtherColoursHaveWordsNames(string hex, string name)
    {
        Assert.Equal("Formatted: Font color: " + name, Run(f => f.Color = DocumentColor.FromHex(hex)));
    }

    [Fact]
    public void ParagraphPropertiesTurnedBackAreNamedAsWordNamesThem()
    {
        Assert.Equal("Formatted: Widow/Orphan control", Para(f => f.WidowControl = true, f => f.WidowControl = false));
        Assert.Equal("Formatted: Don't keep lines together", Para(f => f.KeepTogether = false, f => f.KeepTogether = true));
        Assert.Equal("Formatted: No page break before", Para(f => f.PageBreakBefore = false, f => f.PageBreakBefore = true));
        Assert.Equal("Formatted: Hyphenate", Para(f => f.SuppressAutoHyphens = false, f => f.SuppressAutoHyphens = true));
        Assert.Equal("Formatted: Add space between paragraphs of the same style", Para(f => f.ContextualSpacing = false, f => f.ContextualSpacing = true));
        Assert.Equal("Formatted: Border: Top: (No border)", Para(f => f.BorderTop = new Border(BorderStyle.None), f => f.BorderTop = new Border(BorderStyle.Single, 0.5, DocumentColor.FromHex("000000"))));
        Assert.Equal("Formatted: Pattern: Clear", Para(f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.Auto), f => f.Shading = new Shading(ShadingPattern.Clear, DocumentColor.FromHex("FFFF00"))));
        Assert.Equal("Formatted: None", Para(f => f.OutlineLevel = 9, f => f.OutlineLevel = 0));
        Assert.Equal("Formatted: Right:  0 cm", Para(f => f.RightIndent = 0, f => f.RightIndent = 36));
        Assert.Equal("Formatted: Indent: First line:  0 cm", Para(f => f.FirstLineIndent = 0, f => f.FirstLineIndent = 18));
        Assert.Equal("Formatted: Indent: Hanging:  0,63 cm", Para(f => f.FirstLineIndent = -18));
        Assert.Equal("Formatted: Indent: Hanging:  0.25\"", Para(f => f.FirstLineIndent = -18, options: American));
    }

    [Fact]
    public void ParagraphFlagsComeInWordsOrder()
    {
        Assert.Equal(
            "Formatted: Right, Indent: Left:  0,63 cm, Space After:  4 pt, Don't add space between paragraphs of the same style, Line spacing:  Exactly 12 pt, No widow/orphan control, Page break before, Keep with next, Keep lines together, Suppress line numbers, Don't hyphenate, Don't swap indents on facing pages, Tab stops:  3,53 cm, Bar",
            Para(f =>
            {
                f.Alignment = ParagraphAlignment.Right;
                f.ContextualSpacing = true;
                f.SuppressAutoHyphens = true;
                f.PageBreakBefore = true;
                f.KeepTogether = true;
                f.KeepWithNext = true;
                f.WidowControl = false;
                f.SpaceAfter = 4;
                f.LeftIndent = 18;
                f.Bidi = true;
                f.LineSpacing = 12;
                f.LineSpacingRule = LineSpacingRule.Exactly;
                f.MirrorIndents = true;
                f.SuppressLineNumbers = true;
                f.TabStops = [new TabStop(100, TabAlignment.Bar)];
            }));
    }

    [Fact]
    public void AListComesAfterTheSpacing()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("List and more.");
        paragraph.SetList(document.Lists.AddNumbered());
        paragraph.Format.Alignment = ParagraphAlignment.Center;
        paragraph.Format.KeepWithNext = true;
        paragraph.Format.SpaceBefore = 6;
        FormatRevision revision = new("Ann", null, new ParagraphFormat());

        Assert.Equal(
            "Formatted: Centered, Space Before:  6 pt, Numbered + Level: 1 + Numbering Style: 1, 2, 3, … + Start at: 1 + Alignment: Left + Aligned at:  0,63 cm + Indent at:  1,27 cm, Keep with next",
            FormatChangeDescriber.Describe(paragraph, revision, Norwegian));
    }

    [Theory]
    [InlineData(BorderStyle.DotDash, "Dash dot")]
    [InlineData(BorderStyle.DotDotDash, "Dash dot dot")]
    [InlineData(BorderStyle.Triple, "Triple solid lines")]
    [InlineData(BorderStyle.ThinThickSmallGap, "Thin-thick small gap")]
    [InlineData(BorderStyle.ThickThinMediumGap, "Thick-thin medium gap")]
    [InlineData(BorderStyle.ThinThickThinLargeGap, "Thin-thick-thin large gap")]
    [InlineData(BorderStyle.Wave, "Single wavy")]
    [InlineData(BorderStyle.DoubleWave, "Double wavy")]
    [InlineData(BorderStyle.DashSmallGap, "Dashed (small gap)")]
    [InlineData(BorderStyle.DashDotStroked, "Dash dot (stroked)")]
    [InlineData(BorderStyle.ThreeDEmboss, "Emboss 3D")]
    [InlineData(BorderStyle.ThreeDEngrave, "Engrave 3D")]
    [InlineData(BorderStyle.Outset, "Outset")]
    [InlineData(BorderStyle.Inset, "Inset")]
    public void BorderStylesHaveWordsNames(BorderStyle style, string name)
    {
        Assert.Equal($"Formatted: Border: Bottom: ({name},  1,5 pt Line width)", Para(f => f.BorderBottom = new Border(style, 1.5, DocumentColor.FromHex("000000"))));
    }

    [Theory]
    [InlineData(TabLeader.Dot, "Formatted: Tab stops:  5,08 cm, Right,Leader: …")]
    [InlineData(TabLeader.Hyphen, "Formatted: Tab stops:  5,08 cm, Right,Leader: ---")]
    [InlineData(TabLeader.Underscore, "Formatted: Tab stops:  5,08 cm, Right,Leader: ___")]
    [InlineData(TabLeader.Heavy, "Formatted: Tab stops:  5,08 cm, Right,Heavy")]
    [InlineData(TabLeader.MiddleDot, "Formatted: Tab stops:  5,08 cm, Right")]
    public void TabLeadersAreWrittenAsWordWritesThem(TabLeader leader, string expected)
    {
        Assert.Equal(expected, Para(f => f.TabStops = [new TabStop(144, TabAlignment.Right, leader)]));
    }

    [Theory]
    [InlineData(NumberStyle.UpperRoman, "Numbered + Level: 1 + Numbering Style: I, II, III, … + Start at: 3")]
    [InlineData(NumberStyle.UpperLetter, "Numbered + Level: 1 + Numbering Style: A, B, C, … + Start at: 3")]
    [InlineData(NumberStyle.Ordinal, "Numbered + Level: 1 + Numbering Style: 1st, 2nd, 3rd … + Start at: 3")]
    [InlineData(NumberStyle.CardinalText, "Numbered + Level: 1 + Numbering Style: One, Two, Three … + Start at: 3")]
    [InlineData(NumberStyle.OrdinalText, "Numbered + Level: 1 + Numbering Style: First, Second, Third … + Start at: 3")]
    [InlineData(NumberStyle.DecimalZero, "Numbered + Level: 1 + Numbering Style: 01, 02, 03, … + Start at: 3")]
    public void NumberStylesAreWrittenAsWordWritesThem(NumberStyle style, string expected)
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[0].NumberStyle = style;
        list.Definition.Levels[0].StartAt = 3;
        Paragraph paragraph = document.AddSection().Body.AddParagraph("numbered");
        paragraph.SetList(list);

        Assert.Equal(
            "Formatted: " + expected + " + Alignment: Left + Aligned at:  0,63 cm + Indent at:  1,27 cm",
            FormatChangeDescriber.Describe(paragraph, new FormatRevision("Ann", null, new ParagraphFormat()), Norwegian));
    }

    [Fact]
    public void ALevelWithoutNumbersCountsAsBulleted()
    {
        Document document = new();
        List list = document.Lists.AddNumbered();
        list.Definition.Levels[0].NumberStyle = NumberStyle.None;
        Paragraph paragraph = document.AddSection().Body.AddParagraph("no number");
        paragraph.SetList(list);

        Assert.Equal(
            "Formatted: Bulleted + Level: 1 + Aligned at:  0,63 cm + Indent at:  1,27 cm",
            FormatChangeDescriber.Describe(paragraph, new FormatRevision("Ann", null, new ParagraphFormat()), Norwegian));
    }

    [Theory]
    [InlineData(BuiltInStyle.Heading3, "Heading 3")]
    [InlineData(BuiltInStyle.Heading9, "Heading 9")]
    [InlineData(BuiltInStyle.Subtitle, "Subtitle")]
    [InlineData(BuiltInStyle.Quote, "Quote")]
    [InlineData(BuiltInStyle.ListParagraph, "List Paragraph")]
    [InlineData(BuiltInStyle.Caption, "Caption")]
    [InlineData(BuiltInStyle.NoSpacing, "No Spacing")]
    [InlineData(BuiltInStyle.Header, "Header")]
    [InlineData(BuiltInStyle.Footer, "Footer")]
    [InlineData(BuiltInStyle.FootnoteText, "Footnote Text")]
    [InlineData(BuiltInStyle.EndnoteText, "Endnote Text")]
    [InlineData(BuiltInStyle.CommentText, "Comment Text")]
    [InlineData(BuiltInStyle.HtmlPreformatted, "HTML Preformatted")]
    [InlineData(BuiltInStyle.Toc1, "TOC 1")]
    [InlineData(BuiltInStyle.Toc5, "TOC 5")]
    public void BuiltInParagraphStylesHaveWordsNames(BuiltInStyle builtIn, string name)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("styled");
        paragraph.Style = (ParagraphStyle)document.Styles.AddBuiltIn(builtIn);

        Assert.Equal("Formatted: " + name, FormatChangeDescriber.Describe(paragraph, new FormatRevision("Ann", null, new ParagraphFormat()) { StyleChanged = true }, Norwegian));
    }

    [Theory]
    [InlineData(BuiltInStyle.Emphasis, "Emphasis")]
    [InlineData(BuiltInStyle.Hyperlink, "Hyperlink")]
    [InlineData(BuiltInStyle.FootnoteReference, "Footnote Reference")]
    [InlineData(BuiltInStyle.CommentReference, "Comment Reference")]
    public void BuiltInCharacterStylesHaveWordsNames(BuiltInStyle builtIn, string name)
    {
        Document document = new();
        Run run = document.AddSection().Body.AddParagraph().AddRun("styled");
        run.Style = (CharacterStyle)document.Styles.AddBuiltIn(builtIn);

        Assert.Equal("Formatted: " + name, FormatChangeDescriber.Describe(run, new FormatRevision("Ann", null, new RunFormat()) { StyleChanged = true }, Norwegian));
    }

    [Fact]
    public void TheUnitFollowsTheCulturesRegionUnlessSet()
    {
        Assert.Equal(DescriptionUnit.Centimeters, Norwegian.EffectiveUnit);
        Assert.Equal(DescriptionUnit.Inches, American.EffectiveUnit);
        Assert.Equal(DescriptionUnit.Centimeters, new FormatDescriptionOptions { Culture = CultureInfo.GetCultureInfo("en-GB") }.EffectiveUnit);
        FormatDescriptionOptions inches = Norwegian with { Unit = DescriptionUnit.Inches };
        Assert.Equal("Formatted: Indent: Left:  0,5\"", Para(f => f.LeftIndent = 36, options: inches));
    }
}
