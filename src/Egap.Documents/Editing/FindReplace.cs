using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Egap.Documents;

/// <summary>How <see cref="Node.Find(string, FindOptions?)"/> and <see cref="Node.Replace(string, string, FindOptions?)"/> match.</summary>
public sealed class FindOptions
{
    /// <summary>Upper and lower case must match.</summary>
    public bool MatchCase { get; init; }

    /// <summary>Only whole words match.</summary>
    public bool WholeWord { get; init; }

    /// <summary>Text with a tracked deletion is left out of matching, as Word's Find does by default with markup shown.</summary>
    public bool SkipDeletedText { get; init; } = true;
}

/// <summary>
/// A match <see cref="Node.Find(string, FindOptions?)"/> found: where it is in its paragraph's text as Find sees it (runs
/// joined, a tab as \t, a line break as \v, field codes left out, deleted text left out unless the options keep it) and the
/// text it matched.
/// </summary>
/// <param name="Paragraph">The paragraph the match is in; matches never span paragraphs.</param>
/// <param name="Start">Where the match starts in the paragraph's text as Find sees it.</param>
/// <param name="Length">How many characters it covers.</param>
/// <param name="Value">The text it matched.</param>
public sealed record TextMatch(Paragraph Paragraph, int Start, int Length, string Value);

/// <summary>
/// Find and Replace over text that crosses run boundaries (Phase 6 design Q3): each paragraph's text is matched as one
/// string, with tabs and line breaks as their control characters; a replacement takes the formatting of the first run the
/// match touches, as Aspose.Words and GemBox.Document do. Matches never span paragraphs. A field's code is not text: only
/// its result is matched and changed, as in Word.
/// </summary>
internal static class FindReplace
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Per story, the open fields at the start of each paragraph that starts inside one, from one walk of the story. A
    /// replacement changes no field character, so the walk stays good while only Find and Replace change the story.
    /// </summary>
    private static readonly ConditionalWeakTable<Story, FieldStates> States = new();

    /// <summary>The open fields at a point, innermost first: whether its code is being read, and how many codes are open.</summary>
    private sealed record Open(bool InCode, Open? Outer)
    {
        public int Codes { get; } = (Outer?.Codes ?? 0) + (InCode ? 1 : 0);
    }

    /// <summary>
    /// The paragraphs are never changed once made, so that threads reading one document can share them; only a
    /// replacement, which changes the document anyway, moves the version on.
    /// </summary>
    private sealed class FieldStates(long version, Dictionary<Paragraph, Open> starts)
    {
        public long Version { get; set; } = version;

        public Dictionary<Paragraph, Open> Starts { get; } = starts;
    }

    /// <summary>The regular expression that finds <paramref name="find"/> as the options say.</summary>
    public static Regex RegexFor(string find, FindOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(find);
        string pattern = Regex.Escape(find);
        RegexOptions flags = (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant;
        if (options.WholeWord)
        {
            // Thai, Lao, Khmer and Myanmar have no spaces between words, so \b never falls inside a run of their letters:
            // an edge of such a letter is checked against the dictionary word boundaries instead.
            bool dictionaryStart = DictionaryWords.IsComplexContext(find, first: true);
            bool dictionaryEnd = DictionaryWords.IsComplexContext(find, first: false);
            // No word character may join on at either end, whatever character the text itself starts or ends with: "C#" is a
            // word of its own in "C# here" and not in "C#x". Beside a letter or digit, \b says that and is the quicker test.
            string start = dictionaryStart ? string.Empty : char.IsLetterOrDigit(find[0]) ? @"\b" : @"(?<!\w)";
            string end = dictionaryEnd ? string.Empty : char.IsLetterOrDigit(find[^1]) ? @"\b" : @"(?!\w)";
            pattern = start + pattern + end;
            if (dictionaryStart || dictionaryEnd)
            {
                return new DictionaryWords.WholeWordRegex(pattern, flags, Timeout, dictionaryStart, dictionaryEnd);
            }
        }

        return new Regex(pattern, flags, Timeout);
    }

    internal static IEnumerable<Match> MatchesIn(Regex regex, string text)
    {
        return regex is DictionaryWords.WholeWordRegex words ? words.WholeWords(text) : regex.Matches(text);
    }

    public static int Replace(Node scope, string find, string replacement, FindOptions? options)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        options ??= new FindOptions();
        return Replace(scope, RegexFor(find, options), _ => replacement, options);
    }

    /// <summary>Every match in the paragraphs under <paramref name="scope"/>, in document order.</summary>
    public static IReadOnlyList<TextMatch> Find(Node scope, Regex regex, FindOptions? options)
    {
        ArgumentNullException.ThrowIfNull(regex);
        options ??= new FindOptions();
        List<TextMatch> found = [];
        foreach (Paragraph paragraph in scope is Paragraph p ? [p] : scope.Descendants<Paragraph>())
        {
            (string text, _) = TextOf(paragraph, options);
            int first = found.Count;
            foreach (Match match in MatchesIn(regex, text))
            {
                if (match.Length > 0)
                {
                    found.Add(new TextMatch(paragraph, match.Index, match.Length, match.Value));
                }
            }

            if (regex.RightToLeft)
            {
                found.Reverse(first, found.Count - first);
            }
        }

        return found;
    }

    public static int Replace(Node scope, Regex regex, Func<Match, string> replacement, FindOptions? options)
    {
        ArgumentNullException.ThrowIfNull(regex);
        ArgumentNullException.ThrowIfNull(replacement);
        options ??= new FindOptions();
        List<Paragraph> paragraphs = scope is Paragraph p ? [p] : [.. scope.Descendants<Paragraph>()];
        int count = 0;
        foreach (Paragraph paragraph in paragraphs)
        {
            count += ReplaceIn(paragraph, regex, replacement, options);
        }

        return count;
    }

    private static int ReplaceIn(Paragraph paragraph, Regex regex, Func<Match, string> replacement, FindOptions options)
    {
        (string text, List<(Inline Node, int Start)> pieces) = TextOf(paragraph, options);
        if (text.Length == 0)
        {
            return 0;
        }

        List<Match> matches = [.. MatchesIn(regex, text).Where(m => m.Length > 0)];
        if (regex.RightToLeft)
        {
            // Such a regex gives them from the end; they are applied from the end of this list.
            matches.Reverse();
        }
        if (matches.Count == 0)
        {
            return 0;
        }

        Story? story = paragraph.OwnerStory;
        FieldStates? states = story is not null && States.TryGetValue(story, out FieldStates? cached) && cached.Version == story.Version ? cached : null;

        // Replacing text adds and removes no field character, so what was found about the story's fields stays true, unless
        // the caller's replacement function changes the story itself.
        long version = story?.Version ?? 0;
        long expected = version;
        bool own = story is not null;

        // From the last match back, so earlier offsets stay right while later text changes.
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            Match match = matches[i];
            string with = replacement(match);
            own = own && story!.Version == expected;
            Apply(paragraph, pieces, match.Index, match.Length, with);
            expected = story?.Version ?? 0;
        }

        if (own)
        {
            if (states is not null)
            {
                states.Version = story!.Version;
            }

            Field.KeepEnds(story!, version);
        }

        return matches.Count;
    }

    /// <summary>The paragraph's matchable text and where each inline's part of it starts.</summary>
    private static (string Text, List<(Inline Node, int Start)> Pieces) TextOf(Paragraph paragraph, FindOptions options)
    {
        StringBuilder text = new();
        List<(Inline, int)> pieces = [];
        Open? open = OpenAtStart(paragraph);
        foreach (Node node in paragraph.Descendants())
        {
            if (node.OwnerStory != paragraph.OwnerStory || node is not Inline inline)
            {
                continue;
            }

            if (inline is FieldStart or FieldSeparator or FieldEnd)
            {
                // A start without a separator or an end is no field: what follows it is text.
                if (inline is not FieldStart start || paragraph.OwnerStory is not { } story || Field.BeginsCode(story, start))
                {
                    open = Step(open, inline);
                }

                continue;
            }

            if (open is { Codes: > 0 })
            {
                continue;
            }

            if (options.SkipDeletedText && inline.Revision is { Removes: true })
            {
                continue;
            }

            string? piece = inline switch
            {
                Run run => run.Text,
                Tab => "\t",
                Break { Kind: BreakKind.Line } => "\v",
                _ => null,
            };
            if (piece is not null)
            {
                pieces.Add((inline, text.Length));
                text.Append(piece);
            }
        }

        return (text.ToString(), pieces);
    }

    private static Open? Step(Open? open, Node node) => node switch
    {
        FieldStart => new Open(true, open),
        FieldSeparator when open is not null => new Open(false, open.Outer),
        FieldEnd when open is not null => open.Outer,
        _ => open,
    };

    /// <summary>The fields begun in earlier paragraphs of the story that are still open where this one starts.</summary>
    private static Open? OpenAtStart(Paragraph paragraph)
    {
        if (paragraph.OwnerStory is not { } story)
        {
            return null;
        }

        if (!States.TryGetValue(story, out FieldStates? states) || states.Version != story.Version)
        {
            Dictionary<Paragraph, Open> starts = [];
            long version = story.Version;
            Open? open = null;
            foreach (Node node in story.Descendants())
            {
                if (node is FieldStart or FieldSeparator or FieldEnd)
                {
                    if (node.OwnerStory == story && (node is not FieldStart start || Field.BeginsCode(story, start)))
                    {
                        open = Step(open, node);
                    }
                }
                else if (open is not null && node is Paragraph inside && inside.OwnerStory == story)
                {
                    starts[inside] = open;
                }
            }

            states = new FieldStates(version, starts);
            States.AddOrUpdate(story, states);
        }

        return states.Starts.GetValueOrDefault(paragraph);
    }

    private static void Apply(Paragraph paragraph, List<(Inline Node, int Start)> pieces, int start, int length, string replacement)
    {
        int end = start + length;
        Run? first = null;
        foreach ((Inline node, int pieceStart) in pieces)
        {
            int pieceLength = node is Run run ? run.Text.Length : 1;
            int pieceEnd = pieceStart + pieceLength;
            if (pieceEnd <= start || pieceStart >= end || node.Parent is null)
            {
                continue;
            }

            int from = Math.Max(start, pieceStart) - pieceStart;
            int to = Math.Min(end, pieceEnd) - pieceStart;
            if (node is Run r)
            {
                if (first is null)
                {
                    first = r;
                    r.Text = string.Concat(r.Text.AsSpan(0, from), replacement, r.Text.AsSpan(to));
                }
                else
                {
                    r.Text = r.Text.Remove(from, to - from);
                    if (r.Text.Length == 0)
                    {
                        r.Remove();
                    }
                }
            }
            else
            {
                // A tab or line break in the match: the replacement goes in a new run where the first one was.
                if (first is null)
                {
                    first = new Run(paragraph.Document, replacement);
                    if (PreviousRun(node) is { } before)
                    {
                        first.Format.Apply(before.Format);
                    }

                    Insert(node, first);
                }

                node.Remove();
            }
        }

        // Keep the offsets of the pieces before this match right for the next, earlier match: only text after it changed.
    }

    private static Run? PreviousRun(Node node)
    {
        for (Node? n = node.PreviousSibling; n is not null; n = n.PreviousSibling)
        {
            if (n is Run run)
            {
                return run;
            }
        }

        return null;
    }

    private static void Insert(Node before, Inline inline)
    {
        switch (before.Parent)
        {
            case Paragraph paragraph:
                paragraph.Inlines.Insert(before.IndexInParent, inline);
                break;
            case CompositeInline composite:
                composite.Inlines.Insert(before.IndexInParent, inline);
                break;
        }
    }
}
