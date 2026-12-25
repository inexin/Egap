using System.Buffers;
using System.Buffers.Text;

using Egap.Pdf.IO;
using Egap.Pdf.Parsing;

namespace Egap.Pdf.Signatures;

/// <summary>
/// Finds a file's revisions (Phase 5 design, 5.1): the original file and each incremental update after it (ISO 32000-2,
/// 7.5.6). A revision ends at the <c>%%EOF</c> after the <c>startxref</c> that names its cross-reference section. Sections no
/// <c>startxref</c> names, such as the main section of a linearized file, belong to the newer revision that leads to them
/// through <c>/Prev</c>, so a linearized file is one revision.
/// </summary>
internal static class RevisionScanner
{
    /// <summary>One revision: where its newest cross-reference section is, where its <c>%%EOF</c> ends, and its length with the end-of-line after it.</summary>
    internal readonly record struct Found(long XrefOffset, long EofEnd, long Length);

    private static readonly SearchValues<byte> WhiteSpace = SearchValues.Create("\0\t\n\f\r "u8);

    public static List<Found> Scan(PdfSource source, XrefTable xref, bool rebuilt)
    {
        List<XrefSection> chain = [.. xref.Sections.Where(s => !s.IsHybrid)];
        if (rebuilt || chain.Count == 0)
        {
            long eof = SourceSearch.LastIndexOf(source, "%%EOF"u8, source.Length);
            long end = eof < 0 ? source.Length : eof + 5;
            return WithTrailingData(source, [new Found(chain.Count > 0 ? chain[0].Offset : 0, end, EndOfLine(source, end))]);
        }

        // Each revision's startxref normally follows its section closely, before the next section starts, so it is looked for
        // there: every byte is searched once. Only a section that has none there makes the whole file be searched, once.
        long[] offsets = [.. chain.Select(s => s.Offset).Distinct().Order()];
        EofFinder eofs = new(source);
        Dictionary<long, List<(long At, long EofEnd)>>? named = null;
        List<Found> found = [];
        Found? current = null;
        foreach (XrefSection section in chain)
        {
            // The first startxref after the section that names it ends the revision; an update repeats no offset, so one is enough.
            int above = Array.BinarySearch(offsets, section.Offset) + 1;
            long eofEnd = NamingStartXref(source, section.Offset, above < offsets.Length ? offsets[above] : source.Length, eofs);
            if (eofEnd < 0 && (named ??= StartXrefs(source)).TryGetValue(section.Offset, out List<(long At, long EofEnd)>? ends))
            {
                foreach ((_, long end) in ends)
                {
                    if (end > section.Offset)
                    {
                        eofEnd = end;
                        break;
                    }
                }
            }

            if (eofEnd >= 0)
            {
                current = new Found(section.Offset, eofEnd, EndOfLine(source, eofEnd));
                found.Add(current.Value);
            }
            else if (current is null)
            {
                // The newest section is named by no startxref: the file was damaged after it, so its revision is the whole file.
                current = new Found(section.Offset, source.Length, source.Length);
                found.Add(current.Value);
            }
        }

        // Oldest first, and a later revision always ends after an earlier one.
        found.Sort((a, b) => a.Length.CompareTo(b.Length));
        return WithTrailingData(source, [.. found.DistinctBy(f => f.Length)]);
    }

    /// <summary>
    /// Anything but white space after the last <c>%%EOF</c> is one more revision that ends with the file: what was appended
    /// there can change the document, so no earlier revision is the whole file.
    /// </summary>
    private static List<Found> WithTrailingData(PdfSource source, List<Found> found)
    {
        Span<byte> buffer = stackalloc byte[256];
        for (long at = found[^1].Length; at < source.Length;)
        {
            int count = source.Read(at, buffer);
            if (count == 0)
            {
                break;
            }

            if (buffer[..count].ContainsAnyExcept(WhiteSpace))
            {
                found.Add(new Found(found[^1].XrefOffset, source.Length, source.Length));
                break;
            }

            at += count;
        }

        return found;
    }

    /// <summary>
    /// The end of the <c>%%EOF</c> after the first <c>startxref</c> from <paramref name="offset"/> to <paramref name="limit"/>
    /// that names the offset, or -1 when none there does.
    /// </summary>
    private static long NamingStartXref(PdfSource source, long offset, long limit, EofFinder eofs)
    {
        for (long at = SourceSearch.IndexOf(source, "startxref"u8, offset, limit); at >= 0; at = SourceSearch.IndexOf(source, "startxref"u8, at + 9, limit))
        {
            if (NamedOffset(source, at + 9, out long after) == offset)
            {
                return eofs.EndAfter(after);
            }
        }

        return -1;
    }

    /// <summary>
    /// Every <c>startxref</c> in the file: the offset it names, mapped to where it is and where the <c>%%EOF</c> after it
    /// ends (the end of the file when none follows), in file order.
    /// </summary>
    private static Dictionary<long, List<(long At, long EofEnd)>> StartXrefs(PdfSource source)
    {
        EofFinder eofs = new(source);
        Dictionary<long, List<(long At, long EofEnd)>> named = [];
        for (long at = SourceSearch.IndexOf(source, "startxref"u8, 0); at >= 0; at = SourceSearch.IndexOf(source, "startxref"u8, at + 9))
        {
            long offset = NamedOffset(source, at + 9, out long after);
            if (offset < 0)
            {
                continue;
            }

            if (!named.TryGetValue(offset, out List<(long At, long EofEnd)>? ends))
            {
                ends = [];
                named[offset] = ends;
            }

            // Repeats of one end add nothing.
            long end = eofs.EndAfter(after);
            if (ends.Count == 0 || ends[^1].EofEnd != end)
            {
                ends.Add((at, end));
            }
        }

        return named;
    }

    /// <summary>
    /// The offset written after a <c>startxref</c> keyword that ends at <paramref name="at"/>, or -1. Only the next few bytes
    /// are read: a <c>startxref</c> inside a stream's data may be followed by anything.
    /// </summary>
    private static long NamedOffset(PdfSource source, long at, out long after)
    {
        Span<byte> buffer = stackalloc byte[64];
        ReadOnlySpan<byte> text = buffer[..source.Read(at, buffer)];
        int i = 0;
        while (i < text.Length && (CharClass.IsWhiteSpace(text[i]) || text[i] == '%'))
        {
            if (text[i] == '%')
            {
                int line = text[i..].IndexOfAny((byte)'\r', (byte)'\n');
                i = line < 0 ? text.Length : i + line;
            }
            else
            {
                i++;
            }
        }

        i += i < text.Length && text[i] == '+' ? 1 : 0;
        bool parsed = Utf8Parser.TryParse(text[i..], out long offset, out int digits) && text[i] is >= (byte)'0' and <= (byte)'9';
        i += digits;
        after = at + i;
        return parsed && (i == text.Length || !CharClass.IsRegular(text[i])) ? offset : -1;
    }

    /// <summary>The position after one end-of-line (CR LF, LF or CR) at <paramref name="at"/>, or <paramref name="at"/> itself.</summary>
    private static long EndOfLine(PdfSource source, long at)
    {
        byte[] next = source.ReadBytes(at, 2);
        return next switch
        {
            [(byte)'\r', (byte)'\n'] => at + 2,
            [(byte)'\r', ..] or [(byte)'\n', ..] => at + 1,
            _ => at,
        };
    }

    /// <summary>Finds the <c>%%EOF</c> after a position, keeping the last one found so rising positions search each byte once.</summary>
    private sealed class EofFinder(PdfSource source)
    {
        private long from = long.MaxValue;
        private long at = -1;

        /// <summary>Where the first <c>%%EOF</c> at or after <paramref name="position"/> ends; the end of the file when none follows.</summary>
        public long EndAfter(long position)
        {
            if (position < from || position > at)
            {
                long eof = SourceSearch.IndexOf(source, "%%EOF"u8, position);
                from = position;
                at = eof < 0 ? source.Length : eof;
            }

            return Math.Min(at + 5, source.Length);
        }
    }
}
