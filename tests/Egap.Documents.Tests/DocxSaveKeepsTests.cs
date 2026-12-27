using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Docx;
using Egap.Documents.Layout;
using Egap.Documents.Office;

namespace Egap.Documents.Tests;

/// <summary>What a loaded DOCX keeps, changes and drops when it is saved again, and what a new one holds.</summary>
public class DocxSaveKeepsTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" "
        + "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" "
        + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" "
        + "xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\" "
        + "xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\" "
        + "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\"";

    private const string WordType = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
    private const string Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    [Theory]
    [InlineData("<w:bookmarkEnd w:id=\"7\"/>", "")]
    [InlineData("", "<w:bookmarkEnd w:id=\"7\"/>")]
    public void AMarkBetweenTableRowsIsWrittenOnce(string between, string last)
    {
        string table = "<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"4000\"/></w:tblGrid><w:tr><w:tc><w:p><w:r><w:t>first</w:t></w:r></w:p></w:tc></w:tr>"
            + between + "<w:tr><w:tc><w:p><w:r><w:t>second</w:t></w:r></w:p></w:tc></w:tr>" + last + "</w:tbl>";
        Document document = Load("<w:p><w:bookmarkStart w:id=\"7\" w:name=\"a\"/><w:r><w:t>x</w:t></w:r></w:p>" + table + "<w:p><w:r><w:t>after</w:t></w:r></w:p>");
        document.Descendants<Run>().Single(r => r.Text == "after").Text = "changed";

        XElement body = MainPart(Save(document));

        Assert.Single(body.Descendants(W + "bookmarkEnd"));
    }

    [Fact]
    public void ABookmarkBetweenBlocksCanBeRenamedAndRemoved()
    {
        const string Body = "<w:bookmarkStart w:id=\"1\" w:name=\"old\"/><w:p><w:r><w:t>x</w:t></w:r></w:p><w:bookmarkEnd w:id=\"1\"/><w:p/>";

        Document renamed = Load(Body);
        renamed.Descendants<BookmarkStart>().Single().Name = "new";
        Assert.Equal("new", (string?)MainPart(Save(renamed)).Descendants(W + "bookmarkStart").Single().Attribute(W + "name"));

        Document removed = Load(Body);
        removed.Descendants<BookmarkStart>().Single().Remove();
        removed.Descendants<BookmarkEnd>().Single().Remove();
        XElement body = MainPart(Save(removed));
        Assert.Empty(body.Descendants(W + "bookmarkStart"));
        Assert.Empty(body.Descendants(W + "bookmarkEnd"));
    }

    [Fact]
    public void TheCodeOfAFieldAroundAnotherStaysFieldCode()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph first = body.AddParagraph();
        foreach (Inline inline in (Inline[])[new FieldStart(document), new Run(document, " IF "), new FieldStart(document), new Run(document, " PAGE "),
            new FieldEnd(document), new Run(document, " = 1 ")])
        {
            first.Inlines.Add(inline);
        }

        Paragraph second = body.AddParagraph();
        foreach (Inline inline in (Inline[])[new Run(document, "\"a\" "), new FieldSeparator(document), new Run(document, "a"), new FieldEnd(document)])
        {
            second.Inlines.Add(inline);
        }

        XElement written = MainPart(Save(document));

        Assert.Equal([" IF ", " PAGE ", " = 1 ", "\"a\" "], written.Descendants(W + "instrText").Select(e => e.Value));
        Assert.Equal(["a"], written.Descendants(W + "t").Select(e => e.Value));
    }

    [Fact]
    public void ASymbolGivenOtherTextIsWrittenAsThatText()
    {
        Document document = Load("<w:p><w:r><w:sym w:font=\"Wingdings\" w:char=\"F0FC\"/></w:r></w:p>");
        document.Descendants<Run>().Single().Text = "x";

        XElement body = MainPart(Save(document));

        Assert.Empty(body.Descendants(W + "sym"));
        Assert.Equal("x", body.Descendants(W + "t").Single().Value);
    }

    private const string DropDown = "<w:sdt><w:sdtPr><w:dropDownList><w:listItem w:displayText=\"One\" w:value=\"1\"/></w:dropDownList></w:sdtPr>"
        + "<w:sdtContent><w:p><w:r><w:t>One</w:t></w:r></w:p></w:sdtContent></w:sdt>";

    [Fact]
    public void ChangedListItemsAreSavedAndKeptOnesKeepTheirValues()
    {
        Document document = Load(DropDown);
        document.Descendants<ContentControl>().Single().Properties.Items = ["One", "Two"];

        XElement list = MainPart(Save(document)).Descendants(W + "dropDownList").Single();

        Assert.Equal(["One:1", "Two:Two"], list.Elements(W + "listItem").Select(e => (string)e.Attribute(W + "displayText")! + ":" + (string)e.Attribute(W + "value")!));
    }

    [Fact]
    public void AChangedControlKindIsSaved()
    {
        Document document = Load(DropDown);
        document.Descendants<ContentControl>().Single().Properties.Kind = ContentControlKind.PlainText;

        XElement properties = MainPart(Save(document)).Descendants(W + "sdtPr").Single();

        Assert.Empty(properties.Elements(W + "dropDownList"));
        Assert.Single(properties.Elements(W + "text"));
    }

    [Fact]
    public void AMultiLineControlStaysMultiLineAfterAnEdit()
    {
        Document document = Load("<w:p><w:sdt><w:sdtPr><w:text w:multiLine=\"1\"/></w:sdtPr><w:sdtContent><w:r><w:t>a</w:t></w:r></w:sdtContent></w:sdt></w:p>");
        document.Descendants<Run>().Single().Text = "b";

        XElement text = MainPart(Save(document)).Descendants(W + "text").Single();

        Assert.Equal("1", (string?)text.Attribute(W + "multiLine"));
    }

    [Fact]
    public void AnEquationFromRtfIsSavedAsAnEquation()
    {
        Document document = RtfFormat.Parse(@"{\rtf1\ansi x {\mmath{\*\moMath{\mf{\mnum{\mr a}}{\mden{\mr b}}}}} y\par}");

        XElement body = MainPart(Save(document));

        Assert.Single(body.Descendants(M + "f"));
    }

    [Fact]
    public void AKeptRunElementStaysInItsRunWhenImported()
    {
        Document source = Load("<w:p><w:r><w:fldData>AA==</w:fldData></w:r><w:r><w:t>x</w:t></w:r></w:p>");
        Document target = new();
        target.AddSection().Body.Blocks.Add((Block)target.Import(source.Sections[0].Body.Blocks[0]));

        XElement data = MainPart(Save(target)).Descendants(W + "fldData").Single();

        Assert.Equal(W + "r", data.Parent!.Name);
    }

    [Fact]
    public void AShapesThemeTintIsSavedAndReadBack()
    {
        Document document = new();
        DocumentColor fill = DocumentColor.FromTheme(ThemeColor.Accent1, tint: 0.4);
        document.AddSection().Body.AddParagraph().Inlines.Add(new Shape(document, ShapeKind.Rectangle, 40, 40) { Fill = fill });

        Document loaded = DocxFormat.Load(new MemoryStream(Save(document)));

        DocumentColor read = loaded.Descendants<Shape>().Single().Fill!.Value;
        Assert.Equal(fill.Theme, read.Theme);
        Assert.Equal(0.4, read.Tint, 3);
    }

    [Fact]
    public void AChangedCommentDateIsSaved()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("x").Inlines.Add(new Comment(document, "Ann")).AddParagraph("note");
        Document loaded = DocxFormat.Load(new MemoryStream(Save(document)));
        DateTimeOffset date = new(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
        loaded.Descendants<Comment>().Single().Date = date;

        Document again = DocxFormat.Load(new MemoryStream(Save(loaded)));

        Assert.Equal(date, again.Descendants<Comment>().Single().Date);
    }

    [Fact]
    public void ACustomNumberFormatStaysAfterAStyleChange()
    {
        const string Numbering = "<w:numbering " + Namespaces + "><w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\">"
            + "<mc:AlternateContent><mc:Choice Requires=\"w14\"><w:numFmt w:val=\"custom\" w:format=\"001, 002, 003, ...\"/></mc:Choice>"
            + "<mc:Fallback><w:numFmt w:val=\"decimal\"/></mc:Fallback></mc:AlternateContent><w:lvlText w:val=\"%1\"/></w:lvl></w:abstractNum>"
            + "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>";
        Document document = Load("<w:p/>", [("/word/numbering.xml", WordType + "numbering+xml", Numbering, Relationships + "numbering")]);
        document.Styles.DefaultRunFormat.Size = 13;

        XElement numbering = Part(Save(document), "word/numbering.xml");

        Assert.Contains(numbering.Descendants(W + "numFmt"), f => (string?)f.Attribute(W + "format") == "001, 002, 003, ...");
    }

    [Fact]
    public void AFormatTheModelHasNotIsReportedAndKept()
    {
        const string Body = "<w:p/><w:sectPr><w:pgNumType w:fmt=\"numberInDash\"/></w:sectPr>";
        Document document = DocxFormat.Load(new MemoryStream(Package(Body)), out IReadOnlyList<ConversionWarning> warnings);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.LayoutApproximated);

        document.Sections[0].PageSetup.MarginLeft = 90;
        XElement page = MainPart(Save(document)).Descendants(W + "pgNumType").Single();

        Assert.Equal("numberInDash", (string?)page.Attribute(W + "fmt"));
    }

    private const string FontTable = "<w:fonts " + Namespaces + "><w:font w:name=\"Calibri\"><w:family w:val=\"swiss\"/></w:font></w:fonts>";

    [Fact]
    public void FontsAddedToAndRemovedFromALoadedFileAreSaved()
    {
        Document document = Load("<w:p/>", [("/word/fontTable.xml", WordType + "fontTable+xml", FontTable, Relationships + "fontTable")]);
        byte[] font = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        document.EmbeddedFonts.Add(new EmbeddedFont("Fancy", Bold: false, Italic: false, font));

        Document added = DocxFormat.Load(new MemoryStream(Save(document)));
        Assert.Equal(font, Assert.Single(added.EmbeddedFonts).Data.ToArray());

        added.EmbeddedFonts.Clear();
        byte[] saved = Save(added);
        Assert.Empty(DocxFormat.Load(new MemoryStream(saved)).EmbeddedFonts);
        Assert.DoesNotContain(Names(saved), n => n.EndsWith(".odttf", StringComparison.Ordinal));
    }

    [Fact]
    public void AFamilysFontsAreWrittenOncePerFaceInOrder()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("x");
        byte[] font = [.. Enumerable.Range(0, 64).Select(i => (byte)i)];
        document.EmbeddedFonts.Add(new EmbeddedFont("Fancy", Bold: true, Italic: false, font));
        document.EmbeddedFonts.Add(new EmbeddedFont("Fancy", Bold: false, Italic: false, font));
        document.EmbeddedFonts.Add(new EmbeddedFont("Fancy", Bold: false, Italic: false, (byte[])font.Clone()));

        XElement table = Part(Save(document), "word/fontTable.xml");

        Assert.Equal(["embedRegular", "embedBold"], table.Element(W + "font")!.Elements().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void ARemovedPictureLeavesTheFile()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        builder.Write("text");
        builder.CurrentParagraph.Inlines.Add(new Picture(document, ImageData.FromBytes(Png()), 10, 10));
        Document loaded = DocxFormat.Load(new MemoryStream(Save(document)));
        Assert.Contains(Names(Save(loaded)), n => n.StartsWith("word/media/", StringComparison.Ordinal));
        loaded.Descendants<Picture>().Single().Remove();

        byte[] saved = Save(loaded);

        Assert.DoesNotContain(Names(saved), n => n.StartsWith("word/media/", StringComparison.Ordinal));
        Assert.DoesNotContain(Part(saved, "word/_rels/document.xml.rels").Elements(), e => ((string)e.Attribute("Type")!).EndsWith("/image", StringComparison.Ordinal));
    }

    [Fact]
    public void NewIdsStayPositiveWhenTheFileUsesTheLargest()
    {
        const string Body = "<w:p><w:r><w:drawing><wp:inline><wp:extent cx=\"100\" cy=\"100\"/><wp:docPr id=\"4294967295\" name=\"a\"/></wp:inline></w:drawing></w:r></w:p>"
            + "<w:p><w:ins w:id=\"2147483647\" w:author=\"a\"><w:r><w:t>y</w:t></w:r></w:ins></w:p>";
        Document document = Load(Body);
        Paragraph added = document.Sections[0].Body.AddParagraph();
        added.Inlines.Add(new Picture(document, ImageData.FromBytes(Png()), 10, 10));
        added.Inlines.Add(new Run(document, "z") { Revision = new Revision(RevisionKind.Insertion, "b") });

        XElement body = MainPart(Save(document));

        Assert.All(body.Descendants(Wp + "docPr"), e => Assert.True(long.Parse((string)e.Attribute("id")!, System.Globalization.CultureInfo.InvariantCulture) > 0));
        Assert.All(body.Descendants(W + "ins"), e => Assert.True(long.Parse((string)e.Attribute(W + "id")!, System.Globalization.CultureInfo.InvariantCulture) > 0));
    }

    [Fact]
    public void ANewHeaderIsFoundWhenTheMainPartIsElsewhere()
    {
        OpcPackageWriter writer = new();
        writer.AddXmlPart("/docs/main.xml", WordType + "document.main+xml", XDocument.Parse("<w:document " + Namespaces + "><w:body><w:p/></w:body></w:document>"));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "docs/main.xml");
        using MemoryStream stream = new();
        writer.Save(stream);
        Document document = DocxFormat.Load(new MemoryStream(stream.ToArray()));
        document.Sections[0].HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph("head");

        Document loaded = DocxFormat.Load(new MemoryStream(Save(document)));

        Assert.Equal("head", loaded.Sections[0].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.GetText().Trim());
    }

    [Fact]
    public void AnImportedChunkKeepsItsRelationship()
    {
        Document source = DocxFormat.Load(new MemoryStream(Package("<w:altChunk r:id=\"rId5\"/><w:p/>",
            [("/word/chunk.html", "text/html", "<html><body><p>chunk</p></body></html>", Relationships + "aFChunk")], firstId: 5)),
            new DocxLoadOptions { Limits = new DocumentLimits() });
        if (source.Sections[0].Body.Blocks[0] is not BlockIsland island)
        {
            return;
        }

        Document target = new();
        target.AddSection().Body.Blocks.Add((Block)target.Import(island));

        byte[] saved = Save(target);

        string? id = (string?)MainPart(saved).Descendants(W + "altChunk").Single().Attribute(R + "id");
        XElement relationship = Part(saved, "word/_rels/document.xml.rels").Elements().Single(e => (string?)e.Attribute("Id") == id);
        Assert.EndsWith("/aFChunk", (string)relationship.Attribute("Type")!, StringComparison.Ordinal);
    }

    [Fact]
    public void PartNamesAreWrittenEscaped()
    {
        byte[] package = Package("<w:p/>", [("/word/media/my image.png", "image/png", "x", "urn:test:kept")]);

        byte[] saved = Save(DocxFormat.Load(new MemoryStream(package)));

        Assert.Contains("word/media/my%20image.png", Names(saved));
        Assert.DoesNotContain(Part(saved, "[Content_Types].xml").Elements(), e => ((string?)e.Attribute("PartName"))?.Contains(' ', StringComparison.Ordinal) == true);
    }

    [Fact]
    public void ARelationshipIsFoundByIdAmongMany()
    {
        OpcPackageWriter writer = new();
        writer.AddPart("/a.xml", "application/xml", "<a/>"u8.ToArray());
        for (int i = 0; i < 40; i++)
        {
            writer.AddRelationship("/a.xml", "rId" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), "t", "b.xml");
        }

        writer.AddRelationship("/a.xml", "rId3", "second", "c.xml");
        using MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        OpcPart part = OpcPackage.Read(stream, new DocumentLimits()).GetPart("/a.xml")!;

        Assert.Equal("t", part.GetRelationship("rId3")!.Type);
        Assert.NotNull(part.GetRelationship("rId39"));
        Assert.Null(part.GetRelationship("rId40"));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyRelationshipsOfOnePartAreFoundInTime()
    {
        OpcPackageWriter writer = new();
        writer.AddPart("/a.xml", "application/xml", "<a/>"u8.ToArray());
        string[] ids = [.. Enumerable.Range(0, 100_000).Select(i => "rId" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        foreach (string id in ids)
        {
            writer.AddRelationship("/a.xml", id, "t", "b.xml");
        }

        using MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        OpcPart part = OpcPackage.Read(stream, new DocumentLimits()).GetPart("/a.xml")!;
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.All(ids, id => Assert.NotNull(part.GetRelationship(id)));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Fact]
    public void ALinkedStyleOfAListLevelIsKeptByAClone()
    {
        Document document = new();
        ParagraphStyle style = document.Styles.AddParagraphStyle("Mine");
        document.Lists.AddNumbered().Definition.Levels[0].LinkedStyle = style;

        Document copy = (Document)document.Clone();

        Assert.Same(copy.Styles["Mine"], copy.Lists.Definitions[0].Levels[0].LinkedStyle);
    }

    [Theory]
    [InlineData("<w:footnotePr><w:numRestart w:val=\"eachSect\"/></w:footnotePr>", null, "1", "1")]
    [InlineData(null, "<w:footnotePr><w:numFmt w:val=\"upperRoman\"/></w:footnotePr>", "I", "2")]
    public void NoteNumbersFollowTheSectionsSettings(string? settings, string? section, string first, string second)
    {
        const string Footnotes = "<w:footnotes " + Namespaces + "><w:footnote w:id=\"1\"><w:p/></w:footnote><w:footnote w:id=\"2\"><w:p/></w:footnote></w:footnotes>";
        string body = "<w:p><w:pPr><w:sectPr>" + section + "</w:sectPr></w:pPr><w:r><w:footnoteReference w:id=\"1\"/></w:r></w:p>"
            + "<w:p><w:r><w:footnoteReference w:id=\"2\"/></w:r></w:p>";
        Document document = Load(body, [
            ("/word/footnotes.xml", WordType + "footnotes+xml", Footnotes, Relationships + "footnotes"),
            ("/word/settings.xml", WordType + "settings+xml", "<w:settings " + Namespaces + ">" + settings + "</w:settings>", Relationships + "settings")]);

        Assert.Equal([first, second], document.Descendants<Footnote>().Select(f => f.Mark));
    }

    [Fact]
    public void ANoteWithAMarkOfItsOwnGetsNoAutomaticNumberAndShowsItsMarkOnce()
    {
        const string Footnotes = "<w:footnotes " + Namespaces + "><w:footnote w:id=\"1\"><w:p><w:r><w:t>* text</w:t></w:r></w:p></w:footnote></w:footnotes>";
        Document document = Load("<w:p><w:r><w:t>body</w:t></w:r><w:r><w:footnoteReference w:id=\"1\" w:customMarkFollows=\"1\"/><w:t>*</w:t></w:r></w:p>", [
            ("/word/footnotes.xml", WordType + "footnotes+xml", Footnotes, Relationships + "footnotes")]);
        LayoutOptions options = new() { Fonts = new FontSettings { UseSystemFonts = false } };
        Assert.Contains(document.Layout(options).Pages[0].Boxes.OfType<AreaBox>().SelectMany(a => a.Descendants().OfType<LineBox>()), l => l.Text == "* text");

        document.Descendants<Run>().Single(r => r.Text == "* text").Text = "* more";

        Assert.DoesNotContain(Part(Save(document), "word/footnotes.xml").Descendants(), e => e.Name.LocalName == "footnoteRef");
    }

    [Fact]
    public void ADocumentIsSavedOverAFileAReaderThatSharesItHolds()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".docx");
        try
        {
            Document document = new();
            document.AddSection().Body.AddParagraph("first");
            document.Save(path);
            document.Descendants<Run>().Single().Text = "second";
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                document.Save(path);
            }

            Assert.Equal("second", Document.Load(path).Descendants<Run>().Single().Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AFlexRowOfMoreItemsThanATableRowHoldsGoesOnInTheNext()
    {
        Document document = new();
        FlexContainer flex = document.AddSection().Body.Blocks.Add(new FlexContainer(document));
        for (int i = 0; i < 100; i++)
        {
            flex.AddItem("item " + i);
        }

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Descendants<Table>().Single();

        Assert.All(table.Rows, row => Assert.InRange(row.Cells.Count, 1, 63));
        Assert.Equal(Enumerable.Range(0, 100).Select(i => "item " + i), table.Rows.SelectMany(r => r.Cells).Select(c => c.GetText().Trim()));
    }

    [Fact]
    public void BuiltInStylesAreFoundByNameAndByDefault()
    {
        Document document = Load("<w:p/>", [("/word/styles.xml", WordType + "styles+xml", "<w:styles " + Namespaces + ">"
            + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Standard\"><w:name w:val=\"Normal\"/></w:style>"
            + "<w:style w:type=\"paragraph\" w:styleId=\"berschrift1\"><w:name w:val=\"heading 1\"/></w:style></w:styles>", Relationships + "styles")]);
        int count = document.Styles.Count;

        Assert.Equal("berschrift1", document.Styles.AddBuiltIn(BuiltInStyle.Heading1).Id);
        Assert.Equal("Standard", document.Styles.AddBuiltIn(BuiltInStyle.Normal).Id);
        Assert.Equal(count, document.Styles.Count);
    }

    [Theory]
    [InlineData(BuiltInStyle.Caption)]
    [InlineData(BuiltInStyle.Title)]
    [InlineData(BuiltInStyle.Header)]
    [InlineData(BuiltInStyle.FootnoteText)]
    [InlineData(BuiltInStyle.TableGrid)]
    public void BuiltInStylesSaySingleSpacingIsAMultiple(BuiltInStyle builtIn)
    {
        Style style = new Document().Styles.AddBuiltIn(builtIn);

        ParagraphFormat format = style is TableStyle table ? table.ParagraphFormat : ((ParagraphStyle)style).ParagraphFormat;

        Assert.Equal(LineSpacingRule.Multiple, format.LineSpacingRule);
    }

    [Fact]
    public void AClonedThemeKeepsItsFormatScheme()
    {
        Document document = DocxFormat.Load(new MemoryStream(Save(new Document())));

        Theme copy = ((Document)document.Clone()).Theme;

        Assert.NotNull(document.Theme.FormatScheme);
        Assert.Same(document.Theme.FormatScheme, copy.FormatScheme);
    }

    [Fact]
    public void ALongChainOfStylesStillRefusesALoop()
    {
        Document document = new();
        ParagraphStyle[] styles = [.. Enumerable.Range(0, 50).Select(i => document.Styles.AddParagraphStyle("s" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))];
        for (int i = 1; i < styles.Length; i++)
        {
            styles[i].BasedOn = styles[i - 1];
        }

        Assert.Throws<ArgumentException>(() => styles[0].BasedOn = styles[^1]);
        Assert.Throws<ArgumentException>(() => styles[5].BasedOn = styles[5]);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyStylesInOneChainLoadInTime()
    {
        StringBuilder styles = new("<w:styles " + Namespaces + ">");
        for (int i = 0; i < 40_000; i++)
        {
            styles.Append(System.Globalization.CultureInfo.InvariantCulture, $"<w:style w:type=\"paragraph\" w:styleId=\"s{i}\"><w:name w:val=\"s{i}\"/><w:basedOn w:val=\"s{i - 1}\"/></w:style>");
        }

        styles.Append("</w:styles>");
        byte[] package = Package("<w:p/>", [("/word/styles.xml", WordType + "styles+xml", styles.ToString(), Relationships + "styles")]);
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();

        Document document = DocxFormat.Load(new MemoryStream(package));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), watch.Elapsed.ToString());
        Assert.Equal("s0", document.Styles["s1"]!.BasedOn!.Id);
    }

    [Theory]
    [InlineData("1e999%")]
    [InlineData("Infinity%")]
    public void ATableWidthBeyondAnyNumberIsNotTaken(string width)
    {
        Document document = Load("<w:tbl><w:tblPr><w:tblW w:type=\"pct\" w:w=\"" + width + "\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"100\"/></w:tblGrid>"
            + "<w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl><w:p/>");

        TableWidth? read = document.Sections[0].Body.Tables.Single().Format.Width;

        Assert.True(read is null || double.IsFinite(read.Value.Value));
    }

    [Fact]
    public void AChangedIndentDropsTheCharacterCountThatWouldOverrideIt()
    {
        Document document = Load("<w:p><w:pPr><w:spacing w:beforeLines=\"100\" w:before=\"240\"/><w:ind w:firstLineChars=\"200\" w:firstLine=\"480\" w:leftChars=\"100\" w:left=\"240\"/></w:pPr><w:r><w:t>x</w:t></w:r></w:p>");
        Paragraph paragraph = document.Sections[0].Body.Paragraphs.First();
        paragraph.Format.FirstLineIndent = 72;
        paragraph.Format.SpaceBefore = 30;

        XElement body = MainPart(Save(document));
        XElement indent = body.Descendants(W + "ind").Single();
        XElement spacing = body.Descendants(W + "spacing").Single();

        Assert.Null(indent.Attribute(W + "firstLineChars"));
        Assert.Equal("100", (string?)indent.Attribute(W + "leftChars"));
        Assert.Null(spacing.Attribute(W + "beforeLines"));
    }

    [Theory]
    [InlineData(33, "pct35")]
    [InlineData(37.5, "pct37")]
    [InlineData(1, "clear")]
    [InlineData(99, "solid")]
    public void PercentShadingIsOneOfWordsShades(double percent, string written)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("x");
        paragraph.Format.Shading = new Shading(ShadingPattern.Percent, DocumentColor.Auto, DocumentColor.Auto, percent);

        XElement shade = MainPart(Save(document)).Descendants(W + "shd").Single();

        Assert.Equal(written, (string?)shade.Attribute(W + "val"));
    }

    [Fact]
    public void ANestedRowOfItemsStaysInsideItsCell()
    {
        Document document = new();
        FlexContainer outer = document.AddSection().Body.Blocks.Add(new FlexContainer(document));
        FlexContainer inner = outer.AddItem().Blocks.Add(new FlexContainer(document));
        inner.AddItem("a");
        inner.AddItem("b");
        outer.AddItem("c");

        Table table = DocxFormat.Load(new MemoryStream(Save(document))).Sections[0].Body.Tables.Single();
        Table nested = table.Rows[0].Cells[0].Blocks.OfType<Table>().Single();

        Assert.True(nested.Grid!.Sum() <= table.Grid![0] + 0.1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyContainerIsATableWithACell(bool gridContainer)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        if (gridContainer)
        {
            body.Blocks.Add(new GridContainer(document));
        }
        else
        {
            body.Blocks.Add(new FlexContainer(document));
        }

        XElement written = MainPart(Save(document));

        Assert.All(written.Descendants(W + "tbl"), t => Assert.NotEmpty(t.Elements(W + "tr")));
        Assert.All(written.Descendants(W + "tr"), r => Assert.NotEmpty(r.Elements(W + "tc")));
        Assert.Single(written.Descendants(W + "tbl"));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void AGridItemInsideAnothersSpanKeepsItsContent(int row, int column)
    {
        Document document = new();
        GridContainer grid = document.AddSection().Body.Blocks.Add(new GridContainer(document));
        GridItem wide = grid.AddItem("AAA");
        (wide.Row, wide.Column, wide.ColumnSpan, wide.RowSpan) = (1, 1, 2, 2);
        GridItem inside = grid.AddItem("BBB");
        (inside.Row, inside.Column) = (row, column);

        string text = DocxFormat.Load(new MemoryStream(Save(document))).GetText();

        Assert.Contains("AAA", text, StringComparison.Ordinal);
        Assert.Contains("BBB", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACopiedSmartArtKeepsItsStoredDrawing()
    {
        Document document = new();
        Island island = new(document, IslandKind.SmartArt, "docx", "<a/>");
        document.AddSection().Body.AddParagraph().Inlines.Add(island);
        XNamespace dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
        DocxDrawings.KeepDiagram(island, new XElement(dsp + "drawing", new XElement(dsp + "spTree")), images: null);

        Document copy = (Document)document.Clone();

        Assert.NotNull(DocxDrawings.DiagramTree(copy.Descendants<Island>().Single()));
    }

    [Fact]
    public void ASaveThatFailsLeavesTheFileThatWasThere()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(folder, "a.docx");
            File.WriteAllText(path, "as it was");
            Document document = new();

            Assert.ThrowsAny<ArgumentException>(() => document.SaveAsDocx(path, new DocxSaveOptions { Password = new string('a', 256) }));

            Assert.Equal("as it was", File.ReadAllText(path));
            Assert.Equal([path], Directory.GetFiles(folder));

            document.SaveAsDocx(path);
            Assert.NotNull(DocxFormat.Load(path));
            Assert.Equal([path], Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnEncryptedFileLoadsWithNoLimitOnItsSize()
    {
        using MemoryStream stream = new();
        DocxFormat.Save(new Document(), stream, new DocxSaveOptions { Password = "p" });

        Document loaded = DocxFormat.Load(new MemoryStream(stream.ToArray()), new DocxLoadOptions { Password = "p", Limits = new DocumentLimits { MaxPartSize = long.MaxValue } });

        Assert.NotNull(loaded);
    }

    [Theory]
    [InlineData("encryptedHmacKey")]
    [InlineData("encryptedHmacValue")]
    public void AnIntegrityElementWithoutItsValuesIsRefused(string missing)
    {
        using MemoryStream stream = new();
        DocxFormat.Save(new Document(), stream, new DocxSaveOptions { Password = "p" });
        CompoundFile file = CompoundFile.Read(stream.ToArray(), new DocumentLimits());
        byte[] info = file.ReadStream("EncryptionInfo")!;
        XDocument xml = XDocument.Parse(Encoding.UTF8.GetString(info.AsSpan(8)));
        xml.Descendants().Single(e => e.Name.LocalName == "dataIntegrity").Attribute(missing)!.Remove();
        using MemoryStream changed = new();
        CompoundFileWriter.Write(changed, [("EncryptionInfo", [.. info[..8], .. Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting))]),
            ("EncryptedPackage", file.ReadStream("EncryptedPackage")!)]);

        Assert.Throws<DocumentException>(() => DocxFormat.Load(new MemoryStream(changed.ToArray()), new DocxLoadOptions { Password = "p" }));
    }

    [Fact]
    public void AnEncryptedFileWithoutAnIntegrityRecordLoadsWithAWarning()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("kept");
        using MemoryStream stream = new();
        DocxFormat.Save(document, stream, new DocxSaveOptions { Password = "p" });
        CompoundFile file = CompoundFile.Read(stream.ToArray(), new DocumentLimits());
        byte[] info = file.ReadStream("EncryptionInfo")!;
        XDocument xml = XDocument.Parse(Encoding.UTF8.GetString(info.AsSpan(8)));
        xml.Descendants().Single(e => e.Name.LocalName == "dataIntegrity").Remove();
        using MemoryStream changed = new();
        CompoundFileWriter.Write(changed, [("EncryptionInfo", [.. info[..8], .. Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting))]),
            ("EncryptedPackage", file.ReadStream("EncryptedPackage")!)]);

        Document loaded = DocxFormat.Load(new MemoryStream(changed.ToArray()), out IReadOnlyList<ConversionWarning> warnings, new DocxLoadOptions { Password = "p" });
        Document.Load(new MemoryStream(changed.ToArray()), out IReadOnlyList<ConversionWarning> anyFormat, new DocumentLoadOptions { Password = "p" });
        DocxFormat.Load(new MemoryStream(stream.ToArray()), out IReadOnlyList<ConversionWarning> whole, new DocxLoadOptions { Password = "p" });

        Assert.Contains("kept", loaded.GetText(), StringComparison.Ordinal);
        Assert.Contains(warnings, w => w.Kind == ConversionWarningKind.IntegrityNotChecked);
        Assert.Contains(anyFormat, w => w.Kind == ConversionWarningKind.IntegrityNotChecked);
        Assert.DoesNotContain(whole, w => w.Kind == ConversionWarningKind.IntegrityNotChecked);
    }

    private const string Changed = " w:id=\"9\" w:author=\"Ann\" w:date=\"2026-01-02T03:04:05Z\"";

    /// <summary>A change of every kind the model does not list, in a paragraph mark, a table and the section.</summary>
    private static string UnlistedChanges => "<w:p><w:pPr><w:rPr><w:b/><w:rPrChange" + Changed + "><w:rPr/></w:rPrChange></w:rPr></w:pPr><w:r><w:t>a</w:t></w:r></w:p>"
        + "<w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/><w:tblPrChange" + Changed + "><w:tblPr/></w:tblPrChange></w:tblPr>"
        + "<w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/><w:tblGridChange w:id=\"10\"><w:tblGrid/></w:tblGridChange></w:tblGrid>"
        + "<w:tr><w:tblPrEx><w:tblPrExChange" + Changed + "><w:tblPrEx/></w:tblPrExChange></w:tblPrEx><w:trPr><w:trPrChange" + Changed + "><w:trPr/></w:trPrChange></w:trPr>"
        + "<w:tc><w:tcPr><w:cellIns" + Changed + "/><w:tcPrChange" + Changed + "><w:tcPr/></w:tcPrChange></w:tcPr><w:p><w:r><w:t>kept</w:t></w:r></w:p></w:tc>"
        + "<w:tc><w:tcPr><w:cellDel" + Changed + "/></w:tcPr><w:p><w:r><w:t>gone</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"
        + "<w:p/><w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:sectPrChange" + Changed + "><w:sectPr/></w:sectPrChange></w:sectPr>";

    [Fact]
    public void LoadingTellsOfTrackedChangesThatAreNotListed()
    {
        Document document = DocxFormat.Load(new MemoryStream(Package(UnlistedChanges)), out IReadOnlyList<ConversionWarning> warnings);

        ConversionWarning[] told = [.. warnings.Where(w => w.Kind == ConversionWarningKind.TrackedChangesKept)];
        Assert.Equal(8, told.Length);
        Assert.Empty(document.Revisions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcceptingAllTakesUnlistedChangesOutOfTheSavedFile(bool clone)
    {
        Document document = Load(UnlistedChanges);

        document.Revisions.AcceptAll();
        XElement saved = MainPart(Save(clone ? document.Clone() : document));

        Assert.DoesNotContain(saved.Descendants(), e => e.Name.LocalName.EndsWith("Change", StringComparison.Ordinal) || e.Name.LocalName is "cellIns" or "cellDel" or "cellMerge");
        Assert.Equal(["a", "kept"], saved.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
    }

    [Fact]
    public void RejectingAllKeepsUnlistedChanges()
    {
        Document document = Load(UnlistedChanges);

        document.Revisions.RejectAll();
        XElement saved = MainPart(Save(document));

        Assert.Contains(saved.Descendants(), e => e.Name.LocalName == "tblPrChange");
        Assert.Contains(saved.Descendants(), e => e.Name.LocalName == "cellDel");
    }

    [Fact]
    public void ACopiedDocumentKeepsItsOwnMarksBetweenBlocks()
    {
        const string Body = "<w:p><w:r><w:t>one</w:t></w:r></w:p><w:bookmarkStart w:id=\"0\" w:name=\"x\"/><w:p><w:r><w:t>two</w:t></w:r></w:p>"
            + "<w:p><w:r><w:t>three</w:t></w:r><w:bookmarkEnd w:id=\"0\"/></w:p>";

        // A change in the copy next to the mark writes it once.
        Document original = Load(Body);
        Document copy = original.Clone();
        copy.Descendants<Run>().Single(r => r.Text == "two").Text = "changed";
        Assert.Single(MainPart(Save(copy)).Descendants(W + "bookmarkStart"));

        // A mark removed from the copy stays removed, and what is done to the original does not move the copy's.
        original = Load(Body);
        copy = original.Clone();
        Document removed = original.Clone();
        removed.Descendants<BookmarkStart>().Single().Remove();
        removed.Descendants<BookmarkEnd>().Single().Remove();
        Assert.Empty(MainPart(Save(removed)).Descendants(W + "bookmarkStart"));

        original.Descendants<BookmarkStart>().Single().Paragraph!.Remove();
        Assert.Single(MainPart(Save(copy)).Descendants(W + "bookmarkStart"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHeaderOfTwoSectionsKeepsItsMarksBetweenBlocks(bool first)
    {
        const string Body = "<w:p><w:pPr><w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId1\"/></w:sectPr></w:pPr></w:p><w:p/>"
            + "<w:sectPr><w:headerReference w:type=\"default\" r:id=\"rId1\"/></w:sectPr>";
        string header = "<w:hdr " + Namespaces + "><w:p><w:r><w:t>A</w:t></w:r></w:p><w:bookmarkStart w:id=\"1\" w:name=\"h\"/>"
            + "<w:p><w:r><w:t>B</w:t></w:r><w:bookmarkEnd w:id=\"1\"/></w:p></w:hdr>";
        Document document = Load(Body, [("/word/header1.xml", WordType + "header+xml", header, Relationships + "header")]);
        document.Sections[first ? 0 : 1].HeadersFooters[HeaderFooterKind.HeaderPrimary]!.Descendants<Run>().First().Text = "changed";

        byte[] saved = Save(document);

        foreach (string name in Names(saved).Where(n => n.StartsWith("word/header", StringComparison.Ordinal)))
        {
            XElement written = Part(saved, name);
            Assert.Equal("bookmarkStart", written.Elements().ElementAt(1).Name.LocalName);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMarkAfterTheLastParagraphCanBeRemoved(bool change)
    {
        Document document = Load("<w:p><w:bookmarkStart w:id=\"0\" w:name=\"x\"/><w:r><w:t>x</w:t></w:r></w:p><w:bookmarkEnd w:id=\"0\"/><w:sectPr/>");
        if (change)
        {
            document.Descendants<Run>().Single().Text = "y";
        }

        document.Descendants<BookmarkStart>().Single().Remove();
        document.Descendants<BookmarkEnd>().Single().Remove();

        Assert.Empty(MainPart(Save(document)).Descendants(W + "bookmarkEnd"));
    }

    [Theory]
    [InlineData("</w:tr><w:permEnd w:id=\"5\"/>", "")]
    [InlineData("<w:permEnd w:id=\"5\"/></w:tr>", "")]
    [InlineData("</w:tr>", "<w:permEnd w:id=\"5\"/>")]
    public void AnEditableRangeEndingBetweenCellsOrRowsIsKept(string endOfRow, string endOfTable)
    {
        Document document = Load("<w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"4000\"/></w:tblGrid><w:tr><w:tc><w:p><w:permStart w:id=\"5\" w:edGrp=\"everyone\"/>"
            + "<w:r><w:t>first</w:t></w:r></w:p></w:tc>" + endOfRow + "<w:tr><w:tc><w:p><w:r><w:t>second</w:t></w:r></w:p></w:tc></w:tr>" + endOfTable
            + "</w:tbl><w:p/>");
        document.Descendants<Run>().Single(r => r.Text == "second").Text = "changed";

        XElement body = MainPart(Save(document));

        Assert.Single(body.Descendants(W + "permEnd"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMarkAfterADeletedRowIsWrittenInItsParagraph(bool wholeTable)
    {
        Document document = Load("<w:p><w:bookmarkStart w:id=\"1\" w:name=\"b\"/><w:r><w:t>x</w:t></w:r></w:p><w:tbl><w:tblPr/><w:tblGrid><w:gridCol w:w=\"4000\"/></w:tblGrid>"
            + "<w:tr><w:tc><w:p/></w:tc></w:tr><w:tr><w:tc><w:p/></w:tc></w:tr><w:bookmarkEnd w:id=\"1\"/></w:tbl><w:p><w:r><w:t>text</w:t></w:r></w:p>");
        Table table = document.Descendants<Table>().Single();
        if (wholeTable)
        {
            table.Remove();
        }
        else
        {
            table.Rows[^1].Remove();
        }

        XElement body = MainPart(Save(document));

        Assert.Single(body.Descendants(W + "bookmarkEnd"));
    }

    private static byte[] Png()
    {
        return Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    }

    private static byte[] Package(string body, (string Name, string ContentType, string Content, string Type)[]? parts = null, int firstId = 1)
    {
        OpcPackageWriter writer = new();
        writer.AddPart("/word/document.xml", WordType + "document.main+xml", Encoding.UTF8.GetBytes("<w:document " + Namespaces + "><w:body>" + body + "</w:body></w:document>"));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        int id = firstId;
        foreach ((string name, string contentType, string content, string type) in parts ?? [])
        {
            writer.AddPart(name, contentType, Encoding.UTF8.GetBytes(content));
            writer.AddRelationship("/word/document.xml", "rId" + id++.ToString(System.Globalization.CultureInfo.InvariantCulture), type, name["/word/".Length..]);
        }

        using MemoryStream stream = new();
        writer.Save(stream);
        return stream.ToArray();
    }

    private static Document Load(string body, (string Name, string ContentType, string Content, string Type)[]? parts = null)
    {
        return DocxFormat.Load(new MemoryStream(Package(body, parts)));
    }

    [Fact]
    public void ATextBoxAsWideAsItsTextIsSavedWithRoomForIt()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("");
        Shape shape = new(document, ShapeKind.Rectangle, 0, 30) { Floating = new FloatingPlacement(), FitToText = true };
        shape.AddTextBox().Blocks.Add(new Paragraph(document));
        ((Paragraph)shape.TextBox!.Blocks[0]).AddRun("A line as wide as its text");
        paragraph.Inlines.Add(shape);

        byte[] docx = Save(document);
        using MemoryStream rtf = new();
        RtfFormat.Save(document, rtf);

        using ZipArchive zip = new(new MemoryStream(docx));
        using Stream part = zip.GetEntry("word/document.xml")!.Open();
        XElement body = XDocument.Load(part).Root!;
        XElement extent = body.Descendants(Wp + "extent").Single();
        Assert.InRange((long)extent.Attribute("cx")!, 100 * 12700, 400 * 12700);
        Assert.Equal("none", (string?)body.Descendants().Single(e => e.Name.LocalName == "bodyPr").Attribute("wrap"));
        Assert.Contains("WrapText", Encoding.ASCII.GetString(rtf.ToArray()), StringComparison.Ordinal);
    }

    private static byte[] Save(Document document)
    {
        using MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        return stream.ToArray();
    }

    private static XElement MainPart(byte[] package) => Part(package, "word/document.xml");

    private static XElement Part(byte[] package, string name)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        using Stream entry = zip.GetEntry(name)!.Open();
        return XElement.Load(entry);
    }

    private static List<string> Names(byte[] package)
    {
        using ZipArchive zip = new(new MemoryStream(package));
        return [.. zip.Entries.Select(e => e.FullName)];
    }
}
