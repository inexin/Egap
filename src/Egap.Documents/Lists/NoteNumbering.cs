namespace Egap.Documents;

/// <summary>A section's own settings for its footnotes or endnotes; null where it takes the document's.</summary>
internal sealed record NoteRules(bool? Restarts, int? StartAt, NumberStyle? Style);

/// <summary>
/// Footnote and endnote marks: numbered in document order through the section bodies, footnotes 1, 2, 3 and endnotes i, ii,
/// iii as Word does by default; notes with a custom mark keep it and are not counted. A file may number each section anew, or
/// give a section its own format and first number. Kept until the document changes.
/// </summary>
internal static class NoteNumbering
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, State> States = new();

    public static string Mark(Footnote note)
    {
        if (note.CustomMark is { } custom)
        {
            return custom;
        }

        Document document = note.Document;
        State state = States.GetValue(document, _ => new State());
        if (state.Version != document.TreeVersion || state.Numbers is null)
        {
            state.Numbers = Compute(document);
            state.Version = document.TreeVersion;
        }

        return state.Numbers.TryGetValue(note, out (int Number, NumberStyle Style) found) ? Numbering.Format(found.Number, found.Style) : "";
    }

    private static Dictionary<Footnote, (int Number, NumberStyle Style)> Compute(Document document)
    {
        Dictionary<Footnote, (int Number, NumberStyle Style)> numbers = [];
        DocumentSettings settings = document.Settings;
        int footnotes = 0, endnotes = 0;
        bool first = true;
        foreach (Section section in document.Sections)
        {
            NoteRules? footnote = section.FootnoteRules, endnote = section.EndnoteRules;
            if (first || (footnote?.Restarts ?? settings.FootnotesRestartEachSection))
            {
                footnotes = (footnote?.StartAt ?? settings.FootnoteStartAt) - 1;
            }

            if (first || (endnote?.Restarts ?? settings.EndnotesRestartEachSection))
            {
                endnotes = (endnote?.StartAt ?? settings.EndnoteStartAt) - 1;
            }

            first = false;
            NumberStyle footnoteStyle = footnote?.Style ?? settings.FootnoteNumberStyle, endnoteStyle = endnote?.Style ?? settings.EndnoteNumberStyle;
            foreach (Footnote note in section.Body.Descendants<Footnote>())
            {
                if (note.CustomMark is null)
                {
                    numbers[note] = note.Kind == NoteKind.Footnote ? (++footnotes, footnoteStyle) : (++endnotes, endnoteStyle);
                }
            }
        }

        return numbers;
    }

    private sealed class State
    {
        public long Version { get; set; } = -1;

        public Dictionary<Footnote, (int Number, NumberStyle Style)>? Numbers { get; set; }
    }
}
