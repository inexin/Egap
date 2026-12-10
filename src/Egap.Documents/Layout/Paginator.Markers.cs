using System.Globalization;

namespace Egap.Documents.Layout;

/// <summary>
/// Page markers (XSL-FO's fo:marker and fo:retrieve-marker, XSL 1.1, 6.13.5 and 6.13.6): a MARKER field in a header or footer
/// shows, on each page, the text of a marker the layout finds on that page's body, or before it within the field's boundary.
/// </summary>
internal sealed partial class Paginator
{
    /// <summary>The most MARKER fields' texts kept per pass: one per page and field code.</summary>
    private const int MaxMarkerTexts = 1 << 20;

    /// <summary>Each page's MARKER field texts, by page index and field code; empty until a pass has found them.</summary>
    private Dictionary<(int Page, string Code), string> markerTexts = [];

    /// <summary>Whether a field is a MARKER field: Word has none, and the XSL-FO reader makes them for fo:retrieve-marker.</summary>
    internal static bool IsMarker(Field field)
    {
        return field.Kind == FieldKind.Unknown && field.Code.AsSpan().TrimStart().StartsWith("MARKER ", StringComparison.Ordinal);
    }

    /// <summary>A MARKER field's text on the page being filled: null before the first pass has found the pages' markers.</summary>
    private string? MarkerText(Field field)
    {
        return markerTexts.Count == 0 ? null : markerTexts.GetValueOrDefault((pages.Count - 1, field.Code.Trim()), "");
    }

    /// <summary>The MARKER fields' texts on every page of the last pass.</summary>
    private Dictionary<(int Page, string Code), string> FindMarkerTexts(List<string> codes)
    {
        // Each page's markers in order, with whether their paragraph starts and ends on the page.
        List<List<(Paragraph Paragraph, bool Starts, bool Ends)>> found = [];
        for (int i = 0; i < pages.Count; i++)
        {
            List<(Paragraph Paragraph, bool Starts, bool Ends)> here = [];
            foreach (LayoutBox box in pages[i].Build(i, this).Boxes.SelectMany(b => b.Descendants()))
            {
                if (box is ParagraphBox { Paragraph: { PageMarkers: not null, OwnerStory: Body } paragraph } part)
                {
                    int at = here.FindIndex(m => m.Paragraph == paragraph);
                    if (at < 0)
                    {
                        here.Add((paragraph, !part.IsContinuation, !part.Continues));
                    }
                    else
                    {
                        here[at] = (paragraph, here[at].Starts || !part.IsContinuation, here[at].Ends || !part.Continues);
                    }
                }
            }

            found.Add(here);
        }

        Dictionary<(int Page, string Code), string> texts = [];
        foreach (string code in codes)
        {
            FieldCode parsed = FieldCode.Parse(code);
            if (parsed.Arguments is not [string name, ..])
            {
                continue;
            }

            string position = parsed.Arguments.Count > 1 ? parsed.Arguments[1] : "first-starting-within-page";
            string boundary = parsed.Arguments.Count > 2 ? parsed.Arguments[2] : "page-sequence";

            // A table's markers only, for its retrieve-table-markers.
            int table = parsed.Arguments.Count > 3 && int.TryParse(parsed.Arguments[3], CultureInfo.InvariantCulture, out int number) ? number : 0;

            // The marker last seen before the page: the last one starting on an earlier page, within the boundary.
            string? carried = null;
            int scope = -1;
            for (int i = 0; i < pages.Count && texts.Count < MaxMarkerTexts; i++)
            {
                int pageScope = pages[i].Section.MarkerScope;
                if (boundary == "page-sequence" && pageScope != scope)
                {
                    carried = null;
                }

                scope = pageScope;
                List<(string Text, bool Starts, bool Ends)> ofClass = [.. found[i].SelectMany(m => m.Paragraph.PageMarkers!
                    .Where(p => p.Class == name && (table == 0 || p.Table == table)).Select(p => (p.Text, m.Starts, m.Ends)))];
                (string Text, bool Starts, bool Ends)? pick = position switch
                {
                    "first-including-carryover" => ofClass.Count > 0 ? ofClass[0] : null,
                    "last-starting-within-page" => ofClass.LastOrDefault(m => m.Starts) is { Text: not null } last ? last : null,
                    "last-ending-within-page" => ofClass.LastOrDefault(m => m.Ends) is { Text: not null } ending ? ending : null,
                    _ => ofClass.FirstOrDefault(m => m.Starts) is { Text: not null } first ? first : null,
                };
                string text = pick?.Text ?? (boundary == "page" ? "" : carried ?? "");
                texts[(i, code)] = text;
                if (ofClass.Count > 0)
                {
                    carried = ofClass[^1].Text;
                }
            }
        }

        return texts;
    }
}
