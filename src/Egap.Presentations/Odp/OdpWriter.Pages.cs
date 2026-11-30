using System.Globalization;
using System.Xml.Linq;

using Egap.Documents.DrawingML;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Odp;

/// <summary>The writer's pages: master pages for masters and layouts, draw:page for slides, presentation:notes for notes pages.</summary>
internal sealed partial class OdpWriter
{
    /// <summary>
    /// What shapes are written into: the page they are on, the automatic styles of the part they go to, the page's theme with
    /// its colour map, and the values its fields show.
    /// </summary>
    private sealed class Sheet(SlideBase page, OdpStyleSet styles, Theme theme, FieldValues fields, bool isMaster)
    {
        public SlideBase Page { get; } = page;

        public OdpStyleSet Styles { get; } = styles;

        public Theme Theme { get; } = theme;

        public FieldValues Fields { get; } = fields;

        /// <summary>Whether the shapes go to a master page, where placeholders are templates.</summary>
        public bool IsMaster { get; } = isMaster;
    }

    /// <summary>
    /// The master page of <paramref name="master"/> alone (<paramref name="layout"/> null) or of one of its layouts: the
    /// background, the master's shapes behind the layout's (unless the layout hides them), and the placeholders as
    /// presentation objects. Each holds the notes page's layout too.
    /// </summary>
    private XElement MasterPage(SlideMaster master, SlideLayout? layout, string name, string displayName, XElement? notes)
    {
        SlideBase page = (SlideBase?)layout ?? master;
        Sheet sheet = new(page, masterStyles, ThemeOf(page), new FieldValues(null, DateTime.Now), isMaster: true);
        XElement element = new(StyleNs + "master-page",
            new XAttribute(StyleNs + "name", name),
            new XAttribute(StyleNs + "display-name", displayName),
            new XAttribute(StyleNs + "page-layout-name", "PM1"),
            new XAttribute(DrawNs + "style-name", PageStyle(sheet, Background(page, layout is null ? null : master), hidden: false, transition: null, showsMaster: true)));
        if (layout is null || Shows(layout))
        {
            Sheet masterSheet = layout is null ? sheet : new Sheet(master, masterStyles, ThemeOf(master), sheet.Fields, isMaster: true);
            element.Add(Shapes(master.Shapes, masterSheet, Placement.Page, layout is null ? ShapeFilter.Everything : ShapeFilter.Decoration));
        }

        if (layout is not null)
        {
            element.Add(Shapes(layout.Shapes, sheet, Placement.Page, ShapeFilter.Everything));
        }

        if (notes is not null)
        {
            element.Add(new XElement(notes));
        }

        return element;
    }

    /// <summary>The notes master as the presentation:notes each master page holds, or null when the deck has none.</summary>
    private XElement? NotesMasterPage()
    {
        if (deck.NotesMaster is not { } notesMaster)
        {
            return null;
        }

        Sheet sheet = new(notesMaster, masterStyles, ThemeOf(notesMaster), new FieldValues(null, DateTime.Now), isMaster: true);
        return new XElement(PresentationNs + "notes",
            new XAttribute(StyleNs + "page-layout-name", "PM2"),
            new XAttribute(DrawNs + "style-name", PageStyle(sheet, Background(notesMaster, null), hidden: false, transition: null, showsMaster: true)),
            Shapes(notesMaster.Shapes, sheet, Placement.Page, ShapeFilter.Everything));
    }

    /// <summary>A slide as a draw:page, with its notes page.</summary>
    private XElement Page(Slide slide, int number, XElement masterPages)
    {
        Sheet sheet = new(slide, contentStyles, ThemeOf(slide), new FieldValues(number + FirstNumber() - 1, DateTime.Now), isMaster: false);
        string masterName = slide.Layout is { } layout && layoutPages.TryGetValue(layout, out string? found)
            ? found
            : masterPages.Elements(StyleNs + "master-page").First().Attr(StyleNs, "name")!;
        bool showsMaster = Shows(slide);
        XElement page = new(DrawNs + "page",
            new XAttribute(DrawNs + "name", slide.Name.Length > 0 ? slide.Name : "Slide" + number.ToString(CultureInfo.InvariantCulture)),
            new XAttribute(DrawNs + "style-name", PageStyle(sheet, Background(slide, null), slide.Hidden, slide.Transition, showsMaster)),
            new XAttribute(DrawNs + "master-page-name", masterName),
            new XAttribute(DrawNs + "id", "Slide" + slide.SlideId.ToString(CultureInfo.InvariantCulture)));
        page.Add(Shapes(slide.Shapes, sheet, Placement.Page, ShapeFilter.Everything));
        if (slide.Notes is { } notes)
        {
            Sheet notesSheet = new(notes, contentStyles, ThemeOf(notes), sheet.Fields, isMaster: false);
            page.Add(new XElement(PresentationNs + "notes",
                new XAttribute(DrawNs + "style-name", PageStyle(notesSheet, Background(notes, null), hidden: false, transition: null, showsMaster: true)),
                Shapes(notes.Shapes, notesSheet, Placement.Page, ShapeFilter.Everything)));
        }

        return page;
    }

    /// <summary>The number the first slide shows (<c>firstSlideNum</c>).</summary>
    private int FirstNumber() => (int)(PptxNames.Long(deck.Main.Root, "firstSlideNum") ?? 1);

    /// <summary>Whether a page shows the shapes of the pages behind it (<c>showMasterSp</c>).</summary>
    private static bool Shows(SlideBase page) => PptxNames.Bool(page.Xml.Root, "showMasterSp", fallback: true);

    /// <summary>The page's own background (<c>p:bg</c>), or its fallback's when it has none.</summary>
    private static (XElement? Background, SlideBase Owner) Background(SlideBase page, SlideBase? fallback)
    {
        if (page.Xml.Root.Element(P + "cSld")?.Element(P + "bg") is { } own)
        {
            return (own, page);
        }

        SlideBase? next = page switch
        {
            Slide slide => slide.Layout,
            SlideLayout layout => layout.Master,
            _ => fallback,
        };
        return next is null ? (null, page) : Background(next, null);
    }

    /// <summary>
    /// A drawing-page style: the background fill, whether the slide is hidden, its transition, and whether the master page's
    /// shapes show; header, footer, date and number placeholders are off, as the slide writes its own.
    /// </summary>
    private string PageStyle(Sheet sheet, (XElement? Background, SlideBase Owner) background, bool hidden, SlideTransition? transition, bool showsMaster)
    {
        XElement properties = new(StyleNs + "drawing-page-properties");
        if (background.Background is { } bg)
        {
            (XElement? fill, Egami.Pixels.Rgba8? placeholder) = BackgroundFill(bg, sheet.Theme);
            if (fill is not null)
            {
                Fill(properties, fill, placeholder, sheet, background.Owner.PartName, page: true);
                properties.Add(new XAttribute(DrawNs + "background-size", "full"));
            }
            else
            {
                properties.Add(new XAttribute(DrawNs + "fill", "none"));
            }
        }
        else
        {
            properties.Add(new XAttribute(DrawNs + "fill", "solid"), new XAttribute(DrawNs + "fill-color", "#ffffff"));
        }

        properties.Add(
            new XAttribute(PresentationNs + "visibility", hidden ? "hidden" : "visible"),
            new XAttribute(PresentationNs + "background-objects-visible", showsMaster ? "true" : "false"),
            new XAttribute(PresentationNs + "background-visible", "true"),
            new XAttribute(PresentationNs + "display-header", "false"),
            new XAttribute(PresentationNs + "display-footer", "false"),
            new XAttribute(PresentationNs + "display-page-number", "false"),
            new XAttribute(PresentationNs + "display-date-time", "false"));
        if (transition is not null)
        {
            Transition(properties, transition, sheet.Page.Xml.Root.Element(P + "transition"));
        }

        return sheet.Styles.Style("drawing-page", properties);
    }

    /// <summary>A background's fill: its own (<c>p:bgPr</c>) or the theme's background style it names (<c>p:bgRef</c>).</summary>
    private static (XElement? Fill, Egami.Pixels.Rgba8? Placeholder) BackgroundFill(XElement bg, Theme theme)
    {
        if (bg.Element(P + "bgPr") is { } properties)
        {
            return (properties.Elements().FirstOrDefault(DrawingFills.IsFill), null);
        }

        if (bg.Element(P + "bgRef") is { } reference)
        {
            Egami.Pixels.Rgba8? color = DrawingColors.Resolve(reference, theme, null);
            int index = (int)(PptxNames.Long(reference, "idx") ?? 0);
            XElement? scheme = theme.FormatScheme;
            XElement? fill = index switch
            {
                >= 1001 => scheme?.Element(A + "bgFillStyleLst")?.Elements().ElementAtOrDefault(index - 1001),
                > 0 => scheme?.Element(A + "fillStyleLst")?.Elements().ElementAtOrDefault(index - 1),
                _ => null,
            };
            if (fill is not null)
            {
                return (fill, color);
            }

            if (color is { } plain)
            {
                return (new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", Hex(plain)[1..]))), null);
            }
        }

        return (null, null);
    }

    /// <summary>A slide's transition as the drawing page's smil:type, smil:subtype, speed and automatic advance.</summary>
    private static void Transition(XElement properties, SlideTransition transition, XElement? element)
    {
        XElement? effect = element?.Descendants().FirstOrDefault(e => e.Name.Namespace == P && e.Name.LocalName is not ("sndAc" or "stSnd" or "snd" or "endSnd"));
        string? dir = (string?)effect?.Attribute("dir");
        (string? type, string? subtype, bool reverse) = transition.Type switch
        {
            SlideTransitionType.Fade => ("fade", (string?)effect?.Attribute("thruBlk") is "1" or "true" ? "fadeOverColor" : "crossfade", false),
            SlideTransitionType.Wipe => ("barWipe", dir is "u" or "d" ? "topToBottom" : "leftToRight", dir is "u" or "l"),
            SlideTransitionType.Push => ("pushWipe", dir switch { "d" => "fromTop", "u" => "fromBottom", "l" => "fromRight", _ => "fromLeft" }, false),
            SlideTransitionType.Cover => ("slideWipe", dir switch { "d" => "fromTop", "u" => "fromBottom", "l" => "fromRight", _ => "fromLeft" }, false),
            SlideTransitionType.Uncover => ("slideWipe", dir switch { "d" => "fromTop", "u" => "fromBottom", "l" => "fromRight", _ => "fromLeft" }, true),
            SlideTransitionType.Circle => ("ellipseWipe", "circle", false),
            SlideTransitionType.Zoom => ("irisWipe", "rectangle", false),
            SlideTransitionType.Split => ("barnDoorWipe", (string?)effect?.Attribute("orient") == "horz" ? "horizontal" : "vertical", (string?)effect?.Attribute("dir") == "in"),
            SlideTransitionType.Blinds => ("blindsWipe", dir == "horz" ? "horizontal" : "vertical", false),
            SlideTransitionType.Checker => ("checkerBoardWipe", "across", false),
            SlideTransitionType.RandomBars => ("randomBarWipe", dir == "horz" ? "horizontal" : "vertical", false),
            SlideTransitionType.Dissolve => ("dissolve", null, false),
            SlideTransitionType.Wheel => ("clockWipe", "clockwiseTwelve", false),
            SlideTransitionType.Wedge => ("fanWipe", "centerTop", false),
            SlideTransitionType.Strips => ("waterfallWipe", "horizontalLeft", false),
            SlideTransitionType.Random => ("random", null, false),
            SlideTransitionType.None or SlideTransitionType.Cut => (null, null, false),
            _ => ("fade", "crossfade", false),
        };

        if (type is not null)
        {
            properties.Add(new XAttribute(SmilNs + "type", type));
            if (subtype is not null)
            {
                properties.Add(new XAttribute(SmilNs + "subtype", subtype));
            }

            if (reverse)
            {
                properties.Add(new XAttribute(SmilNs + "direction", "reverse"));
            }

            properties.Add(new XAttribute(PresentationNs + "transition-speed", transition.Speed switch
            {
                TransitionSpeed.Slow => "slow",
                TransitionSpeed.Medium => "medium",
                _ => "fast",
            }));
            if (transition.DurationMilliseconds is int duration)
            {
                properties.Add(new XAttribute(SmilNs + "dur", Seconds(duration)));
            }
        }

        if (transition.AdvanceAfterMilliseconds is int after)
        {
            properties.Add(new XAttribute(PresentationNs + "transition-type", "automatic"), new XAttribute(PresentationNs + "duration", Seconds(after)));
        }

        static string Seconds(int milliseconds) => "PT" + Number(milliseconds / 1000.0, 3) + "S";
    }

    /// <summary>The footer, header and date declarations the body starts with: none, as each page writes its own fields.</summary>
    private static IEnumerable<XElement> Declarations() => [];
}
