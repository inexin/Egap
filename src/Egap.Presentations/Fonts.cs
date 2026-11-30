using System.Xml.Linq;

using Egap.Documents;
using Egap.Presentations.Pptx;

namespace Egap.Presentations;

/// <summary>The fonts a deck names and embeds.</summary>
public sealed partial class Presentation
{
    /// <summary>
    /// The typefaces the slides, their layouts and masters and the notes name for their text, the theme fonts they refer to
    /// (<c>+mj-lt</c> and the like) named as the master's theme gives them, and the theme's heading and body fonts; sorted,
    /// each once. Whether a font is installed does not matter here; <see cref="EmbeddedFontNames"/> lists those the file carries.
    /// </summary>
    public IReadOnlyList<string> GetFontNames()
    {
        SortedSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<SlideMaster> masters = [];
        foreach (Slide slide in Slides)
        {
            Add(slide, slide.Master?.Theme);
            if (slide.Notes is { } notes)
            {
                Add(notes, slide.Master?.Theme);
            }

            if (slide.Layout is { } layout)
            {
                Add(layout, layout.Master.Theme);
            }

            if (slide.Master is { } master && masters.Add(master))
            {
                Add(master, master.Theme);
                if (master.Theme is { } theme)
                {
                    Name(theme.MajorLatinFont, null);
                    Name(theme.MinorLatinFont, null);
                }
            }
        }

        return [.. names];

        void Add(SlideBase page, PresentationTheme? theme)
        {
            foreach (XElement font in page.Xml.Root.Descendants())
            {
                if (font.Name.Namespace == PptxNames.A && font.Name.LocalName is "latin" or "ea" or "cs")
                {
                    Name((string?)font.Attribute("typeface"), theme);
                }
            }
        }

        void Name(string? typeface, PresentationTheme? theme)
        {
            string? name = typeface switch
            {
                "+mj-lt" => theme?.GetFont(ThemeFont.MajorLatin),
                "+mj-ea" => theme?.GetFont(ThemeFont.MajorEastAsia),
                "+mj-cs" => theme?.GetFont(ThemeFont.MajorComplexScript),
                "+mn-lt" => theme?.GetFont(ThemeFont.MinorLatin),
                "+mn-ea" => theme?.GetFont(ThemeFont.MinorEastAsia),
                "+mn-cs" => theme?.GetFont(ThemeFont.MinorComplexScript),
                _ => typeface,
            };
            if (name is { Length: > 0 } && name[0] != '+')
            {
                names.Add(name);
            }
        }
    }

    /// <summary>The typefaces the file embeds (PowerPoint's Embed fonts), in the order its font list gives them.</summary>
    public IReadOnlyList<string> EmbeddedFontNames =>
        [.. (Main.Root.Element(PptxNames.P + "embeddedFontLst")?.Elements(PptxNames.P + "embeddedFont") ?? [])
            .Select(e => (string?)e.Element(PptxNames.P + "font")?.Attribute("typeface"))
            .OfType<string>()
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
}
