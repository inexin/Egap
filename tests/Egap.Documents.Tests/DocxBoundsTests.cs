using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Documents.Pdf;

namespace Egap.Documents.Tests;

/// <summary>DOCX reading and saving stay within bounds, and keep what the file holds.</summary>
public class DocxBoundsTests
{
    private const string WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Namespaces = "xmlns:w=\"" + WNs + "\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        + " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\""
        + " xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\" xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\""
        + " xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:v=\"urn:schemas-microsoft-com:vml\""
        + " xmlns:wp14=\"http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing\" xmlns:wpg=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\""
        + " xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\"";

    private const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
    private const string RelationshipBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    [Fact]
    public void AGridItemPlacedFarOutDoesNotFillATableWithEmptyCells()
    {
        Document document = new();
        GridContainer grid = document.AddSection().Body.Blocks.Add(new GridContainer(document));
        GridItem item = grid.AddItem("far");
        item.Row = 100;
        item.Column = 100;

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Sections[0].Body.Tables.Single();

        Assert.Single(table.Rows);
        Assert.Single(table.Rows[0].Cells);
        Assert.Equal("far", table.Rows[0].Cells[0].GetText().Trim());
    }

    [Fact]
    public void AWideGridKeepsEveryItemWithinWordsColumns()
    {
        Document document = new();
        GridContainer grid = document.AddSection().Body.Blocks.Add(new GridContainer(document));
        for (int i = 1; i <= 80; i++)
        {
            GridItem item = grid.AddItem("item" + i);
            item.Row = 1;
            item.Column = i;
        }

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Sections[0].Body.Tables.Single();

        Assert.Equal(63, table.Rows[0].Cells.Count);
        string text = table.GetText();
        Assert.All(Enumerable.Range(1, 80), i => Assert.Contains("item" + i, text, StringComparison.Ordinal));
    }

    [Fact]
    public void ACompactedGridKeepsTheWidthOfEveryColumnAnItemCovers()
    {
        Document document = new();
        GridContainer grid = document.AddSection().Body.Blocks.Add(new GridContainer(document));
        GridItem narrow = grid.AddItem("narrow");
        narrow.Row = 1;
        narrow.Column = 1;
        GridItem wide = grid.AddItem("wide");
        wide.Row = 1;
        wide.Column = 3;
        wide.ColumnSpan = 3;
        GridItem far = grid.AddItem("far");
        far.Row = 400;
        far.Column = 1;

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Sections[0].Body.Tables.Single();

        Assert.Equal(2, table.Grid!.Count);
        Assert.Equal(3 * table.Grid[0], table.Grid[1], 0.5);
    }

    [Fact]
    public void AnOrdinaryGridKeepsItsEmptyCells()
    {
        Document document = new();
        GridContainer grid = document.AddSection().Body.Blocks.Add(new GridContainer(document));
        GridItem first = grid.AddItem("a");
        first.Row = 1;
        first.Column = 1;
        GridItem last = grid.AddItem("b");
        last.Row = 3;
        last.Column = 3;

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Sections[0].Body.Tables.Single();

        Assert.Equal(3, table.Rows.Count);
        Assert.All(table.Rows, row => Assert.Equal(3, row.Cells.Count));
    }

    [Theory]
    [InlineData("1e308in")]
    [InlineData("1e308cm")]
    [InlineData("1e400")]
    public void AHyphenationZoneTooLargeToHoldIsIgnored(string value)
    {
        Document document = Load("<w:p/>", parts: [("settings.xml", "settings", WordType + "settings+xml", $"<w:settings {Namespaces}><w:hyphenationZone w:val=\"{value}\"/></w:settings>")]);

        Assert.Equal(18, document.Settings.HyphenationZone);
    }

    [Fact]
    public void AShapeGroupInWordsChoiceAndFallbackFormIsRead()
    {
        Document document = Load("""
            <w:p><w:r><mc:AlternateContent><mc:Choice Requires="wpg"><w:drawing><wp:inline><wp:extent cx="1270000" cy="635000"/><wp:docPr id="1" name="g"/>
              <a:graphic><a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingGroup"><wpg:wgp/></a:graphicData></a:graphic></wp:inline></w:drawing></mc:Choice>
              <mc:Fallback><w:pict><v:group style="width:100pt;height:50pt"/></w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>
            """);

        Island group = Assert.Single(document.Descendants<Island>());
        Assert.Equal(IslandKind.ShapeGroup, group.Kind);
        Assert.Equal(100, group.Width);
    }

    [Fact]
    public void AVmlGroupAloneTakesItsSize()
    {
        Document document = Load("<w:p><w:r><w:pict><v:group style=\"width:100pt;height:50pt\"/></w:pict></w:r></w:p>");

        Island group = Assert.Single(document.Descendants<Island>());
        Assert.Equal((100.0, 50.0), (group.Width, group.Height));
    }

    [Fact]
    public void ANegativeTableIndentIsKept()
    {
        Document document = Load("<w:tbl><w:tblPr><w:tblInd w:w=\"-720\" w:type=\"dxa\"/></w:tblPr><w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl>");

        Assert.Equal(-36, document.Sections[0].Body.Tables.Single().Format.Indent);
    }

    [Fact]
    public void ACellSpansAtMostWordsColumns()
    {
        Document document = Load("""
            <w:tbl><w:tr><w:tc><w:tcPr><w:gridSpan w:val="2147483647"/></w:tcPr><w:p/></w:tc><w:tc><w:tcPr><w:gridSpan w:val="2147483647"/></w:tcPr><w:p/></w:tc></w:tr></w:tbl>
            """);

        Assert.All(document.Sections[0].Body.Tables.Single().Rows[0].Cells, c => Assert.Equal(63, c.Format.GridSpan));
    }

    [Fact]
    public void ACellSpansAsManyColumnsAsTheGridHas()
    {
        string grid = string.Concat(Enumerable.Repeat("<w:gridCol w:w=\"100\"/>", 80));
        Document document = Load($"<w:tbl><w:tblGrid>{grid}</w:tblGrid><w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"80\"/></w:tcPr><w:p/></w:tc></w:tr>"
            + "<w:tr><w:tc><w:tcPr><w:gridSpan w:val=\"70\"/></w:tcPr><w:p/></w:tc><w:tc><w:tcPr><w:gridSpan w:val=\"70\"/></w:tcPr><w:p/></w:tc></w:tr></w:tbl>");

        Table table = document.Sections[0].Body.Tables.Single();
        Assert.Equal(80, table.Rows[0].Cells[0].Format.GridSpan);
        Assert.Equal([70, 63], table.Rows[1].Cells.Select(c => c.Format.GridSpan ?? 1));
    }

    [Fact]
    public void AnRtfPartNamedManyTimesIsReadOnlyAsFarAsTheLimitAllows()
    {
        string chunks = string.Concat(Enumerable.Repeat("<w:altChunk r:id=\"rIdC\"/>", 10));
        (string, string, byte[]) part = ("chunk.rtf", "application/rtf", Encoding.ASCII.GetBytes(@"{\rtf1 " + new string('x', 1000) + @"\par}"));

        Assert.Throws<DocumentLimitException>(() => Load(chunks, binary: [part], limit: 200_000, relationships: [("rIdC", "aFChunk", "chunk.rtf")]));

        Document document = Load(chunks, binary: [part], relationships: [("rIdC", "aFChunk", "chunk.rtf")]);
        Assert.Equal(10, document.Sections[0].Body.Paragraphs.Count());
    }

    [Fact]
    public void AHeaderNamedByManySectionsIsReadOnlyAsFarAsTheLimitAllows()
    {
        const string reference = "<w:headerReference w:type=\"default\" r:id=\"rIdH\"/>";
        string body = string.Concat(Enumerable.Repeat($"<w:p><w:pPr><w:sectPr>{reference}</w:sectPr></w:pPr></w:p>", 10)) + $"<w:sectPr>{reference}</w:sectPr>";
        (string, string, string, string) header = ("header1.xml", "header", WordType + "header+xml",
            $"<w:hdr {Namespaces}><w:p><w:r><w:t>{new string('h', 1000)}</w:t></w:r></w:p></w:hdr>");

        Assert.Throws<DocumentLimitException>(() => Load(body, parts: [header], ids: ["rIdH"], limit: 200_000));

        Document document = Load(body, parts: [header], ids: ["rIdH"]);
        Assert.All(document.Sections, s => Assert.Single(s.HeadersFooters));
    }

    [Fact]
    public void ANoteNamedManyTimesIsReadOnlyAsFarAsTheLimitAllows()
    {
        string body = "<w:p>" + string.Concat(Enumerable.Repeat("<w:r><w:footnoteReference w:id=\"2\"/></w:r>", 10)) + "</w:p>";
        (string, string, string, string) notes = ("footnotes.xml", "footnotes", WordType + "footnotes+xml",
            $"<w:footnotes {Namespaces}><w:footnote w:id=\"2\">{string.Concat(Enumerable.Repeat("<w:p><w:r><w:t>n</w:t></w:r></w:p>", 40))}</w:footnote></w:footnotes>");

        Assert.Throws<DocumentLimitException>(() => Load(body, parts: [notes], limit: 200_000));

        Document document = Load(body, parts: [notes]);
        Assert.Equal(10, document.Descendants<Footnote>().Count());
    }

    [Fact]
    public void APositionInAChoiceAndFallbackIsRead()
    {
        Document document = Load("""
            <w:p><w:r><w:drawing><wp:anchor><wp:simplePos x="0" y="0"/>
              <mc:AlternateContent><mc:Choice Requires="wp14"><wp:positionH relativeFrom="page"><wp14:pctPosHOffset>45500</wp14:pctPosHOffset></wp:positionH></mc:Choice>
                <mc:Fallback><wp:positionH relativeFrom="page"><wp:posOffset>3535680</wp:posOffset></wp:positionH></mc:Fallback></mc:AlternateContent>
              <wp:positionV relativeFrom="page"><wp:posOffset>127000</wp:posOffset></wp:positionV>
              <wp:extent cx="12700" cy="12700"/><wp:wrapNone/><wp:docPr id="1" name="x"/><a:graphic><a:graphicData uri="other"/></a:graphic></wp:anchor></w:drawing></w:r></w:p>
            """);

        FloatingPlacement floating = Assert.Single(document.Descendants<Island>()).Floating!;
        Assert.Equal(HorizontalAnchor.Page, floating.HorizontalAnchor);
        Assert.Equal(278.4, floating.HorizontalOffset, 6);
    }

    [Fact]
    public void FindingAListByItsIdDoesNotSearchTheLists()
    {
        Document document = new();
        ListDefinition definition = document.Lists.AddDefinition();
        for (int i = 0; i < 100; i++)
        {
            document.Lists.Add(definition);
        }

        Assert.NotNull(document.Lists[100]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++)
        {
            _ = document.Lists[(i % 100) + 1];
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" w:fontKey=\"{00112233-4455-6677-8899-AABBCCDDEEFF}\"")]
    public void AFontPartNamedByManyFontsIsHeldOnce(string key)
    {
        string fonts = string.Concat(Enumerable.Range(0, 3).Select(i => $"<w:font w:name=\"F{i}\"><w:embedRegular r:id=\"rId1\"{key}/></w:font>"));
        Document document = Load("<w:p/>",
            parts: [("fontTable.xml", "fontTable", WordType + "fontTable+xml", $"<w:fonts {Namespaces}>{fonts}</w:fonts>")],
            binary: [("fonts/font1.odttf", "application/vnd.openxmlformats-officedocument.obfuscatedFont", new byte[100])],
            partRelationships: [("/word/fontTable.xml", "rId1", "font", "fonts/font1.odttf")]);

        Assert.Equal(3, document.EmbeddedFonts.Count);
        Assert.All(document.EmbeddedFonts, f => Assert.Equal(document.EmbeddedFonts[0].Data, f.Data));

        // Saved, the three share one part too, and read back as they were.
        document = new Document { EmbeddedFonts = { document.EmbeddedFonts[0], document.EmbeddedFonts[1] } };
        byte[] saved = Save(document);
        using ZipArchive zip = new(new MemoryStream(saved));
        Assert.Single(zip.Entries, e => e.FullName.EndsWith(".odttf", StringComparison.Ordinal));
        Assert.Equal(2, DocxFormat.Load(new MemoryStream(saved)).EmbeddedFonts.Count);
    }

    [Fact]
    public void ADiagramNamedByManyDrawingsIsReadOnce()
    {
        const string drawing = "<w:r><w:drawing><wp:inline><wp:extent cx=\"12700\" cy=\"12700\"/><wp:docPr id=\"1\" name=\"d\"/><a:graphic>"
            + "<a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"><dgm:relIds r:dm=\"rIdD\"/></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
        Document document = Load($"<w:p>{drawing}{drawing}</w:p>",
            parts: [("data1.xml", "diagramData", "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml", $"<dgm:dataModel {Namespaces}/>")],
            ids: ["rIdD"],
            binary: [("drawing1.xml", "application/vnd.ms-office.drawingml.diagramDrawing+xml", Encoding.UTF8.GetBytes($"<dsp:drawing {Namespaces}><dsp:spTree/></dsp:drawing>"))],
            partRelationships: [("/word/data1.xml", "rId1", "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing", "drawing1.xml")]);

        Island[] islands = [.. document.Descendants<Island>()];
        Assert.Equal(2, islands.Length);
        Assert.NotNull(DocxDrawings.DiagramTree(islands[0]));
        Assert.Same(DocxDrawings.DiagramTree(islands[0]), DocxDrawings.DiagramTree(islands[1]));
    }

    [Fact]
    public void ContentControlsAroundCellsAndRowsSurviveAnEdit()
    {
        Document document = Load("""
            <w:tbl><w:sdt><w:sdtPr><w:tag w:val="Rows"/></w:sdtPr><w:sdtContent>
              <w:tr><w:sdt><w:sdtPr><w:tag w:val="Name"/></w:sdtPr><w:sdtContent><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc></w:sdtContent></w:sdt>
                <w:tc><w:p><w:r><w:t>b</w:t></w:r></w:p></w:tc></w:tr>
              <w:tr><w:tc><w:p><w:r><w:t>c</w:t></w:r></w:p></w:tc></w:tr>
            </w:sdtContent></w:sdt></w:tbl><w:p/>
            """);
        document.Sections[0].Body.Tables.Single().Rows[0].Cells[1].Paragraphs.Single().Runs.Single().Text = "changed";

        XElement table = MainXml(Save(document)).Descendants(Ns.W + "tbl").Single();

        XElement rows = Assert.Single(table.Elements(Ns.W + "sdt"));
        Assert.Equal("Rows", rows.Element(Ns.W + "sdtPr")!.Element(Ns.W + "tag").Val());
        XElement[] tr = [.. rows.Element(Ns.W + "sdtContent")!.Elements(Ns.W + "tr")];
        Assert.Equal(2, tr.Length);
        XElement cell = Assert.Single(tr[0].Elements(Ns.W + "sdt"));
        Assert.Equal("Name", cell.Element(Ns.W + "sdtPr")!.Element(Ns.W + "tag").Val());
        Assert.Equal("a", cell.Value);
        Assert.Contains("changed", table.Value, StringComparison.Ordinal);
    }

    private const string InsertedThenDeleted = """
        <w:p><w:ins w:id="1" w:author="Ann"><w:r><w:t>keep </w:t></w:r><w:del w:id="2" w:author="Bob"><w:r><w:delText>gone</w:delText></w:r></w:del></w:ins></w:p>
        """;

    [Fact]
    public void RejectingEverythingRemovesTextThatWasInsertedAndThenDeleted()
    {
        Document document = Load(InsertedThenDeleted);

        document.Revisions.RejectAll();

        Assert.Equal("", document.Sections[0].Body.Paragraphs.Single().GetText().Trim());
    }

    [Fact]
    public void RejectingTheDeletionLeavesTheInsertion()
    {
        Document document = Load(InsertedThenDeleted);

        document.Revisions.Single(c => c.Author == "Bob").Reject();

        Assert.All(document.Sections[0].Body.Paragraphs.Single().Inlines, i => Assert.Equal((RevisionKind.Insertion, "Ann"), (i.Revision!.Kind, i.Revision.Author)));
    }

    [Fact]
    public void ADeletionInsideAnInsertionIsSavedInsideIt()
    {
        Document document = Load(InsertedThenDeleted);
        document.Sections[0].Body.Paragraphs.Single().Inlines.Add(new Run(document, "!"));

        XElement deletion = Assert.Single(MainXml(Save(document)).Descendants(Ns.W + "del"));

        Assert.Equal(Ns.W + "ins", deletion.Parent!.Name);
        Assert.Equal("gone", deletion.Value);
    }

    [Fact]
    public void ARubyInsideARubyLoads()
    {
        Document document = Load("""
            <w:p><w:r><w:ruby><w:rubyPr/><w:rt/><w:rubyBase><w:r><w:ruby><w:rubyPr/><w:rt/><w:rubyBase><w:r><w:t>a</w:t></w:r></w:rubyBase></w:ruby></w:r></w:rubyBase></w:ruby></w:r></w:p>
            """);

        Assert.Equal("a", Assert.Single(document.Descendants<Ruby>()).GetText().Trim());
    }

    [Fact]
    public void CommentsThatAnswerEachOtherDoNotFormACircle()
    {
        Document document = CircularComments();

        Comment[] comments = [.. document.Descendants<Comment>()];
        Assert.Single(comments, c => c.ParentId is not null);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task TheCommentPaneEndsOnRepliesSetInACircle()
    {
        Document document = CircularComments();
        Comment[] comments = [.. document.Descendants<Comment>()];
        comments[1].ParentId = comments[2].Id;
        comments[2].ParentId = comments[1].Id;

        Task export = Task.Run(() => document.SaveAsPdf(new MemoryStream(), new PdfExportOptions { Comments = PdfCommentMode.Margin }), TestContext.Current.CancellationToken);

        await export.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void AnObjectFromAnotherFormatIsSavedAsItsPicture()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        ImageData image = new(Png(1), "image/png");
        paragraph.Inlines.Add(new Island(document, IslandKind.OleObject, "rtf", "{}") { Fallback = image, Width = 36, Height = 18 });
        paragraph.Inlines.Add(new Island(document, IslandKind.OleObject, "rtf", "{}") { Width = 36, Height = 18 });
        document.Sections[0].Body.Blocks.Add(new BlockIsland(document, "html", "<hr>"));

        MemoryStream saved = new();
        IReadOnlyList<ConversionWarning> warnings = DocxFormat.Save(document, saved);

        saved.Position = 0;
        Picture picture = Assert.Single(DocxFormat.Load(saved).Descendants<Picture>());
        Assert.Equal((36.0, 18.0), (picture.Width, picture.Height));
        Assert.Equal(2, warnings.Where(w => w.Kind == ConversionWarningKind.DrawingDropped).Sum(w => w.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TextBoxesInsideTextBoxesAreWrittenOncePerBox(bool edit)
    {
        Document document = Load(NestedBoxes(14, "innermost"));
        if (edit)
        {
            document.Descendants<Run>().Single(r => r.Text == "innermost").Text = "rewritten";
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[] saved = Save(document);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Twice for the innermost box, which has a branch to copy into.
        int written = MainXml(saved).Descendants(Ns.W + "t").Count(t => t.Value is "innermost" or "rewritten");
        Assert.InRange(written, 1, 2);
        Assert.True(allocated < 8_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void SavingManyCommentsReadsTheirRepliesPartOnce()
    {
        const int count = 200;
        string body = "<w:p>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<w:r><w:commentReference w:id=\"{i}\"/></w:r>")) + "</w:p>";
        string comments = string.Concat(Enumerable.Range(0, count).Select(i => $"<w:comment w:id=\"{i}\" w:author=\"a\"><w:p w14:paraId=\"{i + 1:X8}\"/></w:comment>"));
        string extended = string.Concat(Enumerable.Range(0, count).Select(i => $"<w15:commentEx w15:paraId=\"{i + 1:X8}\" w15:done=\"1\"/>"));
        Document document = Load(body, parts:
        [
            ("comments.xml", "comments", WordType + "comments+xml", $"<w:comments {Namespaces}>{comments}</w:comments>"),
            ("commentsExtended.xml", "http://schemas.microsoft.com/office/2011/relationships/commentsExtended", WordType + "commentsExtended+xml", $"<w15:commentsEx {Namespaces}>{extended}</w15:commentsEx>"),
        ]);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Save(document);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 8_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void AChangedHeaderLeavesNoPartWithItsOldText()
    {
        const string sectPr = "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"rIdH\"/></w:sectPr>";
        Document document = Load("<w:p/>" + sectPr,
            parts: [("header1.xml", "header", WordType + "header+xml", $"<w:hdr {Namespaces}><w:p><w:r><w:t>confidential</w:t></w:r></w:p></w:hdr>")], ids: ["rIdH"]);
        document.Sections[0].HeadersFooters.Single().Blocks.OfType<Paragraph>().Single().Runs.Single().Text = "public";

        using ZipArchive zip = new(new MemoryStream(Save(document)));

        ZipArchiveEntry header = Assert.Single(zip.Entries, e => e.FullName.StartsWith("word/header", StringComparison.Ordinal));
        using StreamReader reader = new(header.Open());
        Assert.Contains("public", reader.ReadToEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void SavingManyPicturesDoesNotSearchTheirNamesAgainForEach()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        for (int i = 0; i < 1000; i++)
        {
            paragraph.Inlines.Add(new Picture(document, new ImageData(Png(i), "image/png"), 1, 1));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Save(document);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 40_000_000, $"{allocated:N0} bytes allocated");
    }

    [Theory]
    [InlineData("cell")]
    [InlineData("header")]
    public void AnEmptiedCellOrHeaderIsSavedWithAParagraph(string what)
    {
        Document document = Load("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc></w:tr></w:tbl><w:p/><w:sectPr><w:headerReference w:type=\"default\" r:id=\"rIdH\"/></w:sectPr>",
            parts: [("header1.xml", "header", WordType + "header+xml", $"<w:hdr {Namespaces}><w:p/></w:hdr>")], ids: ["rIdH"]);
        if (what == "cell")
        {
            document.Sections[0].Body.Tables.Single().Rows[0].Cells[0].Blocks.Clear();
        }
        else
        {
            document.Sections[0].HeadersFooters.Single().Blocks.Clear();
        }

        byte[] saved = Save(document);

        Assert.Single(MainXml(saved).Descendants(Ns.W + "tc").Single().Elements(Ns.W + "p"));
        using ZipArchive zip = new(new MemoryStream(saved));
        using Stream header = zip.Entries.Single(e => e.FullName.StartsWith("word/header", StringComparison.Ordinal)).Open();
        Assert.Single(XDocument.Load(header).Root!.Elements(Ns.W + "p"));
    }

    [Fact]
    public void ANewReplyTakesAParagraphIdNoOtherParagraphHas()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("text");
        Comment comment = new(document, "A");
        paragraph.Inlines.Add(comment);
        comment.AddParagraph("note");
        comment.Done = true;
        document = DocxFormat.Load(new MemoryStream(Save(document)));
        document.Descendants<Comment>().Single().AddReply("B", "ok");

        document = DocxFormat.Load(new MemoryStream(Save(document)));

        Comment[] comments = [.. document.Descendants<Comment>()];
        Assert.Equal(comments[0].Id, comments.Single(c => c.Author == "B").ParentId);
    }

    private static Document CircularComments()
    {
        string body = "<w:p>" + string.Concat(Enumerable.Range(0, 3).Select(i => $"<w:commentRangeStart w:id=\"{i}\"/><w:r><w:t>x</w:t></w:r><w:commentRangeEnd w:id=\"{i}\"/><w:r><w:commentReference w:id=\"{i}\"/></w:r>")) + "</w:p>";
        string comments = string.Concat(Enumerable.Range(0, 3).Select(i => $"<w:comment w:id=\"{i}\" w:author=\"a\"><w:p w14:paraId=\"{i + 1:X8}\"/></w:comment>"));
        const string extended = "<w15:commentEx w15:paraId=\"00000002\" w15:paraIdParent=\"00000003\"/><w15:commentEx w15:paraId=\"00000003\" w15:paraIdParent=\"00000002\"/>";
        return Load(body, parts:
        [
            ("comments.xml", "comments", WordType + "comments+xml", $"<w:comments {Namespaces}>{comments}</w:comments>"),
            ("commentsExtended.xml", "http://schemas.microsoft.com/office/2011/relationships/commentsExtended", WordType + "commentsExtended+xml", $"<w15:commentsEx {Namespaces}>{extended}</w15:commentsEx>"),
        ]);
    }

    [Fact]
    public void AnEditedNestedBoxWithTwoBoxesInItsFallbackIsSaved()
    {
        const string Box = "<v:rect style=\"width:9pt;height:9pt\"><v:textbox><w:txbxContent>";
        const string End = "</w:txbxContent></v:textbox></v:rect>";
        string body = "<w:p><w:r><mc:AlternateContent><mc:Choice Requires=\"v\"><w:pict>" + Box + NestedBoxes(1, "inner") + End
            + "</w:pict></mc:Choice><mc:Fallback><w:pict>" + Box + End + Box + End + "</w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>";
        Document document = Load(body);
        document.Descendants<Run>().Single(r => r.Text == "inner").Text = "changed";

        Document saved = DocxFormat.Load(new MemoryStream(Save(document)));

        Assert.Single(saved.Descendants<Run>(), r => r.Text == "changed");
    }

    private static string NestedBoxes(int depth, string text)
    {
        string inner = $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";
        for (int i = 0; i < depth; i++)
        {
            inner = "<w:p><w:r><mc:AlternateContent><mc:Choice Requires=\"v\"><w:pict><v:rect style=\"width:9pt;height:9pt\"><v:textbox><w:txbxContent>" + inner
                + "</w:txbxContent></v:textbox></v:rect></w:pict></mc:Choice><mc:Fallback><w:pict><v:rect style=\"width:9pt;height:9pt\"><v:textbox><w:txbxContent/></v:textbox></v:rect></w:pict></mc:Fallback></mc:AlternateContent></w:r></w:p>";
        }

        return inner;
    }

    /// <summary>The start of a PNG file, different for each seed: the writer keeps a picture's bytes as they are.</summary>
    private static byte[] Png(int seed) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, (byte)seed, (byte)(seed >> 8)];

    private static byte[] Save(Document document)
    {
        MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        return stream.ToArray();
    }

    private static XElement MainXml(byte[] package)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        using Stream main = zip.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(main).Root!;
    }

    /// <summary>A document with this body, loaded from a package with the parts given.</summary>
    private static Document Load(
        string body,
        (string Name, string Type, string ContentType, string Xml)[]? parts = null,
        string[]? ids = null,
        (string Name, string ContentType, byte[] Data)[]? binary = null,
        (string Id, string Type, string Target)[]? relationships = null,
        (string Source, string Id, string Type, string Target)[]? partRelationships = null,
        long? limit = null)
    {
        static string Type(string type) => type.StartsWith("http", StringComparison.Ordinal) ? type : RelationshipBase + type;

        OpcPackageWriter writer = new();
        writer.AddPart("/word/document.xml", WordType + "document.main+xml", Encoding.UTF8.GetBytes($"<w:document {Namespaces}><w:body>{body}</w:body></w:document>"));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        for (int i = 0; i < (parts?.Length ?? 0); i++)
        {
            (string name, string type, string contentType, string xml) = parts![i];
            writer.AddPart("/word/" + name, contentType, Encoding.UTF8.GetBytes(xml));
            writer.AddRelationship("/word/document.xml", ids is not null && i < ids.Length ? ids[i] : "rIdPart" + i, Type(type), name);
        }

        foreach ((string name, string contentType, byte[] data) in binary ?? [])
        {
            writer.AddPart("/word/" + name, contentType, data);
        }

        foreach ((string id, string type, string target) in relationships ?? [])
        {
            writer.AddRelationship("/word/document.xml", id, Type(type), target);
        }

        foreach ((string source, string id, string type, string target) in partRelationships ?? [])
        {
            writer.AddRelationship(source, id, Type(type), target);
        }

        MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        DocumentLimits limits = limit is long total ? new DocumentLimits { MaxTotalSize = total } : new DocumentLimits();
        return DocxFormat.Load(stream, new DocxLoadOptions { Limits = limits });
    }
}
