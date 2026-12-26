using System.Globalization;
using System.Security;
using System.Text;

namespace Egap.Documents.Email;

/// <summary>
/// An RTF body's attachments shown in the text, as Outlook shows a message written in rich text: each attachment an icon with
/// its name under it, where the body's attachment placeholder (<c>\objattph</c>, [MS-OXRTFEX] 2.1.3.1.2) stands, the rest at
/// the end of the last paragraph. Such a message's header has no Attachments row. The icon is the one the message carries for
/// the attachment (<c>PidTagAttachRendering</c>, a Windows metafile) when Egami reads it, else Egap's own file icon.
/// </summary>
internal static class RtfAttachmentIcons
{
    /// <summary>The character a placeholder becomes while the RTF is read, from the Private Use Area.</summary>
    private const char Marker = '';

    /// <summary>The size Outlook prints an attachment icon at, in points (96 by 81 pixels).</summary>
    private const double IconWidth = 72, IconHeight = 60.75;

    /// <summary>The RTF with each placeholder group turned into a marker character the reader keeps as text.</summary>
    public static byte[] MarkPlaceholders(byte[] rtf)
    {
        if (rtf.AsSpan().IndexOf(Word) < 0)
        {
            return rtf;
        }

        // One pass: the placeholder is a group of its own, {\*\objattph ...}; a bare control word stands for itself, and
        // what else is in the group around it stays.
        List<(int Start, int End)> found = [];
        Stack<int> groups = new();
        for (int i = 0; i < rtf.Length; i++)
        {
            switch (rtf[i])
            {
                case (byte)'\\' when IsWord(rtf, i):
                    int end = i + Word.Length;
                    end += end < rtf.Length && rtf[end] == ' ' ? 1 : 0;
                    found.Add((i, end));
                    i = end - 1;
                    break;
                case (byte)'\\':
                    i++; // the escaped character, or the control word's first letter
                    break;
                case (byte)'{':
                    groups.Push(i);
                    break;
                case (byte)'}' when groups.TryPop(out int start) && IsPlaceholder(rtf, start):
                    found.Add((start, i + 1));
                    break;
            }
        }

        // A group begins before the control word in it, so it comes first and takes the word with it.
        found.Sort();
        List<byte> marked = new(rtf.Length);
        int copied = 0;
        foreach ((int start, int end) in found)
        {
            if (start >= copied)
            {
                marked.AddRange(rtf.AsSpan(copied, start - copied));
                marked.AddRange(@"{\uc1\u-7936?}"u8);
                copied = end;
            }
        }

        marked.AddRange(rtf.AsSpan(copied));
        return [.. marked];
    }

    /// <summary>The placeholder's control word.</summary>
    private static ReadOnlySpan<byte> Word => @"\objattph"u8;

    /// <summary>Whether the control word <c>\objattph</c>, and no longer one, starts at <paramref name="at"/>.</summary>
    private static bool IsWord(byte[] rtf, int at) =>
        rtf.AsSpan(at).StartsWith(Word) && (at + Word.Length == rtf.Length || !char.IsAsciiLetter((char)rtf[at + Word.Length]));

    /// <summary>Whether the group whose brace is at <paramref name="at"/> is a placeholder's: it starts with the word.</summary>
    private static bool IsPlaceholder(byte[] rtf, int at)
    {
        int i = at + 1;
        Space();
        if (rtf.AsSpan(i).StartsWith(@"\*"u8))
        {
            i += 2;
            Space();
        }

        return IsWord(rtf, i);

        void Space()
        {
            while (i < rtf.Length && rtf[i] is (byte)' ' or (byte)'\r' or (byte)'\n')
            {
                i++;
            }
        }
    }

    /// <summary>
    /// Puts the attachments' icons into the document read from the body: one at each marker, in the order the attachments
    /// come, then the rest at the end of the last paragraph. Markers past the attachments are taken out.
    /// </summary>
    public static void Place(Document document, IReadOnlyList<EmailAttachment> attachments)
    {
        int next = 0;
        foreach (Run run in document.Sections.SelectMany(s => s.Body.Descendants<Run>()).ToList())
        {
            if (run.Parent is Paragraph paragraph)
            {
                PlaceIn(paragraph, run, attachments, ref next, document);
                continue;
            }

            // A run outside a paragraph's own inlines, in a link or field, gets the names as text.
            StringBuilder text = new();
            foreach (char c in run.Text)
            {
                if (c != Marker)
                {
                    text.Append(c);
                }
                else if (next < attachments.Count)
                {
                    text.Append(attachments[next++].FileName);
                }
            }

            run.Text = text.ToString();
        }

        if (next >= attachments.Count)
        {
            return;
        }

        Paragraph? last = document.Sections.Count > 0 ? document.Sections[^1].Body.Blocks.OfType<Paragraph>().LastOrDefault() : null;
        if (last is null)
        {
            last = (document.Sections.Count > 0 ? document.Sections[^1] : document.AddSection()).Body.AddParagraph();
        }

        for (; next < attachments.Count; next++)
        {
            last.Inlines.Add(Icon(document, attachments[next]));
        }
    }

    /// <summary>The run's markers, each the next attachment's icon, the run split around them.</summary>
    private static void PlaceIn(Paragraph paragraph, Run run, IReadOnlyList<EmailAttachment> attachments, ref int next, Document document)
    {
        if (!run.Text.Contains(Marker, StringComparison.Ordinal))
        {
            return;
        }

        // The text is taken apart once: each piece is split off the run's text only once however many markers it holds.
        string[] pieces = run.Text.Split(Marker);
        List<(string Before, EmailAttachment Attachment)> placed = [];
        StringBuilder text = new(pieces[0]);
        for (int i = 1; i < pieces.Length; i++)
        {
            if (next < attachments.Count)
            {
                placed.Add((text.ToString(), attachments[next++]));
                text.Clear();
            }

            text.Append(pieces[i]);
        }

        string rest = text.ToString();
        if (placed.Count == 0)
        {
            // Markers past the attachments are only taken out.
            run.Text = rest;
            return;
        }

        int index = paragraph.Inlines.IndexOf(run);
        foreach ((string before, EmailAttachment attachment) in placed)
        {
            if (before.Length > 0)
            {
                Run copy = run.Clone();
                copy.Text = before;
                paragraph.Inlines.Insert(index++, copy);
            }

            paragraph.Inlines.Insert(index++, Icon(document, attachment));
        }

        if (rest.Length > 0)
        {
            run.Text = rest;
        }
        else
        {
            // The marker was the run's text, as a placeholder group gives it a run of its own.
            paragraph.Inlines.Remove(run);
        }
    }

    /// <summary>The attachment's icon: the one the message carries when Egami reads it, else Egap's own.</summary>
    private static Picture Icon(Document document, EmailAttachment attachment)
    {
        if (attachment.Rendering is { Length: > 0 } rendering && Readable(rendering))
        {
            return new Picture(document, new ImageData(rendering, "image/x-wmf"), IconWidth, IconHeight);
        }

        (string svg, double width) = OwnIcon(attachment.FileName);
        return new Picture(document, new ImageData(Encoding.UTF8.GetBytes(svg), "image/svg+xml"), width, IconHeight);
    }

    private static bool Readable(byte[] metafile)
    {
        try
        {
            Egami.Metafiles.Metafile.Load(metafile);
            return true;
        }
        catch (Exception e) when (e is Egami.EgamiException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Egap's file icon, drawn for this: a page with a folded corner over the file's name, the extension on a band across the
    /// page. Wider than Outlook's 72 points only for a long name, which is cut with an ellipsis past 32 characters.
    /// </summary>
    private static (string Svg, double Width) OwnIcon(string name)
    {
        string label = name.Length > 32 ? name[..31] + "…" : name;
        double width = Math.Max(IconWidth, Math.Min(180, label.Length * 5.2 + 8));
        string extension = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        extension = extension.Length > 4 ? extension[..4] : extension;
        double middle = width / 2;
        string x = (middle - 12).ToString("0.##", CultureInfo.InvariantCulture);
        StringBuilder svg = new();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width:0.##}pt\" height=\"{IconHeight:0.##}pt\" viewBox=\"0 0 {width:0.##} {IconHeight:0.##}\">");
        svg.Append(CultureInfo.InvariantCulture, $"<g transform=\"translate({x} 4)\">");
        svg.Append("<path d=\"M0.5 0.5H16.5L23.5 7.5V31.5H0.5Z\" fill=\"#ffffff\" stroke=\"#8a8a8a\"/>");
        svg.Append("<path d=\"M16.5 0.5V7.5H23.5\" fill=\"#e6e6e6\" stroke=\"#8a8a8a\"/>");
        if (extension.Length > 0)
        {
            svg.Append("<rect x=\"-2\" y=\"16\" width=\"22\" height=\"9\" fill=\"#2f6fb5\"/>");
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"9\" y=\"23\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"6.5\" font-weight=\"bold\" fill=\"#ffffff\" text-anchor=\"middle\">{SecurityElement.Escape(extension)}</text>");
        }

        svg.Append("</g>");
        svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{middle:0.##}\" y=\"50\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"9\" fill=\"#000000\" text-anchor=\"middle\">{SecurityElement.Escape(label)}</text>");
        svg.Append("</svg>");
        return (svg.ToString(), width);
    }
}
