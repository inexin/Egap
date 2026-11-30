namespace Egap.Documents.Benchmarks;

/// <summary>
/// Generated documents for the compare benchmarks: about 560 words a page (Letter, the default style), in paragraphs of 40
/// to 120 words, with a heading every 12 paragraphs and a five-row table every 30. EGAP_COMPARE_PAGES=1 prints the page
/// counts. Egap.Documents.Tests builds this file too, for the compare's allocation budgets.
/// </summary>
internal static class CompareSamples
{
    private static readonly string[] Vocabulary =
    [
        "the", "of", "and", "to", "in", "a", "is", "that", "for", "it", "as", "with", "be", "on", "not", "this", "by", "are",
        "or", "at", "from", "which", "but", "have", "all", "any", "may", "shall", "will", "party", "agreement", "notice",
        "term", "section", "contract", "payment", "within", "days", "after", "before", "written", "consent", "provided",
        "under", "each", "other", "such", "time", "price", "goods", "services", "delivery", "period", "date", "law",
        "court", "rights", "obligations", "terminate", "breach", "remedy", "liability", "damages", "loss", "insurance",
        "property", "confidential", "information", "disclose", "employee", "supplier", "customer", "invoice", "amount",
    ];

    /// <summary>A document of about <paramref name="pages"/> pages.</summary>
    public static Document Make(int pages, int seed)
    {
        Random random = new(seed);
        Document document = new();
        Body body = document.AddSection().Body;
        int words = 0;
        for (int p = 0; words < pages * 560; p++)
        {
            if (p % 12 == 0)
            {
                body.AddParagraph($"Section {p / 12 + 1} {Words(random, 3)}");
            }

            if (p % 30 == 29)
            {
                Table table = body.AddTable(5, 3);
                foreach (Cell cell in table.Descendants<Cell>())
                {
                    cell.Paragraphs.First().AddRun(Words(random, 1 + random.Next(4)));
                }
            }

            int count = 40 + random.Next(81);
            body.AddParagraph(Words(random, count));
            words += count;
        }

        return document;
    }

    /// <summary>
    /// A copy with <paramref name="share"/> of its paragraphs edited the way people edit: words replaced, inserted and
    /// deleted, and paragraphs added and removed.
    /// </summary>
    public static Document Edit(Document document, double share, int seed)
    {
        Random random = new(seed);
        Document copy = document.Clone();
        List<Paragraph> paragraphs = [.. copy.Sections[0].Body.Paragraphs];
        int edits = (int)Math.Round(paragraphs.Count * share);
        HashSet<int> chosen = [];
        while (chosen.Count < edits)
        {
            chosen.Add(random.Next(paragraphs.Count));
        }

        foreach (int index in chosen)
        {
            Paragraph paragraph = paragraphs[index];
            string[] text = paragraph.GetText().TrimEnd('\r').Split(' ');
            switch (random.Next(10))
            {
                case < 5:
                    text[random.Next(text.Length)] = Words(random, 1);
                    text[random.Next(text.Length)] = Words(random, 1);
                    Replace(paragraph, string.Join(' ', text));
                    break;
                case < 7:
                    int at = random.Next(text.Length);
                    Replace(paragraph, string.Join(' ', [.. text[..at], Words(random, 3), .. text[at..]]));
                    break;
                case < 8:
                    int from = random.Next(text.Length);
                    Replace(paragraph, string.Join(' ', [.. text[..from], .. text[Math.Min(text.Length, from + 4)..]]));
                    break;
                case < 9:
                    paragraph.Remove();
                    break;
                default:
                    Paragraph added = new(copy);
                    added.AddRun(Words(random, 40 + random.Next(40)));
                    NodeCollection<Block> blocks = copy.Sections[0].Body.Blocks;
                    blocks.Insert(blocks.IndexOf(paragraph) + 1, added);
                    break;
            }
        }

        return copy;
    }

    private static void Replace(Paragraph paragraph, string text)
    {
        paragraph.Inlines.Clear();
        paragraph.AddRun(text);
    }

    private static string Words(Random random, int count)
    {
        return string.Join(' ', Enumerable.Range(0, count).Select(_ => Vocabulary[random.Next(Vocabulary.Length)]));
    }
}
