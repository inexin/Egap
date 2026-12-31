using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Office;
using Egap.Presentations.Ppt;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>
/// What a .ppt keeps of its persist directories, shape adjust values and paths, masters and schemes, footers, numbering,
/// tab stops and computed colours.
/// </summary>
public sealed class PptDetailTests
{
    private static readonly XNamespace A = PptxNames.A;
    private static readonly XNamespace P = PptxNames.P;
    private static readonly XNamespace R = PptxNames.R;

    private static byte[] Record(int type, byte[] body, int instance = 0, int version = 0) => PptBuilder.Record(type, body, instance, version);

    private static byte[] Container(int type, params byte[][] children) => PptBuilder.Container(type, children);

    private static byte[] Ints(params int[] values) => [.. values.SelectMany(BitConverter.GetBytes)];

    private static byte[] Shorts(params int[] values) => [.. values.SelectMany(v => BitConverter.GetBytes((short)v))];

    private static byte[] Chars(string text) => Record(0x0FA0, Encoding.Unicode.GetBytes(text));

    private static PptBuilder OneSlide()
    {
        PptBuilder builder = new();
        builder.Slides.Add(("Title", "Body"));
        return builder;
    }

    private static Presentation Load(PptBuilder builder, DocumentLimits? limits = null) =>
        Presentation.Load(new MemoryStream(builder.Build()), new PresentationLoadOptions { Limits = limits ?? new DocumentLimits() });

    /// <summary>A shape of a type with simple and complex properties, at (400, 400) of 1600 by 1200 master units.</summary>
    private static byte[] Shape(int spid, int type, (int Id, int Value)[] properties, (int Id, byte[] Data)[]? complex = null, params byte[][] more)
    {
        complex ??= [];
        List<byte> options = [];
        foreach ((int id, int value) in properties)
        {
            options.AddRange(BitConverter.GetBytes((ushort)id));
            options.AddRange(BitConverter.GetBytes(value));
        }

        foreach ((int id, byte[] data) in complex)
        {
            options.AddRange(BitConverter.GetBytes((ushort)(id | 0x8000)));
            options.AddRange(BitConverter.GetBytes(data.Length));
        }

        options.AddRange(complex.SelectMany(c => c.Data));
        return Container(0xF004, [Record(0xF00A, Ints(spid, 0xA00), type, 2), Record(0xF00B, [.. options], properties.Length + complex.Length, 3),
            Record(0xF010, Shorts(400, 400, 2000, 1600)), .. more]);
    }

    /// <summary>The XML of the shape named <paramref name="spid"/> added to the first slide.</summary>
    private static XElement Added(PptBuilder builder, byte[] shape)
    {
        builder.Shapes.Add(shape);
        return Load(builder).Slides[0].Shapes[^1].Element;
    }

    private static List<(string Name, string Value)> Adjusts(XElement shape) =>
        [.. shape.Descendants(A + "gd").Select(g => ((string)g.Attribute("name")!, ((string)g.Attribute("fmla")!)[4..]))];

    /// <summary>A PowerPoint Document stream of a DocumentContainer, what <paramref name="between"/> adds and user edits of its directories.</summary>
    private static byte[] Edited(Func<int, (byte[] Records, int[] Directories)> between, int crypt = 0)
    {
        List<byte> stream = [.. Container(0x03E8, Record(0x03EA, []))];
        (byte[] records, int[] directories) = between(stream.Count);
        stream.AddRange(records);
        int last = 0;
        foreach (int directory in directories)
        {
            byte[] edit = Ints(256, 0x03030000, last, directory, 99, 100, 1);
            if (crypt > 0)
            {
                edit = [.. edit, .. Ints(crypt)];
            }

            last = stream.Count;
            stream.AddRange(Record(0x0FF5, edit));
        }

        byte[] user = Record(0x0FF6, [.. Ints(20, unchecked((int)(crypt > 0 ? 0xF3D1C4DF : 0xE391C05F)), last, 0x03F40004, 3), .. "Egap"u8, .. Ints(8)]);
        using MemoryStream file = new();
        CompoundFileWriter.Write(file, [("PowerPoint Document", [.. stream]), ("Current User", user)]);
        return file.ToArray();
    }

    private static PptFile Open(byte[] file, string? password = null) =>
        PptFile.Read(CompoundFile.Read(file, new DocumentLimits()), new DocumentLimits(), password);

    [Fact]
    [Trait("Category", "Timing")]
    public void ADirectoryManyUserEditsNameIsReadOnce()
    {
        // 2,048 user edits of one directory of 500,000 entries: read for each, it would be read a thousand million times.
        byte[] file = Edited(at =>
        {
            byte[] entries = [.. Enumerable.Range(0, 500_000 / 4000).SelectMany(_ => Ints([1 | (4000 << 20), .. new int[4000]]))];
            return (Record(0x1772, entries), [.. Enumerable.Repeat(at, 2048)]);
        });

        Stopwatch watch = Stopwatch.StartNew();
        Open(file);

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
    }

    [Fact]
    public void DirectoriesThatHoldOneAnotherAreDamage()
    {
        // Each directory's entries are the next one's records: together they claim far more entries than the stream can hold.
        byte[] file = Edited(at =>
        {
            const int Count = 64;
            List<byte> nested = [];
            for (int i = 0; i < Count; i++)
            {
                nested.AddRange(Ints(0x17720000, (Count - 1 - i) * 8));
            }

            return ([.. nested], [.. Enumerable.Range(0, Count).Select(i => at + (i * 8))]);
        });

        DocumentException error = Assert.Throws<DocumentException>(() => Open(file));

        Assert.Contains("overlap", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EncryptedObjectsThatOverlapAreDamage()
    {
        PptEncryptor encryptor = new("secret", 128, [.. Enumerable.Range(0, 16).Select(i => (byte)i)]);
        byte[] file = Edited(at =>
        {
            // Eight headers one after another, each claiming all the bytes after it; the highest is decrypted first.
            const int Count = 8, Length = 4096;
            byte[] region = new byte[(Count * 8) + Length];
            for (int i = 0; i < Count; i++)
            {
                Record(0x0FA0, []).CopyTo(region, i * 8);
                BinaryPrimitives.WriteInt32LittleEndian(region.AsSpan((i * 8) + 4), region.Length - (i * 8) - 8);
                encryptor.Encrypt(region.AsSpan(i * 8, 8), (uint)(Count - i));
            }

            byte[] crypt = Record(0x2F14, encryptor.Info(clearProperties: true), 0, 0xF);
            int cryptAt = at + region.Length;
            int[] offsets = [.. Enumerable.Range(0, Count).Select(i => at + ((Count - 1 - i) * 8)), cryptAt];
            byte[] directory = Record(0x1772, Ints([1 | (offsets.Length << 20), .. offsets]));
            return ([.. region, .. crypt, .. directory], [cryptAt + crypt.Length]);
        }, crypt: 9);

        DocumentException error = Assert.Throws<DocumentException>(() => Open(file, "secret"));

        Assert.IsNotType<DocumentPasswordException>(error);
        Assert.Contains("overlap", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CalloutsKeepWhereTheirTailsPoint()
    {
        XElement callout = Added(OneSlide(), Shape(20, 61, [(0x147, 30000), (0x148, -5000)]));
        XElement untouched = Added(OneSlide(), Shape(20, 61, []));
        XElement line = Added(OneSlide(), Shape(20, 47, [(0x147, -6480), (0x148, 23760), (0x149, -2160), (0x14A, 4320)]));

        Assert.Equal([("adj1", "88889"), ("adj2", "-73148")], Adjusts(callout));
        Assert.Equal([("adj1", "-43750"), ("adj2", "70000")], Adjusts(untouched));
        Assert.Equal([("adj1", "20000"), ("adj2", "-10000"), ("adj3", "110000"), ("adj4", "-30000")], Adjusts(line));
    }

    [Theory]
    [InlineData(13, 16200, 5400, "50000", "33333")]
    [InlineData(66, 5400, 5400, "50000", "33333")]
    [InlineData(67, 16200, 5400, "50000", "25000")]
    [InlineData(68, 5400, 5400, "50000", "25000")]
    public void ArrowsKeepTheirHeadsAndShafts(int type, int head, int shaft, string width, string length)
    {
        // 1600 by 1200 master units: the shorter side is the height.
        XElement arrow = Added(OneSlide(), Shape(20, type, [(0x147, head), (0x148, shaft)]));

        Assert.Equal([("adj1", width), ("adj2", length)], Adjusts(arrow));
    }

    [Fact]
    public void AStarKeepsItsInnerRadius()
    {
        XElement star = Added(OneSlide(), Shape(20, 58, [(0x147, 4320)]));

        Assert.Equal([("adj", "30000")], Adjusts(star));
    }

    private static byte[] Points(params int[] coordinates) =>
        [.. Shorts(coordinates.Length / 2, coordinates.Length / 2, 8), .. Ints(coordinates)];

    private static byte[] Segments(params int[] entries) => [.. Shorts(entries.Length, entries.Length, 2), .. Shorts(entries)];

    [Theory]
    [InlineData(0xA304)] // arcTo, four vertices
    [InlineData(0xA604)] // clockwiseArc
    public void AnArcTakesItsOwnVerticesOnly(int escape)
    {
        // Move to the top left, an arc in the whole box from its left to its top, then a line to the bottom right.
        XElement shape = Added(OneSlide(), Shape(20, 0, [],
        [
            (0x145, Points(0, 0, 0, 0, 21600, 21600, 0, 10800, 10800, 0, 21600, 21000)),
            (0x146, Segments(0x4000, unchecked((short)escape), 0x0001, unchecked((short)0x8000))),
        ]));

        XElement last = shape.Descendants(A + "path").Single().Elements().Last();
        Assert.Equal(A + "lnTo", last.Name);
        Assert.Equal(("21600", "21000"), ((string)last.Element(A + "pt")!.Attribute("x")!, (string)last.Element(A + "pt")!.Attribute("y")!));
        Assert.NotEmpty(shape.Descendants(A + "cubicBezTo"));
    }

    [Theory]
    [InlineData(0xA203, 3)] // angle ellipse
    [InlineData(0xA702, 2)] // quadrants
    [InlineData(0xA902, 2)] // quadratic curves
    public void CurveEscapesAreCurves(int escape, int vertices)
    {
        int[] points = escape == 0xA203 ? [10800, 10800, 10800, 10800, 0, 23592960] : [10800, 0, 21600, 10800];
        XElement shape = Added(OneSlide(), Shape(20, 0, [],
        [
            (0x145, Points([0, 10800, .. points[..(vertices * 2)], 100, 200])),
            (0x146, Segments(0x4000, unchecked((short)escape), 0x0001, unchecked((short)0x8000))),
        ]));

        XElement path = shape.Descendants(A + "path").Single();
        Assert.Contains(path.Elements(), e => e.Name == A + "cubicBezTo" || e.Name == A + "quadBezTo");
        Assert.Equal("100", (string?)path.Elements().Last().Element(A + "pt")?.Attribute("x"));
    }

    [Fact]
    public void ATrapezoidHasItsLongSideOnTop()
    {
        XElement trapezoid = Added(OneSlide(), Shape(20, 8, [(0x147, 4000)]));

        (int X, int Y)[] points = [.. trapezoid.Descendants(A + "pt").Select(p => ((int)p.Attribute("x")!, (int)p.Attribute("y")!))];
        Assert.Equal([(0, 0), (21600, 0), (17600, 21600), (4000, 21600)], points);
    }

    [Fact]
    public void AnElementLimitAsHighAsItGoesStillLoads() =>
        Assert.Single(Load(OneSlide(), new DocumentLimits { MaxEntries = int.MaxValue }).Slides);

    /// <summary>A round-trip package: the main XML, its relationships and other entries.</summary>
    private static byte[] RoundTrip(string main, string relationships, params (string Name, byte[] Data)[] others)
    {
        const string Open = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">";
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in (IEnumerable<(string, byte[])>)
            [
                ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>"u8.ToArray()),
                ("_rels/.rels", Encoding.UTF8.GetBytes(Open + "<Relationship Id=\"rId1\" Type=\"main\" Target=\"drs/main.xml\"/></Relationships>")),
                ("drs/main.xml", Encoding.UTF8.GetBytes(main)),
                ("drs/_rels/main.xml.rels", Encoding.UTF8.GetBytes(Open + relationships + "</Relationships>")),
                .. others,
            ])
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    private const string Picture = "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"image1.png\"/>";
    private static readonly string Namespaces = $"xmlns:a=\"{A.NamespaceName}\" xmlns:p=\"{P.NamespaceName}\" xmlns:r=\"{R.NamespaceName}\"";

    /// <summary>Every <c>r:embed</c> of a part names a relationship of it that reaches a picture.</summary>
    private static void AssertPictures(Presentation deck, string part)
    {
        XElement[] blips = [.. deck.Package.Xml(deck.Package.GetPart(part)!).Root.Descendants(A + "blip")];
        Assert.NotEmpty(blips);
        Assert.All(blips, b => Assert.StartsWith("image/", deck.Package.Target(deck.Package.GetPart(part)!.Name, (string)b.Attribute(R + "embed")!)?.ContentType, StringComparison.Ordinal));
    }

    [Fact]
    public void ARoundTripThemesPictureFillsKeepTheirPictures()
    {
        PptBuilder builder = OneSlide();
        string theme = $"<a:theme {Namespaces} name=\"Textured\"><a:themeElements><a:fmtScheme name=\"f\"><a:bgFillStyleLst><a:blipFill><a:blip r:embed=\"rId1\"/></a:blipFill></a:bgFillStyleLst></a:fmtScheme></a:themeElements></a:theme>";
        builder.MasterRecords = Record(0x040E, RoundTrip(theme, Picture, ("drs/image1.png", Convert.FromBase64String(PptxBuilder.PngBase64))));

        Presentation deck = Load(builder);

        AssertPictures(deck, "/ppt/theme/theme1.xml");
    }

    [Theory]
    [InlineData(true, "Saved", "101010")]
    [InlineData(false, "Egap", "FFFFFF")]
    public void AThemePackageAsPowerPointSavesItGivesItsThemeThroughTheThemeManager(bool related, string name, string light)
    {
        PptBuilder builder = OneSlide();
        string theme = $"<a:theme {Namespaces} name=\"Saved\"><a:themeElements><a:clrScheme name=\"Saved\"><a:dk1><a:srgbClr val=\"FFFF00\"/></a:dk1><a:lt1><a:srgbClr val=\"101010\"/></a:lt1><a:dk2><a:srgbClr val=\"202020\"/></a:dk2></a:clrScheme></a:themeElements></a:theme>";
        string relationship = "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"theme1.xml\"/>";
        string map = $"<a:clrMap xmlns:a=\"{A.NamespaceName}\" bg1=\"dk2\" tx1=\"lt1\" bg2=\"dk1\" tx2=\"lt2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>";
        builder.MasterRecords =
        [
            .. Record(0x040E, RoundTrip($"<a:themeManager xmlns:a=\"{A.NamespaceName}\"/>", related ? relationship : "", ("drs/theme1.xml", Encoding.UTF8.GetBytes(theme)))),
            .. Record(0x040F, Encoding.UTF8.GetBytes(map)),
        ];

        Presentation deck = Load(builder);

        // Without its theme the colour scheme's is used, where light 1 is the background.
        XElement saved = deck.Package.Xml(deck.Package.GetPart("/ppt/theme/theme1.xml")!).Root;
        Assert.Equal(name, (string?)saved.Attribute("name"));
        Assert.Equal(light, Color(saved.Descendants(A + "lt1").Single()));
    }

    [Fact]
    public void RoundTripPictureBulletsKeepTheirPictures()
    {
        PptBuilder builder = OneSlide();
        string styles = $"<p:txStyles {Namespaces}><p:titleStyle/><p:bodyStyle><a:lvl1pPr><a:buBlip><a:blip r:embed=\"rId1\"/></a:buBlip></a:lvl1pPr></p:bodyStyle><p:otherStyle/></p:txStyles>";
        builder.MasterRecords = Record(0x0423, RoundTrip(styles, Picture, ("drs/image1.png", Convert.FromBase64String(PptxBuilder.PngBase64))));

        Presentation deck = Load(builder);

        AssertPictures(deck, "/ppt/slideMasters/slideMaster1.xml");
    }

    private static readonly int[] White = [0xFFFFFF, 0x000000, 0x808080, 0x000000, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00];

    // Dark background, white text and titles (COLORREF, red low).
    private static readonly int[] Dark = [0x202020, 0xFFFFFF, 0x808080, 0xEEEEEE, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00];

    /// <summary>A TxMasterStyleAtom of one level that colours text with a scheme index.</summary>
    private static byte[] MasterStyle(int type, int index) => Record(0x0FA3, [.. Shorts(1), .. Ints(0, 0x40000), 0, 0, 0, (byte)index], type);

    private static string? Color(XElement element) => (string?)element.Descendants(A + "srgbClr").FirstOrDefault()?.Attribute("val");

    [Fact]
    public void ASlideWithItsOwnSchemeTakesItsBackgroundAndTextColours()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. MasterStyle(0, 3), .. MasterStyle(4, 1)];
        builder.Shapes.Add(Placeholder(40, 13, Chars("A title")));
        builder.SlideScheme = Dark;
        builder.SlideFlags = 0x5;

        Presentation deck = Load(builder);
        XElement slide = deck.Package.Xml(deck.Package.GetPart("/ppt/slides/slide1.xml")!).Root;

        Assert.Equal("202020", Color(slide.Element(P + "cSld")!.Element(P + "bg")!));
        XElement[] shapes = [.. slide.Descendants(P + "sp")];
        Assert.Equal(["FFFFFF", "EEEEEE"], new[] { shapes[0], shapes[^1] }.Select(s => Color(s.Descendants(A + "lstStyle").Single())));
    }

    [Fact]
    public void EachMastersTextStylesUseItsScheme()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = MasterStyle(1, 1);
        builder.SecondMaster = (Dark, MasterStyle(1, 1));

        Presentation deck = Load(builder);

        XElement body = deck.Package.Xml(deck.Package.GetPart("/ppt/slideMasters/slideMaster2.xml")!).Root.Element(P + "txStyles")!.Element(P + "bodyStyle")!;
        Assert.Equal("FFFFFF", Color(body));
    }

    /// <summary>A second design, dark with white other text, whose title master the first slide follows.</summary>
    private static PptBuilder TitledSecondDesign(uint? background = null)
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = MasterStyle(4, 1);
        builder.SecondMaster = (Dark, MasterStyle(4, 1));
        builder.TitleMaster = (Dark, background);
        return builder;
    }

    private static XElement Root(Presentation deck, string part) => deck.Package.Xml(deck.Package.GetPart(part)!).Root;

    [Fact]
    public void ATitleSlideOfAnotherDesignsTitleMasterTakesThatDesign()
    {
        Presentation deck = Load(TitledSecondDesign());

        SlideLayout layout = deck.Slides[0].Layout!;
        Assert.Equal("Title Slide", layout.Name);
        Assert.Equal(deck.SlideMasters[1].PartName, layout.Master.PartName);
    }

    [Fact]
    public void TextOutsidePlaceholdersTakesItsOwnMastersOtherStyle()
    {
        Presentation deck = Load(TitledSecondDesign());

        XElement[] shapes = [.. Root(deck, "/ppt/slides/slide1.xml").Descendants(P + "sp")];
        Assert.Equal("FFFFFF", Color(shapes[1].Descendants(A + "lstStyle").Single()));
    }

    [Theory]
    [InlineData(0x00FF00u, "00FF00")]
    // Without one of its own the title master shows its main master's, in the slide's scheme.
    [InlineData(null, "808080")]
    public void ATitleSlideWithItsOwnSchemeKeepsTheTitleMastersBackground(uint? background, string shown)
    {
        PptBuilder builder = TitledSecondDesign(background);
        builder.SlideScheme = [0x808080, 0xFFFFFF, 0x808080, 0xEEEEEE, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00];
        builder.SlideFlags = 0x5;
        XElement slide = Root(Load(builder), "/ppt/slides/slide1.xml");

        Assert.Equal(shown, Color(slide.Element(P + "cSld")!.Element(P + "bg")!));
    }

    [Theory]
    [InlineData(false, "123456")]
    // A title master that says it follows its main master's scheme leaves its own unused.
    [InlineData(true, "000000")]
    public void ASlideFollowingItsTitleMastersSchemeTakesThatScheme(bool titleFollows, string shown)
    {
        PptBuilder builder = TitledSecondDesign();
        builder.TitleMaster = ([0x563412, 0xFFFFFF, 0x808080, 0xEEEEEE, 0xBBE0E3, 0x333399, 0x009999, 0x99CC00], null);
        builder.TitleMasterFollowsScheme = titleFollows;
        builder.SlideFlags = 0x7;
        Presentation deck = Load(builder);
        XElement? background = Root(deck, "/ppt/slides/slide1.xml").Element(P + "cSld")!.Element(P + "bg");

        // A slide in the main master's scheme writes no background of its own.
        Assert.Equal(titleFollows ? null : shown, background is null ? null : Color(background));
    }

    [Fact]
    public void APentagonArrowsAndAChevronsTipIsAsLongAsOfficeArtHasIt()
    {
        foreach (int type in (int[])[15, 55])
        {
            // The tip starts at 19200 of 21600 of the width: 2400/21600 of 1600, against a height of 1200.
            Assert.Equal([("adj", "14815")], Adjusts(Added(OneSlide(), Shape(20, type, [(0x147, 19200)]))));
            Assert.Equal([("adj", "33333")], Adjusts(Added(OneSlide(), Shape(20, type, []))));
        }
    }

    /// <summary>A master's placeholder: its OEPlaceholderAtom (7 date, 8 slide number, 9 footer) and its text.</summary>
    private static byte[] Placeholder(int spid, int kind, byte[] text) => Shape(spid, 202, [], null,
        Container(0xF011, Record(0x0BC3, [.. Ints(-1), (byte)kind, 0, 0, 0])),
        Container(0xF00D, [Record(0x0F9F, Ints(4)), text]));

    /// <summary>A HeadersFootersContainer of the slides: the flags and, when given, the footer's text.</summary>
    private static byte[] HeadersFooters(int flags, string? footer, int instance) => PptBuilder.Container(0x0FD9, instance,
        Record(0x0FDA, Shorts(13, flags)), footer is null ? [] : Record(0x0FBA, Encoding.Unicode.GetBytes(footer), 2));

    private static PptBuilder Footed()
    {
        PptBuilder builder = OneSlide();
        builder.MasterShapes.Add(Placeholder(30, 7, [.. Chars("*"), .. Record(0x0FF7, Ints(0, 0))]));
        builder.MasterShapes.Add(Placeholder(31, 9, [.. Chars("*"), .. Record(0x0FFA, Ints(0))]));
        builder.MasterShapes.Add(Placeholder(32, 8, [.. Chars("*"), .. Record(0x0FD8, Ints(0))]));
        return builder;
    }

    private static Dictionary<string, XElement> Placeholders(Presentation deck, string part) =>
        deck.Package.Xml(deck.Package.GetPart(part)!).Root.Descendants(P + "sp")
            .Where(s => (string?)s.Descendants(P + "ph").FirstOrDefault()?.Attribute("type") is "dt" or "ftr" or "sldNum")
            .ToDictionary(s => (string)s.Descendants(P + "ph").First().Attribute("type")!);

    [Fact]
    public void TheDocumentsFooterAndSlideNumberShowOnItsSlides()
    {
        PptBuilder builder = Footed();
        builder.Records = (HeadersFooters(0x28, "Confidential", 3), []);

        Presentation deck = Load(builder);

        Dictionary<string, XElement> slide = Placeholders(deck, "/ppt/slides/slide1.xml");
        Assert.Equal(["ftr", "sldNum"], slide.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Confidential", slide["ftr"].Descendants(A + "t").Single().Value);
        Assert.Equal("slidenum", (string?)slide["sldNum"].Descendants(A + "fld").Single().Attribute("type"));
        Assert.Equal("Confidential", Placeholders(deck, "/ppt/slideMasters/slideMaster1.xml")["ftr"].Descendants(A + "t").Single().Value);
    }

    [Fact]
    public void ASlidesOwnSettingsShowItsFixedDate()
    {
        PptBuilder builder = Footed();
        builder.Records = (HeadersFooters(0x28, "Confidential", 3),
            PptBuilder.Container(0x0FD9, 0, Record(0x0FDA, Shorts(13, 0x5)), Record(0x0FBA, Encoding.Unicode.GetBytes("12 May"), 0)));

        Dictionary<string, XElement> slide = Placeholders(Load(builder), "/ppt/slides/slide1.xml");

        Assert.Equal(["dt"], slide.Keys);
        Assert.Equal("12 May", slide["dt"].Descendants(A + "t").Single().Value);
    }

    [Fact]
    public void OutlineTextKeepsItsAutomaticNumbering()
    {
        PptBuilder builder = OneSlide();
        builder.Outline = [.. Record(0x0F9F, Ints(1)), .. Chars("First\rSecond")];
        builder.Shapes.Add(Shape(20, 202, [], null, Container(0xF00D, Record(0x0F9E, Ints(0)))));

        // The header names slide 256's first outline text; its style: arabicPeriod (3) from 5.
        byte[] style = Record(0x0FAC, [.. Ints(0x03000000), .. Shorts(1, 3, 5), .. Ints(0, 0)]);
        byte[] props = Container(0x0FAE, Record(0x0FAF, Ints(256, 1)), style);
        builder.Records = (Container(0x07D0, Container(0x1388, Container(0x138A, Record(0x0FBA, Encoding.Unicode.GetBytes("___PPT9")),
            Record(0x138B, props)))), []);

        XElement shape = Load(builder).Slides[0].Shapes[^1].Element;

        XElement numbering = shape.Descendants(A + "buAutoNum").First();
        Assert.Equal(("arabicPeriod", "5"), ((string)numbering.Attribute("type")!, (string)numbering.Attribute("startAt")!));
    }

    [Fact]
    public void ARulersTabStopsAreTheListStylesTabs()
    {
        // TextRulerAtom: fTabStops, a right tab at 5 inches and a left one at 1.
        byte[] ruler = Record(0x0FA6, [.. Ints(0x4), .. Shorts(2, 2880, 2, 576, 0)]);
        XElement shape = Added(OneSlide(), Shape(20, 202, [], null, Container(0xF00D, Record(0x0F9F, Ints(4)), Chars("Item\t12.50"), ruler)));

        XElement tabs = shape.Descendants(A + "lvl1pPr").Single().Element(A + "tabLst")!;

        Assert.Equal([("914400", "l"), ("4572000", "r")], tabs.Elements().Select(t => ((string)t.Attribute("pos")!, (string)t.Attribute("algn")!)));
    }

    [Theory]
    [InlineData(0x108001F0, "000080")] // darken the fill by half
    [InlineData(0x108002F0, "7F7FFF")] // lighten it
    [InlineData(0x104003F0, "4040FF")] // add
    [InlineData(0x104004F0, "0000BF")] // subtract
    [InlineData(0x100020F0, "FFFF00")] // invert
    public void ASystemColourKeepsItsProcedure(int line, string expected)
    {
        // A blue fill and a line in a colour computed from it.
        XElement shape = Added(OneSlide(), Shape(20, 1, [(0x181, 0x00FF0000), (0x1BF, 0x00100010), (0x1C0, line)]));

        Assert.Equal(expected, Color(shape.Descendants(A + "ln").Single()));
    }

    [Theory]
    [InlineData(false, "dk2", "Egap")]
    [InlineData(true, null, "Saved")]
    [InlineData(true, "zzz", "Saved")]
    public void ASavedColourMapIsWrittenOnlyWithItsThemeAndWhenItIsSound(bool themeReads, string? map, string name)
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(themeReads), .. SavedMap(map)];

        Presentation deck = Load(builder);

        Assert.Equal(name, (string?)deck.Package.Xml(deck.Package.GetPart("/ppt/theme/theme1.xml")!).Root!.Attribute("name"));
        Assert.Equal("lt1", (string?)deck.Package.Xml(deck.Package.GetPart("/ppt/slideMasters/slideMaster1.xml")!).Root!.Element(P + "clrMap")!.Attribute("bg1"));
    }

    [Fact]
    public void AMastersColourMapKeepsTheSlotsThatNameASchemeColour()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(true), .. SavedMap("zzz")];

        Presentation deck = Load(builder);

        XElement map = deck.Package.Xml(deck.Package.GetPart("/ppt/slideMasters/slideMaster1.xml")!).Root!.Element(P + "clrMap")!;
        Assert.Equal(("lt1", "lt1", "dk1"), ((string?)map.Attribute("bg1"), (string?)map.Attribute("tx1"), (string?)map.Attribute("bg2")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("zzz")]
    public void ASlidesColourMapIsNotUsedBesideAMastersThatIsNotSound(string? masters)
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(true), .. SavedMap(masters)];
        builder.Records = ([], SavedMap("dk2"));

        Presentation deck = Load(builder);

        XElement slide = deck.Package.Xml(deck.Package.GetPart("/ppt/slides/slide1.xml")!).Root!;
        Assert.NotNull(slide.Element(P + "clrMapOvr")!.Element(A + "masterClrMapping"));
    }

    [Fact]
    public void ASlidesColourMapIsNotUsedWhenTheSlideHasAThemeOfItsOwn()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(true), .. SavedMap("lt1")];
        builder.Records = ([], [.. SavedTheme(true), .. SavedMap("dk2")]);

        Presentation deck = Load(builder);

        XElement slide = deck.Package.Xml(deck.Package.GetPart("/ppt/slides/slide1.xml")!).Root!;
        Assert.NotNull(slide.Element(P + "clrMapOvr")!.Element(A + "masterClrMapping"));
    }

    [Fact]
    public void ASlidesOwnColourMapThatNamesNoSchemeColourIsNotUsed()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(true), .. SavedMap("lt1")];
        builder.Records = ([], SavedMap("zzz"));

        Presentation deck = Load(builder);

        XElement slide = deck.Package.Xml(deck.Package.GetPart("/ppt/slides/slide1.xml")!).Root!;
        Assert.NotNull(slide.Element(P + "clrMapOvr")!.Element(A + "masterClrMapping"));
    }

    [Fact]
    public void ASlidesOwnSavedColourMapOverridesItsMasters()
    {
        PptBuilder builder = OneSlide();
        builder.MasterRecords = [.. SavedTheme(true), .. SavedMap("lt1")];
        builder.Records = ([], SavedMap("dk2"));

        Presentation deck = Load(builder);

        XElement slide = deck.Package.Xml(deck.Package.GetPart("/ppt/slides/slide1.xml")!).Root!;
        Assert.Equal("dk2", (string?)slide.Element(P + "clrMapOvr")!.Element(A + "overrideClrMapping")?.Attribute("bg1"));
    }

    private static byte[] SavedTheme(bool reads)
    {
        string theme = $"<a:theme {Namespaces} name=\"Saved\"><a:themeElements><a:clrScheme name=\"Saved\"><a:dk1><a:srgbClr val=\"FFFF00\"/></a:dk1></a:clrScheme></a:themeElements></a:theme>";
        string relationship = "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme\" Target=\"theme1.xml\"/>";
        return Record(0x040E, RoundTrip($"<a:themeManager xmlns:a=\"{A.NamespaceName}\"/>", reads ? relationship : "", ("drs/theme1.xml", Encoding.UTF8.GetBytes(theme))));
    }

    private static byte[] SavedMap(string? background)
    {
        string map = $"<a:clrMap xmlns:a=\"{A.NamespaceName}\" bg1=\"{background}\" tx1=\"lt1\" bg2=\"dk1\" tx2=\"lt2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/>";
        return Record(0x040F, Encoding.UTF8.GetBytes(background is null ? "<broken" : map));
    }
}
