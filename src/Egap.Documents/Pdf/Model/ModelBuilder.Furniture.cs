using System.Globalization;
using System.Text.RegularExpressions;

using Egap.Pdf;


namespace Egap.Documents.Pdf;

internal sealed partial class ModelBuilder
{
    // A page's furniture and its numberings are read once, for the section starts and then for the headers and footers.
    private readonly Dictionary<(PageDraft, bool), (List<BlockDraft> Blocks, string Key)> bands = [];
    private readonly Dictionary<PageDraft, HashSet<(int Offset, NumberStyle Style)>> numberings = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The pages that start a section of their own among pages of one size: where page numbering changes its offset or its
    /// style, or where the header or footer text changes for good, as from one chapter to the next.
    /// </summary>
    private HashSet<PageDraft> SectionStarts()
    {
        SortedSet<int> changes = [];
        List<HashSet<(int, NumberStyle)>> numbers = [.. pages.Select(NumbersOf)];

        // Numbering changes where two numbered pages in a row agree on one that the pages before did not have.
        (int Offset, NumberStyle Style)? current = null;
        for (int i = 0, next = 0; i < pages.Count; i++)
        {
            if (numbers[i].Count == 0 || (current is { } held && numbers[i].Contains(held)))
            {
                continue;
            }

            for (next = Math.Max(next, i + 1); next < pages.Count && numbers[next].Count == 0; next++)
            {
            }

            // Where the two agree on more than one numbering, the one that holds for the most pages from here on counts.
            List<(int Offset, NumberStyle Style)> common = next < pages.Count ? [.. numbers[i].Where(numbers[next].Contains)] : [];
            if (common.Count > 0)
            {
                (int Offset, NumberStyle Style) agreed = common.Count == 1 ? common[0]
                    : common.MaxBy(n => numbers.Skip(next).Where(set => set.Count > 0).TakeWhile(set => set.Contains(n)).Count());
                // Pages before the first number that it would count as none or less do not take it.
                if (current is not null || (i > 0 && pages[0].Content.Index + 1 + agreed.Item1 < 1))
                {
                    changes.Add(i);
                }

                current = agreed;
            }
        }

        foreach (bool header in (bool[])[true, false])
        {
            List<string> keys = [.. pages.Select(p => Band(p, header).Key)];

            // Odd and even pages apart, as their texts can alternate.
            foreach (int side in (int[])[0, 1])
            {
                Dictionary<string, (int Count, int Last)> all = [];
                for (int i = side; i < pages.Count; i += 2)
                {
                    all[keys[i]] = (all.GetValueOrDefault(keys[i]).Count + 1, i);
                }

                HashSet<string> seen = [];
                int latest = -1;
                bool ran = false;
                for (int i = side; i < pages.Count; i += 2)
                {
                    string key = keys[i];
                    if (key.Length == 0)
                    {
                        continue;
                    }

                    // Text that ran over pages gives way to new text that stays, and none of the old comes back.
                    if (ran && !seen.Contains(key) && latest < i && all[key].Count >= 2)
                    {
                        changes.Add(i);
                        seen.Clear();
                        latest = -1;
                        ran = false;
                    }

                    seen.Add(key);
                    ran |= all[key].Count >= 2;
                    latest = Math.Max(latest, all[key].Last);
                }
            }
        }

        // A change seen on two pages in a row is one change.
        HashSet<PageDraft> starts = new(ReferenceEqualityComparer.Instance);
        int last = -2;
        foreach (int change in changes)
        {
            if (change > last + 1)
            {
                starts.Add(pages[change]);
                last = change;
            }
        }

        return starts;
    }

    /// <summary>
    /// Running headers and footers for a run of same-sized pages (design Q4): the text most of its pages repeat (numbers aside)
    /// becomes the primary header or footer, a first page that differs gets its own, and pages that alternate get even and
    /// odd ones. A page number becomes a PAGE field, a page count a NUMPAGES field, and numbering that does not start at the
    /// first page's place sets where the section's numbering starts.
    /// </summary>
    private void Headers(Section section, SectionPlan plan, List<SectionPlan> plans)
    {
        int first = plan.FirstPage.Content.Index;
        int end = plans.FirstOrDefault(p => p.Group > plan.Group)?.FirstPage.Content.Index ?? pages[^1].Content.Index + 1;
        List<PageDraft> run = [.. pages.Where(p => p.Content.Index >= first && p.Content.Index < end)];
        if (run.Count == 0)
        {
            return;
        }

        // A page with nothing for the body is not written, so the section starts at the first page that has something.
        int lead = plan.Items.Count > 0 ? Math.Max(0, run.IndexOf(plan.Items[0].Page)) : 0;
        (int Offset, NumberStyle Style)? numbering = Numbering(run);
        if (numbering is (int offset, NumberStyle style))
        {
            // A section after one whose numbering was set says where its own starts.
            int start = run[lead].Content.Index + 1 + offset;
            if (start >= 1 && (offset != 0 || document.Sections.Any(s => s != section && s.PageSetup.PageNumberStart is not null)))
            {
                section.PageSetup.PageNumberStart = start;
            }

            if (style != NumberStyle.Decimal)
            {
                section.PageSetup.PageNumberStyle = style;
            }
        }

        Frame frame = new(plan.Left, plan.Width - plan.Right);
        foreach (bool header in (bool[])[true, false])
        {
            List<List<BlockDraft>> furniture = [.. run.Select(p => Band(p, header).Blocks)];
            List<string> keys = [.. run.Select(p => Band(p, header).Key)];
            ILookup<string, int> alike = Enumerable.Range(0, run.Count).ToLookup(i => keys[i]);
            List<PageWord>?[] words = new List<PageWord>?[run.Count];
            List<PageWord> Words(int i) => words[i] ??= [.. furniture[i].SelectMany(b => b.Lines).SelectMany(l => l.Words)];

            void Story(HeaderFooterKind kind, int at) => Fill(section, kind, furniture[at], frame, Fields(at));

            // The words of one page's furniture that count: the page number where the same word on the pages with the same
            // text counts with the page, and the page count where it follows that number ("3 of 12", "3 / 12").
            Dictionary<PageWord, string> Fields(int at)
            {
                Dictionary<PageWord, string> fields = new(ReferenceEqualityComparer.Instance);
                if (numbering is not (int offset, NumberStyle style))
                {
                    return fields;
                }

                List<PageWord> template = Words(at);
                string number = Label(run[at].Content.Index + 1 + offset, style);
                string total = run.Count.ToString(CultureInfo.InvariantCulture);
                List<int> peers = [.. alike[keys[at]].Where(i => i != at && Words(i).Count == template.Count)];
                for (int k = 0; k < template.Count; k++)
                {
                    if (Core(template[k].Text) is not string core)
                    {
                        continue;
                    }

                    if (core == total && k >= 2 && fields.GetValueOrDefault(template[k - 2]) == "PAGE" && template[k - 1].Text.Length <= 3)
                    {
                        fields[template[k]] = "NUMPAGES";
                    }
                    else if (core == number && peers.Count(i => Core(Words(i)[k].Text) == Label(run[i].Content.Index + 1 + offset, style)) * 2 >= peers.Count)
                    {
                        fields[template[k]] = "PAGE";
                    }
                }

                return fields;
            }

            string? primary = keys.Where(k => k.Length > 0).GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (primary is null)
            {
                // A section without a header or footer of its own shows the one before it, so these pages get an empty one.
                if (document.Sections.TakeWhile(s => s != section).Any(s => s.HeadersFooters.Any(story => story.IsHeader == header)))
                {
                    Fill(section, header ? HeaderFooterKind.HeaderPrimary : HeaderFooterKind.FooterPrimary, [], frame, []);
                }

                continue;
            }

            double distance = header ? furniture.Where(f => f.Count > 0).Min(f => f[0].Box.Top)
                : run.Zip(furniture).Where(p => p.Second.Count > 0).Min(p => p.First.Content.Height - p.Second.Max(b => b.Box.Bottom));
            if (header)
            {
                section.PageSetup.HeaderDistance = Math.Max(0, Math.Round(distance * 2) / 2);
            }
            else
            {
                section.PageSetup.FooterDistance = Math.Max(0, Math.Round(distance * 2) / 2);
            }

            // Even and odd pages alternate when each repeats its own text.
            int Number(int i) => run[i].Content.Index + 1 + (numbering?.Offset ?? 0);
            List<int> rest = [.. Enumerable.Range(0, run.Count).Where(i => i != lead)];
            string? even = Most(rest.Where(i => Number(i) % 2 == 0).Select(i => keys[i]));
            string? odd = Most(rest.Where(i => Number(i) % 2 == 1).Select(i => keys[i]));
            bool alternate = even is not null && odd is not null && even != odd && rest.Count(i => keys[i] == even) >= 2 && rest.Count(i => keys[i] == odd) >= 2;
            if (alternate)
            {
                document.Settings.EvenAndOddHeaders = true;
                Story(header ? HeaderFooterKind.HeaderEven : HeaderFooterKind.FooterEven, rest.First(i => keys[i] == even));
                Story(header ? HeaderFooterKind.HeaderPrimary : HeaderFooterKind.FooterPrimary, rest.First(i => keys[i] == odd));
            }
            else
            {
                Story(header ? HeaderFooterKind.HeaderPrimary : HeaderFooterKind.FooterPrimary, keys.IndexOf(primary));
            }

            if (keys[lead] != primary && !(alternate && (keys[lead] == even || keys[lead] == odd)) && run.Count > 1)
            {
                section.PageSetup.DifferentFirstPage = true;
                Story(header ? HeaderFooterKind.HeaderFirst : HeaderFooterKind.FooterFirst, lead);
            }
        }
    }

    /// <summary>
    /// Fills in the first-page and even-page headers and footers a section lacks. Turning either kind on applies to headers
    /// and footers alike, so the one that does not differ is the primary one again.
    /// </summary>
    private void FillHeaderKinds()
    {
        foreach (Section section in document.Sections)
        {
            foreach ((HeaderFooterKind primary, HeaderFooterKind even, HeaderFooterKind first) in ((HeaderFooterKind, HeaderFooterKind, HeaderFooterKind)[])
                [(HeaderFooterKind.HeaderPrimary, HeaderFooterKind.HeaderEven, HeaderFooterKind.HeaderFirst), (HeaderFooterKind.FooterPrimary, HeaderFooterKind.FooterEven, HeaderFooterKind.FooterFirst)])
            {
                if (section.HeadersFooters[primary] is not HeaderFooter source)
                {
                    continue;
                }

                if (document.Settings.EvenAndOddHeaders)
                {
                    Copy(section, source, even);
                }

                if (section.PageSetup.DifferentFirstPage == true)
                {
                    Copy(section, source, first);
                }
            }
        }

        static void Copy(Section section, HeaderFooter source, HeaderFooterKind kind)
        {
            if (section.HeadersFooters[kind] is not null)
            {
                return;
            }

            HeaderFooter copy = section.HeadersFooters.GetOrAdd(kind);
            foreach (Block old in copy.Blocks.ToList())
            {
                old.Remove();
            }

            foreach (Block block in source.Blocks)
            {
                copy.Blocks.Add((Block)block.Clone());
            }
        }
    }

    /// <summary>Fills a header or footer from one page's furniture: a paragraph per line, blocks on one line apart by centre and right tabs.</summary>
    private void Fill(Section section, HeaderFooterKind kind, List<BlockDraft> blocks, Frame frame, Dictionary<PageWord, string> fields)
    {
        HeaderFooter part = section.HeadersFooters.GetOrAdd(kind);
        foreach (Block old in part.Blocks.ToList())
        {
            old.Remove();
        }

        writer.Fields = fields.GetValueOrDefault;
        try
        {
            List<List<BlockDraft>> rows = [];
            foreach (BlockDraft block in blocks.OrderBy(b => b.Lines[0].Baseline))
            {
                if (rows.Count > 0 && Math.Abs(rows[^1][0].Lines[0].Baseline - block.Lines[0].Baseline) < block.Lines[0].Size * 0.5)
                {
                    rows[^1].Add(block);
                }
                else
                {
                    rows.Add([block]);
                }
            }

            double center = (frame.Left + frame.Right) / 2;
            foreach (List<BlockDraft> row in rows)
            {
                row.Sort((a, b) => a.Box.Left.CompareTo(b.Box.Left));
                if (row.Count == 1)
                {
                    StyleEntry entry = styles.For(row[0]);
                    Paragraph paragraph = Line(entry);
                    PageBox box = row[0].Box;
                    paragraph.Format.Alignment = Math.Abs(((box.Left + box.Right) / 2) - center) < frame.Width * 0.05 ? ParagraphAlignment.Center
                        : box.Left > center && frame.Right - box.Right < frame.Width * 0.1 ? ParagraphAlignment.Right : ParagraphAlignment.Left;
                    writer.Write(paragraph, row[0].Lines, entry.Font);
                    part.Blocks.Add(paragraph);
                    continue;
                }

                // Blocks side by side, line by line: a block of two lines gives a second paragraph.
                List<List<(PageLine Line, BlockDraft Block)>> across = [];
                foreach ((PageLine Line, BlockDraft Block) item in row.SelectMany(b => b.Lines.Select(l => (l, b))).OrderBy(i => i.l.Baseline))
                {
                    if (across.Count > 0 && Math.Abs(across[^1][0].Line.Baseline - item.Line.Baseline) < item.Line.Size * 0.5)
                    {
                        across[^1].Add(item);
                    }
                    else
                    {
                        across.Add([item]);
                    }
                }

                foreach (List<(PageLine Line, BlockDraft Block)> line in across)
                {
                    StyleEntry entry = styles.For(line[0].Block);
                    Paragraph paragraph = Line(entry);
                    paragraph.Format.Alignment = ParagraphAlignment.Left;
                    paragraph.Format.TabStops = [new TabStop(Math.Round(frame.Width / 2), TabAlignment.Center), new TabStop(Math.Round(frame.Width), TabAlignment.Right)];
                    int stop = 0;
                    foreach ((PageLine text, BlockDraft block) in line.OrderBy(i => i.Line.Box.Left))
                    {
                        PageBox box = block.Box;
                        int at = Math.Abs(((box.Left + box.Right) / 2) - center) < frame.Width * 0.1 ? 1 : box.Left > center ? 2 : 0;
                        for (; stop < at; stop++)
                        {
                            paragraph.AddTab();
                        }

                        writer.Write(paragraph, [text], entry.Font);
                    }

                    part.Blocks.Add(paragraph);
                }
            }
        }
        finally
        {
            writer.Fields = null;
        }

        if (part.Blocks.Count == 0)
        {
            part.Blocks.Add(new Paragraph(document));
        }
    }

    private Paragraph Line(StyleEntry entry)
    {
        Paragraph paragraph = new(document) { Style = entry.Style };
        paragraph.Format.SpaceBefore = 0;
        paragraph.Format.SpaceAfter = 0;
        paragraph.Format.LeftIndent = 0;
        paragraph.Format.FirstLineIndent = 0;
        return paragraph;
    }

    /// <summary>
    /// A page's header or footer blocks from the top, and their text with digits as one sign, to compare across pages.
    /// </summary>
    private (List<BlockDraft> Blocks, string Key) Band(PageDraft page, bool header)
    {
        if (!bands.TryGetValue((page, header), out (List<BlockDraft> Blocks, string Key) band))
        {
            List<BlockDraft> blocks = [.. page.Blocks.Where(b => Furniture(b) && (b.Box.Top < page.Content.Height / 2) == header).OrderBy(b => b.Box.Top)];
            bands[(page, header)] = band = (blocks, string.Join("|", blocks.Select(b => Digits().Replace(b.Text, "#"))));
        }

        return band;
    }

    private static string? Most(IEnumerable<string> keys)
    {
        return keys.Where(k => k.Length > 0).GroupBy(k => k).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>
    /// How the pages are numbered: the offset between the number a page shows in its furniture and its place in the run that
    /// most pages agree on, and whether the numbers are arabic or roman. Null when no page shows its number.
    /// </summary>
    private (int Offset, NumberStyle Style)? Numbering(List<PageDraft> run)
    {
        Dictionary<(int, NumberStyle), int> votes = [];
        foreach (PageDraft page in run)
        {
            foreach ((int, NumberStyle) numbered in NumbersOf(page))
            {
                votes[numbered] = votes.GetValueOrDefault(numbered) + 1;
            }
        }

        if (votes.Count == 0)
        {
            return null;
        }

        KeyValuePair<(int, NumberStyle), int> best = votes.MaxBy(v => v.Value);
        return best.Value >= Math.Min(2, run.Count) ? best.Key : null;
    }

    private HashSet<(int Offset, NumberStyle Style)> NumbersOf(PageDraft page)
    {
        if (numberings.Count == 0)
        {
            // A word that stands unchanged at the same place on the page beside is running text, not a page's number.
            List<HashSet<(string, double, double)>> words = [.. pages.Select(p => NumberWords(p).Select(Stands).ToHashSet())];
            for (int i = 0; i < pages.Count; i++)
            {
                numberings[pages[i]] = Numbers(pages[i], NumberWords(pages[i]).Where(w =>
                    !(i > 0 && words[i - 1].Contains(Stands(w))) && !(i + 1 < pages.Count && words[i + 1].Contains(Stands(w)))));
            }
        }

        return numberings.TryGetValue(page, out HashSet<(int Offset, NumberStyle Style)>? numbers) ? numbers : [];

        static IEnumerable<PageWord> NumberWords(PageDraft of) => of.Blocks.Where(Furniture).SelectMany(b => b.Lines).SelectMany(l => l.Words);

        static (string, double, double) Stands(PageWord word) => (word.Text, Math.Round(word.Box.Left), Math.Round(word.Box.Top));
    }

    /// <summary>The numberings a page's furniture could be showing: the offset from its place in the file, and the style.</summary>
    private static HashSet<(int Offset, NumberStyle Style)> Numbers(PageDraft page, IEnumerable<PageWord> words)
    {
        HashSet<(int, NumberStyle)> seen = [];
        foreach (PageWord word in words)
        {
            if (Core(word.Text) is not string core)
            {
                continue;
            }

            (int Value, NumberStyle Style)? number = core.All(char.IsAsciiDigit) && core.Length <= 5 ? (int.Parse(core, CultureInfo.InvariantCulture), NumberStyle.Decimal)
                : ListBuilder.Parse(core, true) is { Style: NumberStyle.LowerRoman or NumberStyle.UpperRoman } roman ? (roman.Value, roman.Style) : null;
            if (number is (int value, NumberStyle style))
            {
                seen.Add((value - page.Content.Index - 1, style));
            }
        }

        return seen;
    }

    /// <summary>A word's letters and digits without the punctuation around them ("- 3 -" gives "3"); null when that leaves nothing.</summary>
    private static string? Core(string text)
    {
        string core = text.Trim().Trim('-', '\u2013', '\u2014', '(', ')', '[', ']', '.', '|', '/', ',');
        return core.Length == 0 || !core.All(char.IsLetterOrDigit) ? null : core;
    }

    private static string Label(int number, NumberStyle style)
    {
        if (style is not (NumberStyle.LowerRoman or NumberStyle.UpperRoman) || number <= 0)
        {
            return number.ToString(CultureInfo.InvariantCulture);
        }

        string[] thousands = ["", "M", "MM", "MMM"], hundreds = ["", "C", "CC", "CCC", "CD", "D", "DC", "DCC", "DCCC", "CM"];
        string[] tens = ["", "X", "XX", "XXX", "XL", "L", "LX", "LXX", "LXXX", "XC"], ones = ["", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX"];
        string roman = thousands[Math.Min(number / 1000, 3)] + hundreds[number / 100 % 10] + tens[number / 10 % 10] + ones[number % 10];
        return style == NumberStyle.LowerRoman ? roman.ToLowerInvariant() : roman;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
