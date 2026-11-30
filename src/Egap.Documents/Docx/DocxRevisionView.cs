using System.Xml.Linq;

namespace Egap.Documents.Docx;

/// <summary>
/// The settings part's <c>w:revisionView</c> (ECMA-376 Part 1, 17.15.1.69): which kinds of markup show. Each attribute is an
/// ST_OnOff that is on when absent.
/// </summary>
internal static class DocxRevisionView
{
    public static MarkupVisibility Read(XElement root)
    {
        if (root.Element(Ns.W + "revisionView") is not { } view)
        {
            return MarkupVisibility.All;
        }

        return new MarkupVisibility
        {
            Markup = On(view, "markup"),
            Comments = On(view, "comments"),
            InsertionsAndDeletions = On(view, "insDel"),
            Formatting = On(view, "formatting"),
            InkAnnotations = On(view, "inkAnnotations"),
        };
    }

    /// <summary>The element for <paramref name="visibility"/>, with only the kinds turned off; null when everything shows.</summary>
    public static XElement? Write(MarkupVisibility visibility)
    {
        if (visibility == MarkupVisibility.All)
        {
            return null;
        }

        XElement view = new(Ns.W + "revisionView");
        Off(view, "markup", visibility.Markup);
        Off(view, "comments", visibility.Comments);
        Off(view, "insDel", visibility.InsertionsAndDeletions);
        Off(view, "formatting", visibility.Formatting);
        Off(view, "inkAnnotations", visibility.InkAnnotations);
        return view;
    }

    private static bool On(XElement view, string name)
    {
        return view.W(name) is not ("false" or "0" or "off");
    }

    private static void Off(XElement view, string name, bool on)
    {
        if (!on)
        {
            view.Add(new XAttribute(Ns.W + name, "0"));
        }
    }
}
