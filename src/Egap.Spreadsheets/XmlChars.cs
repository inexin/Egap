using System.Text;
using System.Xml;

namespace Egap.Spreadsheets;

/// <summary>Text made fit for an XML part: the control characters and lone surrogates XML cannot hold left out.</summary>
internal static class XmlChars
{
    /// <summary><paramref name="text"/> without the characters an XML part cannot hold; the same string when it has none.</summary>
    public static string Clean(string text)
    {
        int i = 0;
        while (i < text.Length)
        {
            if (XmlConvert.IsXmlChar(text[i]))
            {
                i++;
            }
            else if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i += 2;
            }
            else
            {
                break;
            }
        }

        if (i == text.Length)
        {
            return text;
        }

        StringBuilder kept = new(text.Length);
        kept.Append(text, 0, i);
        for (; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                kept.Append(text, i++, 2);
            }
            else if (XmlConvert.IsXmlChar(text[i]))
            {
                kept.Append(text[i]);
            }
        }

        return kept.ToString();
    }

    /// <summary>As <see cref="Clean(string)"/>, keeping null.</summary>
    public static string? CleanOrNull(string? text) => text is null ? null : Clean(text);
}
