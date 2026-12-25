using System.Globalization;
using System.Text;

using Egami.Fonts.Unicode;

namespace Egap.Documents.Comparing;

/// <summary>What a <see cref="ParagraphPiece"/> of a paragraph is.</summary>
internal enum PieceKind
{
    /// <summary>A run of text; its characters are in the paragraph's text.</summary>
    Text,

    /// <summary>One or more inlines compared as one token: a tab, break, picture, note, whole field and so on.</summary>
    Atom,

    /// <summary>An inline with no text that marks a place, such as a bookmark edge; not compared.</summary>
    Marker,
}

/// <summary>
/// A stretch of a paragraph's inlines and where it sits in the paragraph's comparison text: a run (all its characters), an
/// atom (one placeholder character) or a marker (no characters).
/// </summary>
internal readonly record struct ParagraphPiece(PieceKind Kind, Inline First, int Count, int Start, int Length);

/// <summary>
/// A paragraph cut into tokens for comparing: UAX #29 words and the spaces and punctuation between them (or grapheme
/// clusters), with one token for each atomic inline. Token ids come from a <see cref="TokenTable"/> shared by both documents,
/// so equal tokens have equal ids.
/// </summary>
internal sealed class ParagraphTokens
{
    /// <summary>The character that stands for an atom in <see cref="Text"/>.</summary>
    public const char AtomChar = '\uFFFC';

    private ParagraphTokens(Paragraph paragraph, string text, ParagraphPiece[] pieces, int[] ids, int[] starts, bool[] words, ulong key)
    {
        Paragraph = paragraph;
        Text = text;
        Pieces = pieces;
        Ids = ids;
        Starts = starts;
        Words = words;
        Key = key;
    }

    /// <summary>The paragraph.</summary>
    public Paragraph Paragraph { get; }

    /// <summary>The text compared: the runs' characters with <see cref="AtomChar"/> for each atom.</summary>
    public string Text { get; }

    /// <summary>The paragraph's inlines in order, each with its place in <see cref="Text"/>.</summary>
    public ParagraphPiece[] Pieces { get; }

    /// <summary>The token ids in order.</summary>
    public int[] Ids { get; }

    /// <summary>Where each token starts in <see cref="Text"/>, with the text's length after the last.</summary>
    public int[] Starts { get; }

    /// <summary>Whether each token is a word (letters or digits) rather than spaces, punctuation or an atom.</summary>
    public bool[] Words { get; }

    /// <summary>A 64-bit hash of the token ids, equal for paragraphs that compare equal.</summary>
    public ulong Key { get; }

    /// <summary>How many tokens there are.</summary>
    public int Count => Ids.Length;

    /// <summary>The text of tokens <paramref name="start"/> to <paramref name="end"/>, atoms shown as their plain text.</summary>
    public string TextOf(int start, int end)
    {
        if (start >= end)
        {
            return "";
        }

        int from = Starts[start], to = Starts[end];
        bool atoms = false;
        foreach (ParagraphPiece piece in Pieces)
        {
            if (piece.Kind == PieceKind.Atom && piece.Start < to && piece.Start + piece.Length > from)
            {
                atoms = true;
                break;
            }
        }

        if (!atoms)
        {
            // Without atoms the compared text is the plain text.
            return from == 0 && to == Text.Length ? Text : Text.Substring(from, to - from);
        }

        StringBuilder text = new();
        foreach (ParagraphPiece piece in Pieces)
        {
            if (piece.Start + piece.Length <= from || piece.Start >= to || piece.Kind == PieceKind.Marker)
            {
                continue;
            }

            if (piece.Kind == PieceKind.Text)
            {
                int s = Math.Max(from, piece.Start), e = Math.Min(to, piece.Start + piece.Length);
                text.Append(((Run)piece.First).Text, s - piece.Start, e - s);
            }
            else
            {
                text.Append(AtomText(piece));
            }
        }

        return text.ToString();
    }

    /// <summary>Cuts <paramref name="paragraph"/> into tokens.</summary>
    public static ParagraphTokens Create(Paragraph paragraph, TokenTable table)
    {
        // The pieces and tokens go into the table's buffers, kept for the whole comparison, and are copied out once at their
        // size.
        TokenBuilder builder = table.Builder;
        builder.Clear();
        Walk(paragraph, table, ref builder.Sink, builder.Pieces);
        string text = TextOf(builder.Pieces);
        builder.Sink.Add(0, text.Length, false);
        int count = builder.Sink.Count - 1;
        int[] ids = builder.Sink.Ids.AsSpan(0, count).ToArray();
        return new ParagraphTokens(
            paragraph, text, [.. builder.Pieces], ids, builder.Sink.Starts.AsSpan(0, count + 1).ToArray(), builder.Sink.Words.AsSpan(0, count).ToArray(), Hash(ids));
    }

    /// <summary>The compared text of a paragraph's pieces: the run's own text when it is the only one with text.</summary>
    private static string TextOf(List<ParagraphPiece> pieces)
    {
        int length = 0, texts = 0;
        Run? only = null;
        foreach (ParagraphPiece piece in pieces)
        {
            if (piece.Kind == PieceKind.Marker)
            {
                continue;
            }

            length += piece.Length;
            if (piece.Kind == PieceKind.Atom)
            {
                texts += 2;
            }
            else if (piece.Length > 0)
            {
                only = (Run)piece.First;
                texts++;
            }
        }

        if (texts == 1)
        {
            return only!.Text;
        }

        return length == 0 ? "" : string.Create(length, pieces, static (span, pieces) =>
        {
            int at = 0;
            foreach (ParagraphPiece piece in pieces)
            {
                if (piece.Kind == PieceKind.Text)
                {
                    ((Run)piece.First).Text.CopyTo(span[at..]);
                }
                else if (piece.Kind == PieceKind.Atom)
                {
                    span[at] = AtomChar;
                }

                at += piece.Length;
            }
        });
    }

    /// <summary>
    /// The <see cref="Key"/> <see cref="Create"/> would give <paramref name="paragraph"/>, worked out as the tokens are cut,
    /// without keeping its text or tokens.
    /// </summary>
    public static ulong KeyOf(Paragraph paragraph, TokenTable table)
    {
        KeySink sink = new(14695981039346656037UL);
        Walk(paragraph, table, ref sink, null);
        return sink.Hash;
    }

    /// <summary>Receives a paragraph's tokens in order from <see cref="Walk"/>.</summary>
    internal interface ITokenSink
    {
        /// <summary>A token: its id, where it starts in the compared text, and whether it is a word.</summary>
        void Add(int id, int start, bool word);
    }

    /// <summary>Keeps the tokens in growing arrays, reused from one paragraph to the next.</summary>
    internal struct ArraySink() : ITokenSink
    {
        public int[] Ids { get; private set; } = new int[64];

        public int[] Starts { get; private set; } = new int[64];

        public bool[] Words { get; private set; } = new bool[64];

        public int Count { get; private set; }

        public void Clear()
        {
            Count = 0;
        }

        public void Add(int id, int start, bool word)
        {
            if (Count == Ids.Length)
            {
                int size = Count * 2;
                int[] ids = Ids, starts = Starts;
                bool[] words = Words;
                Array.Resize(ref ids, size);
                Array.Resize(ref starts, size);
                Array.Resize(ref words, size);
                (Ids, Starts, Words) = (ids, starts, words);
            }

            Ids[Count] = id;
            Starts[Count] = start;
            Words[Count] = word;
            Count++;
        }
    }

    /// <summary>Adds the ids of the words to a list.</summary>
    internal readonly struct WordSink(List<int> words) : ITokenSink
    {
        public void Add(int id, int start, bool word)
        {
            if (word)
            {
                words.Add(id);
            }
        }
    }

    /// <summary>Counts the words.</summary>
    internal struct CountSink : ITokenSink
    {
        public int Words { get; private set; }

        public void Add(int id, int start, bool word)
        {
            Words += word ? 1 : 0;
        }
    }

    /// <summary>Hashes the token ids as <see cref="ParagraphTokens.Hash(ReadOnlySpan{int}, ulong)"/> does.</summary>
    private struct KeySink(ulong seed) : ITokenSink
    {
        public ulong Hash { get; private set; } = seed;

        public void Add(int id, int start, bool word)
        {
            Hash = (Hash ^ (uint)id) * 1099511628211UL;
        }
    }

    /// <summary>
    /// Cuts a paragraph into tokens and hands each to <paramref name="sink"/>, in order: the one place tokens are cut, so
    /// every use of them gets the same ids. The text between two atoms is segmented on its own, so an atom always stands
    /// alone; a stretch of more than one run is put together in the table's buffer. <paramref name="pieces"/>, when given,
    /// gets the paragraph's pieces.
    /// </summary>
    internal static void Walk<TSink>(Paragraph paragraph, TokenTable table, ref TSink sink, List<ParagraphPiece>? pieces)
        where TSink : struct, ITokenSink
    {
        NodeCollection<Inline> inlines = paragraph.Inlines;
        Walker walker = new(table);
        for (int i = 0; i < inlines.Count; i++)
        {
            Inline inline = inlines[i];
            switch (inline)
            {
                case Run run:
                    pieces?.Add(new ParagraphPiece(PieceKind.Text, run, 1, walker.At, run.Text.Length));
                    walker.Text(run);
                    break;
                case BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd or EditableRangeStart or EditableRangeEnd or Comment:
                    pieces?.Add(new ParagraphPiece(PieceKind.Marker, inline, 1, walker.At, 0));
                    break;
                default:
                    int count = inline is FieldStart && walker.FieldEnd(inlines, i) is int end ? end - i + 1 : 1;
                    ParagraphPiece atom = new(PieceKind.Atom, inline, count, walker.At, 1);
                    pieces?.Add(atom);
                    walker.Atom(ref sink, atom);
                    i += count - 1;
                    break;
            }
        }

        walker.Flush(ref sink);
    }

    /// <summary>Where <see cref="Walk"/> is in a paragraph: the compared text so far, and the stretch of runs since the last atom.</summary>
    private struct Walker(TokenTable table)
    {
        private int count;
        private int spaceEnd = -1;
        private int stretchStart;
        private int stretchRuns;
        private Run? stretchRun;

        // Where each field start of the paragraph ends, once one was found that does not end.
        private int[]? fieldEnds;

        /// <summary>
        /// Where the field that starts at <paramref name="start"/> ends; null when it does not. A field is looked through once; one
        /// with no end would be looked through to the paragraph's end each time, so the first such matches all the rest at once.
        /// </summary>
        public int? FieldEnd(NodeCollection<Inline> inlines, int start)
        {
            if (fieldEnds is null)
            {
                if (FieldEndIndex(inlines, start) is int end)
                {
                    return end;
                }

                fieldEnds = FieldEnds(inlines);
            }

            return fieldEnds[start] is var matched and > 0 ? matched : null;
        }

        /// <summary>Where the next piece starts in the compared text.</summary>
        public int At { get; private set; }

        /// <summary>A run: its text joins the stretch.</summary>
        public void Text(Run run)
        {
            string text = run.Text;
            if (text.Length == 0)
            {
                return;
            }

            if (stretchRuns == 0)
            {
                stretchRun = run;
            }
            else
            {
                if (stretchRuns == 1)
                {
                    table.Buffer.Clear();
                    table.Buffer.Append(stretchRun!.Text);
                }

                table.Buffer.Append(text);
            }

            stretchRuns++;
            At += text.Length;
        }

        /// <summary>An atom: the stretch before it is cut, then the atom is one token.</summary>
        public void Atom<TSink>(ref TSink sink, ParagraphPiece atom)
            where TSink : struct, ITokenSink
        {
            Flush(ref sink);
            if (table.AcrossFormats && ShownText(atom) is string shown && IsSingleWord(shown))
            {
                // Across formats a field that shows one word, such as a page number in a table of contents, is that word,
                // as another format may keep it as plain text.
                sink.Add(table.Text(shown), At, true);
            }
            else
            {
                StringBuilder key = table.AtomKey;
                key.Clear();
                AtomKey(atom, table.FieldCodes, table.AcrossFormats, key);
                sink.Add(table.Atom(key), At, false);
            }

            count++;
            At++;
            stretchStart = At;
        }

        /// <summary>Cuts the stretch since the last atom into tokens, segmented on its own so an atom always stands alone.</summary>
        public void Flush<TSink>(ref TSink sink)
            where TSink : struct, ITokenSink
        {
            if (stretchRuns == 0)
            {
                stretchStart = At;
                return;
            }

            ReadOnlySpan<char> stretch = stretchRuns == 1 ? stretchRun!.Text : table.Buffer.Span;
            if (table.Characters)
            {
                foreach (TextSegment segment in TextSegmenter.Graphemes(stretch))
                {
                    AddText(ref sink, stretch.Slice(segment.Start, segment.Length), stretchStart + segment.Start);
                }
            }
            else
            {
                foreach (TextSegment segment in TextSegmenter.Words(stretch, null))
                {
                    AddWord(ref sink, stretch.Slice(segment.Start, segment.Length), stretchStart + segment.Start);
                }
            }

            stretchRuns = 0;
            stretchRun = null;
            stretchStart = At;
        }

        // UAX #29 keeps a full stop between letters inside a word ("one.This", where a space is missing); Word reads two
        // words and the stop, so the word is cut there.
        private void AddWord<TSink>(ref TSink sink, ReadOnlySpan<char> token, int start)
            where TSink : struct, ITokenSink
        {
            int from = 0;
            for (int k = 1; k + 1 < token.Length; k++)
            {
                if (token[k] == '.' && char.IsLetter(token[k - 1]) && char.IsLetter(token[k + 1]))
                {
                    AddText(ref sink, token[from..k], start + from);
                    AddText(ref sink, token.Slice(k, 1), start + k);
                    from = k + 1;
                }
            }

            AddText(ref sink, token[from..], start + from);
        }

        private void AddText<TSink>(ref TSink sink, ReadOnlySpan<char> token, int start)
            where TSink : struct, ITokenSink
        {
            if (table.AcrossFormats && token.Length > 0 && token.Trim().IsEmpty)
            {
                // Across formats a stretch of white space is one, whatever it is made of: HTML keeps runs of spaces and tabs
                // as no-break spaces, so only that there is space counts.
                if (spaceEnd == start && count > 0)
                {
                    spaceEnd = start + token.Length;
                    return;
                }

                sink.Add(table.Text(" "), start, false);
                count++;
                spaceEnd = start + token.Length;
                return;
            }

            sink.Add(table.Text(token), start, IsWord(token));
            count++;
        }
    }

    /// <summary>The plain text an atom stands for, for change lists.</summary>
    public static string AtomText(ParagraphPiece piece)
    {
        StringBuilder text = new();
        Node? node = piece.First;
        for (int i = 0; i < piece.Count && node is not null; i++, node = node.NextSibling)
        {
            text.Append(node.GetText());
        }

        return text.ToString();
    }

    /// <summary>The inlines a piece covers, in order.</summary>
    public static IEnumerable<Inline> InlinesOf(ParagraphPiece piece)
    {
        Node? node = piece.First;
        for (int i = 0; i < piece.Count && node is Inline inline; i++)
        {
            Node? next = node.NextSibling;
            yield return inline;
            node = next;
        }
    }

    /// <summary>The 64-bit FNV-1a hash of a list of ids.</summary>
    public static ulong Hash(ReadOnlySpan<int> ids, ulong seed = 14695981039346656037UL)
    {
        ulong hash = seed;
        foreach (int id in ids)
        {
            hash = (hash ^ (uint)id) * 1099511628211UL;
        }

        return hash;
    }

    private static bool IsWord(ReadOnlySpan<char> token)
    {
        foreach (char c in token)
        {
            if (char.IsLetterOrDigit(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The text a whole field shows (its result, nested fields' codes left out); null for other atoms.</summary>
    public static string? ShownText(ParagraphPiece atom)
    {
        if (atom.First is not FieldStart || atom.Count < 2 || InlinesOf(atom).Last() is not FieldEnd)
        {
            return null;
        }

        StringBuilder text = new();
        List<bool> inResult = [];
        foreach (Inline inline in InlinesOf(atom))
        {
            switch (inline)
            {
                case FieldStart:
                    inResult.Add(false);
                    break;
                case FieldSeparator when inResult.Count > 0:
                    inResult[^1] = true;
                    break;
                case FieldEnd when inResult.Count > 0:
                    inResult.RemoveAt(inResult.Count - 1);
                    break;
                default:
                    if (!inResult.Contains(false))
                    {
                        text.Append(inline.GetText());
                    }

                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>Whether <paramref name="text"/> is one word, as the tokenizer would cut it.</summary>
    private static bool IsSingleWord(string text)
    {
        if (text.Length == 0 || !IsWord(text) || text.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (TextSegment segment in TextSegmenter.Words(text, null))
        {
            return segment.Start == 0 && segment.Length == text.Length;
        }

        return false;
    }

    /// <summary>For each field start, where its end is; 0 for one with no end and for other inlines.</summary>
    private static int[] FieldEnds(NodeCollection<Inline> inlines)
    {
        int[] ends = new int[inlines.Count];
        Stack<int> open = [];
        for (int i = 0; i < inlines.Count; i++)
        {
            switch (inlines[i])
            {
                case FieldStart:
                    open.Push(i);
                    break;
                case FieldEnd when open.TryPop(out int start):
                    ends[start] = i;
                    break;
            }
        }

        return ends;
    }

    private static int? FieldEndIndex(NodeCollection<Inline> inlines, int start)
    {
        int depth = 0;
        for (int i = start; i < inlines.Count; i++)
        {
            switch (inlines[i])
            {
                case FieldStart:
                    depth++;
                    break;
                case FieldEnd:
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return null;
    }

    /// <summary>
    /// What an atom is compared by: its kind, its settings that show, and its text. A note goes by its kind and mark and a
    /// shape by its kind and size, as their text is compared as a story of its own; a picture by its image and size; a field
    /// by its code and result, or by its result only. Written to <paramref name="key"/>.
    /// </summary>
    private static void AtomKey(ParagraphPiece atom, bool fieldCodes, bool acrossFormats, StringBuilder key)
    {
        bool skipping = !fieldCodes && atom.First is FieldStart;
        int depth = 0;
        foreach (Inline inline in InlinesOf(atom))
        {
            if (skipping)
            {
                // A field's result only: what follows its own separator, nested fields' codes skipped likewise.
                depth += inline switch
                {
                    FieldStart => 1,
                    FieldEnd => -1,
                    _ => 0,
                };
                if (inline is FieldSeparator && depth == 1)
                {
                    skipping = false;
                }

                continue;
            }

            if (inline is Hyperlink or InlineContentControl)
            {
                CompositeKey((CompositeInline)inline, acrossFormats, key);
            }
            else
            {
                LeafKey(inline, acrossFormats, key);
            }

            key.Append('\u0001');
        }
    }

    /// <summary>
    /// What a link or content control is compared by: its link, its text, and what each other inline it holds is compared by,
    /// so another picture or shape in it is a change. Across formats a link's text goes with its white space folded.
    /// </summary>
    private static void CompositeKey(CompositeInline composite, bool acrossFormats, StringBuilder key)
    {
        bool folded = acrossFormats && composite is Hyperlink;
        AppendHead(composite, key);
        if (folded)
        {
            key.AppendJoin(' ', composite.GetText().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        // Walked without recursion, however deep composites are nested.
        Stack<(NodeCollection<Inline> Inlines, int Next)> outer = [];
        NodeCollection<Inline> inlines = composite.Inlines;
        for (int i = 0; ; i++)
        {
            while (i == inlines.Count)
            {
                if (!outer.TryPop(out var up))
                {
                    return;
                }

                key.Append('\u0004');
                (inlines, i) = up;
            }

            switch (inlines[i])
            {
                case Run run:
                    if (!folded)
                    {
                        key.Append(run.Text);
                    }

                    break;
                case CompositeInline inner:
                    outer.Push((inlines, i + 1));
                    key.Append('\u0003');
                    AppendHead(inner, key);
                    (inlines, i) = (inner.Inlines, -1);
                    break;
                case BookmarkStart or BookmarkEnd or CommentRangeStart or CommentRangeEnd or EditableRangeStart or EditableRangeEnd or Comment:
                    break;
                case var leaf:
                    key.Append('\u0002');
                    LeafKey(leaf, acrossFormats, key);
                    break;
            }
        }

        static void AppendHead(CompositeInline composite, StringBuilder key)
        {
            key.Append(composite.GetType().Name).Append(':');
            if (composite is Ruby ruby)
            {
                key.Append(ruby.Text).Append(':');
            }

            if (composite is Hyperlink link)
            {
                key.Append(link.Address).Append('#').Append(link.Anchor).Append(':');
            }
        }
    }

    private static void LeafKey(Inline inline, bool acrossFormats, StringBuilder key)
    {
        key.Append(inline.GetType().Name).Append(':');
        switch (inline)
        {
            case Break line:
                key.Append(line.Kind);
                break;
            case Picture picture:
                key.Append(Hash(picture.Image.Bytes.Span).ToString("x16", CultureInfo.InvariantCulture))
                    .Append(':').Append(picture.Width.ToString("R", CultureInfo.InvariantCulture))
                    .Append('x').Append(picture.Height.ToString("R", CultureInfo.InvariantCulture));
                break;
            case Shape shape:
                key.Append(shape.Kind).Append(':').Append(shape.Width.ToString("R", CultureInfo.InvariantCulture))
                    .Append('x').Append(shape.Height.ToString("R", CultureInfo.InvariantCulture)).Append(':')
                    .Append(shape.TextBox is null ? '-' : '+');
                break;
            case Footnote note:
                key.Append(note.Kind).Append(':').Append(note.CustomMark);
                break;
            case Ruby ruby:
                // A ruby is its base and its annotation: a change of either is a change of the ruby.
                key.Append(ruby.GetText()).Append('\u0002').Append(ruby.Text);
                break;
            case Island island when acrossFormats:
                // Each format keeps its own markup for what it cannot read, so across formats an island is known only
                // by its kind, and a drawing (a VML shape, a shape group, an embedded object) as one, as one format
                // keeps as a VML shape what another keeps as a group or an object.
                key.Append(island.Kind is IslandKind.Math or IslandKind.Chart or IslandKind.SmartArt or IslandKind.Ink ? island.Kind : IslandKind.Other);
                break;
            case Island island:
                key.Append(island.Kind).Append(':').Append(island.Format).Append(':')
                    .Append(Hash(Encoding.UTF8.GetBytes(island.Markup)).ToString("x16", CultureInfo.InvariantCulture));
                break;
            default:
                key.Append(inline.GetText());
                break;
        }
    }

    private static ulong Hash(ReadOnlySpan<byte> bytes)
    {
        ulong hash = 14695981039346656037UL;
        foreach (byte b in bytes)
        {
            hash = (hash ^ b) * 1099511628211UL;
        }

        return hash;
    }
}

/// <summary>
/// Token ids shared by the two documents of a comparison: equal text (after the comparison's case and white-space
/// folding) or equal atoms get equal ids.
/// </summary>
internal sealed class TokenTable(bool characters, bool ignoreCase, bool ignoreWhitespace, bool fieldCodes = true, bool acrossFormats = false)
{
    private readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
    private readonly CharBuffer atomKey = new();

    /// <summary>Whether tokens are grapheme clusters rather than words.</summary>
    public bool Characters => characters;

    /// <summary>Where the tokenizer puts together the text of a stretch of several runs, kept for the whole comparison.</summary>
    public CharBuffer Buffer { get; } = new();

    /// <summary>Where <see cref="ParagraphTokens.Create"/> gathers a paragraph's pieces and tokens, kept for the whole comparison.</summary>
    public TokenBuilder Builder { get; } = new();

    /// <summary>Whether a field is compared by its code as well as its result.</summary>
    public bool FieldCodes => fieldCodes;

    /// <summary>
    /// Whether the documents come from different formats: a field that shows one word then equals that word as plain text, as
    /// one format keeps as a field (a page number in a table of contents) what another keeps as text.
    /// </summary>
    public bool AcrossFormats => acrossFormats;

    /// <summary>The id of a text token.</summary>
    public int Text(ReadOnlySpan<char> token)
    {
        if (ignoreWhitespace && IsWhitespace(token))
        {
            token = " ";
        }

        if (ignoreCase)
        {
            Span<char> lower = token.Length <= 64 ? stackalloc char[token.Length] : new char[token.Length];
            token.ToLowerInvariant(lower);
            return Id(lower);
        }

        return Id(token);
    }

    /// <summary>Where the tokenizer writes an atom's key, kept for the whole comparison.</summary>
    public StringBuilder AtomKey { get; } = new();

    /// <summary>The id of an atom with <paramref name="key"/>.</summary>
    public int Atom(StringBuilder key)
    {
        // The key is looked up behind a mark that keeps it apart from text, without making a string of it unless it is new.
        atomKey.Clear();
        atomKey.Append("\u0000");
        foreach (ReadOnlyMemory<char> chunk in key.GetChunks())
        {
            atomKey.Append(chunk.Span);
        }

        return Id(atomKey.Span);
    }

    private int Id(ReadOnlySpan<char> key)
    {
        Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> table = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        if (!table.TryGetValue(key, out int id))
        {
            id = ids.Count;
            table[key] = id;
        }

        return id;
    }

    private static bool IsWhitespace(ReadOnlySpan<char> token)
    {
        foreach (char c in token)
        {
            if (!char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return token.Length > 0;
    }
}

/// <summary>A growing buffer of characters, cleared and filled again for each use.</summary>
internal sealed class CharBuffer
{
    private char[] chars = new char[256];
    private int length;

    /// <summary>The characters put in since the last <see cref="Clear"/>.</summary>
    public ReadOnlySpan<char> Span => chars.AsSpan(0, length);

    public void Clear()
    {
        length = 0;
    }

    public void Append(ReadOnlySpan<char> text)
    {
        if (length + text.Length > chars.Length)
        {
            Array.Resize(ref chars, Math.Max(chars.Length * 2, length + text.Length));
        }

        text.CopyTo(chars.AsSpan(length));
        length += text.Length;
    }
}

/// <summary>A paragraph's pieces and tokens while <see cref="ParagraphTokens.Create"/> cuts it.</summary>
internal sealed class TokenBuilder
{
    /// <summary>The tokens.</summary>
    public ParagraphTokens.ArraySink Sink = new();

    /// <summary>The pieces.</summary>
    public List<ParagraphPiece> Pieces { get; } = [];

    public void Clear()
    {
        Sink.Clear();
        Pieces.Clear();
    }
}
