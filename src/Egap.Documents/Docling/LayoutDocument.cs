using Egap.Documents;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents;

/// <summary>
/// A flow document from page layouts alone, without the PDF they came from (Build Plan task 18): what DoclingDocument JSON
/// holds is roles, text, tables and pictures, not fonts or line breaks, so paragraphs take the built-in styles of their roles.
/// </summary>
internal static class LayoutDocument
{
    public static Document Build(IReadOnlyList<PdfPageLayout> pages)
    {
        Document document = new();
        Section? section = null;
        PdfPageLayout? previous = null;
        List? list = null;
        Paragraph? last = null;

        // Numbered items: their numbers and punctuation are kept, and the last marker at each level tells a letter from a
        // roman numeral.
        ListBuilder lists = new(document);
        Dictionary<int, Marker> markers = [];
        foreach (PdfPageLayout page in pages)
        {
            if (section is null || previous is null || Math.Abs(page.Width - previous.Width) >= 1 || Math.Abs(page.Height - previous.Height) >= 1)
            {
                section = document.AddSection();
                section.PageSetup.PageWidth = page.Width;
                section.PageSetup.PageHeight = page.Height;
                section.PageSetup.Orientation = page.Width > page.Height ? PageOrientation.Landscape : PageOrientation.Portrait;
                if (document.Sections.Count > 1)
                {
                    section.PageSetup.SectionStart = SectionStart.NewPage;
                }

                Furniture(document, section, page);
            }

            foreach (LayoutElement element in page.Elements)
            {
                switch (element)
                {
                    case LayoutBlock { Role: LayoutRole.PageHeader or LayoutRole.PageFooter or LayoutRole.PageNumber }:
                        break;
                    case LayoutBlock { ContinuesPrevious: true } block when last is not null:
                        bool code = block.Role == LayoutRole.Code;
                        if (code)
                        {
                            last.AddBreak(BreakKind.Line);
                        }

                        AddText(last, code ? block.Text : " " + block.Text, code);
                        break;
                    case LayoutBlock block:
                        Paragraph paragraph = section.Body.AddParagraph();
                        paragraph.Style = Style(document, block);
                        string text = block.Text;
                        if (block.Role == LayoutRole.ListItem)
                        {
                            int level = Math.Clamp(block.Level - 1, 0, 8);
                            if (Read(block.ListMarker, markers.GetValueOrDefault(level)) is { Style: not NumberStyle.Bullet } marker)
                            {
                                markers[level] = marker;
                                lists.Add(paragraph, marker, level, (36 * (level + 1)) - 18, 36 * (level + 1));
                                list = paragraph.ListLabel?.List;
                            }
                            else
                            {
                                list ??= document.Lists.AddBulleted();
                                paragraph.SetList(list, level);
                            }

                            if (block.ListMarker is string written && text.StartsWith(written, StringComparison.Ordinal))
                            {
                                text = text[written.Length..].TrimStart();
                            }
                        }
                        else
                        {
                            list = null;
                            lists.Break();
                        }

                        AddText(paragraph, text, block.Role == LayoutRole.Code);
                        last = paragraph;
                        break;
                    case LayoutTable table:
                        Table(section.Body, table);
                        lists.Break();
                        list = null;
                        last = null;
                        break;
                    case LayoutFigure { Embedded: (ImageData image, _, _) } figure:
                        Paragraph holder = section.Body.AddParagraph();
                        (double width, double height) = figure.Bounds.Width > 0 && figure.Bounds.Height > 0
                            ? (figure.Bounds.Width, figure.Bounds.Height) : OwnSize(image, section);
                        Picture picture = holder.AddPicture(image, Math.Round(width, 2), Math.Round(height, 2));
                        if (figure.AltText is string alt)
                        {
                            picture.Description = alt;
                        }

                        lists.Break();
                        list = null;
                        last = null;
                        break;
                }
            }

            previous = page;
        }

        if (document.Sections.Count == 0)
        {
            document.AddSection().Body.AddParagraph();
        }

        return document;
    }

    /// <summary>Adds text with its line feeds as line breaks, code in a fixed-pitch font.</summary>
    private static void AddText(Paragraph paragraph, string text, bool code)
    {
        // Most text is one line, and is added as the string it is.
        if (!text.AsSpan().ContainsAny('\r', '\n'))
        {
            AddLine(paragraph, text, code);
            return;
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                paragraph.AddBreak(BreakKind.Line);
            }

            if (lines[i].Length > 0)
            {
                AddLine(paragraph, lines[i], code);
            }
        }
    }

    private static void AddLine(Paragraph paragraph, string line, bool code)
    {
        Run run = paragraph.AddRun(line);
        if (code)
        {
            run.Format.FontAscii = run.Format.FontHighAnsi = "Courier New";
        }
    }

    /// <summary>A list item's marker, a single letter read as the one that follows <paramref name="previous"/>.</summary>
    private static Marker? Read(string? written, Marker previous)
    {
        if (written is null || ListBuilder.Parse(written, false) is not { } letter)
        {
            return null;
        }

        // Only a letter may be a roman numeral too.
        if (letter.Style is not (NumberStyle.LowerLetter or NumberStyle.UpperLetter)
            || ListBuilder.Parse(written, true) is not { } roman || letter == roman)
        {
            return letter;
        }

        if (previous.Style == letter.Style && letter.Value == previous.Value + 1)
        {
            return letter;
        }

        // Else a numeral that carries one on, or starts one at "i".
        return (previous.Style == roman.Style && roman.Value == previous.Value + 1) || letter.Value == 'I' - 'A' + 1 ? roman : letter;
    }

    /// <summary>The size of a picture with no box: its own, scaled down to the page.</summary>
    private static (double Width, double Height) OwnSize(ImageData image, Section section)
    {
        (double width, double height) = ImageSize.Intrinsic(image);
        if (!(width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height)))
        {
            return (72, 72);
        }

        double scale = Math.Min(1, Math.Min((section.PageSetup.PageWidth ?? 612) * 0.8 / width, (section.PageSetup.PageHeight ?? 792) * 0.8 / height));
        return (width * scale, height * scale);
    }

    private static ParagraphStyle Style(Document document, LayoutBlock block)
    {
        BuiltInStyle style = block.Role switch
        {
            LayoutRole.Title => BuiltInStyle.Title,
            LayoutRole.Heading => BuiltInStyle.Heading1 + (Math.Clamp(block.Level, 1, 9) - 1),
            LayoutRole.Caption => BuiltInStyle.Caption,
            LayoutRole.Quote => BuiltInStyle.Quote,
            LayoutRole.ListItem => BuiltInStyle.ListParagraph,
            LayoutRole.Footnote => BuiltInStyle.FootnoteText,
            _ => BuiltInStyle.Normal,
        };
        return (ParagraphStyle)document.Styles.AddBuiltIn(style);
    }

    /// <summary>The first page's headers and footers as the section's, each block a paragraph.</summary>
    private static void Furniture(Document document, Section section, PdfPageLayout page)
    {
        foreach (LayoutBlock block in page.Blocks.Where(b => b.Role is LayoutRole.PageHeader or LayoutRole.PageFooter or LayoutRole.PageNumber))
        {
            bool header = block.Role == LayoutRole.PageHeader || (block.Role == LayoutRole.PageNumber && block.Bounds.Y < page.Height / 2);
            HeaderFooter part = section.HeadersFooters.GetOrAdd(header ? HeaderFooterKind.HeaderPrimary : HeaderFooterKind.FooterPrimary);
            Paragraph paragraph = part.AddParagraph();
            AddText(paragraph, block.Text, code: false);
            paragraph.Style = (ParagraphStyle)document.Styles.AddBuiltIn(header ? BuiltInStyle.Header : BuiltInStyle.Footer);
        }
    }

    private static void Table(Body body, LayoutTable source)
    {
        Table table = body.AddTable(0, 0);
        Dictionary<(int, int), LayoutTableCell> covering = [];
        foreach (LayoutTableCell cell in source.Cells)
        {
            for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
            {
                for (int c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
                {
                    covering.TryAdd((r, c), cell);
                }
            }
        }

        for (int r = 0; r < source.RowCount; r++)
        {
            Row row = table.AddRow();
            for (int c = 0; c < source.ColumnCount;)
            {
                LayoutTableCell? cell = covering.GetValueOrDefault((r, c));
                if (cell is not null && cell.Column != c)
                {
                    c++;
                    continue;
                }

                Cell target = row.AddCell();
                int span = cell is null ? 1 : Math.Min(cell.ColumnSpan, source.ColumnCount - c);
                if (span > 1)
                {
                    target.Format.GridSpan = span;
                }

                if (cell is { RowSpan: > 1 })
                {
                    target.Format.VerticalMerge = cell.Row == r ? VerticalMerge.Restart : VerticalMerge.Continue;
                }

                if (cell is not null && cell.Row == r && cell.Text.Length > 0)
                {
                    AddText(target.Paragraphs.First(), cell.Text, code: false);
                }

                c += span;
            }

            if (r == 0 && source.Cells.Where(x => x.Row == 0).All(x => x.IsHeader) && source.Cells.Any(x => x.Row == 0))
            {
                row.Format.IsHeader = true;
            }
        }

    }
}
