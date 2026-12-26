using System.Xml.Linq;

using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>Slide editing: duplicating slides, importing them from other decks with their masters and layouts, and resizing slides.</summary>
public sealed class EditingTests
{
    private static readonly byte[] Png = Convert.FromBase64String(PptxBuilder.PngBase64);
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    [Fact]
    public void AChainOfRelatedPartsIsCopiedWithoutDeepeningTheStack()
    {
        const int length = 500;
        const string type = "http://example.com/relationships/egap-test";
        Presentation deck = Presentation.Create();
        for (int i = 0; i < length; i++)
        {
            deck.Package.AddPart($"/ppt/x/p{i}.bin", "application/octet-stream", [1]);
        }

        for (int i = 0; i + 1 < length; i++)
        {
            deck.Package.AddRelationship($"/ppt/x/p{i}.bin", type, $"/ppt/x/p{i + 1}.bin", "rId1", external: false);
        }

        List<int> depths = [];
        PartCopier copier = new(deck.Package, deck.Package)
        {
            Redirect = (_, _) =>
            {
                depths.Add(new System.Diagnostics.StackTrace().FrameCount);
                return null;
            },
        };
        string copy = copier.Copy("/ppt/x/p0.bin");

        Assert.Equal(length - 1, depths.Count);
        Assert.InRange(depths.Max() - depths.Min(), 0, 2);
        for (int i = 0; i + 1 < length; i++)
        {
            copy = Assert.Single(deck.Package.Relationships(copy)).TargetName;
            Assert.Equal(copier.Copies[$"/ppt/x/p{i + 1}.bin"], copy);
        }
    }

    [Fact]
    public void ADuplicateFollowsItsSlideWithItsOwnPartsAndSharedPictures()
    {
        Presentation deck = Presentation.Create();
        SlideLayout layout = deck.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!;
        Slide first = deck.Slides.Add(layout);
        Slide last = deck.Slides.Add(layout);
        SetTitle(first, "First");
        first.Shapes.AddPicture(Png);
        first.NotesText = "Say this";
        first.Hidden = true;
        CommentAuthor ada = deck.CommentAuthors.Add("Ada");
        first.Comments.Add(ada, "Check the numbers");

        Slide copy = deck.Slides.Duplicate(first);

        Assert.Equal([first, copy, last], deck.Slides);
        Assert.Same(layout, copy.Layout);
        Assert.NotEqual(first.PartName, copy.PartName);
        Assert.Equal(258u, copy.SlideId);
        Assert.True(copy.Hidden);
        Assert.Equal("First", Title(copy));
        Assert.Equal("Say this", copy.NotesText);
        Assert.NotEqual(first.NotesPartName, copy.NotesPartName);
        SlideComment comment = Assert.Single(copy.Comments);
        Assert.Equal("Check the numbers", comment.Text);
        Assert.Equal("Ada", comment.Author!.Name);

        // The copy is the copy's own: changing it leaves the first slide alone.
        SetTitle(copy, "Second");
        copy.NotesText = "Say that";
        Assert.Equal("First", Title(first));
        Assert.Equal("Say this", first.NotesText);

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal(["First", "Second", ""], back.Slides.Select(Title));
        Assert.Equal(["Say this", "Say that", ""], back.Slides.Select(s => s.NotesText));
        Assert.Single(BuildingTests.PartNames(back), p => p.StartsWith("ppt/media/", StringComparison.Ordinal));
        Assert.Equal(2, BuildingTests.PartNames(back).Count(p => p.StartsWith("ppt/comments/", StringComparison.Ordinal)));
        XElement[] comments = [.. back.Slides.Take(2).Select(s => Comments(back, s).Root!.Elements().Single())];
        Assert.NotEqual((string?)comments[0].Attribute("id"), (string?)comments[1].Attribute("id"));
        Assert.Equal(PptxNames.Text(back.Slides[1].SlideId), comments[1].Descendants().Single(e => e.Name.LocalName == "sldMk").Attribute("sldId")!.Value);

        // A notes page points back at its own slide.
        Assert.Equal(back.Slides[1].PartName, back.Package.Related(back.Slides[1].NotesPartName!, PptxNames.SlideRelationship)!.Name);
    }

    [Fact]
    public void ADuplicateGetsItsOwnChartAndWorkbook()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].Layouts[6]);
        AddChart(deck, slide);

        deck.Slides.Duplicate(slide, 0);

        Presentation back = BuildingTests.Reload(deck);
        string[] charts = [.. back.Slides.Select(s => back.Package.Relationships(s.PartName).Single(r => r.Type.EndsWith("/chart", StringComparison.Ordinal)).TargetName)];
        Assert.NotEqual(charts[0], charts[1]);
        string[] books = [.. charts.Select(c => back.Package.Relationships(c).Single().TargetName)];
        Assert.NotEqual(books[0], books[1]);
        Assert.Equal(back.Package.GetPart(books[0])!.Data, back.Package.GetPart(books[1])!.Data);
        Assert.All(back.Slides, s => Assert.Equal("rId9", (string?)s.Xml.Root.Descendants(Cn + "chart").Single().Attribute(R + "id")));
    }

    [Fact]
    public void ASlideCopiedTwiceGetsItsOwnPartsEachTime()
    {
        Presentation source = Presentation.Create();
        Slide slide = source.Slides.Add(source.SlideMasters[0].Layouts[6]);
        AddChart(source, slide);
        slide.NotesText = "Notes";
        slide.Comments.Add(source.CommentAuthors.Add("Grace", "GH"), "Check");

        Presentation imported = Presentation.Create();
        imported.Slides.ImportRange([slide, slide]);
        Presentation duplicated = source;
        duplicated.Slides.Duplicate(slide);
        duplicated.Slides.Duplicate(slide);

        foreach (Presentation deck in new[] { imported, duplicated })
        {
            Presentation back = BuildingTests.Reload(deck);
            string Owned(Slide s, string type) => back.Package.Relationships(s.PartName).Single(r => r.Type.EndsWith(type, StringComparison.Ordinal)).TargetName;
            foreach (string type in new[] { "/chart", "/notesSlide", "/comments" })
            {
                string[] parts = [.. back.Slides.Select(s => Owned(s, type))];
                Assert.Equal(parts.Length, parts.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            }

            foreach (Slide s in back.Slides)
            {
                // The notes page links back to its own slide, and the comment marks its own slide.
                Assert.Equal(s.PartName, back.Package.Relationships(Owned(s, "/notesSlide")).Single(r => r.Type == PptxNames.SlideRelationship).TargetName);
                XDocument comments = back.Package.Xml(back.Package.GetPart(Owned(s, "/comments"))!).Document;
                Assert.Equal(PptxNames.Text(s.SlideId), (string?)comments.Descendants().Single(e => e.Name.LocalName == "sldMk").Attribute("sldId"));
                Assert.Equal("Notes", s.NotesText);
                Assert.Equal("Check", Assert.Single(s.Comments).Text);
            }

            string[] ids = [.. back.Slides.Select(s => (string)back.Package.Xml(back.Package.GetPart(Owned(s, "/comments"))!).Root.Descendants().First(e => e.Name.LocalName == "cm").Attribute("id")!)];
            Assert.Equal(ids.Length, ids.Distinct().Count());
        }
    }

    [Fact]
    public void ImportedSlidesTakeTheDestinationsLayoutByTypeAndName()
    {
        Presentation source = Presentation.Create();
        Slide slide = source.Slides.Add(source.SlideMasters[0].GetLayout(SlideLayoutType.SectionHeader)!);
        SetTitle(slide, "From elsewhere");
        slide.Shapes.AddPicture(Png);
        slide.NotesText = "Notes too";
        Presentation deck = Presentation.Create();
        deck.Slides.Add(deck.SlideMasters[0].Layouts[0]).Shapes.AddPicture(Png);

        Slide copy = deck.Slides.Import(slide);

        Assert.Equal(2, deck.Slides.Count);
        Assert.Single(deck.SlideMasters);
        Assert.Same(deck.SlideMasters[0].GetLayout(SlideLayoutType.SectionHeader), copy.Layout);
        Assert.Equal("From elsewhere", Title(copy));
        Assert.Equal("Notes too", copy.NotesText);
        Assert.NotNull(deck.NotesMasterPartName);

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal("From elsewhere", Title(back.Slides[1]));
        Assert.Equal(back.SlideMasters[0].GetLayout(SlideLayoutType.SectionHeader)!.PartName, back.Slides[1].Layout!.PartName);
        Assert.Single(BuildingTests.PartNames(back), p => p.StartsWith("ppt/media/", StringComparison.Ordinal));
    }

    [Fact]
    public void KeepingSourceFormattingBringsTheMasterOnceAndOnlyTheLayoutsUsed()
    {
        Presentation source = Presentation.Create();
        SlideMaster sourceMaster = source.SlideMasters[0];
        sourceMaster.Xml.Root.Element(P + "cSld")!.AddFirst(new XElement(P + "bg", new XElement(P + "bgPr", new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", "203040"))), new XElement(A + "effectLst"))));
        sourceMaster.Xml.MarkChanged();
        Slide title = source.Slides.Add(sourceMaster.GetLayout(SlideLayoutType.Title)!);
        Slide blank = source.Slides.Add(sourceMaster.GetLayout(SlideLayoutType.Blank)!);
        Slide again = source.Slides.Add(sourceMaster.GetLayout(SlideLayoutType.Title)!);
        Presentation deck = Presentation.Create();
        SlideImportOptions keep = new() { Formatting = SlideFormatting.KeepSource };

        deck.Slides.Import(title, keep);
        deck.Slides.ImportRange([blank, again], keep);

        Assert.Equal(2, deck.SlideMasters.Count);
        SlideMaster copied = deck.SlideMasters[1];
        Assert.Equal([SlideLayoutType.Title, SlideLayoutType.Blank], copied.Layouts.Select(l => l.LayoutType));
        Assert.Equal([copied.Layouts[0], copied.Layouts[1], copied.Layouts[0]], deck.Slides.Select(s => s.Layout));
        Assert.NotEqual(deck.SlideMasters[0].Theme!.PartName, copied.Theme!.PartName);

        // The same master again is recognised, and the destination's own still serves slides that use its look.
        deck.Slides.Import(source.Slides[0], keep);
        Assert.Equal(2, deck.SlideMasters.Count);
        Assert.Same(copied.Layouts[0], deck.Slides[^1].Layout);

        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal(2, back.SlideMasters.Count);
        Assert.Equal(13, back.SlideMasters.Sum(m => m.Layouts.Count));
        Assert.Equal([back.SlideMasters[1].Layouts[0].PartName, back.SlideMasters[1].Layouts[1].PartName], back.Slides.Take(2).Select(s => s.Layout!.PartName));
        uint[] ids = [.. back.Main.Root.Element(P + "sldMasterIdLst")!.Elements().Select(e => (uint)e.Attribute("id")!)
            .Concat(back.SlideMasters.SelectMany(m => m.Xml.Root.Element(P + "sldLayoutIdLst")!.Elements().Select(e => (uint)e.Attribute("id")!)))];
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(id >= 2_147_483_648u));
    }

    [Fact]
    public void AMasterWhoseCopyLeftALinkBehindStillTakesItsOtherLayouts()
    {
        Presentation source = Presentation.Create();
        SlideMaster master = source.SlideMasters[0];
        Slide first = source.Slides.Add(master.GetLayout(SlideLayoutType.Title)!);
        Slide second = source.Slides.Add(master.GetLayout(SlideLayoutType.Blank)!);

        // A link from the master to a slide, which no copy keeps, so the copied master no longer matches its source.
        source.Package.AddRelationship(master.PartName, PptxNames.SlideRelationship, first.PartName);
        Presentation deck = Presentation.Create();

        deck.Slides.ImportRange([first, second], new SlideImportOptions { Formatting = SlideFormatting.KeepSource });

        Assert.Equal(2, deck.SlideMasters.Count);
        Assert.Equal([SlideLayoutType.Title, SlideLayoutType.Blank], deck.SlideMasters[1].Layouts.Select(l => l.LayoutType));
        Assert.Equal(deck.SlideMasters[1].Layouts, deck.Slides.Select(s => s.Layout!));
        Presentation back = BuildingTests.Reload(deck);
        Assert.Equal(2, back.SlideMasters[1].Layouts.Count);
    }

    [Fact]
    public void AnIdenticalMasterIsReusedNotCopied()
    {
        Presentation source = Presentation.Create();
        Slide slide = source.Slides.Add(source.SlideMasters[0].Layouts[1]);
        Presentation deck = Presentation.Create();

        Slide copy = deck.Slides.Import(slide, new SlideImportOptions { Formatting = SlideFormatting.KeepSource });

        Assert.Single(deck.SlideMasters);
        Assert.Same(deck.SlideMasters[0].Layouts[1], copy.Layout);
    }

    [Fact]
    public void LinksBetweenImportedSlidesFollowThemAndOthersGo()
    {
        Presentation source = Presentation.Create();
        SlideLayout layout = source.SlideMasters[0].GetLayout(SlideLayoutType.TitleOnly)!;
        Slide a = source.Slides.Add(layout);
        Slide b = source.Slides.Add(layout);
        Slide c = source.Slides.Add(layout);
        Link(source, a, b, "rId20");
        Link(source, a, c, "rId21");
        Presentation deck = Presentation.Create();

        IReadOnlyList<Slide> copies = deck.Slides.ImportRange([a, b], new SlideImportOptions { IncludeNotes = false });

        XElement[] links = [.. copies[0].Xml.Root.Descendants(A + "hlinkClick")];
        Assert.Equal("rId20", (string?)Assert.Single(links).Attribute(R + "id"));
        Assert.Equal(copies[1].PartName, deck.Package.Target(copies[0].PartName, "rId20")!.Name);
        Assert.Null(deck.Package.Relationship(copies[0].PartName, "rId21"));
        Assert.Single(copies[0].Shapes);
    }

    [Fact]
    public void NotesAndCommentsCanBeLeftBehindAndAuthorsComeAlong()
    {
        Presentation source = Presentation.Create();
        Slide slide = source.Slides.Add(source.SlideMasters[0].Layouts[6]);
        slide.NotesText = "Private";
        slide.Comments.Add(source.CommentAuthors.Add("Grace", "GH"), "Looks good");

        Presentation bare = Presentation.Create();
        Slide plain = bare.Slides.Import(slide, new SlideImportOptions { IncludeNotes = false, IncludeComments = false });
        Assert.Null(plain.Notes);
        Assert.Empty(plain.Comments);
        Assert.Null(bare.NotesMasterPartName);
        Assert.DoesNotContain(plain.Xml.Root.Descendants(), e => e.Name.LocalName == "commentRel");

        Presentation full = Presentation.Create();
        Slide copy = full.Slides.Import(slide);
        Assert.Equal("Private", copy.NotesText);
        Assert.Equal("Grace", Assert.Single(copy.Comments).Author!.Name);
        Assert.Equal("Grace", Assert.Single(full.CommentAuthors).Name);

        Presentation back = BuildingTests.Reload(full);
        Assert.Equal("Looks good", Assert.Single(back.Slides[0].Comments).Text);
    }

    [Fact]
    public void LegacyCommentsTakeTheirAuthorsNextNumber()
    {
        PptxBuilder builder = new();
        builder.Slides.Add(PptxBuilder.Rectangle(2, "Box", 0, 0, 100, 100, "x"));
        Presentation deck = Presentation.Load(new MemoryStream(builder.Build()));
        XmlPart authors = AddLegacyComment(deck, deck.Slides[0]);

        Slide copy = deck.Slides.Duplicate(deck.Slides[0]);

        XElement cm = Comments(deck, copy).Root!.Elements().Single();
        Assert.Equal("2", (string?)cm.Attribute("idx"));
        Assert.Equal("2", (string?)authors.Root.Elements().Single().Attribute("lastIdx"));

        Presentation other = Presentation.Create();
        Slide imported = other.Slides.Import(copy);
        XElement author = Assert.Single(Egap.Presentations.Comments.LegacyAuthors(other)!.Root.Elements());
        Assert.Equal("Lin", (string?)author.Attribute("name"));
        Assert.Equal((string?)author.Attribute("id"), (string?)Comments(other, imported).Root!.Elements().Single().Attribute("authorId"));
        Assert.Equal("Old comment", Assert.Single(BuildingTests.Reload(other).Slides[0].Comments).Text);
    }

    [Fact]
    public void FittingANarrowerSlideScalesAndCentresAsPowerPointDoes()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddShape("rect", new ShapeTransform(4_826_000, 2_540_000, 2_540_000, 1_778_000), "Big");
        SetSize(box, 8000);
        SlideLayout title = deck.SlideMasters[0].Layouts[0];
        ShapeTransform layoutBox = title.Shapes[0].Transform!.Value;

        deck.SetSlideSize(new SlideSize(9_144_000, 6_858_000), SlideScaling.Fit);

        // PowerPoint 16 makes these numbers from the same deck (12,192,000 by 6,858,000 EMUs to 9,144,000 by 6,858,000).
        Assert.Equal(new SlideSize(9_144_000, 6_858_000), deck.SlideSize);
        Assert.Equal(new ShapeTransform(3_619_500, 2_762_250, 1_905_000, 1_333_500), box.Transform!.Value with { Rotation = 0 });
        Assert.Equal("6000", Size(box));
        ShapeTransform stretched = title.Shapes[0].Transform!.Value;
        Assert.Equal(Math.Round(layoutBox.X * 0.75), stretched.X);
        Assert.Equal(layoutBox.Y, stretched.Y);
        Assert.Equal(Math.Round(layoutBox.Width * 0.75), stretched.Width);
        Assert.Equal(layoutBox.Height, stretched.Height);
    }

    [Fact]
    public void TextBoxesGetTheirScaledDefaultSizeAsPowerPointWritesIt()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddTextBox(ShapeTransform.FromPoints(20, 20, 400, 100), "Inherits 18 points");

        deck.SetSlideSize(new SlideSize(9_144_000, 6_858_000), SlideScaling.Fit);

        // PowerPoint 16 writes sz="1350" on such runs: the presentation's default 18 points, scaled by 0.75.
        Assert.Equal("1350", (string?)box.Element.Descendants(A + "rPr").Single().Attribute("sz"));
    }

    [Fact]
    public void AWiderSlideCentresTheContentWithoutScalingIt()
    {
        Presentation deck = Presentation.Create();
        deck.SlideSize = new SlideSize(9_144_000, 6_858_000);
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        AutoShape box = slide.Shapes.AddShape("rect", new ShapeTransform(4_826_000, 2_540_000, 2_540_000, 1_778_000), "Big");

        deck.SetSlideSize(new SlideSize(12_192_000, 6_858_000), SlideScaling.Fit);

        Assert.Equal(new ShapeTransform(6_350_000, 2_540_000, 2_540_000, 1_778_000), box.Transform!.Value with { Rotation = 0 });
    }

    [Fact]
    public void FillStretchAndNoneScaleAsTheySay()
    {
        foreach ((SlideScaling scaling, ShapeTransform expected, string size) in new[]
        {
            (SlideScaling.Fill, new ShapeTransform(1_000_000, 0, 2_000_000, 1_000_000), "3600"),
            (SlideScaling.Stretch, new ShapeTransform(1_000_000, 250_000, 2_000_000, 500_000), "1800"),
            (SlideScaling.None, new ShapeTransform(500_000, 250_000, 1_000_000, 500_000), "1800"),
        })
        {
            Presentation deck = Presentation.Create();
            deck.SlideSize = new SlideSize(2_000_000, 1_000_000);
            Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
            AutoShape box = slide.Shapes.AddShape("rect", new ShapeTransform(500_000, 250_000, 1_000_000, 500_000), "Box");
            SetSize(box, 1800);

            deck.SetSlideSize(new SlideSize(4_000_000, 1_000_000), scaling);

            Assert.Equal(expected, box.Transform!.Value with { Rotation = 0 });
            Assert.Equal(size, Size(box));
        }
    }

    [Fact]
    public void TablesScaleTheirColumnsAndRows()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        GraphicFrame table = slide.Shapes.AddTable(2, 2, new ShapeTransform(0, 0, 4_000_000, 1_000_000));

        deck.SetSlideSize(new SlideSize(6_096_000, 3_429_000), SlideScaling.Fit);

        XElement grid = table.Element.Descendants(A + "tbl").Single();
        Assert.All(grid.Descendants(A + "gridCol"), c => Assert.Equal("1000000", (string?)c.Attribute("w")));
        Assert.Equal(2_000_000, table.Transform!.Value.Width);
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        Presentation deck = Presentation.Create();
        Presentation other = Presentation.Create();
        Slide foreign = other.Slides.Add(other.SlideMasters[0].Layouts[0]);
        Slide own = deck.Slides.Add(deck.SlideMasters[0].Layouts[0]);

        Assert.Throws<ArgumentNullException>(() => deck.Slides.Duplicate(null!));
        Assert.Throws<ArgumentException>(() => deck.Slides.Duplicate(foreign));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.Slides.Duplicate(own, 2));
        Assert.Throws<ArgumentNullException>(() => deck.Slides.Import(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.Slides.Import(foreign, -1));
        Assert.Throws<ArgumentNullException>(() => deck.Slides.ImportRange([null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.SetSlideSize(new SlideSize(100, 100), SlideScaling.Fit));
        Assert.Throws<ArgumentOutOfRangeException>(() => deck.SetSlideSize(deck.SlideSize, (SlideScaling)9));

        // A slide of the same deck "imported" is duplicated.
        Assert.Equal(2, deck.Slides.Import(own).Presentation.Slides.Count);
    }

    private static readonly XNamespace Cn = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static void SetSize(AutoShape shape, int size)
    {
        foreach (XElement run in shape.Element.Descendants(A + "r"))
        {
            XElement properties = run.Element(A + "rPr") ?? new XElement(A + "rPr");
            if (properties.Parent is null)
            {
                run.AddFirst(properties);
            }

            properties.SetAttributeValue("sz", size);
        }
    }

    private static string? Size(AutoShape shape) => (string?)shape.Element.Descendants(A + "rPr").First().Attribute("sz");

    private static string Title(Slide slide) => slide.Shapes.Count > 0 && slide.Shapes[0] is AutoShape { TextBody: { } body } ? body.Text : "";

    private static void SetTitle(Slide slide, string text) => ((AutoShape)slide.Shapes[0]).TextBody!.Text = text;

    private static XDocument Comments(Presentation deck, Slide slide) =>
        deck.Package.Xml(deck.Package.Relationships(slide.PartName).Select(r => deck.Package.GetPart(r.TargetName)).Single(p => p!.Name.Contains("/comments/", StringComparison.Ordinal))!).Document;

    /// <summary>A hyperlink on the slide's first shape to another slide, by the relationship id given.</summary>
    private static void Link(Presentation deck, Slide from, Slide to, string id)
    {
        deck.Package.AddRelationship(from.PartName, PptxNames.SlideRelationship, to.PartName, id, external: false);
        XElement properties = from.Xml.Root.Descendants(P + "cNvPr").First(e => (string?)e.Attribute("id") != "1");
        properties.Add(new XElement(A + "hlinkClick", new XAttribute(R + "id", id), new XAttribute("action", "ppaction://hlinksldjump")));
        from.Xml.MarkChanged();
    }

    /// <summary>A chart on the slide (<c>rId9</c>) with an embedded workbook, as PowerPoint stores one.</summary>
    private static void AddChart(Presentation deck, Slide slide)
    {
        PptxPackage package = deck.Package;
        package.AddXmlPart("/ppt/charts/chart1.xml", "application/vnd.openxmlformats-officedocument.drawingml.chart+xml", XDocument.Parse(
            $"<c:chartSpace xmlns:c=\"{Cn}\" xmlns:a=\"{A}\" xmlns:r=\"{R}\"><c:chart><c:plotArea><c:layout/></c:plotArea></c:chart><c:externalData r:id=\"rId1\"><c:autoUpdate val=\"0\"/></c:externalData></c:chartSpace>"));
        package.AddPart("/ppt/embeddings/Microsoft_Excel_Worksheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [0x50, 0x4B, 1, 2]);
        package.AddRelationship("/ppt/charts/chart1.xml", PptxNames.Office + "package", "/ppt/embeddings/Microsoft_Excel_Worksheet.xlsx", "rId1", external: false);
        package.AddRelationship(slide.PartName, PptxNames.Office + "chart", "/ppt/charts/chart1.xml", "rId9", external: false);
        slide.ShapeTree.Add(new XElement(P + "graphicFrame",
            new XElement(P + "nvGraphicFramePr", new XElement(P + "cNvPr", new XAttribute("id", "5"), new XAttribute("name", "Chart")), new XElement(P + "cNvGraphicFramePr"), new XElement(P + "nvPr")),
            new XElement(P + "xfrm", new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")), new XElement(A + "ext", new XAttribute("cx", "3000000"), new XAttribute("cy", "2000000"))),
            new XElement(A + "graphic", new XElement(A + "graphicData", new XAttribute("uri", Cn.NamespaceName), new XElement(Cn + "chart", new XAttribute(R + "id", "rId9"))))));
        slide.Xml.MarkChanged();
    }

    /// <summary>A legacy comment by "Lin" on the slide, with the authors part (whose part is returned).</summary>
    private static XmlPart AddLegacyComment(Presentation deck, Slide slide)
    {
        PptxPackage package = deck.Package;
        PackagePart authors = package.AddXmlPart("/ppt/commentAuthors.xml", DefaultTemplate.Ct + "commentAuthors+xml", XDocument.Parse(
            $"<p:cmAuthorLst xmlns:p=\"{P}\"><p:cmAuthor id=\"0\" name=\"Lin\" initials=\"L\" lastIdx=\"1\" clrIdx=\"0\"/></p:cmAuthorLst>"));
        package.AddRelationship(deck.Main.Part.Name, PptxNames.Office + "commentAuthors", authors.Name);
        PackagePart comments = package.AddXmlPart("/ppt/comments/comment1.xml", DefaultTemplate.Ct + "comments+xml", XDocument.Parse(
            $"<p:cmLst xmlns:p=\"{P}\"><p:cm authorId=\"0\" dt=\"2026-11-29T10:00:00.000\" idx=\"1\"><p:pos x=\"10\" y=\"10\"/><p:text>Old comment</p:text></p:cm></p:cmLst>"));
        package.AddRelationship(slide.PartName, PptxNames.Office + "comments", comments.Name);
        return authors.Xml!;
    }
}
