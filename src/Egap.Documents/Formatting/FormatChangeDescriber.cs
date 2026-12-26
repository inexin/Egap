using System.Globalization;

using Egami.Pixels;

namespace Egap.Documents;

/// <summary>The unit Word gives lengths in when it describes a formatting change.</summary>
internal enum DescriptionUnit
{
    /// <summary>Centimetres, as "1,27 cm".</summary>
    Centimeters,

    /// <summary>Inches, as <c>0.5"</c>.</summary>
    Inches,
}

/// <summary>
/// How <see cref="FormatChangeDescriber"/> writes numbers: the culture whose decimal and list separators it uses, and the unit
/// for lengths (by default centimetres where the culture's region is metric, inches elsewhere). Word takes both from the
/// machine (its regional settings and its measurement unit option); the words stay English, as in Word's English interface.
/// </summary>
internal sealed record FormatDescriptionOptions
{
    /// <summary>The culture for the decimal separator and the list separator (in custom colours), and the default unit.</summary>
    public CultureInfo Culture { get; init; } = CultureInfo.CurrentCulture;

    /// <summary>The unit for lengths, or null for the culture's: centimetres where its region is metric.</summary>
    public DescriptionUnit? Unit { get; init; }

    /// <summary>The unit lengths are given in.</summary>
    internal DescriptionUnit EffectiveUnit => Unit ?? (IsMetric(Culture) ? DescriptionUnit.Centimeters : DescriptionUnit.Inches);

    private static bool IsMetric(CultureInfo culture)
    {
        if (string.IsNullOrEmpty(culture.Name))
        {
            return true;
        }

        try
        {
            return new RegionInfo(culture.Name).IsMetric;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}

/// <summary>
/// Word's text for a tracked formatting change, as its balloons and <c>Revision.FormatDescription</c> give it: "Formatted: "
/// and the new value of each property the change touched, such as <c>Formatted: Font: 14 pt, Bold, Font color: Blue</c>, or
/// "Formatted" alone when none of them is one Word names. Wording, order, separators and spacing (Word puts two spaces before
/// most lengths) are Word's, measured from Word 365's own descriptions of changes to each property.
/// </summary>
internal static class FormatChangeDescriber
{
    /// <summary>Word's names for the colours it names; any other colour is a custom colour with its red, green and blue.</summary>
    private static readonly Dictionary<uint, string> ColorNames = new()
    {
        [0x000000] = "Black",
        [0xFFFFFF] = "White",
        [0xC00000] = "Dark Red",
        [0xFF0000] = "Red",
        [0xFFC000] = "Orange",
        [0xFFFF00] = "Yellow",
        [0x92D050] = "Light Green",
        [0x00B050] = "Green",
        [0x00B0F0] = "Light Blue",
        [0x0070C0] = "Blue",
        [0x002060] = "Dark Blue",
        [0x7030A0] = "Purple",
        [0x0000FF] = "Blue",
        [0x00FF00] = "Bright Green",
        [0x00FFFF] = "Turquoise",
        [0xFF00FF] = "Pink",
        [0x800000] = "Dark Red",
        [0x008000] = "Green",
        [0x000080] = "Dark Blue",
        [0x808000] = "Dark Yellow",
        [0x800080] = "Violet",
        [0x008080] = "Teal",
        [0x808080] = "Gray",
        [0xC0C0C0] = "Light Gray",
        [0xD9D9D9] = "Gray-15%",
        [0xA6A6A6] = "Gray-35%",
        [0x595959] = "Gray-65%",
        [0x404040] = "Gray-75%",
        [0x262626] = "Gray-85%",
        [0x993300] = "Brown",
        [0x333300] = "Olive Green",
        [0x003300] = "Dark Green",
        [0x003366] = "Dark Teal",
        [0x333399] = "Indigo",
        [0x333333] = "Dark Gray",
        [0xFF6600] = "Orange",
        [0xFF9900] = "Light Orange",
        [0x99CC00] = "Lime",
        [0x339966] = "Sea Green",
        [0x33CCCC] = "Aqua",
        [0x3366FF] = "Light Blue",
        [0x969696] = "Gray",
        [0xFFCC00] = "Gold",
        [0xFF99CC] = "Rose",
        [0xFFCC99] = "Tan",
        [0xFFFF99] = "Light Yellow",
        [0xCCFFCC] = "Light Green",
        [0xCCFFFF] = "Light Turquoise",
        [0x99CCFF] = "Pale Blue",
        [0xCC99FF] = "Lavender",
        [0xF3F3F3] = "Gray-5%",
        [0xE6E6E6] = "Gray-10%",
        [0xE0E0E0] = "Gray-12.5%",
        [0xCCCCCC] = "Gray-20%",
        [0xB3B3B3] = "Gray-30%",
        [0xA0A0A0] = "Gray-37.5%",
        [0x999999] = "Gray-40%",
        [0x8C8C8C] = "Gray-45%",
        [0x737373] = "Gray-55%",
        [0x666666] = "Gray-60%",
        [0x606060] = "Gray-62.5%",
        [0x4C4C4C] = "Gray-70%",
        [0x202020] = "Gray-87.5%",
        [0x191919] = "Gray-90%",
        [0x0C0C0C] = "Gray-95%",
        [0x666699] = "Blue-Gray",
        [0x0066CC] = "Ocean Blue",
        [0xCCCCFF] = "Ice Blue",
        [0xFF8080] = "Coral",
    };

    /// <summary>Word's names for languages where they differ from .NET's English names.</summary>
    private static readonly Dictionary<string, string> LanguageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nb-NO"] = "Norwegian (Bokmål)",
        ["nn-NO"] = "Norwegian (Nynorsk)",
        ["da-DK"] = "Danish",
        ["ja-JP"] = "Japanese",
        ["zh-CN"] = "Chinese (Simplified, Mainland China)",
    };

    /// <summary>The text for a formatting change to <paramref name="run"/>.</summary>
    public static string Describe(Run run, FormatRevision revision, FormatDescriptionOptions? options = null)
    {
        Writer w = new(options ?? new FormatDescriptionOptions(), run.Document.Theme);
        RunFormat old = revision.OldFormat as RunFormat ?? new RunFormat();
        RunFormat now = run.Format;
        ResolvedRunFormat shown = run.GetEffectiveFormat();
        List<string> items = [];
        if (revision.StyleChanged)
        {
            items.Add(UiName(run.Style?.Name ?? "Default Paragraph Font"));
        }

        DescribeRun(old, now, shown, w, items);
        return Join(items);
    }

    /// <summary>The text for a formatting change to <paramref name="paragraph"/> (its paragraph properties, not its mark's).</summary>
    public static string Describe(Paragraph paragraph, FormatRevision revision, FormatDescriptionOptions? options = null)
    {
        Writer w = new(options ?? new FormatDescriptionOptions(), paragraph.Document.Theme);
        ParagraphFormat old = revision.OldFormat as ParagraphFormat ?? new ParagraphFormat();
        ParagraphFormat now = paragraph.Format;
        ResolvedParagraphFormat shown = paragraph.GetEffectiveFormat();
        List<string> items = [];
        if (revision.StyleChanged)
        {
            items.Add(UiName(paragraph.Style?.Name ?? "Normal"));
        }

        DescribeParagraph(old, now, shown, w, items);
        return Join(items);
    }

    private static string Join(List<string> items)
    {
        return items.Count == 0 ? "Formatted" : "Formatted: " + string.Join(", ", items);
    }

    private static bool Changed<T>(T old, T now)
    {
        return !EqualityComparer<T>.Default.Equals(old, now);
    }

    // Whether an on/off property changed as Word sees it: a property set to its default where it was not set before (such as
    // "not double strikethrough" over nothing) is no change, so Word says nothing of it.
    private static bool Changed(bool? old, bool? now, bool fallback)
    {
        return old != now && !(old is null && now == fallback);
    }

    private static void DescribeRun(RunFormat old, RunFormat now, ResolvedRunFormat shown, Writer w, List<string> items)
    {
        // Word's Font group comes first, after "Font: ": the font, the size, bold and italic.
        List<string> font = [];
        if (Changed(old.FontAscii, now.FontAscii) || Changed(old.ThemeFontAscii, now.ThemeFontAscii))
        {
            bool allScripts = Changed(old.FontEastAsia, now.FontEastAsia) || Changed(old.FontComplexScript, now.FontComplexScript);
            font.Add((allScripts ? "(Default) " : "") + shown.FontAscii);
        }

        if (Changed(old.Size, now.Size))
        {
            font.Add(w.Points(shown.Size));
        }

        if (Changed(old.Bold, now.Bold, false))
        {
            font.Add(shown.Bold ? "Bold" : "Not Bold");
        }

        if (Changed(old.Italic, now.Italic, false))
        {
            font.Add(shown.Italic ? "Italic" : "Not Italic");
        }

        if (font.Count > 0)
        {
            font[0] = "Font: " + font[0];
            items.AddRange(font);
        }

        if (Changed(old.Underline, now.Underline))
        {
            items.Add(Underline(shown.Underline));
        }

        if (Changed(old.Color, now.Color))
        {
            items.Add("Font color: " + w.Color(shown.Color));
        }

        if (Changed(old.Language, now.Language) && shown.Language is { } language)
        {
            items.Add(LanguageName(language));
        }

        Toggle(old.Strikethrough, now.Strikethrough, shown.Strikethrough, "Strikethrough");
        Toggle(old.DoubleStrikethrough, now.DoubleStrikethrough, shown.DoubleStrikethrough, "Double strikethrough");
        if (Changed(old.VerticalPosition, now.VerticalPosition))
        {
            items.Add(shown.VerticalPosition switch
            {
                VerticalTextPosition.Superscript => "Superscript",
                VerticalTextPosition.Subscript => "Subscript",
                _ => "Not Superscript/ Subscript",
            });
        }

        Toggle(old.Shadow, now.Shadow, shown.Shadow, "Shadow");
        Toggle(old.Outline, now.Outline, shown.Outline, "Outline");
        Toggle(old.Emboss, now.Emboss, shown.Emboss, "Emboss");
        Toggle(old.Imprint, now.Imprint, shown.Imprint, "Engrave");
        Toggle(old.SmallCaps, now.SmallCaps, shown.SmallCaps, "Small caps");
        Toggle(old.AllCaps, now.AllCaps, shown.AllCaps, "All caps");
        Toggle(old.Hidden, now.Hidden, shown.Hidden, "Hidden");
        if (Changed(old.Scale, now.Scale))
        {
            items.Add("Character scale: " + w.Number(shown.Scale) + "%");
        }

        if (Changed(old.Spacing, now.Spacing))
        {
            items.Add(shown.Spacing switch
            {
                > 0 => "Expanded by " + w.SpacedPoints(shown.Spacing),
                < 0 => "Condensed by " + w.SpacedPoints(-shown.Spacing),
                _ => "Not Expanded by / Condensed by ",
            });
        }

        if (Changed(old.Position, now.Position))
        {
            items.Add(shown.Position switch
            {
                > 0 => "Raised by " + w.SpacedPoints(shown.Position),
                < 0 => "Lowered by " + w.SpacedPoints(-shown.Position),
                _ => "Not Raised by / Lowered by ",
            });
        }

        if (Changed(old.Kerning, now.Kerning) && shown.Kerning > 0)
        {
            // Kerning turned off is not named.
            items.Add("Kern at " + w.Points(shown.Kerning));
        }

        if (Changed(old.Border, now.Border))
        {
            items.Add("Border: : " + w.Border(shown.Border));
        }

        if (Changed(old.Shading, now.Shading))
        {
            items.Add("Pattern: " + w.Shading(shown.Shading));
        }

        if (Changed(old.Highlight, now.Highlight))
        {
            items.Add(shown.Highlight == HighlightColor.None ? "Not Highlight" : "Highlight");
        }

        void Toggle(bool? before, bool? after, bool value, string name)
        {
            if (Changed(before, after, false))
            {
                items.Add(value ? name : "Not " + name);
            }
        }
    }

    private static void DescribeParagraph(ParagraphFormat old, ParagraphFormat now, ResolvedParagraphFormat shown, Writer w, List<string> items)
    {
        if (Changed(old.Alignment, now.Alignment))
        {
            items.Add(shown.Alignment switch
            {
                ParagraphAlignment.Center => "Centered",
                ParagraphAlignment.Right => "Right",
                ParagraphAlignment.Justify => "Justified",
                ParagraphAlignment.Distribute => "Distributed",
                _ => "Left",
            });
        }

        if (Changed(old.OutlineLevel, now.OutlineLevel))
        {
            items.Add(shown.OutlineLevel is >= 0 and < 9 ? "Level " + (shown.OutlineLevel + 1).ToString(CultureInfo.InvariantCulture) : "None");
        }

        // The indents: "Indent: " before the left and first-line ones; Word's left indent is where a hanging line starts.
        List<string> indent = [];
        bool firstChanged = Changed(old.FirstLineIndent, now.FirstLineIndent);
        if (Changed(old.LeftIndent, now.LeftIndent))
        {
            indent.Add("Left: " + w.SpacedLength(shown.LeftIndent + Math.Min(0, shown.FirstLineIndent)));
        }

        if (firstChanged)
        {
            indent.Add(shown.FirstLineIndent < 0 ? "Hanging: " + w.SpacedLength(-shown.FirstLineIndent) : "First line: " + w.SpacedLength(shown.FirstLineIndent));
        }

        if (indent.Count > 0)
        {
            indent[0] = "Indent: " + indent[0];
            items.AddRange(indent);
        }

        if (Changed(old.RightIndent, now.RightIndent))
        {
            items.Add("Right: " + w.SpacedLength(shown.RightIndent));
        }

        List<string> space = [];
        if (Changed(old.SpaceBefore, now.SpaceBefore))
        {
            space.Add("Before: " + w.SpacedPoints(shown.SpaceBefore));
        }

        if (Changed(old.SpaceAfter, now.SpaceAfter))
        {
            space.Add("After: " + w.SpacedPoints(shown.SpaceAfter));
        }

        if (space.Count > 0)
        {
            space[0] = "Space " + space[0];
            items.AddRange(space);
        }

        if (Changed(old.List, now.List))
        {
            items.Add(ListText(shown, w));
        }

        if (Changed(old.ContextualSpacing, now.ContextualSpacing, false))
        {
            items.Add(shown.ContextualSpacing ? "Don't add space between paragraphs of the same style" : "Add space between paragraphs of the same style");
        }

        if (Changed(old.LineSpacing, now.LineSpacing) || Changed(old.LineSpacingRule, now.LineSpacingRule))
        {
            items.Add("Line spacing:  " + w.LineSpacing(shown.LineSpacing, shown.LineSpacingRule));
        }

        if (Changed(old.WidowControl, now.WidowControl, true))
        {
            items.Add(shown.WidowControl ? "Widow/Orphan control" : "No widow/orphan control");
        }

        if (Changed(old.PageBreakBefore, now.PageBreakBefore, false))
        {
            items.Add(shown.PageBreakBefore ? "Page break before" : "No page break before");
        }

        if (Changed(old.KeepWithNext, now.KeepWithNext, false))
        {
            items.Add(shown.KeepWithNext ? "Keep with next" : "Don't keep with next");
        }

        if (Changed(old.KeepTogether, now.KeepTogether, false))
        {
            items.Add(shown.KeepTogether ? "Keep lines together" : "Don't keep lines together");
        }

        if (Changed(old.SuppressLineNumbers, now.SuppressLineNumbers, false))
        {
            items.Add(shown.SuppressLineNumbers ? "Suppress line numbers" : "Don't suppress line numbers");
        }

        if (Changed(old.SuppressAutoHyphens, now.SuppressAutoHyphens, false))
        {
            items.Add(shown.SuppressAutoHyphens ? "Don't hyphenate" : "Hyphenate");
        }

        if (Changed(old.MirrorIndents, now.MirrorIndents, false))
        {
            // Word's words for mirrored indents, measured as such.
            items.Add(shown.MirrorIndents ? "Don't swap indents on facing pages" : "Swap indents on facing pages");
        }

        List<string> borders = [];
        Side("Top", old.BorderTop, now.BorderTop, shown.BorderTop);
        Side("Bottom", old.BorderBottom, now.BorderBottom, shown.BorderBottom);
        Side("Left", old.BorderLeft, now.BorderLeft, shown.BorderLeft);
        Side("Right", old.BorderRight, now.BorderRight, shown.BorderRight);
        Side("Between", old.BorderBetween, now.BorderBetween, shown.BorderBetween);
        Side("Bar", old.BorderBar, now.BorderBar, shown.BorderBar);
        if (borders.Count > 0)
        {
            borders[0] = "Border: " + borders[0];
            items.AddRange(borders);
        }

        if (Changed(old.Shading, now.Shading))
        {
            items.Add("Pattern: " + w.Shading(shown.Shading));
        }

        if (!(old.TabStops ?? []).SequenceEqual(now.TabStops ?? []))
        {
            IReadOnlyList<TabStop> before = old.TabStops ?? [];
            IReadOnlyList<TabStop> after = now.TabStops ?? [];
            List<string> tabs = [];
            foreach (TabStop tab in after.Where(t => !before.Contains(t)).OrderBy(t => t.Position))
            {
                tabs.Add(w.SpacedLength(tab.Position) + ", " + TabAlignmentName(tab.Alignment) + TabLeaderText(tab.Leader));
            }

            foreach (TabStop tab in before.Where(t => !after.Any(a => a.Position == t.Position)).OrderBy(t => t.Position))
            {
                tabs.Add("Not at " + w.SpacedLength(tab.Position));
            }

            if (tabs.Count > 0)
            {
                items.Add("Tab stops: " + string.Join(" + ", tabs));
            }
        }

        void Side(string name, Border? before, Border? after, Border? value)
        {
            if (Changed(before, after))
            {
                borders.Add(name + ": " + w.Border(value));
            }
        }
    }

    // A list as Word describes it: kind, level and, for numbers, their style, start and alignment, then where the label and
    // the text start; or "No bullets or numbering" (with Word's two spaces after "Formatted:") when the list was taken off.
    private static string ListText(ResolvedParagraphFormat shown, Writer w)
    {
        if (shown.List is not { } list)
        {
            return " No bullets or numbering";
        }

        // A level without numbers counts as bulleted.

        int index = Math.Clamp(shown.ListLevel, 0, 8);
        ListLevel level = list.GetLevel(index);
        double left = level.ParagraphFormat.LeftIndent ?? 0;
        double first = level.ParagraphFormat.FirstLineIndent ?? 0;
        string where = " + Aligned at: " + w.SpacedLength(left + first) + " + Indent at: " + w.SpacedLength(left);
        string number = "Level: " + (index + 1).ToString(CultureInfo.InvariantCulture);
        if (level.NumberStyle is NumberStyle.Bullet or NumberStyle.None)
        {
            return "Bulleted + " + number + where;
        }

        string alignment = level.Alignment switch
        {
            ParagraphAlignment.Center => "Centered",
            ParagraphAlignment.Right => "Right",
            _ => "Left",
        };
        return "Numbered + " + number + " + Numbering Style: " + NumberingStyle(level.NumberStyle) + " + Start at: "
            + level.StartAt.ToString(CultureInfo.InvariantCulture) + " + Alignment: " + alignment + where;
    }

    private static string NumberingStyle(NumberStyle style)
    {
        return style switch
        {
            NumberStyle.LowerLetter => "a, b, c, …",
            NumberStyle.UpperLetter => "A, B, C, …",
            NumberStyle.LowerRoman => "i, ii, iii, …",
            NumberStyle.UpperRoman => "I, II, III, …",
            NumberStyle.DecimalZero => "01, 02, 03, …",
            NumberStyle.Ordinal => "1st, 2nd, 3rd …",
            NumberStyle.CardinalText => "One, Two, Three …",
            NumberStyle.OrdinalText => "First, Second, Third …",
            _ => "1, 2, 3, …",
        };
    }

    private static string Underline(UnderlineStyle style)
    {
        return style switch
        {
            UnderlineStyle.None => "No underline",
            UnderlineStyle.Single or UnderlineStyle.Words => "Underline",
            UnderlineStyle.Double => "Double underline",
            UnderlineStyle.Thick => "Thick underline",
            UnderlineStyle.Dotted => "Dotted underline",
            UnderlineStyle.DottedHeavy => "Dotted heavy underline",
            UnderlineStyle.Dash => "Dashed underline",
            UnderlineStyle.DashedHeavy => "Dashed heavy underline",
            UnderlineStyle.DashLong => "Dashed long underline",
            UnderlineStyle.DashLongHeavy => "Dashed long heavy underline",
            UnderlineStyle.DotDash => "Dot-dash underline",
            UnderlineStyle.DashDotHeavy => "Dot-dash heavy underline",
            UnderlineStyle.DotDotDash => "Dot-dot-dash underline",
            UnderlineStyle.DashDotDotHeavy => "Dot-dot-dash heavy underline",
            UnderlineStyle.Wave => "Wave underline",
            UnderlineStyle.WavyHeavy => "Wave Heavy underline",
            UnderlineStyle.WavyDouble => "Wave double underline",
            _ => "Underline",
        };
    }

    private static string TabAlignmentName(TabAlignment alignment)
    {
        return alignment switch
        {
            TabAlignment.Center => "Centered",
            TabAlignment.Right => "Right",
            TabAlignment.Decimal => "Decimal aligned",
            TabAlignment.Bar => "Bar",
            _ => "Left",
        };
    }

    private static string TabLeaderText(TabLeader leader)
    {
        // Word lists a heavy leader without "Leader:" and leaves a middle-dot leader out.
        return leader switch
        {
            TabLeader.Dot => ",Leader: …",
            TabLeader.Hyphen => ",Leader: ---",
            TabLeader.Underscore => ",Leader: ___",
            TabLeader.Heavy => ",Heavy",
            _ => "",
        };
    }

    private static string LanguageName(string tag)
    {
        if (LanguageNames.TryGetValue(tag, out string? name))
        {
            return name;
        }

        try
        {
            return CultureInfo.GetCultureInfo(tag).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }

    // The name Word shows for a style: built-in styles stored in lower case ("heading 1") are capitalised as Word shows them.
    private static string UiName(string name)
    {
        if (name.Length == 0 || !char.IsLower(name[0]))
        {
            return name;
        }

        return name switch
        {
            "annotation text" => "Comment Text",
            "annotation reference" => "Comment Reference",
            _ when name.StartsWith("toc ", StringComparison.Ordinal) => "TOC " + name[4..],
            _ => string.Join(' ', name.Split(' ').Select(word => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..])),
        };
    }

    /// <summary>Numbers, lengths and colours in the options' culture and unit.</summary>
    private readonly struct Writer(FormatDescriptionOptions options, Theme theme)
    {
        private readonly CultureInfo culture = options.Culture;
        private readonly DescriptionUnit unit = options.EffectiveUnit;

        public string Number(double value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("0.##", culture);
        }

        public string Points(double points)
        {
            return Number(points) + " pt";
        }

        /// <summary>A size in points after a label, with Word's two spaces: "  18 pt" as " " + "18 pt" after "Before: ".</summary>
        public string SpacedPoints(double points)
        {
            return " " + Points(points);
        }

        /// <summary>
        /// A length after a label, with Word's two spaces: " 1,27 cm" or <c> 0.5"</c>. Word counts 567 twips to the centimetre
        /// (not 566.93), so 18 points is 0,63 cm and 54 points 1,9 cm.
        /// </summary>
        public string SpacedLength(double points)
        {
            return unit == DescriptionUnit.Inches ? " " + Number(points / 72) + "\"" : " " + Number(points * 20 / 567) + " cm";
        }

        public string LineSpacing(double value, LineSpacingRule rule)
        {
            return rule switch
            {
                LineSpacingRule.Exactly => "Exactly " + Points(value),
                LineSpacingRule.AtLeast => "At least " + Points(value),
                _ when value == 1 => "single",
                _ when value == 1.5 => Number(value) + " lines",
                _ when value == 2 => "Double",
                _ => "Multiple " + Number(value) + " li",
            };
        }

        public string Color(DocumentColor color)
        {
            if (color.Kind == DocumentColorKind.Auto)
            {
                return "Auto";
            }

            Rgba8 rgb = color.Resolve(theme, new Rgba8(0, 0, 0, 255));
            uint key = ((uint)rgb.R << 16) | ((uint)rgb.G << 8) | rgb.B;
            if (ColorNames.TryGetValue(key, out string? name))
            {
                return name;
            }

            string separator = culture.TextInfo.ListSeparator;
            return "Custom Color(RGB(" + rgb.R.ToString(CultureInfo.InvariantCulture) + separator + rgb.G.ToString(CultureInfo.InvariantCulture)
                + separator + rgb.B.ToString(CultureInfo.InvariantCulture) + "))";
        }

        // "(Single solid line, Red,  1,5 pt Line width)": black is left out and automatic is "Auto", as Word writes them.
        public string Border(Border? border)
        {
            if (border is null || border.Style == BorderStyle.None)
            {
                return "(No border)";
            }

            string color = border.Color.Kind == DocumentColorKind.Auto ? ", Auto"
                : border.Color.Kind == DocumentColorKind.Rgb && border.Color.Rgb is { R: 0, G: 0, B: 0 } ? "" : ", " + Color(border.Color);
            string spacing = border.Space > 0 ? ", From text: " + SpacedPoints(border.Space) + " Border spacing: " : "";
            return "(" + (border.Shadow ? "Shadowed " : "") + BorderStyleName(border.Style) + color + ", " + SpacedPoints(border.Width)
                + " Line width" + spacing + ")";
        }

        // "Clear (Yellow)", "Solid (100%) (Black)" or "10% (Black Foreground, White Background)".
        public string Shading(Shading? shading)
        {
            if (shading is null)
            {
                return "Clear";
            }

            return shading.Pattern switch
            {
                ShadingPattern.Clear or ShadingPattern.Nil => shading.Fill.Kind == DocumentColorKind.Auto ? "Clear" : "Clear (" + Color(shading.Fill) + ")",
                ShadingPattern.Solid => "Solid (100%) (" + Color(shading.PatternColor) + ")",
                ShadingPattern.Percent => Number(shading.Percent) + "% (" + Color(shading.PatternColor) + " Foreground, " + Color(shading.Fill) + " Background)",
                _ => shading.Pattern + " (" + Color(shading.PatternColor) + " Foreground, " + Color(shading.Fill) + " Background)",
            };
        }

        private static string BorderStyleName(BorderStyle style)
        {
            return style switch
            {
                BorderStyle.Single => "Single solid line",
                BorderStyle.Double => "Double solid lines",
                BorderStyle.Triple => "Triple solid lines",
                BorderStyle.Dotted => "Dotted",
                BorderStyle.Dashed => "Dashed (large gap)",
                BorderStyle.DashSmallGap => "Dashed (small gap)",
                BorderStyle.Thick => "Thick",
                BorderStyle.DotDash => "Dash dot",
                BorderStyle.DotDotDash => "Dash dot dot",
                BorderStyle.ThinThickSmallGap => "Thin-thick small gap",
                BorderStyle.ThickThinSmallGap => "Thick-thin small gap",
                BorderStyle.ThinThickThinSmallGap => "Thin-thick-thin small gap",
                BorderStyle.ThinThickMediumGap => "Thin-thick medium gap",
                BorderStyle.ThickThinMediumGap => "Thick-thin medium gap",
                BorderStyle.ThinThickThinMediumGap => "Thin-thick-thin medium gap",
                BorderStyle.ThinThickLargeGap => "Thin-thick large gap",
                BorderStyle.ThickThinLargeGap => "Thick-thin large gap",
                BorderStyle.ThinThickThinLargeGap => "Thin-thick-thin large gap",
                BorderStyle.Wave => "Single wavy",
                BorderStyle.DoubleWave => "Double wavy",
                BorderStyle.DashDotStroked => "Dash dot (stroked)",
                BorderStyle.ThreeDEmboss => "Emboss 3D",
                BorderStyle.ThreeDEngrave => "Engrave 3D",
                BorderStyle.Outset => "Outset",
                BorderStyle.Inset => "Inset",
                _ => style.ToString(),
            };
        }
    }
}
