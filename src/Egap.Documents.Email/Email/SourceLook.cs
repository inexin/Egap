namespace Egap.Documents.Email;

/// <summary>
/// Keeps an attached document looking as it does on its own when its sections are copied into the message's document, where
/// an import would otherwise give its text the message's document defaults and the message's styles of the same id.
/// </summary>
internal static class SourceLook
{
    /// <summary>
    /// Readies <paramref name="source"/>, which is read for this copy and thrown away after it, to be copied into
    /// <paramref name="target"/> through <paramref name="context"/>: where the two have other document defaults, the text takes
    /// the values it has in the source as direct formatting; a source style that differs from the target's style of the same id
    /// is copied under an id of its own.
    /// </summary>
    public static void Keep(Document source, Document target, CloneContext context)
    {
        if (!SameDefaults(source, target))
        {
            KeepDefaults(source);
        }

        List<(Style Source, Style Copy)> copies = [];
        foreach (Style style in source.Styles)
        {
            if (target.Styles[style.Id] is { } there && there.Type == style.Type && !Same(style, there))
            {
                Style copy = style.CopyTo(context, target.Styles.UniqueId(style.Id));
                copy.Name = style.Name + " (" + copy.Id + ")";
                context.Imported[style] = copy;
                target.Styles.Add(copy);
                copies.Add((style, copy));
            }
        }

        if (copies.Count == 0)
        {
            return;
        }

        UseDefaultStylesByName(source, context);
        foreach ((Style style, Style copy) in copies)
        {
            context.Link(style, copy);
        }
    }

    /// <summary>
    /// A paragraph or table that names no style takes its document's default one; after the copy that would be the target's,
    /// so one whose default is copied names it.
    /// </summary>
    private static void UseDefaultStylesByName(Document source, CloneContext context)
    {
        ParagraphStyle? paragraphStyle = source.Styles.DefaultParagraphStyle is { } p && context.Imported.ContainsKey(p) ? p : null;
        TableStyle? tableStyle = source.Styles.DefaultTableStyle is { } t && context.Imported.ContainsKey(t) ? t : null;
        foreach (Section section in source.Sections)
        {
            if (paragraphStyle is not null)
            {
                foreach (Paragraph paragraph in section.Descendants<Paragraph>())
                {
                    paragraph.Style ??= paragraphStyle;
                }
            }

            if (tableStyle is not null)
            {
                foreach (Table table in section.Descendants<Table>())
                {
                    table.Style ??= tableStyle;
                }
            }
        }
    }

    private static bool SameDefaults(Document a, Document b) =>
        a.Styles.DefaultRunFormat.RawEquals(b.Styles.DefaultRunFormat)
        && a.Styles.DefaultParagraphFormat.RawEquals(b.Styles.DefaultParagraphFormat)
        && a.Theme.MajorLatinFont == b.Theme.MajorLatinFont
        && a.Theme.MinorLatinFont == b.Theme.MinorLatinFont;

    /// <summary>Writes the sizes, fonts and spacing the source's text resolves to onto the text itself.</summary>
    private static void KeepDefaults(Document source)
    {
        foreach (Section section in source.Sections)
        {
            foreach (Paragraph paragraph in section.Descendants<Paragraph>())
            {
                ResolvedParagraphFormat shown = paragraph.GetEffectiveFormat();
                ParagraphFormat format = paragraph.Format;
                format.SpaceBefore ??= shown.SpaceBefore;
                format.SpaceAfter ??= shown.SpaceAfter;
                format.LineSpacingRule ??= shown.LineSpacingRule;
                format.LineSpacing ??= shown.LineSpacing;

                double? mark = paragraph.MarkFormat.Size;
                for (Style? style = paragraph.Style ?? source.Styles.DefaultParagraphStyle; mark is null && style is ParagraphStyle named; style = style.BasedOn)
                {
                    mark = named.RunFormat.Size;
                }

                paragraph.MarkFormat.Size = mark ?? source.Styles.DefaultRunFormat.Size ?? 10;
            }

            foreach (Run run in section.Descendants<Run>())
            {
                ResolvedRunFormat shown = run.GetEffectiveFormat();
                RunFormat format = run.Format;
                format.Size ??= shown.Size;
                format.SizeComplexScript ??= shown.SizeComplexScript;
                format.FontAscii = shown.FontAscii;
                format.FontHighAnsi = shown.FontHighAnsi;
                format.FontEastAsia = shown.FontEastAsia;
                format.FontComplexScript = shown.FontComplexScript;
                format.ThemeFontAscii = null;
                format.ThemeFontHighAnsi = null;
                format.ThemeFontEastAsia = null;
                format.ThemeFontComplexScript = null;
            }
        }
    }

    /// <summary>Whether two styles of one type say the same, so that one can stand for the other.</summary>
    private static bool Same(Style a, Style b)
    {
        if (a.BasedOn?.Id != b.BasedOn?.Id)
        {
            return false;
        }

        return (a, b) switch
        {
            (ParagraphStyle x, ParagraphStyle y) => x.ParagraphFormat.RawEquals(y.ParagraphFormat) && x.RunFormat.RawEquals(y.RunFormat),
            (CharacterStyle x, CharacterStyle y) => x.RunFormat.RawEquals(y.RunFormat),
            (TableStyle x, TableStyle y) => x.ParagraphFormat.RawEquals(y.ParagraphFormat) && x.RunFormat.RawEquals(y.RunFormat)
                && x.TableFormat.RawEquals(y.TableFormat) && x.RowFormat.RawEquals(y.RowFormat) && x.CellFormat.RawEquals(y.CellFormat)
                && Enum.GetValues<TableStyleRegion>().All(r => SameRegion(x[r], y[r])),

            // A list style only names a list, which is copied with what numbers by it.
            _ => true,
        };
    }

    private static bool SameRegion(TableStyleConditional a, TableStyleConditional b) =>
        a.TableFormat.RawEquals(b.TableFormat) && a.RowFormat.RawEquals(b.RowFormat) && a.CellFormat.RawEquals(b.CellFormat)
        && a.ParagraphFormat.RawEquals(b.ParagraphFormat) && a.RunFormat.RawEquals(b.RunFormat);
}
