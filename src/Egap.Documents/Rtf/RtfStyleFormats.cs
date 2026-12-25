namespace Egap.Documents.Rtf;

/// <summary>
/// The formatting styles give, as RTF spells it out. RTF text carries its whole formatting: a paragraph or run written in a
/// style repeats the style's formatting, and a style in the style sheet repeats what it inherits (as Word writes both). The
/// writer writes what the styles give together with the direct formatting; the reader takes what the styles give away again,
/// so that only what differs from the styles is direct formatting, as in a DOCX file of the same document.
/// </summary>
internal static class RtfStyleFormats
{
    /// <summary>
    /// What a paragraph's styles give its paragraph formatting: the document defaults, the style and its bases, and the level
    /// of <paramref name="list"/> it is in (Word's order). Tab stops add up through the levels.
    /// </summary>
    public static ParagraphFormat Paragraph(Document document, ParagraphStyle? style, List? list, int level)
    {
        ParagraphFormat given = new();
        Merge(given, document.Styles.DefaultParagraphFormat);
        foreach (ParagraphStyle s in Chain(style))
        {
            Merge(given, s.ParagraphFormat);
        }

        if (list is not null && list != List.None && document.Lists.Contains(list))
        {
            Merge(given, list.GetLevel(Math.Clamp(level, 0, 8)).ParagraphFormat);
        }

        return given;
    }

    /// <summary>
    /// What a run's styles give its character formatting: the document defaults, the paragraph style's chain, then the
    /// character style's. Each kind of style gives a toggle property (bold, italic...) the value nearest in its chain, and the
    /// two kinds combine by exclusive or, as Word combines them.
    /// </summary>
    public static RunFormat Run(Document document, ParagraphStyle? paragraphStyle, CharacterStyle? characterStyle)
    {
        RunFormat given = new();
        List<ParagraphStyle> paragraph = Chain(paragraphStyle);
        List<CharacterStyle> character = Chain(characterStyle);
        Merge(given, document.Styles.DefaultRunFormat);

        // Text says its size: RTF's is 12 points where nothing says, the model's 10. (A document being read has a size.)
        given.Size ??= 10;
        foreach (ParagraphStyle s in paragraph)
        {
            Merge(given, s.RunFormat);
        }

        foreach (CharacterStyle s in character)
        {
            Merge(given, s.RunFormat);
        }

        foreach (int id in RunFormat.Toggles)
        {
            bool? fromParagraph = null;
            foreach (ParagraphStyle s in paragraph)
            {
                fromParagraph = s.RunFormat.GetRaw(id) as bool? ?? fromParagraph;
            }

            bool? fromCharacter = null;
            foreach (CharacterStyle s in character)
            {
                fromCharacter = s.RunFormat.GetRaw(id) as bool? ?? fromCharacter;
            }

            bool? value = fromParagraph is null && fromCharacter is null
                ? document.Styles.DefaultRunFormat.GetRaw(id) as bool?
                : (fromParagraph ?? false) ^ (fromCharacter ?? false);
            given.SetRawSilently(id, value);
        }

        return given;
    }

    /// <summary>What a style inherits: its base's whole formatting, or, for a paragraph style with no base, the document defaults.</summary>
    public static (ParagraphFormat Paragraph, RunFormat Run) Inherited(Style style)
    {
        ParagraphFormat paragraph = new();
        RunFormat run = new();
        if (style is ParagraphStyle)
        {
            Merge(paragraph, style.Document.Styles.DefaultParagraphFormat);
            Merge(run, style.Document.Styles.DefaultRunFormat);
        }

        if (style is ParagraphStyle or CharacterStyle)
        {
            foreach (Style s in ChainOf(style.BasedOn))
            {
                if (s.GetType() == style.GetType())
                {
                    Merge(paragraph, (s as ParagraphStyle)?.ParagraphFormat ?? new ParagraphFormat());
                    Merge(run, s is ParagraphStyle p ? p.RunFormat : ((CharacterStyle)s).RunFormat);
                }
            }
        }

        return (paragraph, run);
    }

    /// <summary>Sets each property <paramref name="level"/> sets; tab stops add up (a clear stop removes one), a font slot's name and theme font go together.</summary>
    public static void Merge(FormatBase target, FormatBase level)
    {
        for (int i = 0; i < target.PropertyCount; i++)
        {
            if (level.GetRaw(i) is not { } value)
            {
                continue;
            }

            if (target is ParagraphFormat paragraph && i == ParagraphFormat.TabStopsId)
            {
                paragraph.TabStops = AddTabs(paragraph.TabStops, (IReadOnlyList<TabStop>)value);
            }
            else if (target is RunFormat && IsFontSlot(i))
            {
                int slot = (i - RunFormat.FontAsciiId) % 4;
                target.SetRawSilently(RunFormat.FontAsciiId + slot, level.GetRaw(RunFormat.FontAsciiId + slot));
                target.SetRawSilently(RunFormat.ThemeFontAsciiId + slot, level.GetRaw(RunFormat.ThemeFontAsciiId + slot));
            }
            else
            {
                target.SetRawSilently(i, value);
            }
        }
    }

    /// <summary>
    /// Clears, without notifying, each property of <paramref name="direct"/> that has the value <paramref name="given"/> gives. Tab stops become
    /// what changes the given ones: the stops added, and a clear stop for each given stop that is gone.
    /// </summary>
    public static void Subtract(FormatBase direct, FormatBase given)
    {
        if (direct.IsEmpty)
        {
            return;
        }

        for (int i = 0; i < direct.PropertyCount; i++)
        {
            if (direct.GetRaw(i) is { } value)
            {
                Subtract(direct, given, i, value);
            }
        }
    }

    private static void Subtract(FormatBase direct, FormatBase given, int id, object value)
    {
        if (id == ParagraphFormat.TabStopsId && direct is ParagraphFormat)
        {
            direct.SetRawSilently(id, TabChanges((IReadOnlyList<TabStop>)value, (given as ParagraphFormat)?.TabStops ?? []));
        }
        else if (Equals(value, given.GetRaw(id)))
        {
            direct.SetRawSilently(id, null);
        }
    }

    /// <summary>
    /// <see cref="Subtract(FormatBase, FormatBase)"/> for text, which RTF formats in full: a property the styles give and the text leaves out has
    /// RTF's default (after <c>\pard</c> and <c>\plain</c>), so that default becomes direct formatting. As in Word, this
    /// is RTF's own default even where <c>\defpap</c> or <c>\defchp</c> says otherwise.
    /// </summary>
    public static void SubtractFromText(FormatBase direct, FormatBase given)
    {
        // Every run and paragraph read comes through here: one pass, and a bit test rules most properties out.
        long defaulted = direct is RunFormat ? RunDefaults : ParagraphDefaults;
        int count = direct.PropertyCount;
        for (int i = 0; i < count; i++)
        {
            object? value = direct.GetRaw(i);
            if (value is not null)
            {
                Subtract(direct, given, i, value);
            }
            else if ((defaulted & (1L << i)) != 0 && given.GetRaw(i) is { } styled && Default(direct, given, i) is { } fallback
                && !fallback.Equals(styled))
            {
                direct.SetRawSilently(i, fallback);
            }
        }
    }

    private static readonly object Off = false;
    private static readonly object Zero = 0.0;
    private static readonly object Single = 1.0;
    private static readonly object Hundred = 100.0;
    private static readonly object TwelvePoints = 12.0;
    private static readonly object Left = ParagraphAlignment.Left;
    private static readonly object Multiple = LineSpacingRule.Multiple;
    private static readonly object NoUnderline = UnderlineStyle.None;
    private static readonly object AutoColor = DocumentColor.Auto;
    private static readonly object NoHighlight = HighlightColor.None;
    private static readonly object Baseline = VerticalTextPosition.Baseline;

    private const long RunDefaults = (1L << RunFormat.BoldId) | (1L << RunFormat.ItalicId) | (1L << RunFormat.BoldComplexScriptId)
        | (1L << RunFormat.ItalicComplexScriptId) | (1L << RunFormat.UnderlineId) | (1L << RunFormat.StrikethroughId)
        | (1L << RunFormat.DoubleStrikethroughId) | (1L << RunFormat.AllCapsId) | (1L << RunFormat.SmallCapsId)
        | (1L << RunFormat.HiddenId) | (1L << RunFormat.EmbossId) | (1L << RunFormat.ImprintId) | (1L << RunFormat.OutlineId)
        | (1L << RunFormat.ShadowId) | (1L << RunFormat.SizeId) | (1L << RunFormat.SizeComplexScriptId) | (1L << RunFormat.ColorId)
        | (1L << RunFormat.HighlightId) | (1L << RunFormat.VerticalPositionId) | (1L << RunFormat.PositionId)
        | (1L << RunFormat.SpacingId) | (1L << RunFormat.ScaleId) | (1L << RunFormat.KerningId);

    private const long ParagraphDefaults = (1L << ParagraphFormat.AlignmentId) | (1L << ParagraphFormat.LeftIndentId)
        | (1L << ParagraphFormat.RightIndentId) | (1L << ParagraphFormat.FirstLineIndentId) | (1L << ParagraphFormat.SpaceBeforeId)
        | (1L << ParagraphFormat.SpaceAfterId) | (1L << ParagraphFormat.SpaceBeforeAutoId) | (1L << ParagraphFormat.SpaceAfterAutoId)
        | (1L << ParagraphFormat.LineSpacingId) | (1L << ParagraphFormat.LineSpacingRuleId) | (1L << ParagraphFormat.KeepWithNextId)
        | (1L << ParagraphFormat.KeepTogetherId) | (1L << ParagraphFormat.PageBreakBeforeId) | (1L << ParagraphFormat.ContextualSpacingId);

    /// <summary>
    /// RTF's default for property <paramref name="id"/>, or null where it has none that the writer would write back (fonts,
    /// languages, borders). A list gives its paragraphs' indents, so those stay the list's.
    /// </summary>
    private static object? Default(FormatBase direct, FormatBase given, int id)
    {
        if (direct is RunFormat)
        {
            return id switch
            {
                RunFormat.UnderlineId => NoUnderline,
                RunFormat.SizeId or RunFormat.SizeComplexScriptId => TwelvePoints,
                RunFormat.ColorId => AutoColor,
                RunFormat.HighlightId => NoHighlight,
                RunFormat.VerticalPositionId => Baseline,
                RunFormat.PositionId or RunFormat.SpacingId or RunFormat.KerningId => Zero,
                RunFormat.ScaleId => Hundred,
                // The rest of the run's defaulted properties are on or off ones.
                _ => Off,
            };
        }

        return id switch
        {
            ParagraphFormat.AlignmentId => Left,
            ParagraphFormat.LeftIndentId or ParagraphFormat.FirstLineIndentId =>
                direct.GetRaw(ParagraphFormat.ListId) is null && given.GetRaw(ParagraphFormat.ListId) is null ? Zero : null,
            ParagraphFormat.RightIndentId or ParagraphFormat.SpaceBeforeId or ParagraphFormat.SpaceAfterId => Zero,
            ParagraphFormat.LineSpacingId => Single,
            ParagraphFormat.LineSpacingRuleId => Multiple,
            ParagraphFormat.SpaceBeforeAutoId or ParagraphFormat.SpaceAfterAutoId or ParagraphFormat.KeepWithNextId
                or ParagraphFormat.KeepTogetherId or ParagraphFormat.PageBreakBeforeId or ParagraphFormat.ContextualSpacingId => Off,
            _ => null,
        };
    }

    /// <summary>
    /// Clears, without notifying, each property of <paramref name="style"/>'s own formatting that has the value its base
    /// chain (and, for a paragraph style, the document defaults) gives it, so the style keeps only what it changes. Its
    /// formatting in effect stays as it was. Tab stops are left alone: a style's own stops are changes already.
    /// </summary>
    public static void DropRedundant(Style style)
    {
        (ParagraphFormat paragraph, RunFormat run) = Inherited(style);
        switch (style)
        {
            case ParagraphStyle p:
                DropRedundant(p.ParagraphFormat, paragraph);
                DropRedundant(p.RunFormat, run);
                break;
            case CharacterStyle c:
                DropRedundant(c.RunFormat, run);
                break;
        }
    }

    /// <summary>How many styles <paramref name="style"/>'s chain holds, itself included: a base before the styles on it.</summary>
    public static int Depth(Style style)
    {
        return ChainOf(style).Count;
    }

    private static void DropRedundant(FormatBase direct, FormatBase given)
    {
        if (direct.IsEmpty)
        {
            return;
        }

        for (int i = 0; i < direct.PropertyCount; i++)
        {
            if (direct.GetRaw(i) is not { } value || (direct is ParagraphFormat && i == ParagraphFormat.TabStopsId))
            {
                continue;
            }

            if (direct is RunFormat && IsFontSlot(i))
            {
                // A font slot's name and theme font go together: both match or both stay.
                int name = RunFormat.FontAsciiId + ((i - RunFormat.FontAsciiId) % 4), theme = RunFormat.ThemeFontAsciiId + ((i - RunFormat.FontAsciiId) % 4);
                if (Equals(direct.GetRaw(name), given.GetRaw(name)) && Equals(direct.GetRaw(theme), given.GetRaw(theme)))
                {
                    direct.SetRawSilently(name, null);
                    direct.SetRawSilently(theme, null);
                }
            }
            else if (Equals(value, given.GetRaw(i)))
            {
                direct.SetRawSilently(i, null);
            }
        }
    }

    /// <summary>The tab stops after <paramref name="added"/> changes <paramref name="stops"/>, by position.</summary>
    public static TabStop[] AddTabs(IReadOnlyList<TabStop>? stops, IReadOnlyList<TabStop> added)
    {
        List<TabStop> result = [.. stops ?? []];
        foreach (TabStop stop in added)
        {
            result.RemoveAll(t => Math.Abs(t.Position - stop.Position) < 0.01);
            if (stop.Alignment != TabAlignment.Clear)
            {
                result.Add(stop);
            }
        }

        result.Sort((a, b) => a.Position.CompareTo(b.Position));
        return [.. result];
    }

    /// <summary>The changes that turn <paramref name="given"/> into <paramref name="all"/>, by position; null for none.</summary>
    private static TabStop[]? TabChanges(IReadOnlyList<TabStop> all, IReadOnlyList<TabStop> given)
    {
        List<TabStop> changes = [];
        foreach (TabStop stop in all)
        {
            if (stop.Alignment != TabAlignment.Clear && !given.Contains(stop))
            {
                changes.Add(stop);
            }
        }

        foreach (TabStop stop in given)
        {
            if (!all.Any(t => Math.Abs(t.Position - stop.Position) < 0.01 && t.Alignment != TabAlignment.Clear))
            {
                changes.Add(new TabStop(stop.Position, TabAlignment.Clear));
            }
        }

        changes.Sort((a, b) => a.Position.CompareTo(b.Position));
        return changes.Count == 0 ? null : [.. changes];
    }

    /// <summary>What the styles give, kept per style, list and level while one file is read or written.</summary>
    public sealed class Cache(Document document)
    {
        private readonly Dictionary<(ParagraphStyle?, List?, int), ParagraphFormat> paragraphs = [];
        private readonly Dictionary<(ParagraphStyle?, CharacterStyle?), RunFormat> runs = [];

        /// <summary>
        /// What <paramref name="style"/> (the default paragraph style for null) gives a paragraph whose own formatting is
        /// <paramref name="direct"/>: the list level counts from the list the paragraph or its style is in.
        /// </summary>
        public ParagraphFormat Paragraph(ParagraphStyle? style, ParagraphFormat direct)
        {
            style = Effective(style) ?? Effective(document.Styles.DefaultParagraphStyle);
            ParagraphFormat styleOnly = Get(style, null, 0);
            List? list = direct.List ?? styleOnly.List;
            return list is null ? styleOnly : Get(style, list, direct.ListLevel ?? styleOnly.ListLevel ?? 0);
        }

        /// <summary>What the styles give a run: <paramref name="character"/> null for a paragraph mark, which has no character style.</summary>
        public RunFormat Run(ParagraphStyle? paragraph, CharacterStyle? character, bool mark = false)
        {
            paragraph = Effective(paragraph) ?? Effective(document.Styles.DefaultParagraphStyle);
            character = mark ? null : Effective(character) ?? Effective(document.Styles.DefaultCharacterStyle);
            if (!runs.TryGetValue((paragraph, character), out RunFormat? given))
            {
                given = RtfStyleFormats.Run(document, paragraph, character);
                runs[(paragraph, character)] = given;
            }

            return given;
        }

        private ParagraphFormat Get(ParagraphStyle? style, List? list, int level)
        {
            if (!paragraphs.TryGetValue((style, list, level), out ParagraphFormat? given))
            {
                given = RtfStyleFormats.Paragraph(document, style, list, level);
                paragraphs[(style, list, level)] = given;
            }

            return given;
        }

        private static T? Effective<T>(T? style)
            where T : Style
        {
            return style is { IsInDocument: true } ? style : null;
        }
    }

    private static bool IsFontSlot(int id)
    {
        return id is >= RunFormat.FontAsciiId and <= RunFormat.FontComplexScriptId
            or >= RunFormat.ThemeFontAsciiId and <= RunFormat.ThemeFontComplexScriptId;
    }

    /// <summary>A style and its bases, base first, leaving out styles not in the document.</summary>
    private static List<T> Chain<T>(T? style)
        where T : Style
    {
        return [.. ChainOf(style).OfType<T>()];
    }

    private static List<Style> ChainOf(Style? style)
    {
        List<Style> chain = [];
        for (Style? s = style; s is not null && chain.Count < 100; s = s.BasedOn)
        {
            if (s.IsInDocument && !chain.Contains(s))
            {
                chain.Add(s);
            }
        }

        chain.Reverse();
        return chain;
    }
}
