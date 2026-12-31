using System.Globalization;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Doc;
using Egap.Documents.Docx;
using Egap.Documents.Office;
using Egap.Presentations.Odp;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Ppt;

/// <summary>
/// Reads a PowerPoint 97-2003 presentation ([MS-PPT]: .ppt, .pps and .pot) into a package of PresentationML parts, as
/// PowerPoint 2007 and later open one: the main masters become slide masters, their text styles and colour schemes the
/// masters' text styles and themes, the slides and notes slides and notes, their Office Art drawings shapes, pictures and
/// groups. A file a newer PowerPoint saved keeps the parts it saved beside the binary records (theme, layouts, text styles
/// and the DrawingML of shapes), which the reader takes where they agree with the binary.
/// </summary>
internal sealed class PptReader
{
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace R = PptxNames.R;

    private const string Ct = DefaultTemplate.Ct;
    private const double EmuPerMaster = 914400.0 / 576;

    /// <summary>The slots of a colour map, and the colours of a scheme they can name.</summary>
    private static readonly string[] ColorSlots = ["bg1", "tx1", "bg2", "tx2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];
    private static readonly string[] SchemeColors = ["dk1", "lt1", "dk2", "lt2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink"];

    private readonly PptFile file;
    private readonly List<string> fonts = [];
    private readonly Dictionary<object, string?> media = [];
    private readonly Dictionary<int, (string Target, string Location)> hyperlinks = [];
    private readonly Dictionary<int, PptRecord> mediaObjects = [];
    private readonly Dictionary<string, (byte[] Data, string Extension)> sounds = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> soundParts = [];
    private readonly Dictionary<int, string> slidePartsById = [];
    private readonly List<string> slidePartsByNumber = [];
    private readonly List<MasterInfo> masters = [];
    // Where the drawing group's pictures lie: each is read when a shape uses it.
    private List<(byte[] Data, int Start, int End)?> blips = [];
    private readonly OfficeArtPictures pictures;

    // The title masters' layouts by the ids slides name them by, and the containers of those with a background of their own.
    private readonly Dictionary<int, (MasterInfo Master, string Layout, List<uint> Scheme)> titleMasters = [];
    private readonly Dictionary<string, PptRecord> titleBackgrounds = [];
    private PptMasterStyle?[] documentStyles = new PptMasterStyle?[9];

    // The document's header and footer settings for slides, and the slides to give the placeholders of their settings.
    private PptRecord documentHeaders;
    private readonly List<(XElement Tree, PptPart Part, MasterInfo Master, PptRecord Settings, List<uint> Scheme)> footers = [];
    private readonly Dictionary<ImageData, Egami.Pixels.Rgba8[]?> patterns = new(ReferenceEqualityComparer.Instance);

    // The offsets of the persist objects read as a slide, master or notes slide: each is read for one only.
    private readonly HashSet<int> sheets = [];
    private long elements;

    // What is left of DocumentLimits.MaxTotalSize for the round-trip parts.
    private long roundTripBytes;
    private long nextLayoutId = 2147483648L;

    private PptReader(PptFile file, DocumentLimits limits)
    {
        this.file = file;
        Limits = limits;
        roundTripBytes = limits.MaxTotalSize;

        // As for a Word document's pictures, a part's ratio limit holds for them against the whole file.
        long fileLength = (long)file.Stream.Length + file.Pictures.Length;
        pictures = new OfficeArtPictures(Math.Min(limits.MaxPartSize, 1L << 28),
            (long)Math.Min(limits.MaxTotalSize, Math.Max(1 << 20, fileLength * limits.MaxCompressionRatio)));
        Package = PptxPackage.Create();
        Defaults = new OfficeArtShape();
    }

    public PptxPackage Package { get; }

    public DocumentLimits Limits { get; }

    /// <summary>The drawing group's default shape properties.</summary>
    public OfficeArtShape Defaults { get; private set; }

    /// <summary>Whether a compound file is a PowerPoint 97-2003 presentation.</summary>
    public static bool IsPpt(CompoundFile compound) => PptFile.IsPpt(compound);

    /// <summary>Reads a PowerPoint 97-2003 presentation into a PresentationML package; returns the package and its presentation part.</summary>
    /// <exception cref="DocumentException">The file is not a PowerPoint 97-2003 presentation or is damaged.</exception>
    /// <exception cref="DocumentPasswordException">The file is encrypted and <paramref name="password"/> is missing or wrong.</exception>
    /// <exception cref="DocumentLimitException">The file goes past one of the limits.</exception>
    public static (PptReader Reader, XmlPart Main) Read(CompoundFile compound, DocumentLimits limits, string? password = null)
    {
        PptFile file = PptFile.Read(compound, limits, password);
        PptReader reader = new(file, limits);
        return (reader, reader.Build());
    }

    /// <summary>Counts <paramref name="count"/> elements read or made, against the limit on entries.</summary>
    /// <exception cref="DocumentLimitException">Past the limit.</exception>
    public void Count(int count = 1)
    {
        elements += count;
        if (elements > Limits.MaxEntries * 64L)
        {
            throw new DocumentLimitException($"The presentation has more than {Limits.MaxEntries * 64L} elements.");
        }
    }

    /// <summary>
    /// Opens a round-trip part; null when the bytes are not one or go past the limits, among them what is left of
    /// <see cref="DocumentLimits.MaxTotalSize"/> for all of them together.
    /// </summary>
    /// <summary>
    /// The footer's text of the document's settings for slides, or an empty string; at most the 255 characters PowerPoint
    /// takes.
    /// </summary>
    public string FooterText
    {
        get
        {
            const int Most = 255;
            string text = documentHeaders.IsEmpty ? "" : documentHeaders.Child(PptTypes.CString, 2) is { IsEmpty: false } footer ? footer.Utf16() : "";
            return text.Length <= Most ? text : text[..(char.IsHighSurrogate(text[Most - 1]) ? Most - 1 : Most)];
        }
    }

    public PptRoundTrip? RoundTrip(ReadOnlySpan<byte> bytes) => PptRoundTrip.Open(bytes, Limits, ref roundTripBytes);

    /// <summary>The pixels of a picture that is 8 by 8, as a pattern fill's is, read once; else null.</summary>
    public Egami.Pixels.Rgba8[]? PatternPixels(ImageData picture)
    {
        if (!patterns.TryGetValue(picture, out Egami.Pixels.Rgba8[]? pixels))
        {
            patterns[picture] = pixels = PptShapes.PatternPixels(picture.Bytes);
        }

        return pixels;
    }

    /// <summary>A picture of the blip store by its 1-based index (a pib), or null.</summary>
    public ImageData? Blip(int pib) =>
        pib >= 1 && pib <= blips.Count && blips[pib - 1] is { } place ? pictures.Blip(place.Data, place.Start, place.End) : null;

    /// <summary>The part name of a picture in the package (adding it once by <paramref name="key"/>), or null when Egap draws no such picture.</summary>
    public string? Media(byte[] bytes, object key)
    {
        if (media.TryGetValue(key, out string? name))
        {
            return name;
        }

        name = null;
        if (OdpReader.Sniff(bytes) is { } kind)
        {
            name = Package.UniqueName("/ppt/media/image", "." + kind.Extension);
            Package.AddPart(name, kind.ContentType, bytes);
        }

        media[key] = name;
        return name;
    }

    /// <summary>
    /// An action of an InteractiveInfo ([MS-PPT] 2.6.4 InteractiveInfoAtom) as a DrawingML link (<paramref name="name"/>: a
    /// click or a hover): a hyperlink to an address or to a slide of the deck, or a jump (next, previous, first, last slide,
    /// end of show); null for other actions.
    /// </summary>
    public XElement? Click(PptRecord info, PptPart part, XName name)
    {
        PptRecord atom = info.Child(PptTypes.InteractiveInfoAtom);
        if (atom.IsEmpty)
        {
            return null;
        }

        int action = atom.U8(8);
        int jump = atom.U8(10);
        if (action == 3)
        {
            string? target = jump switch
            {
                1 => "nextslide",
                2 => "previousslide",
                3 => "firstslide",
                4 => "lastslide",
                5 => "lastslideviewed",
                6 => "endshow",
                _ => null,
            };
            return target is null ? null : new XElement(name, new XAttribute(R + "id", ""), new XAttribute("action", "ppaction://hlinkshowjump?jump=" + target));
        }

        if (action != 4 || !hyperlinks.TryGetValue((int)atom.U32(4), out var link))
        {
            return null;
        }

        if (link.Target.Length > 0)
        {
            return new XElement(name, new XAttribute(R + "id", part.Hyperlink(link.Target + (link.Location.Length > 0 ? "#" + link.Location : ""))));
        }

        // A slide of the deck: "slide id,slide number,title".
        string[] fields = link.Location.Split(',');
        if (fields.Length > 0 && int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int slideId) && slidePartsById.TryGetValue(slideId, out string? slidePart))
        {
            return new XElement(name, new XAttribute(R + "id", part.SlideLink(slidePart)), new XAttribute("action", "ppaction://hlinksldjump"));
        }

        if (fields.Length > 1 && int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number >= 1 && number <= slidePartsByNumber.Count)
        {
            return new XElement(name, new XAttribute(R + "id", part.SlideLink(slidePartsByNumber[number - 1])), new XAttribute("action", "ppaction://hlinksldjump"));
        }

        return null;
    }

    /// <summary>
    /// Brings the relationships of DrawingML from a round-trip package into <paramref name="part"/>: pictures added to the
    /// package once, links kept, and the parts a frame relates to (a diagram's data, layout, styles and drawing; a chart and
    /// its workbook) copied with theirs; false when the XML needs what the package does not hold, so the binary records
    /// stand in.
    /// </summary>
    public static bool Adopt(XElement xml, PptRoundTrip trip, PptPart part)
    {
        Dictionary<string, (string Type, string Target, bool External)> relationships = [];
        foreach ((string id, string type, string target, bool external) in trip.Relationships())
        {
            relationships.TryAdd(id, (type, target, external));
        }

        Dictionary<string, string> ids = new(StringComparer.Ordinal);
        Dictionary<string, PackagePart> copied = new(StringComparer.OrdinalIgnoreCase);
        string? Bring(string id)
        {
            if (ids.TryGetValue(id, out string? known))
            {
                return known;
            }

            if (!relationships.TryGetValue(id, out var relationship))
            {
                return null;
            }

            string? made = null;
            if (relationship.Type.EndsWith("/image", StringComparison.Ordinal) && !relationship.External)
            {
                made = trip.Part(relationship.Target) is { } bytes ? part.Image(bytes) : null;
            }
            else if (relationship.Type.EndsWith("/hyperlink", StringComparison.Ordinal) && relationship.External)
            {
                made = part.Hyperlink(relationship.Target);
            }
            else if (!relationship.External && Copy(trip, relationship.Target, part.Reader.Package, copied, ids) is { } target)
            {
                made = part.Relate(relationship.Type, target.Name);
            }

            if (made is not null)
            {
                ids[id] = made;
            }

            return made;
        }

        // A diagram's drawing first: its data names it by the relationship id of the part that shows the diagram.
        foreach ((string id, string type, _, _) in trip.Relationships())
        {
            if (type.EndsWith("/diagramDrawing", StringComparison.Ordinal))
            {
                Bring(id);
            }
        }

        foreach (XAttribute attribute in xml.DescendantsAndSelf().Attributes().Where(a => a.Name.Namespace == R).ToList())
        {
            if (attribute.Value.Length == 0)
            {
                continue;
            }

            if (Bring(attribute.Value) is not { } id)
            {
                return false;
            }

            attribute.Value = id;
        }

        return true;
    }

    /// <summary>
    /// Copies a part of a round-trip package into the package (once), with the parts it relates to, in a folder of /ppt/
    /// named as its folder in the round-trip package. A diagram data part's drawing reference takes the relationship id
    /// the drawing has now. Null when the part is missing or has no content type.
    /// </summary>
    private static PackagePart? Copy(PptRoundTrip trip, string name, PptxPackage package, Dictionary<string, PackagePart> copied, Dictionary<string, string> ids)
    {
        if (copied.TryGetValue(name, out PackagePart? done))
        {
            return done;
        }

        if (copied.Count > 64 || trip.Part(name) is not { } bytes || trip.ContentType(name) is not { } contentType)
        {
            return null;
        }

        string file = name[(name.LastIndexOf('/') + 1)..];
        string folder = name[..Math.Max(0, name.LastIndexOf('/'))];
        folder = folder[(folder.LastIndexOf('/') + 1)..];
        if (folder is "drs" or "" or "_rels")
        {
            folder = "objects";
        }

        int dot = file.LastIndexOf('.');
        string stem = (dot > 0 ? file[..dot] : file).TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        string extension = dot > 0 ? file[dot..] : "";
        if (contentType.EndsWith("diagramData+xml", StringComparison.Ordinal))
        {
            bytes = Renamed(bytes, ids);
        }

        PackagePart made = package.AddPart(package.UniqueName("/ppt/" + folder + "/" + (stem.Length > 0 ? stem : "part"), extension), contentType, bytes);
        copied[name] = made;
        foreach ((string id, string type, string to, bool external) in trip.RelationshipsOf(name))
        {
            if (external)
            {
                package.AddRelationship(made.Name, type, to, id, external: true);
            }
            else if (Copy(trip, to, package, copied, ids) is { } related)
            {
                package.AddRelationship(made.Name, type, related.Name, id, external: false);
            }
        }

        return made;
    }

    /// <summary>A diagram data part with its drawing's relationship id (dsp:dataModelExt relId) renamed; as it was when there is none.</summary>
    private static byte[] Renamed(byte[] bytes, Dictionary<string, string> ids)
    {
        XNamespace dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
        try
        {
            using System.Xml.XmlReader reader = System.Xml.XmlReader.Create(new MemoryStream(bytes), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
            XDocument document = XDocument.Load(reader);
            bool changed = false;
            foreach (XElement extension in document.Descendants(dsp + "dataModelExt"))
            {
                if ((string?)extension.Attribute("relId") is { } old && ids.TryGetValue(old, out string? renamed))
                {
                    extension.SetAttributeValue("relId", renamed);
                    changed = true;
                }
            }

            if (!changed)
            {
                return bytes;
            }

            using MemoryStream stream = new();
            document.Save(stream, SaveOptions.DisableFormatting);
            return stream.ToArray();
        }
        catch (System.Xml.XmlException)
        {
            return bytes;
        }
    }

    private XmlPart Build()
    {
        PptRecord document = file.Document;
        PptRecord documentAtom = document.Child(PptTypes.DocumentAtom);
        long width = Math.Clamp((long)Math.Round(documentAtom.S32(0) * EmuPerMaster), 914400, 51206400);
        long height = Math.Clamp((long)Math.Round(documentAtom.S32(4) * EmuPerMaster), 914400, 51206400);
        if (documentAtom.IsEmpty)
        {
            (width, height) = (9144000, 6858000);
        }

        ReadEnvironment(document.Child(PptTypes.Environment));
        ReadDrawingGroup(document.Child(PptTypes.DrawingGroup));
        ReadHyperlinks(document.Child(PptTypes.ExObjList));
        ReadMedia(document);

        PackagePart main = Package.AddXmlPart("/ppt/presentation.xml", Ct + "presentation.main+xml", DefaultTemplate.Parse($"<p:presentation {DefaultTemplate.Namespaces} saveSubsetFonts=\"1\"/>"));
        Package.AddRelationship("/", OpcRelationshipTypes.OfficeDocument, main.Name);
        XElement presentation = main.Xml!.Root;
        AddProperties();

        List<(PptRecord Persist, List<PptTextBlock> Texts)> slides = SlideList(document, 0);
        List<(PptRecord Persist, List<PptTextBlock> Texts)> masterList = SlideList(document, 1);
        List<(PptRecord Persist, List<PptTextBlock> Texts)> notesList = SlideList(document, 2);
        if (slides.Count + masterList.Count + notesList.Count > Limits.MaxEntries)
        {
            throw new DocumentLimitException($"The presentation has more than {Limits.MaxEntries} slides.");
        }

        // Part names of the slides first: links between slides need them.
        List<(PptRecord Container, int SlideId, List<PptTextBlock> Texts, string PartName)> slideInfos = [];
        foreach ((PptRecord persist, List<PptTextBlock> texts) in slides)
        {
            PptRecord container = file.Persisted((int)persist.U32(0));
            if (container.Type != PptTypes.Slide || !sheets.Add(container.Start))
            {
                continue;
            }

            string name = "/ppt/slides/slide" + (slideInfos.Count + 1).ToString(CultureInfo.InvariantCulture) + ".xml";
            int slideId = (int)persist.U32(12);
            slideInfos.Add((container, slideId, texts, name));
            slidePartsById.TryAdd(slideId, name);
            slidePartsByNumber.Add(name);
        }

        documentHeaders = document.Child(PptTypes.HeadersFooters, 3);
        OutlineNumbering(document, slideInfos);
        ReadMasters(masterList);
        if (masters.Count == 0)
        {
            masters.Add(NewMaster(default, 0, []));
        }

        Dictionary<int, PptRecord> notesById = [];
        foreach ((PptRecord persist, _) in notesList)
        {
            notesById.TryAdd((int)persist.U32(12), file.Persisted((int)persist.U32(0)));
        }

        PackagePart? notesMaster = null;
        XElement slideIds = new(P + "sldIdLst");
        int number = 0;
        foreach ((PptRecord container, int slideId, List<PptTextBlock> texts, string partName) in slideInfos)
        {
            number++;
            PptRecord slideAtom = container.Child(PptTypes.SlideAtom);
            PptRecord notes = notesById.TryGetValue(slideAtom.S32(16), out PptRecord found) && found.Type == PptTypes.Notes && sheets.Add(found.Start) ? found : default;
            if (!notes.IsEmpty && notesMaster is null)
            {
                notesMaster = DefaultTemplate.NotesMaster(Package);
            }

            Slide(container, texts, partName, number, notes, notesMaster);
            string rid = Package.AddRelationship(main.Name, PptxNames.SlideRelationship, partName);
            slideIds.Add(new XElement(P + "sldId", new XAttribute("id", slideId is >= 256 and < int.MaxValue ? slideId : 255 + number), new XAttribute(R + "id", rid)));
        }

        XElement masterIds = new(P + "sldMasterIdLst");
        foreach (MasterInfo master in masters)
        {
            WriteMaster(master);
            string rid = Package.AddRelationship(main.Name, PptxNames.SlideMasterRelationship, master.PartName);
            masterIds.Add(new XElement(P + "sldMasterId", new XAttribute("id", master.Id), new XAttribute(R + "id", rid)));
        }

        // The masters' placeholders are written now: the slides take their footers, dates and numbers from them.
        foreach ((XElement tree, PptPart part, MasterInfo master, PptRecord settings, List<uint> scheme) in footers)
        {
            AddFooters(tree, part, master, settings, scheme);
        }

        Package.AddRelationship(main.Name, PptxNames.ThemeRelationship, masters[0].ThemeName);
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
        long notesWidth = documentAtom.S32(8) > 0 ? (long)Math.Round(documentAtom.S32(8) * EmuPerMaster) : 6858000;
        long notesHeight = documentAtom.S32(12) > 0 ? (long)Math.Round(documentAtom.S32(12) * EmuPerMaster) : 9144000;
        presentation.Add(new XElement(P + "notesSz", new XAttribute("cx", Math.Clamp(notesWidth, 914400, 51206400)), new XAttribute("cy", Math.Clamp(notesHeight, 914400, 51206400))));
        presentation.Add(DefaultTextStyle());

        Package.AddRelationship(main.Name, PptxNames.Office + "presProps", Package.AddXmlPart("/ppt/presProps.xml", Ct + "presProps+xml", DefaultTemplate.Parse($"<p:presentationPr {DefaultTemplate.Namespaces}/>")).Name);
        Package.AddRelationship(main.Name, PptxNames.Office + "viewProps", Package.AddXmlPart("/ppt/viewProps.xml", Ct + "viewProps+xml",
            DefaultTemplate.Parse($"<p:viewPr {DefaultTemplate.Namespaces}><p:normalViewPr><p:restoredLeft sz=\"15620\"/><p:restoredTop sz=\"94660\"/></p:normalViewPr><p:gridSpacing cx=\"76200\" cy=\"76200\"/></p:viewPr>")).Name);
        XDocument tableStyles = document.Child(PptTypes.RoundTripCustomTableStyles12Atom) is { IsEmpty: false } styles && RoundTrip(styles.Bytes) is { } trip && trip.Root.Name == A + "tblStyleLst"
            ? new XDocument(trip.Root)
            : DefaultTemplate.Parse("<a:tblStyleLst xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" def=\"{5C22544A-7EE6-4342-B048-85BDC9FD1C3A}\"/>");
        Package.AddRelationship(main.Name, PptxNames.Office + "tableStyles", Package.AddXmlPart("/ppt/tableStyles.xml", "application/vnd.openxmlformats-officedocument.drawingml.tableStyles+xml", tableStyles).Name);
        return main.Xml!;
    }

    /// <summary>The fonts (FontCollection) and default text styles (TxMasterStyleAtom) of the document's Environment.</summary>
    private void ReadEnvironment(PptRecord environment)
    {
        PptRecord collection = environment.Child(PptTypes.FontCollection);
        foreach (PptRecord font in collection.All(PptTypes.FontEntityAtom))
        {
            Count();
            string face = font.Length >= 64 ? System.Text.Encoding.Unicode.GetString(font.Data, font.Body, 64) : "";
            int end = face.IndexOf('\0', StringComparison.Ordinal);
            face = end >= 0 ? face[..end] : face;
            while (fonts.Count <= font.Instance && fonts.Count < 4096)
            {
                fonts.Add("");
            }

            if (font.Instance < fonts.Count)
            {
                fonts[font.Instance] = face;
            }
        }

        documentStyles = Styles(environment, new PptMasterStyle?[9]);
    }

    /// <summary>The text styles of a container's TxMasterStyleAtoms over <paramref name="inherited"/>: the center, half and quarter body types take the body's, the center title the title's.</summary>
    private static PptMasterStyle?[] Styles(PptRecord container, PptMasterStyle?[] inherited)
    {
        PptMasterStyle?[] styles = (PptMasterStyle?[])inherited.Clone();
        Dictionary<int, PptRecord> atoms = [];
        foreach (PptRecord atom in container.All(PptTypes.TxMasterStyleAtom))
        {
            if (atom.Instance is >= 0 and <= 8)
            {
                atoms.TryAdd(atom.Instance, atom);
            }
        }

        foreach (int type in new[] { 0, 1, 2, 3, 4, 6, 5, 7, 8 })
        {
            PptMasterStyle? under = type switch
            {
                PptText.CenterTitle => styles[PptText.Title],
                PptText.CenterBody or PptText.HalfBody or PptText.QuarterBody => styles[PptText.Body],
                _ => styles[type],
            };
            if (atoms.TryGetValue(type, out PptRecord atom))
            {
                styles[type] = PptText.ReadMaster(atom, under ?? inherited[type]);
            }
            else
            {
                styles[type] ??= under;
            }
        }

        return styles;
    }

    /// <summary>The drawing group's blip store (pictures in the Pictures stream) and default shape properties.</summary>
    private void ReadDrawingGroup(PptRecord group)
    {
        PptRecord dgg = group.Child(PptTypes.OfficeArtDggContainer);
        if (dgg.IsEmpty)
        {
            return;
        }

        blips = OfficeArt.Store(dgg.Data, dgg.Start, dgg.End, file.Pictures);
        Defaults = OfficeArt.Defaults(dgg.Data, dgg.Start, dgg.End);
    }

    /// <summary>The hyperlinks of the ExObjList (ExHyperlinkContainer: id, then the target and location CStrings) by id.</summary>
    private void ReadHyperlinks(PptRecord list)
    {
        foreach (PptRecord link in list.All(PptTypes.ExHyperlink))
        {
            Count();
            PptRecord atom = link.Child(PptTypes.ExHyperlinkAtom);
            if (atom.IsEmpty)
            {
                continue;
            }

            string target = link.Child(PptTypes.CString, 1) is { IsEmpty: false } t ? t.Utf16() : "";
            string location = link.Child(PptTypes.CString, 3) is { IsEmpty: false } l ? l.Utf16() : "";
            hyperlinks.TryAdd((int)atom.U32(0), (target, location));
        }
    }

    /// <summary>
    /// The movies and sounds of the ExObjList by their ExMediaAtom's id (an ExVideoContainer's in a movie), and the sounds of
    /// the SoundCollectionContainer by their id.
    /// </summary>
    private void ReadMedia(PptRecord document)
    {
        foreach (PptRecord entry in document.Child(PptTypes.ExObjList).Children())
        {
            Count();
            PptRecord atom = entry.Child(PptTypes.ExMediaAtom);
            if (atom.IsEmpty)
            {
                atom = entry.Child(PptTypes.ExVideo).Child(PptTypes.ExMediaAtom);
            }

            if (!atom.IsEmpty)
            {
                mediaObjects.TryAdd((int)atom.U32(0), entry);
            }
        }

        foreach (PptRecord sound in document.Child(PptTypes.SoundCollection).All(PptTypes.Sound))
        {
            Count();
            PptRecord data = sound.Child(PptTypes.SoundData);
            if (sound.Child(PptTypes.CString, 2) is { IsEmpty: false } id && !data.IsEmpty)
            {
                string extension = sound.Child(PptTypes.CString, 1) is { IsEmpty: false } ext ? ext.Utf16().ToLowerInvariant() : ".wav";
                sounds.TryAdd(id.Utf16(), (data.Bytes.ToArray(), extension));
            }
        }
    }

    /// <summary>
    /// The media element (<c>a:videoFile</c> or <c>a:audioFile</c>) a shape's ExObjRefAtom names: a movie's or a linked
    /// sound's file, linked, or an embedded sound, as a part of the package; null for any other object.
    /// </summary>
    public XElement? MediaFile(PptPart part, int id)
    {
        if (!mediaObjects.TryGetValue(id, out PptRecord entry))
        {
            return null;
        }

        XNamespace a = PptxNames.A, r = PptxNames.R;
        if (entry.Type == PptTypes.ExWavAudioEmbedded)
        {
            PptRecord atom = entry.Child(PptTypes.ExWavAudioEmbeddedAtom);
            string soundId = ((int)atom.U32(0)).ToString(CultureInfo.InvariantCulture);
            if (atom.IsEmpty || !sounds.TryGetValue(soundId, out (byte[] Data, string Extension) sound))
            {
                return null;
            }

            if (!soundParts.TryGetValue(atom.S32(0), out string? name))
            {
                string extension = sound.Extension is ".wav" or ".mid" or ".midi" or ".mp3" or ".aif" or ".aiff" ? sound.Extension : ".wav";
                name = Package.UniqueName("/ppt/media/media", extension);
                Package.AddPart(name, extension switch { ".mid" or ".midi" => "audio/midi", ".mp3" => "audio/mpeg", ".aif" or ".aiff" => "audio/x-aiff", _ => "audio/wav" }, sound.Data);
                soundParts[atom.S32(0)] = name;
            }

            return new XElement(a + "audioFile", new XAttribute(r + "link", part.Relate(PptxNames.Office + "audio", name)));
        }

        // A movie (ExAviMovieContainer, ExMCIMovieContainer) or a linked sound: the path its CString holds.
        PptRecord video = entry.Child(PptTypes.ExVideo);
        PptRecord holder = video.IsEmpty ? entry : video;
        if (holder.Child(PptTypes.CString) is not { IsEmpty: false } path || path.Utf16() is not { Length: > 0 } file)
        {
            return null;
        }

        string target = Path.IsPathFullyQualified(file) ? "file:///" + file.Replace('\\', '/') : file.Replace('\\', '/');
        bool isVideo = !video.IsEmpty;
        return new XElement(a + (isVideo ? "videoFile" : "audioFile"), new XAttribute(r + "link", part.Link(PptxNames.Office + (isVideo ? "video" : "audio"), target)));
    }

    /// <summary>A SlideListWithText's SlidePersistAtoms (instance 0 slides, 1 masters, 2 notes), each with the text bodies that follow it.</summary>
    private static List<(PptRecord Persist, List<PptTextBlock> Texts)> SlideList(PptRecord document, int instance)
    {
        List<(PptRecord, List<PptTextBlock>)> list = [];
        PptRecord slideList = document.Child(PptTypes.SlideListWithText, instance);
        if (slideList.IsEmpty)
        {
            return list;
        }

        PptRecord current = default;
        List<PptRecord> records = [];
        foreach (PptRecord record in slideList.Children())
        {
            if (record.Type == PptTypes.SlidePersistAtom)
            {
                if (!current.IsEmpty)
                {
                    list.Add((current, PptTextBlock.Read(records)));
                }

                current = record;
                records = [];
            }
            else
            {
                records.Add(record);
            }
        }

        if (!current.IsEmpty)
        {
            list.Add((current, PptTextBlock.Read(records)));
        }

        return list;
    }

    /// <summary>The main masters of the master list, and the title masters as layouts of theirs.</summary>
    private void ReadMasters(List<(PptRecord Persist, List<PptTextBlock> Texts)> list)
    {
        List<(PptRecord Container, int SlideId, List<PptTextBlock> Texts)> titles = [];
        foreach ((PptRecord persist, List<PptTextBlock> texts) in list)
        {
            Count();
            PptRecord container = file.Persisted((int)persist.U32(0));
            if (!container.IsEmpty && !sheets.Add(container.Start))
            {
                continue;
            }

            if (container.Type == PptTypes.MainMaster)
            {
                masters.Add(NewMaster(container, (int)persist.U32(12), texts));
            }
            else if (container.Type == PptTypes.Slide)
            {
                titles.Add((container, (int)persist.U32(12), texts));
            }
        }

        foreach ((PptRecord container, int slideId, List<PptTextBlock> texts) in titles)
        {
            int masterId = container.Child(PptTypes.SlideAtom).S32(12);
            MasterInfo? master = masters.FirstOrDefault(m => m.SlideId == masterId) ?? masters.FirstOrDefault();
            if (master is null)
            {
                continue;
            }

            string name = LayoutName();
            PptRecord atom = container.Child(PptTypes.SlideAtom);
            List<uint> scheme = (atom.U16(20) & 0x2) == 0 && Scheme(container) is { } own ? own : master.Scheme;
            PptStyleContext style = new(fonts, scheme);
            PptPart part = new(this, name);
            PptShapes shapes = new(part, new PptSheet(PptSheetKind.Layout, style) { Outline = texts });
            List<XElement> tree = shapes.Shapes(container.Child(PptTypes.Drawing));
            OtherText(tree, master, scheme);
            XElement layout = new(P + "sldLayout", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
                new XAttribute("type", "title"), new XAttribute("preserve", "1"));
            if ((atom.U16(20) & 0x1) == 0)
            {
                layout.Add(new XAttribute("showMasterSp", "0"));
            }

            layout.Add(new XElement(P + "cSld", new XAttribute("name", "Title Slide"), (atom.U16(20) & 0x4) == 0 ? shapes.Background : null, SpTree(tree)),
                new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
            Package.AddXmlPart(name, Ct + "slideLayout+xml", new XDocument(layout));
            part.Relate(PptxNames.SlideMasterRelationship, master.PartName);
            master.Layouts.Add(name);
            master.TitleLayout = name;
            titleMasters.TryAdd(slideId, (master, name, scheme));
            if ((atom.U16(20) & 0x4) == 0)
            {
                titleBackgrounds[name] = container;
            }
        }
    }

    /// <summary>
    /// A slide master from a MainMasterContainer: its theme (the round-trip theme, or Egap's with the colour scheme), its
    /// layouts (the round-trip layouts) and text styles.
    /// </summary>
    private MasterInfo NewMaster(PptRecord container, int slideId, List<PptTextBlock> texts)
    {
        int index = masters.Count + 1;
        MasterInfo master = new("/ppt/slideMasters/slideMaster" + index.ToString(CultureInfo.InvariantCulture) + ".xml", container, slideId, texts)
        {
            Scheme = Scheme(container) ?? [0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x993333, 0x009999, 0x99CC00],
        };
        master.Styles = Styles(container, documentStyles);
        master.MainMasterId = container.Child(0x041C) is { IsEmpty: false, Length: >= 4 } id ? (int)id.U32(0) : -1;

        master.ThemeName = Package.UniqueName("/ppt/theme/theme", ".xml");
        XDocument? theme = null;

        XElement? savedMap = null;
        bool damagedMap = false;
        if (container.Child(PptTypes.RoundTripColorMapping12Atom) is { IsEmpty: false } mapAtom)
        {
            XElement? map = SavedColorMap(mapAtom);
            damagedMap = map is null || !ColorSlots.All(s => NamesColor(map, s));

            // A slot that names no scheme colour takes the standard one, and the others are kept.
            savedMap = map is null ? null : new XElement(A + "clrMap", ColorSlots.Select(s => new XAttribute(s, NamesColor(map, s) ? map.Attribute(s)!.Value : StandardColor(s))));
        }

        if (container.Child(PptTypes.RoundTripTheme12Atom) is { IsEmpty: false } themeAtom && RoundTrip(themeAtom.Bytes) is { } trip && trip.Root.Name == A + "theme")
        {
            // Its pictures (of fills) come along; a theme that needs what the atom does not hold gives way to the scheme's.
            XElement copy = new(trip.Root);
            if (Adopt(copy, trip, new PptPart(this, master.ThemeName)))
            {
                theme = new XDocument(copy);
            }
        }

        if (theme is not null)
        {
            master.SlidesMapColors = !damagedMap;
            master.ColorMap = savedMap;
        }

        // The scheme's theme is mapped already, so no saved map goes with it.
        theme ??= SchemeTheme(master.Scheme);
        Package.AddXmlPart(master.ThemeName, DefaultTemplate.ThemeContentType, theme);

        if (container.Child(PptTypes.RoundTripOArtTextStyles12Atom) is { IsEmpty: false } stylesAtom && RoundTrip(stylesAtom.Bytes) is { } styles && styles.Root.Name == P + "txStyles")
        {
            master.TextStyles = styles;
        }

        foreach (PptRecord layoutAtom in container.IsEmpty ? Enumerable.Empty<PptRecord>() : container.All(PptTypes.RoundTripContentMasterInfo12Atom).OrderBy(a => a.Instance))
        {
            Count();
            if (RoundTrip(layoutAtom.Bytes) is not { } layoutTrip || layoutTrip.Root.Name != P + "sldLayout")
            {
                continue;
            }

            string name = LayoutName();
            PptPart part = new(this, name);
            XElement layout = new(layoutTrip.Root);
            if (!Adopt(layout, layoutTrip, part))
            {
                // Pictures are brought in; anything else a layout relates to is left out with its element.
                continue;
            }

            Package.AddXmlPart(name, Ct + "slideLayout+xml", new XDocument(layout));
            part.Relate(PptxNames.SlideMasterRelationship, master.PartName);
            master.Layouts.Add(name);
            master.LayoutsByInstance.TryAdd(layoutAtom.Instance, name);
        }

        return master;
    }

    /// <summary>
    /// A slide's own saved colour map, where it differs from its master's and maps the master's saved theme; else null.
    /// </summary>
    private XElement? OwnColorMap(PptRecord container, MasterInfo master)
    {
        if (!master.SlidesMapColors || !container.Child(PptTypes.RoundTripTheme12Atom).IsEmpty
            || container.Child(PptTypes.RoundTripColorMapping12Atom) is not { IsEmpty: false } atom || SavedColorMap(atom) is not { } map
            || !ColorSlots.All(s => NamesColor(map, s))
            || ColorSlots.All(s => map.Attribute(s)!.Value == (master.ColorMap?.Attribute(s)?.Value ?? StandardColor(s))))
        {
            return null;
        }

        return new XElement(A + "overrideClrMapping", ColorSlots.Select(s => new XAttribute(s, map.Attribute(s)!.Value)));
    }

    /// <summary>A saved colour map, whatever its slots name; else null.</summary>
    private XElement? SavedColorMap(PptRecord atom)
    {
        return RoundTrip(atom.Bytes) is { } map && map.Root.Name == A + "clrMap" ? map.Root : null;
    }

    private static bool NamesColor(XElement map, string slot)
    {
        return map.Attribute(slot) is { } named && SchemeColors.Contains(named.Value);
    }

    /// <summary>Where the standard map, written when a master has no saved one, takes a slot.</summary>
    private static string StandardColor(string slot)
    {
        return slot switch { "bg1" => "lt1", "tx1" => "dk1", "bg2" => "lt2", "tx2" => "dk2", _ => slot };
    }

    private string LayoutName() => Package.UniqueName("/ppt/slideLayouts/slideLayout", ".xml");

    /// <summary>A theme of Egap's with a master's colour scheme ([MS-PPT] 2.4.17: background, text, shadow, title, fill, accent, hyperlink, followed hyperlink).</summary>
    private static XDocument SchemeTheme(List<uint> scheme)
    {
        XDocument theme = DefaultTemplate.Theme();
        XElement? colors = theme.Root?.Element(A + "themeElements")?.Element(A + "clrScheme");
        if (colors is null)
        {
            return theme;
        }

        void Set(string name, int index)
        {
            if (index < scheme.Count && colors.Element(A + name) is { } slot)
            {
                slot.RemoveNodes();
                slot.Add(PptStyleContext.Srgb(scheme[index]));
            }
        }

        Set("lt1", 0);
        Set("dk1", 1);
        Set("lt2", 2);
        Set("dk2", 3);
        Set("accent1", 4);
        Set("accent2", 5);
        Set("hlink", 6);
        Set("folHlink", 7);
        return theme;
    }

    /// <summary>A container's colour scheme: its ColorSchemeAtom of instance 1.</summary>
    private static List<uint>? Scheme(PptRecord container)
    {
        if (container.IsEmpty)
        {
            return null;
        }

        PptRecord atom = container.Child(PptTypes.ColorSchemeAtom, 1);
        if (atom.IsEmpty || atom.Length < 32)
        {
            return null;
        }

        List<uint> colors = [];
        for (int i = 0; i < 8; i++)
        {
            colors.Add(atom.U32(i * 4) & 0xFFFFFF);
        }

        return colors;
    }

    /// <summary>Writes a master's part: its shapes, background, layouts, colour map and text styles.</summary>
    private void WriteMaster(MasterInfo master)
    {
        master.Id = nextLayoutId;
        PptPart part = new(this, master.PartName);
        PptStyleContext style = new(fonts, master.Scheme);
        PptShapes shapes = new(part, new PptSheet(PptSheetKind.Master, style) { Outline = master.Texts });
        List<XElement> tree = master.Container.IsEmpty ? [] : shapes.Shapes(master.Container.Child(PptTypes.Drawing));
        OtherText(tree, master, master.Scheme);
        string? name = master.Container.IsEmpty ? null : master.Container.Child(PptTypes.CString, 2) is { IsEmpty: false } cstring ? cstring.Utf16() : null;
        XElement cSld = new(P + "cSld", name is { Length: > 0 } ? new XAttribute("name", name) : null,
            shapes.Background ?? new XElement(P + "bg", new XElement(P + "bgPr", new XElement(A + "solidFill", PptStyleContext.Srgb(master.Scheme[0])), new XElement(A + "effectLst"))),
            SpTree(tree));
        part.Relate(PptxNames.ThemeRelationship, master.ThemeName);
        master.Footers.AddRange(tree.Where(e => e.Name == P + "sp" && PlaceholderType(e) is "dt" or "ftr" or "sldNum"));

        if (master.Layouts.Count == 0)
        {
            LegacyLayout(master, 16);
        }

        XElement layoutIds = new(P + "sldLayoutIdLst");
        long id = master.Id + 1;
        foreach (string layout in master.Layouts)
        {
            string rid = part.Relate(PptxNames.SlideLayoutRelationship, layout);
            layoutIds.Add(new XElement(P + "sldLayoutId", new XAttribute("id", id++), new XAttribute(R + "id", rid)));
        }

        nextLayoutId = id + 1;

        // The text styles a newer PowerPoint saved, with their picture bullets, else the binary ones.
        XElement? textStyles = null;
        if (master.TextStyles is { } trip)
        {
            XElement copy = new(trip.Root);
            if (Adopt(copy, trip, part))
            {
                textStyles = copy;
            }
        }

        XElement colorMap = master.ColorMap is { } map ? new XElement(P + "clrMap", map.Attributes()) : DefaultTemplate.Parse($"<p:clrMap {DefaultTemplate.Namespaces} {DefaultTemplate.StandardColorMap}/>").Root!;
        colorMap.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
        XElement root = new(P + "sldMaster", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
            cSld, colorMap, layoutIds, textStyles ?? TextStyles(master.Styles, master.Scheme));
        Package.AddXmlPart(master.PartName, Ct + "slideMaster+xml", new XDocument(root));
    }

    /// <summary>A layout for slides whose file has none ([MS-PPT] 2.13.27 SlideLayoutType): empty, so its slides' placeholders take the master's look.</summary>
    private string LegacyLayout(MasterInfo master, int geometry)
    {
        if (master.LegacyLayouts.TryGetValue(geometry, out string? existing))
        {
            return existing;
        }

        (string type, string name) = geometry switch
        {
            0 => ("title", "Title Slide"),
            1 => ("obj", "Title and Content"),
            7 => ("titleOnly", "Title Only"),
            8 => ("twoObj", "Two Content"),
            14 => ("fourObj", "Four Content"),
            15 => ("objOnly", "Content"),
            16 => ("blank", "Blank"),
            17 => ("vertTitleAndTx", "Vertical Title and Text"),
            _ => ("cust", "Custom Layout"),
        };
        string partName = LayoutName();
        XElement layout = new(P + "sldLayout", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
            new XAttribute("type", type), new XAttribute("preserve", "1"),
            new XElement(P + "cSld", new XAttribute("name", name), SpTree([])), new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
        Package.AddXmlPart(partName, Ct + "slideLayout+xml", new XDocument(layout));
        Package.AddRelationship(partName, PptxNames.SlideMasterRelationship, master.PartName);
        master.LegacyLayouts[geometry] = partName;
        if (!master.Layouts.Contains(partName))
        {
            master.Layouts.Add(partName);
        }

        return partName;
    }

    /// <summary>A slide (and its notes) from a SlideContainer.</summary>
    private void Slide(PptRecord container, List<PptTextBlock> texts, string partName, int number, PptRecord notes, PackagePart? notesMaster)
    {
        Count();
        PptRecord atom = container.Child(PptTypes.SlideAtom);
        int flags = atom.U16(20);
        int masterRef = atom.S32(12);
        MasterInfo? named = masters.FirstOrDefault(m => m.SlideId == masterRef);
        string? titled = null;
        List<uint>? titledScheme = null;
        if (named is null && titleMasters.TryGetValue(masterRef, out (MasterInfo Master, string Layout, List<uint> Scheme) follows))
        {
            (named, titled, titledScheme) = follows;
        }

        MasterInfo master = named ?? masters[0];
        string layout;
        if (container.Child(PptTypes.RoundTripContentMasterId12Atom) is { IsEmpty: false } layoutAtom)
        {
            int mainMaster = (int)layoutAtom.U32(0);
            int instance = (int)(layoutAtom.U32(4) & 0xFFFF);
            MasterInfo owner = masters.FirstOrDefault(m => m.MainMasterId == mainMaster && m.LayoutsByInstance.ContainsKey(instance)) ?? master;
            master = owner;
            layout = owner.LayoutsByInstance.TryGetValue(instance, out string? found) ? found : owner.Layouts.FirstOrDefault() ?? LegacyLayout(owner, (int)atom.U32(0));
        }
        else if ((titled ?? (atom.U32(0) == 0 ? master.TitleLayout : null)) is { } title)
        {
            layout = title;
        }
        else
        {
            layout = LegacyLayout(master, (int)atom.U32(0));
        }

        List<uint> scheme = (flags & 0x2) == 0 && Scheme(container) is { } own ? own : titledScheme ?? master.Scheme;
        PptPart part = new(this, partName);
        PptShapes shapes = new(part, new PptSheet(PptSheetKind.Slide, new PptStyleContext(fonts, scheme)) { Outline = texts });
        List<XElement> tree = shapes.Shapes(container.Child(PptTypes.Drawing));

        XElement slide = new(P + "sld", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName));
        if ((flags & 0x1) == 0)
        {
            slide.Add(new XAttribute("showMasterSp", "0"));
        }

        PptRecord show = container.Child(PptTypes.SlideShowSlideInfoAtom);
        if (!show.IsEmpty && (show.U16(10) & 0x4) != 0)
        {
            slide.Add(new XAttribute("show", "0"));
        }

        XElement? background = (flags & 0x4) == 0 ? shapes.Background : null;
        if (!scheme.SequenceEqual(master.Scheme))
        {
            // The master's colours are written as they are, so what a slide with its own scheme takes from it is written here.
            // A slide on a title master with a background takes that one, and one on a saved layout with a background that.
            bool fromTitle = titleBackgrounds.TryGetValue(layout, out PptRecord source);
            if ((flags & 0x4) != 0 && (fromTitle || Package.Xml(Package.GetPart(layout)!).Root.Element(P + "cSld")?.Element(P + "bg") is null))
            {
                source = fromTitle ? source : master.Container;
                PptShapes behind = new(part, new PptSheet(PptSheetKind.Slide, new PptStyleContext(fonts, scheme)));
                if (!source.IsEmpty)
                {
                    behind.ReadBackground(source.Child(PptTypes.Drawing));
                }

                background = behind.Background
                    ?? new XElement(P + "bg", new XElement(P + "bgPr", new XElement(A + "solidFill", PptStyleContext.Srgb(scheme[0])), new XElement(A + "effectLst")));
            }

            if (master.TextStyles is null)
            {
                ColorText(tree, master, scheme);
            }
        }

        OtherText(tree, master, scheme);
        XElement spTree = SpTree(tree);
        slide.Add(new XElement(P + "cSld", background, spTree), new XElement(P + "clrMapOvr", OwnColorMap(container, master) ?? new XElement(A + "masterClrMapping")));
        PptRecord settings = container.Child(PptTypes.HeadersFooters) is { IsEmpty: false } mine ? mine : documentHeaders;
        if (!settings.IsEmpty)
        {
            footers.Add((spTree, part, master, settings, scheme));
        }
        if (Transition(show) is { } transition)
        {
            slide.Add(transition);
        }

        if (new PptTiming(part).Timing(container) is { } timing)
        {
            slide.Add(timing);
        }

        Package.AddXmlPart(partName, Ct + "slide+xml", new XDocument(slide));
        part.Relate(PptxNames.SlideLayoutRelationship, layout);

        if (!notes.IsEmpty && notesMaster is not null)
        {
            string notesName = "/ppt/notesSlides/notesSlide" + number.ToString(CultureInfo.InvariantCulture) + ".xml";
            PptPart notesPart = new(this, notesName);
            PptRecord notesAtom = notes.Child(PptTypes.NotesAtom);
            IReadOnlyList<uint> notesScheme = (notesAtom.U16(4) & 0x2) == 0 && Scheme(notes) is { } ownNotes ? ownNotes : master.Scheme;
            PptShapes notesShapes = new(notesPart, new PptSheet(PptSheetKind.Notes, new PptStyleContext(fonts, notesScheme)));
            XElement notesSlide = new(P + "notes", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName), new XAttribute(XNamespace.Xmlns + "p", P.NamespaceName),
                new XElement(P + "cSld", SpTree(notesShapes.Shapes(notes.Child(PptTypes.Drawing)))), new XElement(P + "clrMapOvr", new XElement(A + "masterClrMapping")));
            Package.AddXmlPart(notesName, Ct + "notesSlide+xml", new XDocument(notesSlide));
            notesPart.Relate(PptxNames.NotesMasterRelationship, notesMaster.Name);
            notesPart.Relate(PptxNames.SlideRelationship, partName);
            part.Relate(PptxNames.NotesSlideRelationship, notesName);
        }
    }

    /// <summary>
    /// Sets each slide's outline text's automatic numbering from the document's ___PPT9 tag ([MS-PPT] OutlineTextProps9):
    /// a header naming the slide and the text's place among the slide's, then its StyleTextProp9Atom.
    /// </summary>
    private void OutlineNumbering(PptRecord document, List<(PptRecord Container, int SlideId, List<PptTextBlock> Texts, string PartName)> slideInfos)
    {
        Dictionary<int, List<PptTextBlock>> texts = [];
        foreach ((_, int slideId, List<PptTextBlock> blocks, _) in slideInfos)
        {
            texts.TryAdd(slideId, blocks);
        }

        foreach (PptRecord tag in document.Child(PptTypes.List).Child(PptTypes.ProgTags).All(PptTypes.ProgBinaryTag))
        {
            if (tag.Child(PptTypes.CString).Utf16() != "___PPT9" || tag.Child(PptTypes.BinaryTagDataBlob) is not { IsEmpty: false } blob)
            {
                continue;
            }

            PptRecord all = new(blob.Data, blob.Start, 0xF, blob.Instance, blob.Type, blob.Length);
            PptTextBlock? block = null;
            foreach (PptRecord record in all.Child(PptTypes.OutlineTextProps9).Children())
            {
                Count();
                if (record.Type == PptTypes.OutlineTextPropsHeaderExAtom)
                {
                    block = record.Length >= 8 && texts.TryGetValue(record.S32(0), out List<PptTextBlock>? of) && record.Instance < of.Count ? of[record.Instance] : null;
                }
                else if (record.Type == PptTypes.StyleTextProp9Atom && block is not null)
                {
                    block.Style9 = record;
                    block = null;
                }
            }
        }
    }

    private static string? PlaceholderType(XElement shape) =>
        (string?)shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph")?.Attribute("type");

    /// <summary>
    /// A slide's footer, date and slide number: PowerPoint 97-2003 shows those of its master's placeholders that its settings
    /// ([MS-PPT] 2.4.15 HeadersFootersAtom) turn on; DrawingML needs the slide's own, placed and formatted like the master's.
    /// A slide that has a placeholder of the kind keeps it.
    /// </summary>
    private void AddFooters(XElement tree, PptPart part, MasterInfo master, PptRecord settings, List<uint> scheme)
    {
        int flags = settings.Child(PptTypes.HeadersFootersAtom).U16(2);
        string Setting(int instance) => settings.Child(PptTypes.CString, instance) is { IsEmpty: false } text ? text.Utf16() : "";
        foreach (XElement source in master.Footers)
        {
            string type = PlaceholderType(source)!;
            bool shown = type switch
            {
                "dt" => (flags & 0x1) != 0,
                "sldNum" => (flags & 0x8) != 0,
                _ => (flags & 0x20) != 0 && Setting(2).Length > 0,
            };
            if (!shown || tree.Descendants(P + "sp").Any(s => PlaceholderType(s) == type) || source.Element(P + "txBody") is not { } body)
            {
                continue;
            }

            Count(8);
            XElement? first = body.Element(A + "p");
            XElement? format = first?.Elements().Where(e => e.Name == A + "r" || e.Name == A + "fld").Select(e => e.Element(A + "rPr")).FirstOrDefault()
                ?? first?.Element(A + "endParaRPr");
            XElement rPr = new(A + "rPr", format?.Attributes(), format?.Elements().Where(e => e.Name != A + "hlinkClick").Select(e => new XElement(e)));
            string date = Setting(0);
            XElement text = type == "ftr" ? new XElement(A + "r", rPr, new XElement(A + "t", Setting(2)))
                : type == "dt" && (flags & 0x4) != 0 ? new XElement(A + "r", rPr, new XElement(A + "t", date))
                : new XElement(A + "fld", new XAttribute("id", "{" + Guid.NewGuid().ToString().ToUpperInvariant() + "}"),
                    new XAttribute("type", type == "dt" ? "datetime1" : "slidenum"), rPr,
                    new XElement(A + "t", type == "dt" ? DateTime.Today.ToString("d", CultureInfo.CurrentCulture) : "‹#›"));

            XElement shape = new(source);
            int id = part.NextId();
            shape.Element(P + "nvSpPr")?.Element(P + "cNvPr")?.ReplaceAttributes(new XAttribute("id", id),
                new XAttribute("name", (type switch { "dt" => "Date", "sldNum" => "Slide Number", _ => "Footer" }) + " Placeholder " + (id - 1).ToString(CultureInfo.InvariantCulture)));
            shape.Element(P + "nvSpPr")?.Element(P + "cNvPr")?.RemoveNodes();

            // A picture fill names the master's relationships: the slide inherits it.
            shape.Element(P + "spPr")?.Element(A + "blipFill")?.Remove();
            XElement? pPr = first?.Element(A + "pPr") is { } own ? new XElement(own) : null;
            XElement paragraph = new(A + "p", pPr, text);
            XElement written = shape.Element(P + "txBody")!;
            written.Elements(A + "p").Remove();
            written.Add(paragraph);
            written.Descendants().Where(e => e.Name == A + "buBlip" || e.Name == A + "hlinkClick").Remove();
            tree.Add(shape);
            if (!scheme.SequenceEqual(master.Scheme) && master.TextStyles is null)
            {
                ColorText([shape], master, scheme);
            }
        }
    }

    /// <summary>
    /// Writes into each text body of a slide with its own scheme the colours its levels take from the master's text styles, as
    /// that scheme has them; runs and list styles that say a colour keep it.
    /// </summary>
    private void ColorText(List<XElement> tree, MasterInfo master, IReadOnlyList<uint> scheme)
    {
        PptStyleContext context = new(fonts, scheme);
        Dictionary<int, List<XElement?>> colors = [];
        foreach (XElement shape in tree.SelectMany(e => e.DescendantsAndSelf(P + "sp")))
        {
            if (shape.Element(P + "txBody")?.Element(A + "lstStyle") is not { } list)
            {
                continue;
            }

            Count();
            XElement? ph = shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph");
            int kind = (string?)ph?.Attribute("type") switch
            {
                "title" or "ctrTitle" => PptText.Title,
                "dt" or "ftr" or "sldNum" => PptText.Other,
                _ => ph is null ? PptText.Other : PptText.Body,
            };
            if (!colors.TryGetValue(kind, out List<XElement?>? levels))
            {
                colors[kind] = levels = [.. Levels(master.Styles[kind], context).Select(l => l.Element(A + "defRPr")?.Element(A + "solidFill"))];
            }

            for (int level = levels.Count - 1; level >= 0; level--)
            {
                if (levels[level] is not { } color)
                {
                    continue;
                }

                XName name = A + $"lvl{level + 1}pPr";
                XElement? properties = list.Element(name);
                if (properties is null)
                {
                    // Levels go from the deepest up, each before those already there.
                    properties = new XElement(name);
                    XElement? deeper = list.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("lvl", StringComparison.Ordinal)
                        && string.CompareOrdinal(e.Name.LocalName, name.LocalName) > 0);
                    if (deeper is not null)
                    {
                        deeper.AddBeforeSelf(properties);
                    }
                    else
                    {
                        list.Add(properties);
                    }
                }

                XElement? defaults = properties.Element(A + "defRPr");
                if (defaults is null)
                {
                    properties.Add(defaults = new XElement(A + "defRPr"));
                }

                if (defaults.Element(A + "solidFill") is null && defaults.Element(A + "gradFill") is null && defaults.Element(A + "noFill") is null)
                {
                    if (defaults.Element(A + "ln") is { } line)
                    {
                        line.AddAfterSelf(new XElement(color));
                    }
                    else
                    {
                        defaults.AddFirst(new XElement(color));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Text outside placeholders takes the presentation's default text style, which is the first master's. On a sheet of
    /// another master, or of another scheme, writes where that sheet's "other" text differs into its list styles; runs and
    /// list styles that say a setting keep it.
    /// </summary>
    private void OtherText(List<XElement> tree, MasterInfo master, IReadOnlyList<uint> scheme)
    {
        if (masters.Count == 0 || (master == masters[0] && scheme.SequenceEqual(master.Scheme)))
        {
            return;
        }

        XElement[]? own = null, first = null;
        foreach (XElement body in tree.SelectMany(e => e.DescendantsAndSelf())
            .Where(e => (e.Name == P + "txBody" && e.Parent is { } shape && shape.Name == P + "sp" && shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph") is null)
                || e.Name == A + "txBody"))
        {
            if (body.Element(A + "lstStyle") is not { } list)
            {
                continue;
            }

            own ??= [.. Levels(master.Styles[PptText.Other], new PptStyleContext(fonts, scheme))];
            first ??= [.. Levels(masters[0].Styles[PptText.Other], new PptStyleContext(fonts, masters[0].Scheme))];
            Count();
            for (int level = own.Length - 1; level >= 0; level--)
            {
                if (own[level].Element(A + "defRPr") is { } mine)
                {
                    SetDifferences(list, own[level].Name, mine, level < first.Length ? first[level].Element(A + "defRPr") : null);
                }
            }
        }
    }

    // The children of a:defRPr in the order the schema has them, as far as they are set here.
    private static readonly string[] RunChildren = ["ln", "noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill", "effectLst", "effectDag",
        "highlight", "uLnTx", "uLn", "uFillTx", "uFill", "latin", "ea", "cs", "sym", "hlinkClick", "hlinkMouseOver", "rtl", "extLst"];

    /// <summary>Writes what <paramref name="mine"/> sets otherwise than <paramref name="first"/> into a list style's level.</summary>
    private static void SetDifferences(XElement list, XName level, XElement mine, XElement? first)
    {
        List<XAttribute> attributes = [];
        foreach (string name in (ReadOnlySpan<string>)["sz", "b", "i"])
        {
            string? value = (string?)mine.Attribute(name) ?? (name == "sz" || first?.Attribute(name) is null ? null : "0");
            if (value is not null && value != (string?)first?.Attribute(name))
            {
                attributes.Add(new XAttribute(name, value));
            }
        }

        List<XElement> children = [];
        foreach (string name in (ReadOnlySpan<string>)["solidFill", "latin", "ea", "cs", "sym"])
        {
            if (mine.Element(A + name) is { } child && !XNode.DeepEquals(child, first?.Element(A + name)))
            {
                children.Add(child);
            }
        }

        if (attributes.Count == 0 && children.Count == 0)
        {
            return;
        }

        XElement? properties = list.Element(level);
        if (properties is null)
        {
            // Levels go from the deepest up, each before those already there.
            properties = new XElement(level);
            XElement? deeper = list.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("lvl", StringComparison.Ordinal)
                && string.CompareOrdinal(e.Name.LocalName, level.LocalName) > 0);
            if (deeper is not null)
            {
                deeper.AddBeforeSelf(properties);
            }
            else
            {
                list.Add(properties);
            }
        }

        XElement? defaults = properties.Element(A + "defRPr");
        if (defaults is null)
        {
            properties.Add(defaults = new XElement(A + "defRPr"));
        }

        foreach (XAttribute attribute in attributes)
        {
            if (defaults.Attribute(attribute.Name) is null)
            {
                defaults.Add(attribute);
            }
        }

        foreach (XElement child in children)
        {
            bool fill = child.Name == A + "solidFill";
            if (defaults.Elements().Any(e => fill ? e.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill" or "grpFill" : e.Name == child.Name))
            {
                continue;
            }

            int order = Array.IndexOf(RunChildren, child.Name.LocalName);
            if (defaults.Elements().FirstOrDefault(e => Array.IndexOf(RunChildren, e.Name.LocalName) > order) is { } later)
            {
                later.AddBeforeSelf(new XElement(child));
            }
            else
            {
                defaults.Add(new XElement(child));
            }
        }
    }

    /// <summary>
    /// A slide's transition ([MS-PPT] 2.5.? SlideShowSlideInfoAtom: advance time, sound, direction, effect, flags, speed) as
    /// <c>p:transition</c>, or null when it has none.
    /// </summary>
    private static XElement? Transition(PptRecord show)
    {
        if (show.IsEmpty || show.Length < 16)
        {
            return null;
        }

        int time = show.S32(0);
        int direction = show.U8(8);
        int effect = show.U8(9);
        int flags = show.U16(10);
        int speed = show.U8(12);
        bool auto = (flags & 0x400) != 0;
        if (effect == 0 && direction == 0 && !auto)
        {
            return null;
        }

        XElement transition = new(P + "transition", new XAttribute("spd", speed switch { 0 => "slow", 1 => "med", _ => "fast" }));
        if ((flags & 0x1) == 0 && auto)
        {
            transition.Add(new XAttribute("advClick", "0"));
        }

        if (auto)
        {
            transition.Add(new XAttribute("advTm", Math.Max(0, time)));
        }

        string Side(int value) => value switch { 0 => "l", 1 => "u", 2 => "r", _ => "d" };
        string Corner(int value) => value switch { 4 => "lu", 5 => "ru", 6 => "ld", 7 => "rd", _ => Side(value) };
        XElement? element = effect switch
        {
            0 when direction == 1 => new XElement(P + "cut", new XAttribute("thruBlk", "1")),
            0 => null,
            1 => new XElement(P + "random"),
            2 => new XElement(P + "blinds", new XAttribute("dir", direction == 0 ? "horz" : "vert")),
            3 => new XElement(P + "checker", new XAttribute("dir", direction == 0 ? "horz" : "vert")),
            4 => new XElement(P + "cover", new XAttribute("dir", Corner(direction))),
            5 => new XElement(P + "dissolve"),
            6 => new XElement(P + "fade", direction == 0 ? new XAttribute("thruBlk", "1") : null),
            7 => new XElement(P + "pull", new XAttribute("dir", Corner(direction))),
            8 => new XElement(P + "randomBar", new XAttribute("dir", direction == 0 ? "horz" : "vert")),
            9 => new XElement(P + "strips", new XAttribute("dir", direction switch { 4 => "lu", 5 => "ru", 6 => "ld", _ => "rd" })),
            10 => new XElement(P + "wipe", new XAttribute("dir", Side(direction))),
            11 => new XElement(P + "zoom", new XAttribute("dir", direction == 0 ? "out" : "in")),
            13 => new XElement(P + "split", new XAttribute("orient", direction is 0 or 1 ? "horz" : "vert"), new XAttribute("dir", direction is 0 or 2 ? "out" : "in")),
            17 => new XElement(P + "diamond"),
            18 => new XElement(P + "plus"),
            19 => new XElement(P + "wedge"),
            20 => new XElement(P + "push", new XAttribute("dir", Side(direction))),
            21 => new XElement(P + "comb", new XAttribute("dir", direction == 0 ? "horz" : "vert")),
            22 => new XElement(P + "newsflash"),
            23 => new XElement(P + "fade"),
            26 => new XElement(P + "wheel", new XAttribute("spokes", Math.Max(1, direction))),
            27 => new XElement(P + "circle"),
            _ => new XElement(P + "fade"),
        };
        if (element is not null)
        {
            transition.Add(element);
        }

        return transition;
    }

    /// <summary>A master's text styles from its TxMasterStyleAtoms: the title, body and other text types.</summary>
    private XElement TextStyles(PptMasterStyle?[] styles, IReadOnlyList<uint> scheme)
    {
        PptStyleContext context = new(fonts, scheme);
        return new XElement(P + "txStyles",
            new XElement(P + "titleStyle", Levels(styles[PptText.Title], context)),
            new XElement(P + "bodyStyle", Levels(styles[PptText.Body], context)),
            new XElement(P + "otherStyle", Levels(styles[PptText.Other], context)));
    }

    /// <summary>The presentation's default text style: the first master's "other" text type, which text boxes take.</summary>
    private XElement DefaultTextStyle()
    {
        PptMasterStyle? style = masters.Count > 0 ? masters[0].Styles[PptText.Other] : documentStyles[PptText.Other];
        return new XElement(P + "defaultTextStyle", Levels(style, new PptStyleContext(fonts, masters.Count > 0 ? masters[0].Scheme : [0xFFFFFF, 0])));
    }

    private static IEnumerable<XElement> Levels(PptMasterStyle? style, PptStyleContext context)
    {
        if (style is null)
        {
            yield break;
        }

        for (int level = 0; level < 9; level++)
        {
            int from = Math.Min(level, 4);
            yield return PptText.ParagraphProperties(A + $"lvl{level + 1}pPr", style.Paragraphs[from], null, style.Runs[from], context);
        }
    }

    /// <summary>The summary information's title, author, subject, keywords, comments and dates as the package's core properties.</summary>
    private void AddProperties()
    {
        XNamespace cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        XNamespace dcterms = "http://purl.org/dc/terms/";
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        XElement core = new(cp + "coreProperties", new XAttribute(XNamespace.Xmlns + "cp", cp.NamespaceName), new XAttribute(XNamespace.Xmlns + "dc", dc.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "dcterms", dcterms.NamespaceName), new XAttribute(XNamespace.Xmlns + "xsi", xsi.NamespaceName));
        Dictionary<int, object> summary = OlePropertySet.Read(file.Summary);
        void Text(XName name, int id)
        {
            if (summary.TryGetValue(id, out object? value) && value is string { Length: > 0 } text)
            {
                core.Add(new XElement(name, text));
            }
        }

        void Date(string name, int id)
        {
            if (summary.TryGetValue(id, out object? value) && value is DateTime date && date.Year > 1601)
            {
                core.Add(new XElement(dcterms + name, new XAttribute(xsi + "type", "dcterms:W3CDTF"), date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
            }
        }

        Text(dc + "title", OlePropertySet.Title);
        Text(dc + "subject", OlePropertySet.Subject);
        Text(dc + "creator", OlePropertySet.Author);
        Text(cp + "keywords", OlePropertySet.Keywords);
        Text(dc + "description", OlePropertySet.Comments);
        Text(cp + "lastModifiedBy", OlePropertySet.LastAuthor);
        Date("created", OlePropertySet.Created);
        Date("modified", OlePropertySet.Saved);

        Package.AddXmlPart("/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml", new XDocument(core));
        Package.AddRelationship("/", OpcRelationshipTypes.CoreProperties, "/docProps/core.xml");
        Package.AddXmlPart("/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml", DefaultTemplate.Parse(
            "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Egap.Presentations</Application></Properties>"));
        Package.AddRelationship("/", OpcRelationshipTypes.ExtendedProperties, "/docProps/app.xml");
    }

    private static XElement SpTree(IEnumerable<XElement> shapes)
    {
        XElement tree = DefaultTemplate.Parse($"<p:root {DefaultTemplate.Namespaces}>{DefaultTemplate.Tree("")}</p:root>").Root!.Element(P + "spTree")!;
        tree.Remove();
        tree.Add(shapes);
        return tree;
    }

    /// <summary>A slide master being made: its container, ids, scheme, styles, theme and layouts.</summary>
    private sealed class MasterInfo(string partName, PptRecord container, int slideId, List<PptTextBlock> texts)
    {
        public string PartName { get; } = partName;

        public PptRecord Container { get; } = container;

        public int SlideId { get; } = slideId;

        public List<PptTextBlock> Texts { get; } = texts;

        public int MainMasterId { get; set; } = -1;

        public long Id { get; set; }

        public List<uint> Scheme { get; init; } = [];

        public PptMasterStyle?[] Styles { get; set; } = new PptMasterStyle?[9];

        public string ThemeName { get; set; } = "";

        public XElement? ColorMap { get; set; }

        /// <summary>Whether a slide's own colour map can be used: the theme is the saved one, and the master's map is sound.</summary>
        public bool SlidesMapColors { get; set; }

        public PptRoundTrip? TextStyles { get; set; }

        public string? TitleLayout { get; set; }

        public List<string> Layouts { get; } = [];

        public Dictionary<int, string> LayoutsByInstance { get; } = [];

        /// <summary>The written date, footer and slide number placeholders.</summary>
        public List<XElement> Footers { get; } = [];

        public Dictionary<int, string> LegacyLayouts { get; } = [];
    }
}
