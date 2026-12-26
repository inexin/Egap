using System.Text;

namespace Egap.Pdf.Forms;

/// <summary>
/// Acrobat's tab-delimited form data: the first line names the fields, each further line is one record of values, cells
/// separated by tabs. A cell holding a tab, a line break or a quote is quoted, with quotes doubled. Read as UTF-8 or UTF-16
/// by its byte order mark, UTF-16 by zero bytes, else UTF-8, else Latin-1; written as UTF-8 with a byte order mark.
/// </summary>
internal static class TextFormData
{
    public static void Read(ReadOnlySpan<byte> bytes, PdfFormData data)
    {
        List<List<string>> rows = Rows(Decode(bytes));
        if (rows.Count == 0)
        {
            return;
        }

        List<string> names = rows[0];
        // Only the named columns are walked: a line of many empty names costs nothing for the lines below it.
        int[] named = [.. Enumerable.Range(0, names.Count).Where(c => names[c].Length > 0)];
        if (named.Length == 0)
        {
            return;
        }

        for (int r = 1; r < rows.Count; r++)
        {
            if (r > 1)
            {
                data.AddRecord();
            }

            List<string> row = rows[r];
            if (row.Count > names.Count)
            {
                data.Warn(PdfWarningCode.FormDataIgnored, $"Line {r + 1} has {row.Count} cells for {names.Count} names; the extra cells were not read.");
            }

            foreach (int c in named)
            {
                if (!data.Add(new PdfFormValue(names[c], c < row.Count ? row[c] : "")))
                {
                    return;
                }
            }
        }
    }

    public static void Write(PdfFormData data, Stream stream)
    {
        List<string> names = [];
        HashSet<string> seen = [];
        foreach (PdfFormValue value in data.Records.SelectMany(r => r))
        {
            if (seen.Add(value.Name))
            {
                names.Add(value.Name);
            }
        }

        StringBuilder text = new();
        text.AppendJoin('\t', names.Select((n, i) => Cell(n, first: i == 0))).Append("\r\n");
        foreach (IReadOnlyList<PdfFormValue> record in data.Records)
        {
            Dictionary<string, PdfFormValue> byName = [];
            foreach (PdfFormValue value in record)
            {
                byName[value.Name] = value;
            }

            // Several values, as a list box's, go in one cell a line each. An empty cell alone on its line is quoted, or the
            // line would be blank and the record lost.
            text.AppendJoin('\t', names.Select(n => Cell(byName.TryGetValue(n, out PdfFormValue? v) ? string.Join('\n', v.Values) : "", alone: names.Count == 1))).Append("\r\n");
        }

        stream.Write(Encoding.UTF8.GetPreamble());
        stream.Write(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>
    /// A cell, quoted when it holds a tab, a line break or a leading quote. The file's first cell is also quoted when it is
    /// empty or starts like FDF or XML would, so the text is never taken for them, and a cell alone on its line is quoted
    /// when empty, so the line is not blank.
    /// </summary>
    private static string Cell(string text, bool first = false, bool alone = false)
    {
        bool plain = text.AsSpan().IndexOfAny('\t', '\r', '\n') < 0 && !text.StartsWith('"') && !(alone && text.Length == 0)
            && (!first || (text.Length > 0 && !char.IsWhiteSpace(text[0]) && text[0] is not ('<' or '%' or '﻿' or '\0')));
        return plain ? text : $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    /// <summary>The lines' cells; a quoted cell may hold tabs and line breaks. Blank lines are left out.</summary>
    private static List<List<string>> Rows(string text)
    {
        List<List<string>> rows = [];
        List<string> row = [];
        StringBuilder cell = new();
        int at = 0;
        bool lineHasText = false;
        while (at <= text.Length)
        {
            if (at < text.Length && text[at] == '"' && cell.Length == 0)
            {
                // A quoted cell runs to the quote not doubled; what follows it up to the next tab or line break is kept too.
                at++;
                while (at < text.Length)
                {
                    if (text[at] == '"')
                    {
                        if (at + 1 < text.Length && text[at + 1] == '"')
                        {
                            cell.Append('"');
                            at += 2;
                            continue;
                        }

                        at++;
                        break;
                    }

                    cell.Append(text[at++]);
                }

                lineHasText = true;
                continue;
            }

            char c = at < text.Length ? text[at] : '\n';
            switch (c)
            {
                case '\t':
                    row.Add(cell.ToString());
                    cell.Clear();
                    lineHasText = true;
                    break;
                case '\r' or '\n':
                    if (lineHasText || cell.Length > 0)
                    {
                        row.Add(cell.ToString());
                        rows.Add(row);
                        row = [];
                    }

                    cell.Clear();
                    lineHasText = false;
                    if (c == '\r' && at + 1 < text.Length && text[at + 1] == '\n')
                    {
                        at++;
                    }

                    break;
                default:
                    cell.Append(c);
                    lineHasText = true;
                    break;
            }

            at++;
        }

        return rows;
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[1] == 0 && bytes[0] != 0)
        {
            return Encoding.Unicode.GetString(bytes);
        }

        if (bytes.Length >= 2 && bytes[0] == 0 && bytes[1] != 0)
        {
            return Encoding.BigEndianUnicode.GetString(bytes);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
