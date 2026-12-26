using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>
/// A match <see cref="Presentation.Find(string, FindOptions?)"/> found: where it is in its paragraph's text as Find sees it
/// (runs joined, a line break as \v) and the text it matched. Matches never span paragraphs.
/// </summary>
/// <param name="Page">The slide or notes page the match is on.</param>
/// <param name="Shape">
/// The shape the text is in: for a table cell's text the table's frame, for a SmartArt diagram's the diagram's frame.
/// </param>
/// <param name="Paragraph">The paragraph, or null for a SmartArt diagram's text, which has no paragraph of the model.</param>
/// <param name="Start">Where the match starts in the paragraph's text as Find sees it.</param>
/// <param name="Length">How many characters it covers.</param>
/// <param name="Value">The text it matched.</param>
public sealed record SlideTextMatch(SlideBase Page, SlideShape Shape, TextParagraph? Paragraph, int Start, int Length, string Value);

/// <summary>Finding and replacing text across slides and notes pages.</summary>
public sealed partial class Presentation
{
    /// <summary>
    /// Finds every occurrence of <paramref name="find"/> on the slides and their notes pages, in order: each slide's shapes
    /// (in groups too), table cells and SmartArt text, then its notes. Matches cross run boundaries but not paragraphs.
    /// </summary>
    /// <exception cref="ArgumentException">The text to find is null or empty.</exception>
    public IReadOnlyList<SlideTextMatch> Find(string find, FindOptions? options = null) => Find(FindReplace.RegexFor(find, options ?? new FindOptions()));

    /// <summary>Finds every match of <paramref name="regex"/> on the slides and their notes pages, as <see cref="Find(string, FindOptions?)"/> does.</summary>
    /// <exception cref="ArgumentNullException">The expression is null.</exception>
    public IReadOnlyList<SlideTextMatch> Find(Regex regex)
    {
        ArgumentNullException.ThrowIfNull(regex);
        List<SlideTextMatch> found = [];
        foreach (SlideBase page in TextPages())
        {
            found.AddRange(page.Find(regex));
        }

        return found;
    }

    /// <summary>
    /// Replaces every occurrence of <paramref name="find"/> on the slides and their notes pages with
    /// <paramref name="replacement"/>, also where the text crosses run boundaries: the replacement takes the formatting of
    /// the first run a match touches, and runs it empties go. A <c>\v</c> in the replacement becomes a line break. Shapes whose
    /// text shrinks to fit have it fitted again on save.
    /// </summary>
    /// <returns>How many occurrences were replaced.</returns>
    /// <exception cref="ArgumentException">The text to find is null or empty.</exception>
    /// <exception cref="ArgumentNullException">The replacement is null.</exception>
    public int Replace(string find, string replacement, FindOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return Replace(FindReplace.RegexFor(find, options ?? new FindOptions()), _ => replacement);
    }

    /// <summary>Replaces every match of <paramref name="regex"/>; <paramref name="replacement"/> may name groups as $1 or ${name}.</summary>
    /// <returns>How many matches were replaced.</returns>
    /// <exception cref="ArgumentNullException">The expression or the replacement is null.</exception>
    public int Replace(Regex regex, string replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return Replace(regex, m => m.Result(replacement));
    }

    /// <summary>Replaces every match of <paramref name="regex"/> with what <paramref name="evaluator"/> returns for it.</summary>
    /// <returns>How many matches were replaced.</returns>
    /// <exception cref="ArgumentNullException">The expression or the evaluator is null.</exception>
    public int Replace(Regex regex, Func<Match, string> evaluator)
    {
        ArgumentNullException.ThrowIfNull(regex);
        ArgumentNullException.ThrowIfNull(evaluator);
        int count = 0;
        foreach (SlideBase page in TextPages())
        {
            count += page.Replace(regex, evaluator);
        }

        return count;
    }

    /// <summary>The slides and their notes pages, in order.</summary>
    private IEnumerable<SlideBase> TextPages()
    {
        foreach (Slide slide in Slides.ToList())
        {
            yield return slide;
            if (slide.Notes is { } notes)
            {
                yield return notes;
            }
        }
    }
}

/// <summary>Finding and replacing text on one page.</summary>
public abstract partial class SlideBase
{
    private static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";

    /// <summary>A character no pattern matches by accident, for a field, which matches do not reach into.</summary>
    private const char FieldMark = '￼';

    /// <summary>Finds every occurrence of <paramref name="find"/> on this page, as <see cref="Presentation.Find(string, FindOptions?)"/> does.</summary>
    /// <exception cref="ArgumentException">The text to find is null or empty.</exception>
    public IReadOnlyList<SlideTextMatch> Find(string find, FindOptions? options = null) => Find(FindReplace.RegexFor(find, options ?? new FindOptions()));

    /// <summary>Finds every match of <paramref name="regex"/> on this page.</summary>
    /// <exception cref="ArgumentNullException">The expression is null.</exception>
    public IReadOnlyList<SlideTextMatch> Find(Regex regex)
    {
        ArgumentNullException.ThrowIfNull(regex);
        List<SlideTextMatch> found = [];
        foreach ((SlideShape shape, _, TextParagraph? model, XElement paragraph, _, _) in TextParagraphs(withDrawings: false))
        {
            (string text, _) = TextOf(paragraph);
            foreach (Match match in FindReplace.MatchesIn(regex, text))
            {
                if (match.Length > 0 && match.Value.IndexOf(FieldMark, StringComparison.Ordinal) < 0)
                {
                    found.Add(new SlideTextMatch(this, shape, model, match.Index, match.Length, match.Value));
                }
            }
        }

        return found;
    }

    /// <summary>Replaces every occurrence of <paramref name="find"/> on this page, as <see cref="Presentation.Replace(string, string, FindOptions?)"/> does.</summary>
    /// <returns>How many occurrences were replaced.</returns>
    /// <exception cref="ArgumentException">The text to find is null or empty.</exception>
    /// <exception cref="ArgumentNullException">The replacement is null.</exception>
    public int Replace(string find, string replacement, FindOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return Replace(FindReplace.RegexFor(find, options ?? new FindOptions()), _ => replacement);
    }

    /// <summary>Replaces every match of <paramref name="regex"/> on this page; <paramref name="replacement"/> may name groups as $1 or ${name}.</summary>
    /// <returns>How many matches were replaced.</returns>
    /// <exception cref="ArgumentNullException">The expression or the replacement is null.</exception>
    public int Replace(Regex regex, string replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        return Replace(regex, m => m.Result(replacement));
    }

    /// <summary>Replaces every match of <paramref name="regex"/> on this page with what <paramref name="evaluator"/> returns for it.</summary>
    /// <returns>How many matches were replaced.</returns>
    /// <exception cref="ArgumentNullException">The expression or the evaluator is null.</exception>
    public int Replace(Regex regex, Func<Match, string> evaluator)
    {
        ArgumentNullException.ThrowIfNull(regex);
        ArgumentNullException.ThrowIfNull(evaluator);
        int count = 0;
        HashSet<TextBody> touched = [];
        HashSet<XmlPart> parts = [];
        foreach ((_, TextBody? body, _, XElement paragraph, XmlPart part, bool counted) in TextParagraphs(withDrawings: true).ToList())
        {
            (string text, List<(XElement Node, int Start, int Length)> pieces) = TextOf(paragraph);
            if (text.Length == 0)
            {
                continue;
            }

            List<Match> matches = [.. FindReplace.MatchesIn(regex, text).Where(m => m.Length > 0 && m.Value.IndexOf(FieldMark, StringComparison.Ordinal) < 0)];
            if (matches.Count == 0)
            {
                continue;
            }

            // Asked from the last match back, then put in place in the order of the text.
            List<(int Start, int Length, string Replacement)> edits = new(matches.Count);
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                edits.Add((matches[i].Index, matches[i].Length, evaluator(matches[i])));
            }

            edits.Sort((a, b) => a.Start.CompareTo(b.Start));
            Apply(paragraph, pieces, edits);

            if (counted)
            {
                count += matches.Count;
            }

            parts.Add(part);
            if (body is not null)
            {
                touched.Add(body);
            }
        }

        foreach (XmlPart part in parts)
        {
            part.MarkChanged();
        }

        foreach (TextBody body in touched)
        {
            body.Refresh();
            body.Changed();
        }

        return count;
    }

    /// <summary>
    /// Every paragraph of text on the page: of its shapes, in groups too, its tables' cells, and its SmartArt diagrams' data
    /// (and, <paramref name="withDrawings"/>, the drawings PowerPoint lays them out as, whose matches are not counted twice).
    /// </summary>
    private IEnumerable<(SlideShape Shape, TextBody? Body, TextParagraph? Model, XElement Paragraph, XmlPart Part, bool Counted)> TextParagraphs(bool withDrawings)
    {
        return Walk(Shapes);

        IEnumerable<(SlideShape, TextBody?, TextParagraph?, XElement, XmlPart, bool)> Walk(SlideShapeCollection shapes)
        {
            foreach (SlideShape shape in shapes.ToList())
            {
                switch (shape)
                {
                    case AutoShape { TextBody: { } body }:
                        foreach (TextParagraph paragraph in body.Paragraphs)
                        {
                            yield return (shape, body, paragraph, paragraph.Element, Xml, true);
                        }

                        break;
                    case GroupShape group:
                        foreach (var inner in Walk(group.Shapes))
                        {
                            yield return inner;
                        }

                        break;
                    case GraphicFrame { Kind: GraphicFrameKind.Table, Table: { } table }:
                        foreach (SlideTableRow row in table.Rows)
                        {
                            foreach (SlideTableCell cell in row.Cells)
                            {
                                if (cell.Element.Element(PptxNames.A + "txBody") is null)
                                {
                                    continue;
                                }

                                TextBody body = cell.TextBody;
                                foreach (TextParagraph paragraph in body.Paragraphs)
                                {
                                    yield return (shape, body, paragraph, paragraph.Element, Xml, true);
                                }
                            }
                        }

                        break;
                    case GraphicFrame { Kind: GraphicFrameKind.Diagram } frame:
                        foreach (var diagram in DiagramParagraphs(frame, withDrawings))
                        {
                            yield return diagram;
                        }

                        break;
                }
            }
        }
    }

    private IEnumerable<(SlideShape, TextBody?, TextParagraph?, XElement, XmlPart, bool)> DiagramParagraphs(GraphicFrame frame, bool withDrawings)
    {
        PptxPackage package = Presentation.Package;
        XElement? relIds = frame.Element.Element(PptxNames.A + "graphic")?.Element(PptxNames.A + "graphicData")?.Element(Dgm + "relIds");
        if ((string?)relIds?.Attribute(PptxNames.R + "dm") is not { } dm || package.Target(PartName, dm) is not { } dataPart)
        {
            yield break;
        }

        XmlPart data;
        try
        {
            data = package.Xml(dataPart);
        }
        catch (DocumentException)
        {
            yield break;
        }

        foreach (XElement paragraph in data.Root.Descendants(Dgm + "t").SelectMany(t => t.Elements(PptxNames.A + "p")).ToList())
        {
            yield return (frame, null, null, paragraph, data, true);
        }

        if (!withDrawings)
        {
            yield break;
        }

        PackagePart? drawingPart = null;
        if (data.Root.Descendants(Dsp + "dataModelExt").FirstOrDefault() is { } extension && (string?)extension.Attribute("relId") is { Length: > 0 } relId)
        {
            drawingPart = package.Target(PartName, relId);
        }

        XmlPart? drawing = null;
        try
        {
            drawing = drawingPart is null ? null : package.Xml(drawingPart);
        }
        catch (DocumentException)
        {
        }

        foreach (XElement paragraph in drawing?.Root.Descendants(Dsp + "txBody").SelectMany(b => b.Elements(PptxNames.A + "p")).ToList() ?? [])
        {
            yield return (frame, null, null, paragraph, drawing!, false);
        }
    }

    /// <summary>A paragraph's text as Find sees it, and where each run, break and field's part of it starts.</summary>
    private static (string Text, List<(XElement Node, int Start, int Length)> Pieces) TextOf(XElement paragraph)
    {
        StringBuilder text = new();
        List<(XElement, int, int)> pieces = [];
        foreach (XElement child in paragraph.Elements())
        {
            string? piece = child.Name.LocalName switch
            {
                "r" when child.Name.Namespace == PptxNames.A => (string?)child.Element(PptxNames.A + "t") ?? "",
                "br" when child.Name.Namespace == PptxNames.A => "\v",
                "fld" when child.Name.Namespace == PptxNames.A => FieldMark.ToString(),
                _ => null,
            };
            if (piece is not null)
            {
                pieces.Add((child, text.Length, piece.Length));
                text.Append(piece);
            }
        }

        return (text.ToString(), pieces);
    }

    /// <summary>
    /// Puts each replacement where its match was: in the first run the match touches, taking the text out of the rest. The
    /// edits are in the order of the text and do not overlap; each run is rewritten and the paragraph put together once,
    /// however many there are.
    /// </summary>
    private static void Apply(XElement paragraph, List<(XElement Node, int Start, int Length)> pieces, List<(int Start, int Length, string Replacement)> edits)
    {
        // What changes in which run, in the order of the text; the two below are only for matches over breaks and whole runs.
        List<(int Piece, int From, int To, string Insert)> changes = new(edits.Count);
        Dictionary<XNode, XElement>? added = null;
        HashSet<XNode>? gone = null;
        int piece = 0;
        foreach ((int start, int length, string replacement) in edits)
        {
            int end = start + length;
            while (piece < pieces.Count && pieces[piece].Start + pieces[piece].Length <= start)
            {
                piece++;
            }

            bool placed = false;
            for (int i = piece; i < pieces.Count && pieces[i].Start < end; i++)
            {
                (XElement node, int pieceStart, int pieceLength) = pieces[i];
                int pieceEnd = pieceStart + pieceLength;
                if (pieceEnd <= start)
                {
                    continue;
                }

                if (node.Name.LocalName == "r")
                {
                    changes.Add((i, Math.Max(start, pieceStart) - pieceStart, Math.Min(end, pieceEnd) - pieceStart, placed ? "" : replacement));
                }
                else
                {
                    // A line break in the match: the replacement goes in a run with the formatting of the run before it.
                    if (!placed && replacement.Length > 0)
                    {
                        XElement? before = null;
                        for (int j = i - 1; j >= 0 && before is null; j--)
                        {
                            before = pieces[j].Node.Name.LocalName == "r" ? pieces[j].Node : null;
                        }

                        (added ??= [])[node] = new XElement(PptxNames.A + "r", new XElement(before?.Element(PptxNames.A + "rPr") ?? new XElement(PptxNames.A + "rPr", new XAttribute("lang", "en-US"))),
                            new XElement(PptxNames.A + "t", replacement));
                    }

                    (gone ??= []).Add(node);
                }

                placed = true;
            }
        }

        for (int c = 0; c < changes.Count;)
        {
            (int i, int from, int to, string insert) = changes[c++];
            XElement node = pieces[i].Node;
            XElement t = node.Element(PptxNames.A + "t") ?? new XElement(PptxNames.A + "t");
            if (t.Parent is null)
            {
                node.Add(t);
            }

            string value = t.Value;
            string result;
            if (c == changes.Count || changes[c].Piece != i)
            {
                result = string.Concat(value.AsSpan(0, from), insert, value.AsSpan(to));
            }
            else
            {
                StringBuilder text = new StringBuilder(value.Length).Append(value, 0, from).Append(insert);
                int kept = to;
                for (; c < changes.Count && changes[c].Piece == i; c++)
                {
                    text.Append(value, kept, changes[c].From - kept).Append(changes[c].Insert);
                    kept = changes[c].To;
                }

                result = text.Append(value, kept, value.Length - kept).ToString();
            }

            t.Value = result;
            if (result.Length == 0 && pieces.Count > 1)
            {
                (gone ??= []).Add(node);
            }
        }

        if (gone is null)
        {
            BreakLines(paragraph, edits);
            return;
        }

        List<XNode> nodes = [];
        foreach (XNode node in paragraph.Nodes())
        {
            if (added is not null && added.TryGetValue(node, out XElement? run))
            {
                nodes.Add(run);
            }

            if (!gone.Contains(node))
            {
                nodes.Add(node);
            }
        }

        paragraph.ReplaceNodes(nodes);
        BreakLines(paragraph, edits);
    }

    /// <summary>A line break a replacement brought is written as <c>a:br</c> between runs of the same formatting.</summary>
    private static void BreakLines(XElement paragraph, List<(int Start, int Length, string Replacement)> edits)
    {
        if (!edits.Exists(e => e.Replacement.Contains(ControlChar.LineBreak)))
        {
            return;
        }

        bool broke = false;
        List<XNode> nodes = [];
        foreach (XNode node in paragraph.Nodes())
        {
            if (node is not XElement { Name.LocalName: "r" } run || run.Element(PptxNames.A + "t")?.Value is not { } text
                || !text.Contains(ControlChar.LineBreak))
            {
                nodes.Add(node);
                continue;
            }

            broke = true;
            XElement? formatting = run.Element(PptxNames.A + "rPr");
            string[] lines = text.Split(ControlChar.LineBreak);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    nodes.Add(new XElement(PptxNames.A + "br", formatting is null ? null : new XElement(formatting)));
                }

                if (lines[i].Length > 0)
                {
                    nodes.Add(new XElement(PptxNames.A + "r", formatting is null ? null : new XElement(formatting), new XElement(PptxNames.A + "t", lines[i])));
                }
            }
        }

        if (broke)
        {
            paragraph.ReplaceNodes(nodes);
        }
    }
}
