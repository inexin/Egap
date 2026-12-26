namespace Egap.Documents;

/// <summary>
/// The body's paragraphs, gathered once for all the STYLEREF fields of an update: by style in document order, and the list
/// numbers asked for so far.
/// </summary>
internal sealed class BodyParagraphs
{
    private readonly List<Paragraph> all = [];
    private readonly Dictionary<Paragraph, int> index = [];
    private readonly Dictionary<Style, List<int>> styled = [];
    private readonly Dictionary<Paragraph, (string Label, bool Full)?> numbers = [];

    public BodyParagraphs(Document document)
    {
        foreach (Paragraph paragraph in document.Descendants<Paragraph>())
        {
            if (paragraph.OwnerStory is not Body)
            {
                continue;
            }

            index[paragraph] = all.Count;
            if (paragraph.Style is { } style)
            {
                if (!styled.TryGetValue(style, out List<int>? found))
                {
                    styled[style] = found = [];
                }

                found.Add(all.Count);
            }

            all.Add(paragraph);
        }
    }

    /// <summary>
    /// The last paragraph with <paramref name="style"/> up to <paramref name="here"/>, or else the first of the body.
    /// </summary>
    public Paragraph? Nearest(Style style, Paragraph here)
    {
        if (!styled.TryGetValue(style, out List<int>? found))
        {
            return null;
        }

        int at = index.TryGetValue(here, out int i) ? found.BinarySearch(i) : -1;
        at = at >= 0 ? at : ~at - 1;
        return all[found[Math.Max(at, 0)]];
    }

    /// <summary>
    /// A paragraph's list number, and whether it names every level above it too; null for a paragraph without one.
    /// </summary>
    public (string Label, bool Full)? Number(Paragraph paragraph)
    {
        if (!numbers.ContainsKey(paragraph))
        {
            // All the paragraphs of the style at once: labels are worked out again after each change to the document.
            foreach (int i in paragraph.Style is { } style && styled.TryGetValue(style, out List<int>? same) ? same : [index[paragraph]])
            {
                numbers[all[i]] = Read(all[i]);
            }
        }

        return numbers[paragraph];
    }

    private static (string Label, bool Full)? Read(Paragraph paragraph)
    {
        if (paragraph.GetEffectiveFormat().List is null || paragraph.ListLabel is not { } label || label.Format.NumberStyle == NumberStyle.Bullet || label.Text.Length == 0)
        {
            return null;
        }

        bool full = true;
        for (int level = 1; level <= label.Level; level++)
        {
            full &= label.Format.LevelText.Contains("%" + level, StringComparison.Ordinal);
        }

        return (label.Text, full);
    }
}
