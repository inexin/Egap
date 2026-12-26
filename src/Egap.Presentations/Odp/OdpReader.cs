using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;
using Egap.Documents.Odf;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

namespace Egap.Presentations.Odp;

/// <summary>
/// Reads an OpenDocument presentation (ODF 1.3 Part 3, 10 and 16: ODP, OTP and flat FODP, encrypted or not) into a package of
/// PresentationML parts, as PowerPoint would have written the same deck: the master pages become slide masters and layouts,
/// the pages slides, their notes notes slides; every shape, picture, table and chart with its formatting resolved. The deck
/// then draws, converts, edits and saves as a PowerPoint file does.
/// </summary>
internal sealed partial class OdpReader
{
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace R = PptxNames.R;
    private static readonly XNamespace PresentationNs = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    private static readonly XNamespace SmilNs = "urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0";

    private const string Ct = DefaultTemplate.Ct;
    private const long DefaultWidth = 12192000, DefaultHeight = 6858000;

    private readonly OdfPackage odf;
    private readonly DocumentLimits limits;
    private readonly Dictionary<string, string?> media = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> inline = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageData?> pictures = new(StringComparer.Ordinal);
    private readonly Dictionary<ImageData, (double Width, double Height)> naturalSizes = [];
    private readonly Dictionary<string, string?> charts = new(StringComparer.Ordinal);
    private readonly Dictionary<XElement, string?> inlineCharts = [];
    private readonly Dictionary<string, (MasterInfo Master, string Layout)> layoutsByPage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> footers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> headers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> dates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> masterPages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> slidesByPage = new(StringComparer.Ordinal);

    // The package is made from nothing, so that each kind of part is numbered by a counter of its own.
    private int nextMedia = 1;
    private int nextChart = 1;
    private int nextMaster = 1;
    private int nextLayout = 1;
    private int nextSlide = 1;
    private int nextNotes = 1;

    private OdpReader(OdfPackage odf, DocumentLimits limits)
    {
        this.odf = odf;
        this.limits = limits;
        Context = new OdpContext(limits);
        Styles = new OdpStyles(odf);
        Package = PptxPackage.Create();
    }

    public OdpContext Context { get; }

    public OdpStyles Styles { get; }

    public PptxPackage Package { get; }

    /// <summary>Whether the file is a template (OTP, or a flat file of the template media type).</summary>
    public bool IsTemplate => odf.MediaType == PresentationTemplateMediaType;

    /// <summary>Whether the file is a flat XML file (FODP).</summary>
    public bool IsFlat => odf.IsFlat;

    /// <summary>
    /// Reads an ODP, OTP or FODP file into a PresentationML package; returns the package and its presentation part.
    /// </summary>
    /// <exception cref="DocumentException">The file is not an OpenDocument presentation or is damaged.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="DocumentLimitException">The file goes past one of the limits.</exception>
    public static (OdpReader Reader, XmlPart Main) Read(byte[] bytes, DocumentLimits limits, string? password)
    {
        OdfPackage odf = OdfPackage.Read(bytes, limits, password, null, OdfKind.Presentation);
        if (odf.Content.Descendants(OfficeNs + "presentation").FirstOrDefault() is not { } body)
        {
            throw new DocumentException("The file has no office:presentation body: it is not an OpenDocument presentation.");
        }

        OdpReader reader = new(odf, limits);
        if (odf.IsFlat)
        {
            // A flat file holds its pictures in office:binary-data: each gets a name its href points to, so that pictures and
            // picture fills find it as they find a picture of a package.
            foreach (XElement image in odf.Content.AncestorsAndSelf().Last().Descendants().Where(e => Embeds(e.Name)).ToList())
            {
                if (image.Attr(XLinkNs, "href") is null && reader.Inline(image) is { } key)
                {
                    image.SetAttributeValue(XLinkNs + "href", key);
                }
            }
        }

        XmlPart main = reader.Build(body);
        return (reader, main);
    }

    /// <summary>The part name of the slide made from the page of a name (as a link spells it, escaped or not), or null.</summary>
    public string? SlideOfPage(string name) =>
        slidesByPage.TryGetValue(name, out string? slide) || slidesByPage.TryGetValue(Uri.UnescapeDataString(name), out slide) ? slide : null;

    /// <summary>The name of a picture's part in the new package (adding it once), or null when it is missing or not a picture.</summary>
    public string? Media(string href)
    {
        if (media.TryGetValue(href, out string? name))
        {
            return name;
        }

        name = null;
        if (MediaBytes(href) is { } bytes && Sniff(bytes) is { } kind)
        {
            name = PartName("/ppt/media/image", nextMedia++, "." + kind.Extension);
            Package.AddPart(name, kind.ContentType, bytes);
        }

        media[href] = name;
        return name;
    }

    /// <summary>The bytes of a picture by its href in the ODF package (or a picture held in the flat file), or null.</summary>
    public byte[]? MediaBytes(string href)
    {
        if (inline.TryGetValue(href, out byte[]? bytes))
        {
            return bytes;
        }

        if (href.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("https:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return odf.GetFile(Uri.UnescapeDataString(href));
    }

    /// <summary>A picture's own size in points, at the resolution it states, or null when there is no picture.</summary>
    public (double Width, double Height)? NaturalSize(string href)
    {
        if (!pictures.TryGetValue(href, out ImageData? image))
        {
            image = MediaBytes(href) is { } bytes && Sniff(bytes) is { } kind ? new ImageData(bytes, kind.ContentType) : null;
            pictures[href] = image;
        }

        return image is null ? null : OdfUnits.NaturalSize(image, naturalSizes);
    }

    /// <summary>
    /// Whether an element may hold its picture as <c>office:binary-data</c> instead of a link (ODF 1.3 Part 3, 19.4.3): pictures,
    /// picture fills, picture bullets and background pictures.
    /// </summary>
    internal static bool Embeds(XName name) =>
        name == DrawNs + "image" || name == DrawNs + "fill-image" || name == TextNs + "list-level-style-image" || name == StyleNs + "background-image";

    /// <summary>A name for a picture a flat file holds in office:binary-data, under which <see cref="Media"/> finds it; null when there is none.</summary>
    private string? Inline(XElement image)
    {
        if (image.Element(OfficeNs + "binary-data") is not { } data)
        {
            return null;
        }

        string key = "#inline" + inline.Count.ToString(CultureInfo.InvariantCulture);
        try
        {
            inline[key] = Convert.FromBase64String(data.Value);
        }
        catch (FormatException)
        {
            Context.Warn("A picture's office:binary-data is not base64; it is left out.");
            return null;
        }

        return key;
    }

    /// <summary>The equation of an embedded formula object (MathML inline, or in the object's content.xml), or null.</summary>
    public Egap.Documents.OfficeMath.MathNode? Formula(XElement embedded)
    {
        XElement? math = embedded.Element(MathMLNs + "math");
        if (math is null && embedded.Attr(XLinkNs, "href") is { Length: > 0 } href && !href.Contains(':', StringComparison.Ordinal))
        {
            math = odf.GetXml(OdfPackage.NormalizePath(href) + "/content.xml", limits) is { } root ? Egap.Documents.OfficeMath.MathMLReader.Find(root) : null;
        }

        return math is null ? null : Egap.Documents.OfficeMath.MathMLReader.Read(PlainItalics(math));
    }

    /// <summary>
    /// The MathML with each mi that holds one mathematical italic letter (as PowerPoint writes them, such as U+1D70B for pi) given
    /// the plain letter instead: a one-letter mi is italic already, and an equation keeps plain letters, as PowerPoint's own do.
    /// </summary>
    private static XElement PlainItalics(XElement math)
    {
        // In place: the file's XML is the reader's own, and copying a deeply nested tree would recurse.
        foreach (XElement mi in math.Descendants(MathMLNs + "mi"))
        {
            string text = mi.Value;
            if (!mi.HasElements && text.Length == 2 && char.IsSurrogatePair(text, 0) && mi.Attribute("mathvariant") is null
                && PlainOfItalic(char.ConvertToUtf32(text, 0)) is { } plain)
            {
                mi.Value = char.ConvertFromUtf32(plain);
            }
        }

        return math;
    }

    /// <summary>The plain letter of a mathematical italic one (Unicode's Mathematical Alphanumeric Symbols), or null.</summary>
    internal static int? PlainOfItalic(int code) => code switch
    {
        0x1D455 => null,                                   // reserved: italic h is U+210E
        >= 0x1D434 and <= 0x1D44D => 'A' + (code - 0x1D434),
        >= 0x1D44E and <= 0x1D467 => 'a' + (code - 0x1D44E),
        >= 0x1D6E2 and <= 0x1D6F2 => 0x391 + (code - 0x1D6E2), // Alpha to Rho
        0x1D6F3 => 0x3F4,                                  // capital theta symbol
        >= 0x1D6F4 and <= 0x1D6FA => 0x3A3 + (code - 0x1D6F4), // Sigma to Omega
        0x1D6FB => 0x2207,                                 // nabla
        >= 0x1D6FC and <= 0x1D714 => 0x3B1 + (code - 0x1D6FC), // alpha to omega
        0x1D715 => 0x2202,                                 // partial differential
        0x1D716 => 0x3F5,
        0x1D717 => 0x3D1,
        0x1D718 => 0x3F0,
        0x1D719 => 0x3D5,
        0x1D71A => 0x3F1,
        0x1D71B => 0x3D6,
        _ => null,
    };

    /// <summary>The relationship id, from <paramref name="part"/>, of a chart part made from the chart object at <paramref name="href"/>; null when the object is not a chart.</summary>
    public string? ChartPart(string href, OdpPart part)
    {
        string folder = OdfPackage.NormalizePath(href);
        if (!charts.TryGetValue(folder, out string? name))
        {
            name = null;
            XElement? content = folder.Length == 0 ? null : odf.GetXml(folder + "/content.xml", limits);
            if (content?.Descendants(OdpCharts.ChartNs + "chart").FirstOrDefault() is { } chart)
            {
                XElement? styles = odf.GetXml(folder + "/styles.xml", limits);
                if (OdpCharts.Convert(chart, content, styles, Context) is { } chartSpace)
                {
                    name = PartName("/ppt/charts/chart", nextChart++);
                    Package.AddXmlPart(name, "application/vnd.openxmlformats-officedocument.drawingml.chart+xml", chartSpace);
                }
            }

            charts[folder] = name;
        }

        return name is null ? null : part.Relate(PptxNames.Office + "chart", name);
    }

    /// <summary>The relationship id, from <paramref name="part"/>, of a chart part made from a chart object a flat file holds inline; null when it is not a chart.</summary>
    public string? ChartPart(XElement document, OdpPart part)
    {
        if (!inlineCharts.TryGetValue(document, out string? name))
        {
            name = null;
            if (document.Descendants(OdpCharts.ChartNs + "chart").FirstOrDefault() is { } chart && OdpCharts.Convert(chart, document, document, Context) is { } chartSpace)
            {
                name = PartName("/ppt/charts/chart", nextChart++);
                Package.AddXmlPart(name, "application/vnd.openxmlformats-officedocument.drawingml.chart+xml", chartSpace);
            }

            inlineCharts[document] = name;
        }

        return name is null ? null : part.Relate(PptxNames.Office + "chart", name);
    }

    private static string PartName(string prefix, int number, string extension = ".xml") => prefix + number.ToString(CultureInfo.InvariantCulture) + extension;

    private XmlPart Build(XElement body)
    {
        ReadDeclarations(body);
        List<XElement> pages = [.. body.Elements(DrawNs + "page")];
        if (pages.Count > limits.MaxEntries)
        {
            throw new DocumentLimitException($"The presentation has more than {limits.MaxEntries} pages.");
        }

        if (Styles.MasterPages.Count > limits.MaxEntries)
        {
            throw new DocumentLimitException($"The presentation has more than {limits.MaxEntries} master pages.");
        }

        foreach (XElement masterPage in Styles.MasterPages)
        {
            if (masterPage.Attr(StyleNs, "name") is { } name)
            {
                masterPages.TryAdd(name, masterPage);
            }
        }

        // The slides' part names, numbered as the pages come, for the links between them.
        for (int i = 0; i < pages.Count; i++)
        {
            if (pages[i].Attr(DrawNs, "name") is { Length: > 0 } pageName)
            {
                slidesByPage.TryAdd(pageName, PartName("/ppt/slides/slide", i + 1));
            }
        }

        (long width, long height) = SlideSize(pages);
        PackagePart main = Package.AddXmlPart("/ppt/presentation.xml", Ct + (IsTemplate ? "template.main+xml" : "presentation.main+xml"), DefaultTemplate.Parse(
            $"<p:presentation {DefaultTemplate.Namespaces} saveSubsetFonts=\"1\"/>"));
        Package.AddRelationship("/", OpcRelationshipTypes.OfficeDocument, main.Name);
        XElement presentation = main.Xml!.Root;
        AddProperties();

        PackagePart theme = Package.AddXmlPart("/ppt/theme/theme1.xml", DefaultTemplate.ThemeContentType, DefaultTemplate.Theme());
        List<MasterInfo> masters = Masters(pages, theme.Name);

        XElement masterIds = new(P + "sldMasterIdLst");
        foreach (MasterInfo master in masters)
        {
            string rid = Package.AddRelationship(main.Name, PptxNames.SlideMasterRelationship, master.PartName);
            masterIds.Add(new XElement(P + "sldMasterId", new XAttribute("id", master.Id), new XAttribute(R + "id", rid)));
        }

        Package.AddRelationship(main.Name, PptxNames.ThemeRelationship, theme.Name);
        PackagePart? notesMaster = null;
        XElement slideIds = new(P + "sldIdLst");
        int number = 0;
        foreach (XElement page in pages)
        {
            Context.Count();
            number++;
            if (page.Element(PresentationNs + "notes") is { } notes && notesMaster is null)
            {
                notesMaster = DefaultTemplate.NotesMaster(Package);
            }

            string slide = Slide(page, number, masters, notesMaster);
            string rid = Package.AddRelationship(main.Name, PptxNames.SlideRelationship, slide);
            slideIds.Add(new XElement(P + "sldId", new XAttribute("id", 255 + number), new XAttribute(R + "id", rid)));
        }

        presentation.Add(masterIds);
        if (notesMaster is not null)
        {
            string rid = Package.AddRelationship(main.Name, PptxNames.NotesMasterRelationship, notesMaster.Name);
            presentation.Add(new XElement(P + "notesMasterIdLst", new XElement(P + "notesMasterId", new XAttribute(R + "id", rid))));
        }

        if (number > 0)
        {
            presentation.Add(slideIds);
        }

        presentation.Add(new XElement(P + "sldSz", new XAttribute("cx", width), new XAttribute("cy", height)));
        presentation.Add(new XElement(P + "notesSz", new XAttribute("cx", 6858000), new XAttribute("cy", 9144000)));
        presentation.Add(DefaultTemplate.Parse($"<p:defaultTextStyle {DefaultTemplate.Namespaces}>{DefaultTemplate.Levels(i => "<a:defRPr sz=\"1800\" kern=\"1200\"><a:solidFill><a:schemeClr val=\"tx1\"/></a:solidFill><a:latin typeface=\"+mn-lt\"/><a:ea typeface=\"+mn-ea\"/><a:cs typeface=\"+mn-cs\"/></a:defRPr>", 457200, 0, withDefault: true)}</p:defaultTextStyle>").Root!);

        Package.AddRelationship(main.Name, PptxNames.Office + "presProps", Package.AddXmlPart("/ppt/presProps.xml", Ct + "presProps+xml", PresentationProperties(body)).Name);
        Package.AddRelationship(main.Name, PptxNames.Office + "viewProps", Package.AddXmlPart("/ppt/viewProps.xml", Ct + "viewProps+xml",
            DefaultTemplate.Parse($"<p:viewPr {DefaultTemplate.Namespaces}><p:normalViewPr><p:restoredLeft sz=\"15620\"/><p:restoredTop sz=\"94660\"/></p:normalViewPr><p:gridSpacing cx=\"76200\" cy=\"76200\"/></p:viewPr>")).Name);
        Package.AddRelationship(main.Name, PptxNames.Office + "tableStyles", Package.AddXmlPart("/ppt/tableStyles.xml", "application/vnd.openxmlformats-officedocument.drawingml.tableStyles+xml",
            DefaultTemplate.Parse("<a:tblStyleLst xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" def=\"{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}\"/>")).Name);
        return main.Xml!;
    }

    /// <summary>The footer, header and date declarations of the body (presentation:footer-decl and the like) by name.</summary>
    private void ReadDeclarations(XElement body)
    {
        foreach (XElement element in body.Elements())
        {
            Context.Count();
            if (element.Attr(PresentationNs, "name") is not { } name)
            {
                continue;
            }

            switch (element.Name.LocalName)
            {
                case "footer-decl" when element.Name.Namespace == PresentationNs:
                    footers[name] = element.Value;
                    break;
                case "header-decl" when element.Name.Namespace == PresentationNs:
                    headers[name] = element.Value;
                    break;
                case "date-time-decl" when element.Name.Namespace == PresentationNs:
                    dates[name] = element.Attr(PresentationNs, "source") == "current"
                        ? DateTime.Now.ToString("d", CultureInfo.CurrentCulture)
                        : element.Value;
                    break;
            }
        }
    }

    /// <summary>The slide size: the page layout of the first page's master, or of the first master; 16:9 when none says.</summary>
    private (long Width, long Height) SlideSize(List<XElement> pages)
    {
        string? masterName = (pages.Count > 0 ? pages[0] : null)?.Attr(DrawNs, "master-page-name");
        XElement? master = (masterName is null ? null : masterPages.GetValueOrDefault(masterName)) ?? (Styles.MasterPages.Count > 0 ? Styles.MasterPages[0] : null);
        XElement? properties = Styles.PageLayout(master?.Attr(StyleNs, "page-layout-name"))?.Element(StyleNs + "page-layout-properties");
        long width = OdpValues.Emus(properties?.Attr(FoNs, "page-width")) ?? DefaultWidth;
        long height = OdpValues.Emus(properties?.Attr(FoNs, "page-height")) ?? DefaultHeight;

        // PowerPoint's slides are 1 to 56 inches a side.
        const long Min = 914400, Max = 51206400;
        return (Math.Clamp(width, Min, Max), Math.Clamp(height, Min, Max));
    }

    /// <summary>
    /// The slide masters and their layouts. A master page named as PowerPoint names a layout it writes ("Master1-Layout2-obj-Title-and-Content")
    /// becomes a layout of the master page of its prefix ("Master1-…"); every other master page becomes a master with a layout of its
    /// own, first, when a page uses it or it has no other.
    /// </summary>
    private List<MasterInfo> Masters(List<XElement> pages, string themeName)
    {
        HashSet<string> used = new(pages.Select(p => p.Attr(DrawNs, "master-page-name") ?? ""), StringComparer.Ordinal);
        Dictionary<string, MasterInfo> byPrefix = new(StringComparer.Ordinal);
        List<MasterInfo> masters = [];
        List<(XElement Page, string Prefix, string Type, string Name)> layoutPages = [];
        foreach (XElement page in Styles.MasterPages)
        {
            Context.Count();
            string name = page.Attr(StyleNs, "name") ?? "";
            if (LayoutName().Match(name) is { Success: true } match)
            {
                layoutPages.Add((page, match.Groups[1].Value, match.Groups[2].Value, name[match.Length..].Replace('-', ' ')));
                continue;
            }

            MasterInfo master = new(page, PartName("/ppt/slideMasters/slideMaster", nextMaster++));
            masters.Add(master);
            byPrefix.TryAdd(name, master);
            int dash = name.IndexOf('-', StringComparison.Ordinal);
            if (dash > 0)
            {
                byPrefix.TryAdd(name[..dash], master);
            }
        }

        foreach ((XElement page, string prefix, string type, string name) in layoutPages)
        {
            if (byPrefix.TryGetValue(prefix, out MasterInfo? master))
            {
                master.Layouts.Add((page, type, name));
            }
            else
            {
                // A layout page whose master is missing stands as a master of its own.
                MasterInfo own = new(page, PartName("/ppt/slideMasters/slideMaster", nextMaster++));
                own.Layouts.Add((page, type, name));
                masters.Add(own);
            }
        }

        if (masters.Count == 0)
        {
            // A deck without master pages: one empty master, as its slides need one.
            masters.Add(new MasterInfo(new XElement(StyleNs + "master-page", new XAttribute(StyleNs + "name", "Default")), PartName("/ppt/slideMasters/slideMaster", nextMaster++)));
        }

        long nextId = 2147483648L;
        foreach (MasterInfo master in masters)
        {
            if (master.Layouts.Count == 0 || (!master.Layouts.Exists(l => ReferenceEquals(l.Page, master.Page)) && used.Contains(master.Page.Attr(StyleNs, "name") ?? "")))
            {
                master.Layouts.Insert(0, (master.Page, "blank", master.Page.Attr(StyleNs, "display-name") ?? master.Page.Attr(StyleNs, "name") ?? "Layout"));
            }

            master.Id = nextId;
            nextId += 1 + master.Layouts.Count;
        }

        foreach (MasterInfo master in masters)
        {
            WriteMaster(master, themeName);
        }

        return masters;
    }

    private void WriteMaster(MasterInfo master, string themeName)
    {
        OdpPart part = new(this, master.PartName, OdpStyles.MasterScope);
        OdpShapes shapes = new(this, part, OdpShapes.PartKind.Master, master.Page.Attr(StyleNs, "name"));
        XElement tree = SpTree(shapes.Shapes(master.Page));
        XElement cSld = new(P + "cSld", new XAttribute("name", master.Page.Attr(StyleNs, "display-name") ?? master.Page.Attr(StyleNs, "name") ?? ""), Background(part, master.Page.Attr(DrawNs, "style-name"), master: true), tree);

        part.Relate(PptxNames.ThemeRelationship, themeName);
        XElement layoutIds = new(P + "sldLayoutIdLst");
        long nextLayoutId = master.Id + 1;
        foreach ((XElement page, string type, string name) in master.Layouts)
        {
            Context.Count();
            string layoutName = PartName("/ppt/slideLayouts/slideLayout", nextLayout++);
            OdpPart layoutPart = new(this, layoutName, OdpStyles.MasterScope);
            OdpShapes layoutShapes = new(this, layoutPart, OdpShapes.PartKind.Layout, page.Attr(StyleNs, "name"));

            // A layout made from a master page of its own draws all of its shapes, the master's shapes among them: it hides the
            // master's, which would draw twice. A master's own layout draws the master's shapes and adds none.
            bool own = ReferenceEquals(page, master.Page);
            XElement layout = new(P + "sldLayout", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
                new XAttribute("type", LayoutType(type)), new XAttribute("preserve", "1"));
            if (!own)
            {
                layout.Add(new XAttribute("showMasterSp", "0"));
            }

            XElement layoutTree = SpTree(own ? [] : layoutShapes.Shapes(page));
            layout.Add(new XElement(P + "cSld", new XAttribute("name", name), own ? null : Background(layoutPart, page.Attr(DrawNs, "style-name"), master: false), layoutTree),
                new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
            Package.AddXmlPart(layoutName, Ct + "slideLayout+xml", new XDocument(layout));
            layoutPart.Relate(PptxNames.SlideMasterRelationship, master.PartName);
            string rid = part.Relate(PptxNames.SlideLayoutRelationship, layoutName);
            layoutIds.Add(new XElement(P + "sldLayoutId", new XAttribute("id", nextLayoutId++), new XAttribute(R + "id", rid)));
            layoutsByPage.TryAdd(page.Attr(StyleNs, "name") ?? "", (master, layoutName));
            master.LayoutNames.Add(layoutName);
        }

        XElement root = DefaultTemplate.Parse(
            $"<p:sldMaster {DefaultTemplate.Namespaces}><p:clrMap {DefaultTemplate.StandardColorMap}/>{DefaultTemplate.TextStyles()}</p:sldMaster>").Root!;
        root.AddFirst(cSld);
        root.Element(P + "clrMap")!.AddAfterSelf(layoutIds);
        Package.AddXmlPart(master.PartName, Ct + "slideMaster+xml", new XDocument(root));
    }

    /// <summary>A slide (and its notes page) from a draw:page; returns the slide's part name.</summary>
    private string Slide(XElement page, int number, List<MasterInfo> masters, PackagePart? notesMaster)
    {
        string masterName = page.Attr(DrawNs, "master-page-name") ?? "";
        (MasterInfo master, string layoutName) = layoutsByPage.TryGetValue(masterName, out var found) ? found : (masters[0], masters[0].LayoutNames[0]);
        XElement? masterPage = masterPages.GetValueOrDefault(masterName);
        string? pageStyle = page.Attr(DrawNs, "style-name");
        IReadOnlyDictionary<XName, string> pageProps = Styles.Properties(OdpStyles.ContentScope, "drawing-page", pageStyle, StyleNs + "drawing-page-properties");

        string slideName = PartName("/ppt/slides/slide", nextSlide++);
        OdpPart part = new(this, slideName, OdpStyles.ContentScope)
        {
            SlideNumber = number,
            FooterText = Declared(footers, page.Attr(PresentationNs, "use-footer-name")),
            HeaderText = Declared(headers, page.Attr(PresentationNs, "use-header-name")),
            DateTimeText = Declared(dates, page.Attr(PresentationNs, "use-date-time-name")),
        };

        OdpShapes shapes = new(this, part, OdpShapes.PartKind.Slide, masterName);
        List<XElement> tree = shapes.Shapes(page);

        // The footer, date and page number of the master page, which a page shows when its style says so.
        if (masterPage is not null)
        {
            HashSet<string> present = [.. page.Elements(DrawNs + "frame").Select(f => f.Attr(PresentationNs, "class")).OfType<string>()];
            OdpPart masterPart = new(this, slideName, OdpStyles.MasterScope)
            {
                SlideNumber = number,
                FooterText = part.FooterText,
                HeaderText = part.HeaderText,
                DateTimeText = part.DateTimeText,
            };
            OdpShapes masterShapes = new(this, masterPart, OdpShapes.PartKind.Slide, masterName);
            foreach ((string attribute, string presentationClass) in new[] { ("display-footer", "footer"), ("display-date-time", "date-time"), ("display-page-number", "page-number"), ("display-header", "header") })
            {
                if (pageProps.Get(PresentationNs, attribute) == "true" && !present.Contains(presentationClass)
                    && masterPage.Elements(DrawNs + "frame").FirstOrDefault(f => f.Attr(PresentationNs, "class") == presentationClass) is { } frame
                    && (presentationClass != "footer" || part.FooterText is { Length: > 0 }))
                {
                    if (masterShapes.Shape(frame) is { } shape)
                    {
                        // Ids from the slide's own counter, so that they stay unique on the slide.
                        foreach (XElement cNvPr in shape.Descendants(P + "cNvPr"))
                        {
                            cNvPr.SetAttributeValue("id", part.NextId());
                        }

                        tree.Add(shape);
                    }
                }
            }
        }

        XElement slide = new(P + "sld", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName));
        if (pageProps.Get(PresentationNs, "background-objects-visible") == "false")
        {
            slide.Add(new XAttribute("showMasterSp", "0"));
        }

        if (pageProps.Get(PresentationNs, "visibility") == "hidden")
        {
            slide.Add(new XAttribute("show", "0"));
        }

        XElement cSld = new(P + "cSld");
        if (page.Attr(DrawNs, "name") is { } name && !SlideName().IsMatch(name))
        {
            cSld.Add(new XAttribute("name", name));
        }

        cSld.Add(SlideBackground(part, pageStyle, pageProps), SpTree(tree));
        slide.Add(cSld, new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
        if (Transition(pageProps) is { } transition)
        {
            slide.Add(transition);
        }

        Package.AddXmlPart(slideName, Ct + "slide+xml", new XDocument(slide));
        part.Relate(PptxNames.SlideLayoutRelationship, layoutName);

        if (page.Element(PresentationNs + "notes") is { } notes && notesMaster is not null)
        {
            string notesName = PartName("/ppt/notesSlides/notesSlide", nextNotes++);
            OdpPart notesPart = new(this, notesName, OdpStyles.ContentScope) { SlideNumber = number };
            OdpShapes notesShapes = new(this, notesPart, OdpShapes.PartKind.Notes, null);
            notesPart.Relate(PptxNames.NotesMasterRelationship, notesMaster.Name);
            notesPart.Relate(PptxNames.SlideRelationship, slideName);
            XElement notesSlide = new(P + "notes", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
                new XElement(P + "cSld", SpTree(notesShapes.Shapes(notes))), new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
            Package.AddXmlPart(notesName, Ct + "notesSlide+xml", new XDocument(notesSlide));
            part.Relate(PptxNames.NotesSlideRelationship, notesName);
        }

        _ = master;
        return slideName;
    }

    private static string? Declared(Dictionary<string, string> declarations, string? name) => name is not null && declarations.TryGetValue(name, out string? text) ? text : null;

    /// <summary>A slide's background: its drawing page's fill where it sets one, else the master's.</summary>
    private XElement? SlideBackground(OdpPart part, string? pageStyle, IReadOnlyDictionary<XName, string> pageProps)
    {
        IReadOnlyDictionary<XName, string> own = Styles.Own(OdpStyles.ContentScope, "drawing-page", pageStyle, StyleNs + "drawing-page-properties");
        if (own.Get(DrawNs, "fill") is null && own.Get(DrawNs, "fill-color") is null && own.Get(DrawNs, "fill-image-name") is null && own.Get(DrawNs, "fill-gradient-name") is null)
        {
            return null;
        }

        return BackgroundOf(part, pageProps);
    }

    /// <summary>A master's or layout's background (p:bg) from its drawing page style; white on a master when it sets none.</summary>
    private XElement? Background(OdpPart part, string? pageStyle, bool master)
    {
        IReadOnlyDictionary<XName, string> props = Styles.Properties(part.Scope, "drawing-page", pageStyle, StyleNs + "drawing-page-properties");
        if (props.Get(DrawNs, "fill") is null && props.Get(DrawNs, "fill-color") is null)
        {
            return master ? new XElement(P + "bg", new XElement(P + "bgPr", OdpGraphics.Solid("FFFFFF"), new XElement(A + "effectLst"))) : null;
        }

        return BackgroundOf(part, props);
    }

    private XElement BackgroundOf(OdpPart part, IReadOnlyDictionary<XName, string> props)
    {
        // A picture fill names the picture by a relationship of the part whose background it is.
        XElement fill = OdpGraphics.Fill(props, Styles, part.Image, this) ?? new XElement(A + "noFill");
        return new XElement(P + "bg", new XElement(P + "bgPr", fill, new XElement(A + "effectLst")));
    }

    /// <summary>A page's transition (presentation:transition-speed, smil:type and smil:subtype, presentation:duration) as p:transition, or null.</summary>
    private static XElement? Transition(IReadOnlyDictionary<XName, string> props)
    {
        string? type = props.Get(SmilNs, "type");
        string? auto = props.Get(PresentationNs, "transition-type") == "automatic" ? props.Get(PresentationNs, "duration") : null;
        if (type is null && auto is null)
        {
            return null;
        }

        XElement transition = new(P + "transition");
        string? speed = props.Get(PresentationNs, "transition-speed");
        if (speed is "slow" or "fast")
        {
            transition.Add(new XAttribute("spd", speed == "slow" ? "slow" : "fast"));
        }

        if (auto is not null && Duration(auto) is { } seconds)
        {
            transition.Add(new XAttribute("advTm", (long)Math.Round(seconds * 1000)));
        }

        string? subtype = props.Get(SmilNs, "subtype");
        bool reverse = props.Get(SmilNs, "direction") == "reverse";
        XElement? effect = type switch
        {
            null => null,
            "fade" => subtype == "fadeOverColor" ? new XElement(P + "fade", new XAttribute("thruBlk", "1")) : new XElement(P + "fade"),
            "barWipe" => new XElement(P + "wipe", new XAttribute("dir", subtype == "topToBottom" ? (reverse ? "u" : "d") : (reverse ? "l" : "r"))),
            "pushWipe" => new XElement(P + "push", new XAttribute("dir", subtype switch { "fromTop" => "d", "fromBottom" => "u", "fromRight" => "l", _ => "r" })),
            "slideWipe" => new XElement(P + (reverse ? "pull" : "cover"), new XAttribute("dir", subtype switch { "fromTop" => "d", "fromBottom" => "u", "fromRight" => "l", _ => "r" })),
            "ellipseWipe" => new XElement(P + "circle"),
            "irisWipe" => new XElement(P + "zoom"),
            "barnDoorWipe" => new XElement(P + "split", new XAttribute("orient", subtype == "horizontal" ? "horz" : "vert"), new XAttribute("dir", reverse ? "in" : "out")),
            "blindsWipe" => new XElement(P + "blinds", new XAttribute("dir", subtype == "horizontal" ? "horz" : "vert")),
            "checkerBoardWipe" => new XElement(P + "checker"),
            "randomBarWipe" => new XElement(P + "randomBar", new XAttribute("dir", subtype == "horizontal" ? "horz" : "vert")),
            "dissolve" => new XElement(P + "dissolve"),
            "clockWipe" => new XElement(P + "wheel", new XAttribute("spokes", 1)),
            "fanWipe" => new XElement(P + "wedge"),
            "waterfallWipe" or "snakeWipe" or "spiralWipe" => new XElement(P + "strips"),
            "random" => new XElement(P + "random"),
            _ => new XElement(P + "fade"),
        };
        transition.Add(effect);
        return transition;
    }

    /// <summary>Seconds of an ISO 8601 duration (PT5S, PT1M2.5S) or a plain number of seconds, or null.</summary>
    public static double? Duration(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double plain))
        {
            return plain;
        }

        if (DurationPattern().Match(value) is not { Success: true } match)
        {
            return null;
        }

        double Group(int i) => match.Groups[i].Success ? double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        return (Group(1) * 3600) + (Group(2) * 60) + Group(3);
    }

    /// <summary>The presentation properties of the body: a show that loops, ends without a pause and the like (p:presentationPr).</summary>
    private static XDocument PresentationProperties(XElement body)
    {
        XElement pr = DefaultTemplate.Parse($"<p:presentationPr {DefaultTemplate.Namespaces}/>").Root!;
        if (body.Element(PresentationNs + "settings") is { } settings)
        {
            XElement show = new(P + "showPr");
            if (settings.Attr(PresentationNs, "endless") == "true")
            {
                show.Add(new XAttribute("loop", "1"));
            }

            if (settings.Attr(PresentationNs, "show-end-of-presentation-slide") == "false")
            {
                show.Add(new XAttribute("showNarration", "1"));
            }

            if (show.HasAttributes)
            {
                pr.Add(show);
            }
        }

        return new XDocument(pr);
    }

    /// <summary>The document's title, author, subject, keywords and dates (meta.xml) as the package's core properties.</summary>
    private void AddProperties()
    {
        XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace dcterms = "http://purl.org/dc/terms/";
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        XElement core = new(cp + "coreProperties", new XAttribute(XNamespace.Xmlns + "cp", cp.NamespaceName), new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dcterms", dcterms.NamespaceName), new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName));
        XElement? meta = odf.Meta?.Element(OfficeNs + "meta") ?? odf.Meta;
        void Text(XName name, string? value)
        {
            if (value is { Length: > 0 })
            {
                core.Add(new XElement(name, value));
            }
        }

        void Date(string name, string? value)
        {
            if (value is { Length: > 0 } && DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime date))
            {
                core.Add(new XElement(dcterms + name, new XAttribute(xsi + "type", "dcterms:W3CDTF"), date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
            }
        }

        if (meta is not null)
        {
            Text(dc + "title", meta.Element(DcNs + "title")?.Value);
            Text(dc + "subject", meta.Element(DcNs + "subject")?.Value);
            Text(dc + "creator", meta.Element(MetaNs + "initial-creator")?.Value ?? meta.Element(DcNs + "creator")?.Value);
            string keywords = string.Join(", ", meta.Elements(MetaNs + "keyword").Select(k => k.Value));
            Text(cp + "keywords", keywords);
            Text(dc + "description", meta.Element(DcNs + "description")?.Value);
            Text(cp + "lastModifiedBy", meta.Element(DcNs + "creator")?.Value);
            Date("created", meta.Element(MetaNs + "creation-date")?.Value);
            Date("modified", meta.Element(DcNs + "date")?.Value);
        }

        List<XElement> custom = CustomProperties(meta, core, cp + "category");
        Package.AddXmlPart("/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml", new XDocument(core));
        Package.AddRelationship("/", OpcRelationshipTypes.CoreProperties, "/docProps/core.xml");
        Package.AddXmlPart("/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml", DefaultTemplate.Parse(
            "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Egap.Presentations</Application></Properties>"));
        Package.AddRelationship("/", OpcRelationshipTypes.ExtendedProperties, "/docProps/app.xml");
        if (custom.Count > 0)
        {
            XNamespace properties = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
            Package.AddXmlPart("/docProps/custom.xml", "application/vnd.openxmlformats-officedocument.custom-properties+xml", new XDocument(
                new XElement(properties + "Properties", new XAttribute(XNamespace.Xmlns + "vt", VariantNs.NamespaceName), custom)));
            Package.AddRelationship("/", OpcRelationshipTypes.CustomProperties, "/docProps/custom.xml");
        }
    }

    private static readonly XNamespace VariantNs = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";

    /// <summary>
    /// The custom properties (meta:user-defined, ODF 1.3 Part 3, 4.3.3) as those of a presentation, of their types; the one
    /// named "Category", as PowerPoint writes the category, goes into <paramref name="core"/>. The first of a name counts.
    /// </summary>
    private List<XElement> CustomProperties(XElement? meta, XElement core, XName category)
    {
        XNamespace properties = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
        List<XElement> custom = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (XElement property in meta?.Elements(MetaNs + "user-defined") ?? [])
        {
            Context.Count();
            if (property.Attr(MetaNs, "name") is not { Length: > 0 } name || !names.Add(name))
            {
                continue;
            }

            string value = property.Value;
            if (name.Equals("Category", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length > 0)
                {
                    core.Add(new XElement(category, value));
                }

                continue;
            }

            XElement typed = property.Attr(MetaNs, "value-type") switch
            {
                "float" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) => new XElement(VariantNs + "r8", value),
                "boolean" when value is "true" or "false" => new XElement(VariantNs + "bool", value),
                "date" when DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime date) =>
                    new XElement(VariantNs + "filetime", date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
                _ => new XElement(VariantNs + "lpwstr", value),
            };
            custom.Add(new XElement(properties + "property", new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"),
                new XAttribute("pid", (custom.Count + 2).ToString(CultureInfo.InvariantCulture)), new XAttribute("name", name), typed));
        }

        return custom;
    }

    private static XElement SpTree(IEnumerable<XElement> shapes)
    {
        XElement tree = DefaultTemplate.Parse($"<p:root {DefaultTemplate.Namespaces}>{DefaultTemplate.Tree("")}</p:root>").Root!.Element(P + "spTree")!;
        tree.Remove();
        tree.Add(shapes);
        return tree;
    }

    /// <summary>A layout type PowerPoint knows (ST_SlideLayoutType), from the one a layout page's name gives; "cust" otherwise.</summary>
    private static string LayoutType(string type) => type switch
    {
        "title" or "tx" or "twoColTx" or "tbl" or "txAndChart" or "chartAndTx" or "dgm" or "chart" or "txAndClipArt" or "clipArtAndTx" or "titleOnly"
            or "blank" or "txAndObj" or "objAndTx" or "objOnly" or "obj" or "txAndMedia" or "mediaAndTx" or "objOverTx" or "txOverObj" or "txAndTwoObj"
            or "twoObjAndTx" or "twoObjOverTx" or "fourObj" or "vertTx" or "clipArtAndVertTx" or "vertTitleAndTx" or "vertTitleAndTxOverChart" or "twoObj"
            or "objAndTwoObj" or "twoObjAndObj" or "secHead" or "twoTxTwoObj" or "objTx" or "picTx" => type,
        _ => "cust",
    };

    /// <summary>The kind of a picture's bytes, by their signature, or null when Egap draws no such picture.</summary>
    internal static (string Extension, string ContentType)? Sniff(byte[] bytes)
    {
        ReadOnlySpan<byte> head = bytes;
        if (Signature(head, 0x89, 0x50, 0x4E, 0x47))
        {
            return ("png", "image/png");
        }

        if (Signature(head, 0xFF, 0xD8, 0xFF))
        {
            return ("jpeg", "image/jpeg");
        }

        if (head.StartsWith("GIF8"u8))
        {
            return ("gif", "image/gif");
        }

        if (head.StartsWith("BM"u8))
        {
            return ("bmp", "image/bmp");
        }

        if (Signature(head, 0x49, 0x49, 0x2A, 0x00) || Signature(head, 0x4D, 0x4D, 0x00, 0x2A))
        {
            return ("tiff", "image/tiff");
        }

        if (head.StartsWith("RIFF"u8) && head.Length >= 12 && head[8..12].SequenceEqual("WEBP"u8))
        {
            return ("webp", "image/webp");
        }

        if (Signature(head, 0x01, 0x00, 0x00, 0x00) && head.Length >= 44 && head[40..44].SequenceEqual(" EMF"u8))
        {
            return ("emf", "image/x-emf");
        }

        if (Signature(head, 0xD7, 0xCD, 0xC6, 0x9A) || Signature(head, 0x01, 0x00, 0x09, 0x00) || Signature(head, 0x02, 0x00, 0x09, 0x00))
        {
            return ("wmf", "image/x-wmf");
        }

        if (ImageData.GuessContentType(head) == "application/postscript")
        {
            return ("eps", "image/x-eps");
        }

        ReadOnlySpan<byte> text = head[..Math.Min(head.Length, 512)];
        if (text.IndexOf("<svg"u8) >= 0)
        {
            return ("svg", "image/svg+xml");
        }

        return null;
    }

    private static bool Signature(ReadOnlySpan<byte> head, params ReadOnlySpan<byte> signature) => head.StartsWith(signature);

    [GeneratedRegex(@"^(.+?)-Layout\d+-([A-Za-z]+)-")]
    private static partial Regex LayoutName();

    [GeneratedRegex(@"^(page|Slide)\d+$")]
    private static partial Regex SlideName();

    [GeneratedRegex(@"^P(?:T(?:([0-9]+(?:\.[0-9]+)?)H)?(?:([0-9]+(?:\.[0-9]+)?)M)?(?:([0-9]+(?:\.[0-9]+)?)S)?)$")]
    private static partial Regex DurationPattern();

    /// <summary>A slide master being made: its master page, part, id, and the layout pages under it.</summary>
    private sealed class MasterInfo(XElement page, string partName)
    {
        public XElement Page { get; } = page;

        public string PartName { get; } = partName;

        public long Id { get; set; }

        public List<(XElement Page, string Type, string Name)> Layouts { get; } = [];

        public List<string> LayoutNames { get; } = [];
    }
}
