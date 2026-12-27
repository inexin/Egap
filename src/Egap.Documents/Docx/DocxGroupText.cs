using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egami.Pixels;

namespace Egap.Documents.Docx;

/// <summary>
/// The text of a shape in a Word shape group (<c>wps:txbx</c>) as a DrawingML text body, for the shape engine to set in the
/// shape's text rectangle: each paragraph's alignment, indents and spacing, and each run's font, size, weight, slant,
/// underline, strike-through, capitals and colour, as the document's styles resolve them. Tables, pictures and fields' codes
/// in the box are not drawn.
/// </summary>
internal static class DocxGroupText
{
    private static readonly XNamespace A = DrawingML.DrawingNs.A;

    /// <summary>The text body of a <c>wps:wsp</c>; null when the shape holds no text box.</summary>
    public static XElement? Body(Document document, XElement shape)
    {
        if (shape.Element(Ns.Wps + "txbx")?.Element(Ns.W + "txbxContent") is not { } content)
        {
            return null;
        }

        XElement body = new(A + "txBody", BodyProperties(shape.Element(Ns.Wps + "bodyPr")));

        // Drawing changes nothing in the document: the paragraphs built to read the formats are its own only for the moment.
        Document? outer = Document.Scratching;
        Document.Scratching = document;
        try
        {
            // The box's own paragraphs, not those of a text box drawn inside one of them.
            foreach (XElement p in content.Descendants(Ns.W + "p").Where(p => p.Ancestors(Ns.W + "txbxContent").First() == content))
            {
                body.Add(ParagraphOf(document, p));
            }
        }
        finally
        {
            Document.Scratching = outer;
        }

        return body;
    }

    private static XElement BodyProperties(XElement? bodyPr)
    {
        XElement properties = new(A + "bodyPr");
        if (bodyPr is not null)
        {
            properties.Add(bodyPr.Attributes().Where(a => a.Name.LocalName is "lIns" or "tIns" or "rIns" or "bIns" or "anchor" or "anchorCtr" or "vert" or "rot" or "wrap"));
            properties.Add(bodyPr.Elements(A + "normAutofit"));
        }

        return properties;
    }

    private static XElement ParagraphOf(Document document, XElement p)
    {
        // A paragraph of its own, in no story, to resolve the styles and direct formatting as the page's text does.
        Paragraph paragraph = new(document);
        if (p.Element(Ns.W + "pPr") is { } pPr)
        {
            if (pPr.Element(Ns.W + "pStyle").Val() is { } styleId && document.Styles[styleId] is ParagraphStyle style)
            {
                paragraph.Style = style;
            }

            DocxProperties.ReadParagraph(pPr, paragraph.Format, _ => { });
            if (pPr.Element(Ns.W + "rPr") is { } mark)
            {
                DocxProperties.ReadRun(mark, paragraph.MarkFormat, _ => { });
            }
        }

        ResolvedParagraphFormat format = paragraph.GetEffectiveFormat();
        XElement properties = new(A + "pPr",
            new XAttribute("algn", format.Alignment switch
            {
                ParagraphAlignment.Center => "ctr",
                ParagraphAlignment.Right => "r",
                ParagraphAlignment.Justify => "just",
                _ => "l",
            }),
            new XAttribute("marL", Emu(format.LeftIndent)),
            new XAttribute("indent", Emu(format.FirstLineIndent)),
            new XElement(A + "spcBef", new XElement(A + "spcPts", new XAttribute("val", Hundredths(format.SpaceBefore)))),
            new XElement(A + "spcAft", new XElement(A + "spcPts", new XAttribute("val", Hundredths(format.SpaceAfter)))));
        XElement result = new(A + "p", properties);

        Run? first = null;
        foreach (XElement r in p.Descendants(Ns.W + "r").Where(r => r.Ancestors(Ns.W + "p").First() == p && !r.Ancestors().Any(a => a.Name == Ns.W + "del" || a.Name == Ns.W + "moveFrom")))
        {
            Run run = paragraph.AddRun("");
            if (r.Element(Ns.W + "rPr") is { } rPr)
            {
                if (rPr.Element(Ns.W + "rStyle").Val() is { } styleId && document.Styles[styleId] is CharacterStyle style)
                {
                    run.Style = style;
                }

                DocxProperties.ReadRun(rPr, run.Format, _ => { });
            }

            ResolvedRunFormat look = run.GetEffectiveFormat();
            if (look.Hidden)
            {
                continue;
            }

            first ??= run;
            StringBuilder text = new();
            foreach (XElement part in r.Elements().Where(e => e.Name.Namespace == Ns.W))
            {
                switch (part.Name.LocalName)
                {
                    case "t":
                        text.Append(part.Value);
                        break;
                    case "tab":
                        text.Append('\t');
                        break;
                    case "noBreakHyphen":
                        text.Append('\u2011');
                        break;
                    case "br" or "cr":
                        Add();
                        result.Add(new XElement(A + "br", RunProperties("rPr", look)));
                        break;
                }
            }

            Add();

            void Add()
            {
                if (text.Length > 0)
                {
                    result.Add(new XElement(A + "r", RunProperties("rPr", look), new XElement(A + "t", text.ToString())));
                    text.Clear();
                }
            }
        }

        // An empty paragraph keeps the height of its mark.
        if (first is null)
        {
            result.Add(RunProperties("endParaRPr", paragraph.AddRun("").GetEffectiveFormat()));
        }

        return result;
    }

    private static XElement RunProperties(string name, ResolvedRunFormat look)
    {
        XElement properties = new(A + name,
            new XAttribute("sz", Hundredths(look.Size)),
            new XAttribute("b", look.Bold ? "1" : "0"),
            new XAttribute("i", look.Italic ? "1" : "0"),
            look.Underline == UnderlineStyle.None ? null : new XAttribute("u", "sng"),
            look.Strikethrough ? new XAttribute("strike", "sngStrike") : null,
            look.AllCaps ? new XAttribute("cap", "all") : null);

        // An automatic colour is left to the shape's own font colour.
        if (look.Color.Kind != DocumentColorKind.Auto)
        {
            Rgba8 color = look.TextColor;
            properties.Add(new XElement(A + "solidFill", new XElement(A + "srgbClr",
                new XAttribute("val", string.Create(CultureInfo.InvariantCulture, $"{color.R:X2}{color.G:X2}{color.B:X2}")))));
        }

        if (look.FontAscii is { Length: > 0 } font)
        {
            properties.Add(new XElement(A + "latin", new XAttribute("typeface", font)));
        }

        return properties;
    }

    private static long Emu(double points) => (long)Math.Round(points * DrawingML.DrawingNs.EmuPerPoint);

    private static int Hundredths(double points) => (int)Math.Round(points * 100);
}
