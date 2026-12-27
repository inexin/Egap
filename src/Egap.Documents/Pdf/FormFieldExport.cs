using System.Globalization;
using System.Text;

using Egami.Pixels;

using Egap.Documents.Layout;
using Egap.Pdf;

namespace Egap.Documents.Pdf;

/// <summary>
/// Form controls made PDF form fields on export: each control's laid-out text gives the widget's rectangle (on the page
/// where the control starts), the text is redacted out of the page content on every page it continues on, and a field of the
/// matching kind is added there with the control's value. Where a header, footer or repeated table row shows the control again
/// on a later page, that page keeps its text. Check boxes sharing a radio group become one radio group field.
/// </summary>
internal static class FormFieldExport
{
    public static void Add(DocumentLayout layout, PdfDocument pdf, Dictionary<PageLayout, PdfPage> pageOf)
    {
        List<Control> controls = [];
        foreach (Node node in layout.Document.Descendants())
        {
            ContentControlProperties? properties = node switch
            {
                InlineContentControl inline => inline.Properties,
                ContentControl block => block.Properties,
                _ => null,
            };
            if (properties?.Kind is not (ContentControlKind.PlainText or ContentControlKind.RichText or ContentControlKind.Date
                or ContentControlKind.DropDownList or ContentControlKind.ComboBox or ContentControlKind.CheckBox))
            {
                continue;
            }

            string value = Value(node, properties);
            if (Place(layout, node, value.Contains('\n', StringComparison.Ordinal)) is not (PageLayout page, LayoutRect bounds, var covered, bool wraps))
            {
                continue;
            }

            if (!pageOf.TryGetValue(page, out PdfPage? pdfPage))
            {
                // On a page left out of the PDF.
                continue;
            }

            List<(int, PdfRectangle)> text = new(covered.Count);
            foreach ((PageLayout on, LayoutRect rect) in covered)
            {
                if (pageOf.TryGetValue(on, out PdfPage? written))
                {
                    text.Add((pdf.Pages.IndexOf(written), Upward(rect, on)));
                }
            }

            controls.Add(new Control(node, properties, pdf.Pages.IndexOf(pdfPage), Upward(bounds, page), text, value, wraps, FontSize(node)));
        }

        if (controls.Count == 0)
        {
            return;
        }

        // The controls' own text goes, so only the fields show their values.
        foreach (Control control in controls)
        {
            foreach ((int page, PdfRectangle rectangle) in control.Text)
            {
                pdf.Pages[page].Annotations.Add(new PdfRedactAnnotation(rectangle));
            }
        }

        pdf.ApplyRedactions(new PdfRedactionOptions { Images = PdfRedactImages.None, Paths = PdfRedactPaths.None, GlyphOverlap = 0.5 });

        HashSet<string> names = [.. pdf.Form.GetAllFields().Select(f => f.FullName)];
        int unnamed = 0;
        string Name(string? wanted)
        {
            string name = string.IsNullOrWhiteSpace(wanted) ? "field" + (++unnamed).ToString(CultureInfo.InvariantCulture) : wanted.Trim().Replace('.', '_');
            string unique = name;
            for (int n = 2; !names.Add(unique); n++)
            {
                unique = name + "_" + n.ToString(CultureInfo.InvariantCulture);
            }

            return unique;
        }

        foreach (IGrouping<string, Control> group in controls.Where(c => c.Properties is { Kind: ContentControlKind.CheckBox, RadioGroup: not null }).GroupBy(c => c.Properties.RadioGroup!))
        {
            List<Control> buttons = [.. group];
            List<(int, PdfRectangle, string)> places = [];
            HashSet<string> values = [];
            for (int i = 0; i < buttons.Count; i++)
            {
                if (buttons[i].Properties.Tag is not { Length: > 0 } value || !values.Add(value))
                {
                    // Numbered by its place, or the next number no other button has.
                    int number = i + 1;
                    do
                    {
                        value = number++.ToString(CultureInfo.InvariantCulture);
                    }
                    while (!values.Add(value));
                }

                places.Add((buttons[i].Page, Square(buttons[i].Rectangle), value));
            }

            string? selected = buttons.Select((b, i) => (b, i)).Where(p => p.b.Properties.IsChecked == true).Select(p => places[p.i].Item3).FirstOrDefault();
            pdf.Form.AddRadioGroup(Name(group.Key), places, selected, Options(buttons[0]));
        }

        foreach (Control control in controls.Where(c => c.Properties.RadioGroup is null || c.Properties.Kind != ContentControlKind.CheckBox))
        {
            ContentControlProperties p = control.Properties;
            string name = Name(p.Tag ?? p.Title);
            switch (p.Kind)
            {
                case ContentControlKind.CheckBox:
                    pdf.Form.AddCheckBox(name, control.Page, Square(control.Rectangle), Options(control) is var o
                        ? new PdfButtonOptions { Checked = p.IsChecked == true, Tooltip = o.Tooltip, BorderColor = o.BorderColor, FontSize = 0 }
                        : null);
                    break;
                case ContentControlKind.DropDownList or ContentControlKind.ComboBox:
                    List<string> items = [.. p.Items ?? []];
                    if (control.Value.Length > 0 && !items.Contains(control.Value))
                    {
                        items.Insert(0, control.Value);
                    }

                    PdfFieldOptions choice = Options(control);
                    pdf.Form.AddComboBox(name, control.Page, control.Rectangle, items, editable: p.Kind == ContentControlKind.ComboBox, new PdfChoiceFieldOptions
                    {
                        Value = control.Value.Length > 0 ? control.Value : null,
                        Tooltip = choice.Tooltip,
                        FontSize = choice.FontSize,
                        TextColor = choice.TextColor,
                    });
                    break;
                default:
                    PdfFieldOptions text = Options(control);
                    pdf.Form.AddTextField(name, control.Page, control.Rectangle, new PdfTextFieldOptions
                    {
                        Value = control.Value.Length > 0 ? control.Value : null,
                        Multiline = p.Kind == ContentControlKind.RichText || control.Wraps || control.Value.Contains('\n', StringComparison.Ordinal),
                        Tooltip = text.Tooltip,
                        FontSize = text.FontSize,
                        TextColor = text.TextColor,
                    });
                    break;
            }
        }
    }

    /// <summary>
    /// Where a control is laid out: the widget's place in the first column it is in (<c>Bounds</c>), the rectangles its text is
    /// taken out of (<c>Text</c>, one a line for a control inside a paragraph and one a box for a block control, so that the
    /// text beside and between them stays), and whether a block control's text runs over more than one line (<c>Wraps</c>). The
    /// widget of text that wraps in its paragraph goes on the widest line, or, for a value with line breaks, over all its lines.
    /// </summary>
    private static (PageLayout Page, LayoutRect Bounds, List<(PageLayout Page, LayoutRect Rect)> Text, bool Wraps)? Place(DocumentLayout layout, Node node, bool broken)
    {
        // A block control's footnotes, comments and text boxes stand elsewhere on the page and are not its text.
        List<(PageLayout Page, LayoutBox? Box, LayoutRect Bounds)> rects = node is Inline inline
            ? [.. layout.GetTextRects(inline).Select(r => (r.Page, (LayoutBox?)null, r.Bounds))]
            : [.. node.Descendants().Where(n => n is Block && !InOtherStory(n, node)).Prepend(node).SelectMany(layout.FindBoxes)
                .Select(b => (b.Page, (LayoutBox?)b.Box, b.Box.Bounds)).OrderBy(b => b.Page.Index)];
        rects.RemoveAll(r => !(r.Bounds.Width > 0 && r.Bounds.Height > 0));
        if (rects.Count == 0)
        {
            return null;
        }

        if (Repeats(node))
        {
            rects.RemoveAll(r => r.Page != rects[0].Page);
        }

        PageLayout first = rects[0].Page;
        List<LayoutRect> on = [.. rects.Where(r => r.Page == first).Select(r => r.Bounds)];
        if (node is Inline)
        {
            List<(PageLayout Page, LayoutRect Rect)> lines = [];
            foreach (var line in rects.GroupBy(r => (r.Page, Math.Round(r.Bounds.Y))))
            {
                lines.Add((line.Key.Page, Union([.. line.Select(r => r.Bounds)])));
            }

            if (lines.Count(l => l.Page == first) > 1)
            {
                List<LayoutRect> own = [.. lines.Where(l => l.Page == first).Select(l => l.Rect)];
                LayoutRect widest = own.MaxBy(r => r.Width);
                if (!broken)
                {
                    return (first, widest, lines, false);
                }

                // From the first line's start, so that text before it stays clear, unless a later line is too wide for that.
                LayoutRect all = Union(own);
                double left = Math.Min(own[0].X, all.Right - widest.Width);
                return (first, new LayoutRect(left, all.Y, all.Right - left, all.Height), lines, false);
            }

            return (first, Union(on), lines, false);
        }

        // The widget keeps to the column, or other area of the page, that the control starts in.
        LayoutBox? area = first.Boxes.FirstOrDefault(a => a.Descendants().Contains(rects[0].Box));
        HashSet<LayoutBox> within = new(area?.Descendants() ?? [], ReferenceEqualityComparer.Instance);
        List<LayoutRect> column = [.. rects.Where(r => r.Page == first && within.Contains(r.Box!)).Select(r => r.Bounds)];
        List<(PageLayout Page, LayoutRect Rect)> boxes = [.. rects.Select(r => (r.Page, r.Bounds))];
        bool wraps = column.Count < rects.Count
            || node.Descendants().OfType<Run>().Where(r => !InOtherStory(r, node)).SelectMany(layout.GetTextRects).Select(r => Math.Round(r.Bounds.Y)).Distinct().Skip(1).Any();
        return (first, Union(column.Count > 0 ? column : on), boxes, wraps);
    }

    /// <summary>Whether each page that shows the control shows it whole: it is in a header, a footer or a table's header or footer row.</summary>
    private static bool Repeats(Node control)
    {
        for (Node? n = control; n is not null; n = n.Parent)
        {
            if (n is HeaderFooter or Row { Format.IsHeader: true } or Row { Format.IsFooter: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <paramref name="node"/> is in a note, comment or text box inside <paramref name="control"/>, a text of its own.</summary>
    private static bool InOtherStory(Node node, Node control)
    {
        for (Node? n = node; n is not null && n != control; n = n.Parent)
        {
            if (n is NoteStory or CommentStory or TextBoxStory)
            {
                return true;
            }
        }

        return false;
    }

    private static LayoutRect Union(List<LayoutRect> rects)
    {
        double x = rects.Min(r => r.X), y = rects.Min(r => r.Y);
        return new LayoutRect(x, y, rects.Max(r => r.Right) - x, rects.Max(r => r.Bottom) - y);
    }

    /// <summary>A layout rectangle in the page's PDF coordinates, which count up from its foot.</summary>
    private static PdfRectangle Upward(LayoutRect r, PageLayout page) => new(r.X, page.Height - r.Bottom, r.Right, page.Height - r.Y);

    /// <summary>
    /// The control's value: its text as the export shows it with tracked changes accepted, line breaks and paragraphs kept
    /// (made spaces in a list), no-break padding taken off; nothing while it shows its placeholder.
    /// </summary>
    private static string Value(Node node, ContentControlProperties properties)
    {
        if (properties.ShowingPlaceholder || properties.Kind == ContentControlKind.CheckBox)
        {
            return string.Empty;
        }

        StringBuilder text = new();
        bool joins = false;
        foreach (Node inner in node.Descendants())
        {
            if (Removed(inner, node) || InOtherStory(inner, node))
            {
                continue;
            }

            switch (inner)
            {
                case Run run:
                    text.Append(run.Text);
                    break;
                case Break:
                    text.Append('\n');
                    break;
                case Paragraph paragraph:
                    // A paragraph whose mark is deleted runs on into the next.
                    if (text.Length > 0 && !joins)
                    {
                        text.Append('\n');
                    }

                    joins = paragraph.MarkRevision is { Removes: true };
                    break;
            }
        }

        string[] lines = text.ToString().Split('\n').Select(l => l.Trim(' ', '\u00a0', '\u2002')).ToArray();
        string joined = string.Join('\n', lines).Trim('\n');
        return properties.Kind is ContentControlKind.DropDownList or ContentControlKind.ComboBox ? joined.Replace('\n', ' ') : joined;
    }

    /// <summary>Whether a tracked deletion or move takes <paramref name="node"/>, or what holds it inside <paramref name="control"/>, away.</summary>
    private static bool Removed(Node node, Node control)
    {
        for (Node? n = node; n is not null && n != control; n = n.Parent)
        {
            if (n is Inline { Revision.Removes: true } or Row { Revision.Removes: true })
            {
                return true;
            }
        }

        return false;
    }

    private static Run? FirstRun(Node control)
    {
        return control.Descendants().OfType<Run>().FirstOrDefault(r => !Removed(r, control) && !InOtherStory(r, control));
    }

    private static double FontSize(Node node)
    {
        return FirstRun(node)?.Format.Size is double size and > 0 ? size : 0;
    }

    private static PdfFieldOptions Options(Control control)
    {
        Rgba8 black = new(0, 0, 0, 255);
        Rgba8 color = FirstRun(control.Node)?.Format.Color is DocumentColor c ? c.Resolve(null, black) : black;
        return new PdfFieldOptions { Tooltip = control.Properties.Title, FontSize = control.FontSize, TextColor = color };
    }

    /// <summary>A check box's square, as tall as the text it replaces and centred where it was.</summary>
    private static PdfRectangle Square(PdfRectangle r)
    {
        double side = Math.Min(r.Width, r.Height);
        double x = r.Left + ((r.Width - side) / 2), y = r.Bottom + ((r.Height - side) / 2);
        return new PdfRectangle(x, y, x + side, y + side);
    }

    private sealed record Control(Node Node, ContentControlProperties Properties, int Page, PdfRectangle Rectangle, List<(int Page, PdfRectangle Rectangle)> Text, string Value, bool Wraps,
        double FontSize);
}
