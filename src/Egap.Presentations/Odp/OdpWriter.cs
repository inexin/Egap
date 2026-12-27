using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Docx;
using Egap.Documents.Odf;
using Egap.Presentations.Drawing;
using Egap.Presentations.Pptx;

using static Egap.Documents.Odf.OdfNames;

using Theme = Egap.Documents.Theme;

namespace Egap.Presentations.Odp;

/// <summary>
/// Writes a presentation as an OpenDocument presentation (ODF 1.3 Part 3, 10 and 16): ODP, its template OTP, or the flat
/// FODP, encrypted with a password when one is given. It writes what PowerPoint writes when it saves as ODP: each slide a
/// draw:page whose shapes, text and tables carry their formatting resolved, each slide master a master page and each of its
/// layouts a master page of its own (named "Master1-Layout2-obj-Title-and-Content", as PowerPoint names them, so that a reader
/// finds the layouts again), the notes pages as presentation:notes, and charts as chart objects.
/// </summary>
internal sealed partial class OdpWriter
{
    internal static readonly XNamespace PresentationNs = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    internal static readonly XNamespace SmilNs = "urn:oasis:names:tc:opendocument:xmlns:smil-compatible:1.0";
    internal static readonly XNamespace ChartNs = "urn:oasis:names:tc:opendocument:xmlns:chart:1.0";
    internal static readonly XNamespace Dr3dNs = "urn:oasis:names:tc:opendocument:xmlns:dr3d:1.0";
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace R = PptxNames.R;

    private readonly Presentation deck;
    private readonly OdpStyleSet contentStyles = new("a");
    private readonly OdpStyleSet masterStyles = new("m");
    private readonly OdpNamedStyles named = new();
    private readonly Dictionary<string, string> media = new(StringComparer.Ordinal);
    private readonly List<(string Path, byte[] Data, string MediaType)> files = [];
    private readonly List<(string Folder, XElement Content, XElement Styles)> objects = [];
    private readonly Dictionary<SlideLayout, string> layoutPages = [];
    private readonly SortedSet<string> fonts = new(StringComparer.Ordinal);
    private readonly SlideFonts slideFonts;
    private readonly Dictionary<string, string> pageNames = new(StringComparer.Ordinal);
    private readonly Dictionary<ImageData, (double Width, double Height)> naturalSizes = [];
    private bool hidesShapes;
    private int nextId = 1;

    private OdpWriter(Presentation deck)
    {
        this.deck = deck;
        slideFonts = deck.RenderCache.Fonts(null);
    }

    /// <summary>The media types of the three kinds.</summary>
    private static string MediaTypeOf(PresentationFormat format) =>
        format == PresentationFormat.Otp ? PresentationTemplateMediaType : PresentationMediaType;

    /// <summary>Writes <paramref name="deck"/> to <paramref name="stream"/> as <paramref name="format"/> (ODP, OTP or FODP), encrypted when a password is given.</summary>
    /// <exception cref="ArgumentException">A password is given for a flat file, which cannot be encrypted.</exception>
    public static void Write(Presentation deck, Stream stream, PresentationFormat format, string? password)
    {
        OdpWriter writer = new(deck);
        (XElement content, XElement styles, XElement meta, XElement settings) = writer.Build();
        string mediaType = MediaTypeOf(format);
        if (format == PresentationFormat.Fodp)
        {
            if (!string.IsNullOrEmpty(password))
            {
                throw new ArgumentException("A flat OpenDocument file (FODP) cannot be encrypted: save as ODP to set a password.", nameof(password));
            }

            writer.Flat(stream, mediaType, content, styles, meta, settings);
            return;
        }

        if (string.IsNullOrEmpty(password))
        {
            writer.Package(stream, mediaType, content, styles, meta, settings);
            return;
        }

        using MemoryStream plain = new();
        writer.Package(plain, mediaType, content, styles, meta, settings);
        OdfEncryption.Encrypt(plain.ToArray(), password, OdfEncryptionMethod.AesCbc, stream);
    }

    /// <summary>A new draw:id, unique in the file.</summary>
    private string NewId() => "id" + (nextId++).ToString(CultureInfo.InvariantCulture);

    private (XElement Content, XElement Styles, XElement Meta, XElement Settings) Build()
    {
        SlideSize size = deck.SlideSize;
        XElement pageLayout = new(StyleNs + "page-layout", new XAttribute(StyleNs + "name", "PM1"),
            new XElement(StyleNs + "page-layout-properties",
                new XAttribute(FoNs + "margin-top", "0in"), new XAttribute(FoNs + "margin-bottom", "0in"),
                new XAttribute(FoNs + "margin-left", "0in"), new XAttribute(FoNs + "margin-right", "0in"),
                new XAttribute(FoNs + "page-width", In(size.Width)), new XAttribute(FoNs + "page-height", In(size.Height)),
                new XAttribute(StyleNs + "print-orientation", size.Width >= size.Height ? "landscape" : "portrait")));
        SlideSize notesSize = deck.NotesSize;
        XElement notesLayout = new(StyleNs + "page-layout", new XAttribute(StyleNs + "name", "PM2"),
            new XElement(StyleNs + "page-layout-properties",
                new XAttribute(FoNs + "margin-top", "0in"), new XAttribute(FoNs + "margin-bottom", "0in"),
                new XAttribute(FoNs + "margin-left", "0in"), new XAttribute(FoNs + "margin-right", "0in"),
                new XAttribute(FoNs + "page-width", In(notesSize.Width)), new XAttribute(FoNs + "page-height", In(notesSize.Height)),
                new XAttribute(StyleNs + "print-orientation", notesSize.Width >= notesSize.Height ? "landscape" : "portrait")));

        // The slides' page names before any page, for the links to them; then the masters and layouts, so that the slides find
        // their master pages.
        NamePages();
        XElement masterPages = new(OfficeNs + "master-styles");
        XElement pageLayouts = new(OfficeNs + "styles");
        XElement? notes = NotesMasterPage();
        int masterNumber = 0;
        foreach (SlideMaster master in deck.SlideMasters)
        {
            masterNumber++;
            string prefix = "Master" + masterNumber.ToString(CultureInfo.InvariantCulture);
            string masterName = prefix + "-" + PageName(master.Name.Length > 0 ? master.Name : master.Theme?.Name ?? "Master");
            masterPages.Add(MasterPage(master, null, masterName, master.Name.Length > 0 ? master.Name : masterName, notes));
            int layoutNumber = 0;
            foreach (SlideLayout layout in master.Layouts)
            {
                layoutNumber++;
                string name = $"{prefix}-Layout{layoutNumber.ToString(CultureInfo.InvariantCulture)}-{LayoutToken(layout)}-{PageName(layout.Name.Length > 0 ? layout.Name : "Layout")}";
                layoutPages[layout] = name;
                masterPages.Add(MasterPage(master, layout, name, layout.Name.Length > 0 ? layout.Name : name, notes));
            }
        }

        if (!masterPages.HasElements)
        {
            // A deck without masters still needs one master page for its slides.
            masterPages.Add(new XElement(StyleNs + "master-page", new XAttribute(StyleNs + "name", "Default"), new XAttribute(StyleNs + "page-layout-name", "PM1")));
        }

        XElement presentation = new(OfficeNs + "presentation");
        presentation.Add(Declarations());
        int number = 0;
        foreach (Slide slide in deck.Slides)
        {
            number++;
            presentation.Add(Page(slide, number, masterPages));
        }

        presentation.Add(Settings());
        if (hidesShapes)
        {
            // Hidden shapes are on a layer that is not shown, declared before the master pages, as PowerPoint writes them.
            masterPages.AddFirst(new XElement(DrawNs + "layer-set",
                new XElement(DrawNs + "layer", new XAttribute(DrawNs + "name", HiddenLayer), new XAttribute(DrawNs + "display", "none"))));
        }

        XElement content = new(OfficeNs + "document-content", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"),
            FontFaces(),
            new XElement(OfficeNs + "automatic-styles", contentStyles.Styles),
            new XElement(OfficeNs + "body", presentation));

        pageLayouts.Add(DefaultGraphicStyle());
        pageLayouts.Add(named.Styles);
        XElement styles = new(OfficeNs + "document-styles", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"),
            FontFaces(),
            pageLayouts,
            new XElement(OfficeNs + "automatic-styles", pageLayout, notesLayout, masterStyles.Styles),
            masterPages);
        return (content, styles, Meta(), SettingsPart());
    }

    private const string HiddenLayer = "Invisible";

    /// <summary>The draw:name of each slide's page: the slide's name, made unique, which links to the slide name.</summary>
    private void NamePages()
    {
        HashSet<string> used = new(StringComparer.Ordinal);
        int number = 0;
        foreach (Slide slide in deck.Slides)
        {
            number++;
            string name = slide.Name.Length > 0 ? slide.Name : "Slide" + number.ToString(CultureInfo.InvariantCulture);
            string unique = name;
            for (int again = 2; !used.Add(unique); again++)
            {
                unique = name + " " + again.ToString(CultureInfo.InvariantCulture);
            }

            pageNames[slide.PartName] = unique;
        }
    }

    /// <summary>The namespace declarations every part of the file carries.</summary>
    private static IEnumerable<XAttribute> Namespaces() =>
    [
        new(XNamespace.Xmlns + "office", OfficeNs.NamespaceName),
        new(XNamespace.Xmlns + "style", StyleNs.NamespaceName),
        new(XNamespace.Xmlns + "text", TextNs.NamespaceName),
        new(XNamespace.Xmlns + "table", TableNs.NamespaceName),
        new(XNamespace.Xmlns + "draw", DrawNs.NamespaceName),
        new(XNamespace.Xmlns + "fo", FoNs.NamespaceName),
        new(XNamespace.Xmlns + "xlink", XLinkNs.NamespaceName),
        new(XNamespace.Xmlns + "dc", DcNs.NamespaceName),
        new(XNamespace.Xmlns + "meta", MetaNs.NamespaceName),
        new(XNamespace.Xmlns + "number", NumberNs.NamespaceName),
        new(XNamespace.Xmlns + "presentation", PresentationNs.NamespaceName),
        new(XNamespace.Xmlns + "svg", SvgNs.NamespaceName),
        new(XNamespace.Xmlns + "chart", ChartNs.NamespaceName),
        new(XNamespace.Xmlns + "dr3d", Dr3dNs.NamespaceName),
        new(XNamespace.Xmlns + "smil", SmilNs.NamespaceName),
        new(XNamespace.Xmlns + "config", ConfigNs.NamespaceName),
        new(XNamespace.Xmlns + "loext", LoExtNs.NamespaceName),
        new(XNamespace.Xmlns + "script", ScriptNs.NamespaceName),
        new(XNamespace.Xmlns + "dom", "http://www.w3.org/2001/xml-events"),
    ];

    private static readonly XNamespace ScriptNs = "urn:oasis:names:tc:opendocument:xmlns:script:1.0";

    private XElement FontFaces() => new(OfficeNs + "font-face-decls", fonts.Select(f => new XElement(StyleNs + "font-face",
        new XAttribute(StyleNs + "name", f), new XAttribute(SvgNs + "font-family", Quote(f)))));

    /// <summary>A font family name as svg:font-family and fo:font-family want it: quoted when it holds a space.</summary>
    internal static string Quote(string family) => family.Contains(' ', StringComparison.Ordinal) ? "'" + family.Replace("'", "", StringComparison.Ordinal) + "'" : family;

    /// <summary>The default graphic style: no shadow, text that does not grow the shape, as PowerPoint's shapes behave.</summary>
    private static XElement DefaultGraphicStyle() => new(StyleNs + "default-style", new XAttribute(StyleNs + "family", "graphic"),
        new XElement(StyleNs + "graphic-properties", new XAttribute(DrawNs + "shadow", "hidden"), new XAttribute(DrawNs + "auto-grow-height", "false"),
            new XAttribute(DrawNs + "auto-grow-width", "false"), new XAttribute(StyleNs + "font-independent-line-spacing", "true")),
        new XElement(StyleNs + "paragraph-properties", new XAttribute(StyleNs + "writing-mode", "lr-tb")),
        new XElement(StyleNs + "text-properties", new XAttribute(FoNs + "font-size", "18pt")));

    /// <summary>A name for a master page: its letters and digits, the rest dashes, as PowerPoint names them.</summary>
    private static string PageName(string name)
    {
        StringBuilder text = new();
        foreach (char c in name)
        {
            text.Append(char.IsLetterOrDigit(c) ? c : '-');
        }

        string result = text.ToString().Trim('-');
        return result.Length == 0 ? "Page" : result;
    }

    /// <summary>The layout's type as PowerPoint names it in a layout's master page ("obj", "title", "blank" and the rest).</summary>
    private static string LayoutToken(SlideLayout layout)
    {
        string token = (string?)layout.Xml.Root.Attribute("type") ?? "cust";
        return token.All(char.IsAsciiLetterOrDigit) && token.Length > 0 ? token : "cust";
    }

    // ----- Packaging -----

    private void Package(Stream stream, string mediaType, XElement content, XElement styles, XElement meta, XElement settings)
    {
        using ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true);
        Entry(zip, "mimetype", Encoding.ASCII.GetBytes(mediaType), CompressionLevel.NoCompression);
        Entry(zip, "content.xml", Xml(content), CompressionLevel.Optimal);
        Entry(zip, "styles.xml", Xml(styles), CompressionLevel.Optimal);
        Entry(zip, "meta.xml", Xml(meta), CompressionLevel.Optimal);
        Entry(zip, "settings.xml", Xml(settings), CompressionLevel.Optimal);
        XElement manifest = new(ManifestNs + "manifest", new XAttribute(XNamespace.Xmlns + "manifest", ManifestNs.NamespaceName), new XAttribute(ManifestNs + "version", "1.3"),
            ManifestEntry("/", mediaType, "1.3"),
            ManifestEntry("content.xml", "text/xml"),
            ManifestEntry("styles.xml", "text/xml"),
            ManifestEntry("meta.xml", "text/xml"),
            ManifestEntry("settings.xml", "text/xml"));
        foreach ((string path, byte[] data, string type) in files)
        {
            // Pictures are compressed already.
            Entry(zip, path, data, type.StartsWith("image/", StringComparison.Ordinal) && type != "image/svg+xml" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            manifest.Add(ManifestEntry(path, type));
        }

        foreach ((string folder, XElement objectContent, XElement objectStyles) in objects)
        {
            manifest.Add(ManifestEntry(folder + "/", "application/vnd.oasis.opendocument.chart", "1.3"));
            Entry(zip, folder + "/content.xml", Xml(objectContent), CompressionLevel.Optimal);
            manifest.Add(ManifestEntry(folder + "/content.xml", "text/xml"));
            Entry(zip, folder + "/styles.xml", Xml(objectStyles), CompressionLevel.Optimal);
            manifest.Add(ManifestEntry(folder + "/styles.xml", "text/xml"));
        }

        Entry(zip, "META-INF/manifest.xml", Xml(manifest), CompressionLevel.Optimal);
    }

    private static XElement ManifestEntry(string path, string mediaType, string? version = null) => new(ManifestNs + "file-entry",
        new XAttribute(ManifestNs + "full-path", path), new XAttribute(ManifestNs + "media-type", mediaType),
        version is null ? null : new XAttribute(ManifestNs + "version", version));

    private static void Entry(ZipArchive zip, string name, byte[] data, CompressionLevel level)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using Stream output = entry.Open();
        output.Write(data);
    }

    private static readonly XmlWriterSettings XmlSettings = new() { Encoding = new UTF8Encoding(false), Indent = false };

    private static byte[] Xml(XElement root)
    {
        using MemoryStream stream = new();
        Clean(root);
        using (XmlWriter writer = XmlWriter.Create(stream, XmlSettings))
        {
            new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// The flat file: office:document with the meta, settings, styles and content in one XML, pictures as office:binary-data
    /// in their draw:image and draw:fill-image elements, and charts as office:document of their own inside their draw:object.
    /// </summary>
    private void Flat(Stream stream, string mediaType, XElement content, XElement styles, XElement meta, XElement settings)
    {
        Dictionary<string, byte[]> byPath = files.ToDictionary(f => f.Path, f => f.Data, StringComparer.Ordinal);
        XElement document = new(OfficeNs + "document", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"), new XAttribute(OfficeNs + "mimetype", mediaType),
            meta.Elements(),
            settings.Elements(),
            content.Element(OfficeNs + "font-face-decls"),
            styles.Element(OfficeNs + "styles"),
            new XElement(OfficeNs + "automatic-styles", styles.Element(OfficeNs + "automatic-styles")!.Elements(), content.Element(OfficeNs + "automatic-styles")!.Elements()),
            styles.Element(OfficeNs + "master-styles"),
            content.Element(OfficeNs + "body"));

        // The two sets of automatic styles share one element in a flat file: their prefixes keep their names apart.
        foreach (XElement holder in document.Descendants().Where(e => OdpReader.Embeds(e.Name)).ToList())
        {
            if (holder.Attr(XLinkNs, "href") is { } href && byPath.TryGetValue(href, out byte[]? data))
            {
                holder.Attribute(XLinkNs + "href")!.Remove();
                holder.Attribute(XLinkNs + "type")?.Remove();
                holder.Attribute(XLinkNs + "show")?.Remove();
                holder.Attribute(XLinkNs + "actuate")?.Remove();
                holder.Add(new XElement(OfficeNs + "binary-data", Convert.ToBase64String(data)));
            }
        }

        Dictionary<string, (XElement Content, XElement Styles)> charts = objects.ToDictionary(o => o.Folder, o => (o.Content, o.Styles), StringComparer.Ordinal);
        foreach (XElement holder in document.Descendants(DrawNs + "object").ToList())
        {
            string? href = holder.Attr(XLinkNs, "href");
            if (href is not null && charts.TryGetValue(href.StartsWith("./", StringComparison.Ordinal) ? href[2..] : href, out var chart))
            {
                foreach (string name in new[] { "href", "type", "show", "actuate" })
                {
                    holder.Attribute(XLinkNs + name)?.Remove();
                }

                holder.Add(new XElement(OfficeNs + "document", new XAttribute(OfficeNs + "version", "1.3"), new XAttribute(OfficeNs + "mimetype", "application/vnd.oasis.opendocument.chart"),
                    chart.Styles.Elements(), chart.Content.Elements()));
            }
        }

        Clean(document);
        using XmlWriter writer = XmlWriter.Create(stream, XmlSettings);
        new XDocument(new XDeclaration("1.0", "UTF-8", null), document).Save(writer);
    }

    /// <summary>
    /// Drops the characters XML 1.0 cannot hold (control characters other than tab, line feed and carriage return, lone
    /// surrogates, U+FFFE and U+FFFF) from every attribute and text node, so a name, title or note taken from the model as
    /// it is can never make the XML writer throw.
    /// </summary>
    private static void Clean(XElement root)
    {
        foreach (XElement element in root.DescendantsAndSelf())
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (!IsXmlText(attribute.Value))
                {
                    attribute.Value = XmlText(attribute.Value);
                }
            }

            foreach (XText text in element.Nodes().OfType<XText>())
            {
                if (!IsXmlText(text.Value))
                {
                    text.Value = XmlText(text.Value);
                }
            }
        }
    }

    private static bool IsXmlText(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (!XmlConvert.IsXmlChar(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string XmlText(string value)
    {
        StringBuilder kept = new(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                kept.Append(c).Append(value[i + 1]);
                i++;
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                kept.Append(c);
            }
        }

        return kept.ToString();
    }

    // ----- Meta and settings -----

    private XElement Meta()
    {
        PresentationProperties properties = deck.Properties;
        XElement meta = new(OfficeNs + "meta",
            new XElement(MetaNs + "generator", "Egap.Presentations"),
            Text(DcNs + "title", properties.Title),
            Text(DcNs + "subject", properties.Subject),
            Text(DcNs + "description", properties.Comments),
            Text(MetaNs + "initial-creator", properties.Author),
            Text(DcNs + "creator", properties.LastSavedBy ?? properties.Author),
            Date(MetaNs + "creation-date", properties.Created),
            Date(DcNs + "date", properties.Saved),
            Date(MetaNs + "print-date", properties.Printed));
        foreach (string keyword in (properties.Keywords ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            meta.Add(new XElement(MetaNs + "keyword", keyword));
        }

        if (properties.Category is { Length: > 0 } category)
        {
            meta.Add(new XElement(MetaNs + "user-defined", new XAttribute(MetaNs + "name", "Category"), category));
        }

        meta.Add(CustomProperties(hasCategory: properties.Category is { Length: > 0 }));

        return new XElement(OfficeNs + "document-meta", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"), meta);

        static XElement? Text(XName name, string? value) => string.IsNullOrEmpty(value) ? null : new XElement(name, value);

        static XElement? Date(XName name, DateTimeOffset? value) =>
            value is { } date ? new XElement(name, date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)) : null;
    }

    /// <summary>The custom properties as meta:user-defined (ODF 1.3 Part 3, 4.3.3), each with its value type.</summary>
    private IEnumerable<XElement> CustomProperties(bool hasCategory)
    {
        if (deck.Package.Related("/", OpcRelationshipTypes.CustomProperties) is not { } part)
        {
            yield break;
        }

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (XElement property in deck.Package.Xml(part).Root.Elements().Where(e => e.Name.LocalName == "property"))
        {
            if ((string?)property.Attribute("name") is not { Length: > 0 } name || !names.Add(name)
                || (hasCategory && name.Equals("Category", StringComparison.OrdinalIgnoreCase))
                || property.Elements().FirstOrDefault() is not { } value)
            {
                continue;
            }

            string? type = value.Name.LocalName switch
            {
                "r4" or "r8" or "i1" or "i2" or "i4" or "i8" or "int" or "ui1" or "ui2" or "ui4" or "ui8" or "uint" or "decimal" => "float",
                "bool" => "boolean",
                "filetime" or "date" => "date",
                _ => null,
            };
            yield return new XElement(MetaNs + "user-defined", new XAttribute(MetaNs + "name", name),
                type is null ? null : new XAttribute(MetaNs + "value-type", type), value.Value);
        }
    }

    private static XElement SettingsPart() => new(OfficeNs + "document-settings", Namespaces(), new XAttribute(OfficeNs + "version", "1.3"),
        new XElement(OfficeNs + "settings"));

    /// <summary>The show's settings (presentation:settings): looping, the slide it starts at, and pen and pointer use.</summary>
    private XElement Settings()
    {
        SlideShowSettings show = deck.SlideShow;
        XElement settings = new(PresentationNs + "settings");
        if (show.Loop || show.Type == SlideShowType.Kiosk)
        {
            settings.Add(new XAttribute(PresentationNs + "endless", "true"));
        }

        if (!show.UseTimings)
        {
            settings.Add(new XAttribute(PresentationNs + "force-manual", "true"));
        }

        if (show.WithoutAnimations)
        {
            settings.Add(new XAttribute(PresentationNs + "animations", "disabled"));
        }

        return settings;
    }

    // ----- Units -----

    /// <summary>A length in EMUs as inches, to six places, so that a length read back comes to the same EMUs.</summary>
    internal static string In(double emus) => Number(emus / 914400.0, 6) + "in";

    /// <summary>A length in points.</summary>
    internal static string Pt(double points) => Number(points, 3) + "pt";

    /// <summary>A number with up to <paramref name="places"/> decimals, in the invariant culture, without a needless sign on zero.</summary>
    internal static string Number(double value, int places)
    {
        double rounded = Math.Round(value, places);
        if (rounded == 0 || !double.IsFinite(rounded))
        {
            return "0";
        }

        return rounded.ToString("0." + new string('#', places), CultureInfo.InvariantCulture);
    }

    /// <summary>A percentage, as "50%".</summary>
    internal static string Percent(double fraction) => Number(fraction * 100, 2) + "%";

    /// <summary>An RGB colour as #rrggbb.</summary>
    internal static string Hex(Egami.Pixels.Rgba8 color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}");

    /// <summary>Registers a font family for the font-face declarations.</summary>
    private void Font(string family)
    {
        if (family.Length > 0)
        {
            fonts.Add(family);
        }
    }

    /// <summary>The theme of a page with its colour map applied, as the renderer resolves colours.</summary>
    private Theme ThemeOf(SlideBase page)
    {
        SlideBase owner = page switch
        {
            Slide slide => (SlideBase?)slide.Master ?? slide,
            SlideLayout layout => layout.Master,
            NotesSlide notes => (SlideBase?)notes.Master ?? notes,
            _ => page,
        };
        PackagePart? themePart = deck.Package.Related(owner.PartName, PptxNames.ThemeRelationship);
        return deck.RenderCache.Theme(themePart, page.ColorMap);
    }

    /// <summary>The href of a picture part in the ODF package, copying the part once; null when the part is missing.</summary>
    private string? Media(PackagePart? part)
    {
        if (part is null)
        {
            return null;
        }

        if (media.TryGetValue(part.Name, out string? href))
        {
            return href;
        }

        byte[] data = part.CurrentData;
        string extension = Path.GetExtension(part.Name).ToLowerInvariant();
        href = "Pictures/" + (media.Count + 1).ToString(CultureInfo.InvariantCulture) + (extension.Length > 0 ? extension : ".bin");
        media[part.Name] = href;
        files.Add((href, data, part.ContentType));
        return href;
    }

    /// <summary>The href of picture bytes made by the writer (a gradient, pattern or rendered fallback), stored once for alike bytes.</summary>
    private string AddPicture(byte[] data, string extension, string mediaType)
    {
        // Pictures the writer makes (gradients, shapes drawn alone) are often alike: each is stored once.
        string key = "egap:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        if (media.TryGetValue(key, out string? known))
        {
            return known;
        }

        string href = "Pictures/" + (media.Count + 1).ToString(CultureInfo.InvariantCulture) + "-egap" + extension;
        media[key] = href;
        files.Add((href, data, mediaType));
        return href;
    }
}
