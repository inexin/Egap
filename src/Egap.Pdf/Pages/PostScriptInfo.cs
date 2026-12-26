using System.Globalization;
using System.Text;

using Egami.Formats.Eps;

namespace Egap.Pdf;

/// <summary>
/// What a PostScript or EPS file says about itself in its Document Structuring Conventions comments (Adobe DSC 3.0, TN 5001;
/// EPSF 3.0, TN 5002), read without running it: the page count, bounding box, title, creator and language level. Comments
/// deferred with <c>(atend)</c> are read from the trailer. A DOS EPS file's binary header is followed to its PostScript.
/// </summary>
/// <example>
/// <code>
/// PostScriptInfo info = PostScriptInfo.Read("drawing.eps");
/// Console.WriteLine($"{info.Pages} pages, box {info.BoundingBox}, by {info.Creator}");
/// </code>
/// </example>
public sealed class PostScriptInfo
{
    /// <summary>How far into the file header comments are looked for.</summary>
    private const int MaxHeader = 1 << 20;

    /// <summary>How far from the end the trailer is looked for.</summary>
    private const int MaxTrailer = 1 << 20;

    private PostScriptInfo()
    {
    }

    /// <summary>Gets whether the file is Encapsulated PostScript: its first line names EPSF, or it has a DOS EPS binary header.</summary>
    public bool IsEncapsulated { get; private init; }

    /// <summary>Gets whether the file starts with a DOS EPS binary header (the PostScript and a TIFF or metafile preview).</summary>
    public bool HasBinaryHeader { get; private init; }

    /// <summary>Gets the DSC version of the first line (<c>%!PS-Adobe-3.0</c> gives 3.0), or null for a file without one.</summary>
    public string? DscVersion { get; private init; }

    /// <summary>Gets the page count from <c>%%Pages</c>, or null when the file does not give it.</summary>
    public int? Pages { get; private init; }

    /// <summary>Gets the bounding box in points from <c>%%BoundingBox</c>, or null.</summary>
    public PdfRectangle? BoundingBox { get; private init; }

    /// <summary>Gets the bounding box in points from <c>%%HiResBoundingBox</c>, or null.</summary>
    public PdfRectangle? HiResBoundingBox { get; private init; }

    /// <summary>Gets the title from <c>%%Title</c>, or null.</summary>
    public string? Title { get; private init; }

    /// <summary>Gets the program that made the file, from <c>%%Creator</c>, or null.</summary>
    public string? Creator { get; private init; }

    /// <summary>Gets the creation date as written in <c>%%CreationDate</c> (DSC leaves its form free), or null.</summary>
    public string? CreationDate { get; private init; }

    /// <summary>Gets who the file was made for, from <c>%%For</c>, or null.</summary>
    public string? For { get; private init; }

    /// <summary>Gets the PostScript language level the file needs, from <c>%%LanguageLevel</c>, or null.</summary>
    public int? LanguageLevel { get; private init; }

    /// <summary>Reads the comments of a PostScript or EPS file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>What the comments say; every value null when the file has none.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty.</exception>
    public static PostScriptInfo Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Read(File.ReadAllBytes(path));
    }

    /// <summary>Reads the comments of a PostScript or EPS file from a stream, which is read to its end and left open.</summary>
    /// <param name="stream">The file.</param>
    /// <returns>What the comments say; every value null when the file has none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static PostScriptInfo Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        stream.CopyTo(copy);
        return Read(copy.GetBuffer().AsMemory(0, (int)copy.Length));
    }

    /// <summary>Reads the comments of a PostScript or EPS file held in memory.</summary>
    /// <param name="data">The file's bytes.</param>
    /// <returns>What the comments say; every value null when the file has none.</returns>
    public static PostScriptInfo Read(ReadOnlyMemory<byte> data)
    {
        bool binary = HasDosHeader(data.Span);
        ReadOnlyMemory<byte> program = PostScriptOf(data);
        return Parse(program.Span, binary);
    }

    /// <summary>Whether the data starts with the DOS EPS binary header's signature, C5 D0 D3 C6.</summary>
    internal static bool HasDosHeader(ReadOnlySpan<byte> data) => data.Length >= 30 && data[0] == 0xC5 && data[1] == 0xD0 && data[2] == 0xD3 && data[3] == 0xC6;

    /// <summary>
    /// The PostScript part of a DOS EPS file (Egami's <see cref="EpsFile"/> reads the header) or of a print job wrapped in
    /// PJL, or the data when it is neither.
    /// </summary>
    internal static ReadOnlyMemory<byte> PostScriptOf(ReadOnlyMemory<byte> data)
    {
        if (!HasDosHeader(data.Span))
        {
            return WithoutEndOfFile(WithoutPjl(WithoutEndOfFile(data)));
        }

        try
        {
            return EpsFile.Load(data).PostScript;
        }
        catch (Egami.EgamiException)
        {
            return data;
        }
    }

    /// <summary>Without the Control-D characters Windows drivers start a job with, to end the one before on a serial line.</summary>
    private static ReadOnlyMemory<byte> WithoutEndOfFile(ReadOnlyMemory<byte> data)
    {
        int start = data.Span.IndexOfAnyExcept((byte)4);
        return start <= 0 ? data : data[start..];
    }

    /// <summary>
    /// A job without its PJL wrapper, as printer drivers send it: the Universal Exit Language sequence (ESC %-12345X) and
    /// the <c>@PJL</c> command lines before the PostScript, and everything from the next such sequence on.
    /// </summary>
    private static ReadOnlyMemory<byte> WithoutPjl(ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> uel = "\u001b%-12345X"u8;
        ReadOnlySpan<byte> span = data.Span;
        if (!span.StartsWith(uel))
        {
            return data;
        }

        int start = uel.Length;
        while (start < span.Length)
        {
            ReadOnlySpan<byte> rest = span[start..];
            if (rest.StartsWith(uel))
            {
                start += uel.Length;
                continue;
            }

            if (rest[0] is (byte)'\r' or (byte)'\n')
            {
                start++;
                continue;
            }

            if (!rest.StartsWith("@PJL"u8))
            {
                break;
            }

            int end = rest.IndexOfAny((byte)'\r', (byte)'\n');
            start = end < 0 ? span.Length : start + end;
        }

        int stop = span[start..].IndexOf(uel);
        return stop < 0 ? data[start..] : data.Slice(start, stop);
    }

    private static PostScriptInfo Parse(ReadOnlySpan<byte> data, bool binary)
    {
        Dictionary<string, string> header = new(StringComparer.Ordinal);
        string? first = null;
        int position = 0;
        int limit = Math.Min(data.Length, MaxHeader);
        bool inComments = true;
        while (position < limit)
        {
            string line = NextLine(data, ref position);
            if (first is null)
            {
                first = line;
                continue;
            }

            if (line.StartsWith("%%EndComments", StringComparison.Ordinal))
            {
                break;
            }

            if (!line.StartsWith('%'))
            {
                // A line that is no comment ends the header comments (DSC 3.0, 4.2).
                inComments = line.Trim().Length == 0;
                if (!inComments)
                {
                    break;
                }

                continue;
            }

            if (line.StartsWith("%%", StringComparison.Ordinal) && line.IndexOf(':', StringComparison.Ordinal) is int colon and > 2)
            {
                string key = line[2..colon];
                string value = line[(colon + 1)..].Trim();
                header.TryAdd(key, value);
            }
        }

        // Values deferred to the trailer: the last one there counts.
        if (header.ContainsValue("(atend)"))
        {
            ReadOnlySpan<byte> tail = data[Math.Max(0, data.Length - MaxTrailer)..];
            int trailer = Trailer(tail);
            if (trailer >= 0)
            {
                int p = trailer;
                while (p < tail.Length)
                {
                    string line = NextLine(tail, ref p);
                    if (line.StartsWith("%%", StringComparison.Ordinal) && line.IndexOf(':', StringComparison.Ordinal) is int colon and > 2)
                    {
                        string key = line[2..colon];
                        if (header.TryGetValue(key, out string? deferred) && deferred == "(atend)")
                        {
                            header[key + "@trailer"] = line[(colon + 1)..].Trim();
                        }
                    }
                }

                foreach (string key in header.Keys.Where(k => k.EndsWith("@trailer", StringComparison.Ordinal)).ToList())
                {
                    header[key[..^8]] = header[key];
                }
            }
        }

        string? version = null;
        bool eps = binary;
        if (first is not null && first.StartsWith("%!PS-Adobe-", StringComparison.Ordinal))
        {
            string[] parts = first[11..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            version = parts.Length > 0 ? parts[0] : null;
            eps |= parts.Skip(1).Any(p => p.StartsWith("EPSF", StringComparison.Ordinal));
        }

        return new PostScriptInfo
        {
            IsEncapsulated = eps,
            HasBinaryHeader = binary,
            DscVersion = version,
            Pages = Integer(header, "Pages") is int pages and >= 0 ? pages : null,
            BoundingBox = Box(header, "BoundingBox"),
            HiResBoundingBox = Box(header, "HiResBoundingBox"),
            Title = Text(header, "Title"),
            Creator = Text(header, "Creator"),
            CreationDate = Text(header, "CreationDate"),
            For = Text(header, "For"),
            LanguageLevel = Integer(header, "LanguageLevel") is int level and > 0 ? level : null,
        };
    }

    /// <summary>
    /// Where the file's own trailer starts, or -1: not one of a file included between <c>%%BeginDocument</c> and
    /// <c>%%EndDocument</c>, whose comments are about that file (DSC 3.0, 4.1).
    /// </summary>
    private static int Trailer(ReadOnlySpan<byte> tail)
    {
        int end = tail.Length, included = 0;
        while (tail[..end].LastIndexOf("%%"u8) is >= 0 and int at)
        {
            end = at;
            if (at > 0 && tail[at - 1] is not ((byte)'\r' or (byte)'\n'))
            {
                continue;
            }

            ReadOnlySpan<byte> comment = tail[at..];
            if (comment.StartsWith("%%EndDocument"u8))
            {
                included++;
            }
            else if (comment.StartsWith("%%BeginDocument"u8))
            {
                included = Math.Max(0, included - 1);
            }
            else if (included == 0 && comment.StartsWith("%%Trailer"u8))
            {
                return at;
            }
        }

        return -1;
    }

    /// <summary>The next line: up to CR, LF or CR LF, which are skipped; bytes are taken as Latin-1.</summary>
    private static string NextLine(ReadOnlySpan<byte> data, ref int position)
    {
        int start = position;
        int end = data[start..].IndexOfAny((byte)'\r', (byte)'\n');
        end = end < 0 ? data.Length : start + end;
        position = end;
        if (position < data.Length && data[position] == '\r')
        {
            position++;
        }

        if (position < data.Length && data[position] == '\n')
        {
            position++;
        }

        return Encoding.Latin1.GetString(data[start..Math.Min(end, start + 4096)]);
    }

    private static int? Integer(Dictionary<string, string> header, string key)
    {
        if (!header.TryGetValue(key, out string? value))
        {
            return null;
        }

        string first = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;
    }

    private static PdfRectangle? Box(Dictionary<string, string> header, string key)
    {
        if (!header.TryGetValue(key, out string? value))
        {
            return null;
        }

        string[] parts = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4)
        {
            return null;
        }

        double[] v = new double[4];
        for (int i = 0; i < 4; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]))
            {
                return null;
            }
        }

        return v[2] > v[0] && v[3] > v[1] ? new PdfRectangle(v[0], v[1], v[2], v[3]) : null;
    }

    /// <summary>A text value: a parenthesized PostScript string with its escapes, or the rest of the line.</summary>
    private static string? Text(Dictionary<string, string> header, string key)
    {
        if (!header.TryGetValue(key, out string? value) || value.Length == 0 || value == "(atend)")
        {
            return null;
        }

        if (value[0] != '(' || value[^1] != ')')
        {
            return value;
        }

        StringBuilder text = new();
        for (int i = 1; i < value.Length - 1; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length - 1)
            {
                char e = value[++i];
                if (e is >= '0' and <= '7')
                {
                    int code = e - '0';
                    for (int digits = 1; digits < 3 && i + 1 < value.Length - 1 && value[i + 1] is >= '0' and <= '7'; digits++)
                    {
                        code = (code * 8) + (value[++i] - '0');
                    }

                    text.Append((char)(code & 0xFF));
                    continue;
                }

                text.Append(e switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', _ => e });
                continue;
            }

            text.Append(c);
        }

        return text.ToString();
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return $"PostScriptInfo {{ {(IsEncapsulated ? "EPS" : "PS")}, Pages = {Pages?.ToString(CultureInfo.InvariantCulture) ?? "?"}, BoundingBox = {BoundingBox?.ToString() ?? "none"}, Title = {Title ?? "none"} }}";
    }
}
