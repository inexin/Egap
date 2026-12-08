using System.IO.Compression;
using System.Text;

namespace Egap.Documents.Markdown.Tests;

/// <summary>
/// Text in text boxes written to Markdown: after the paragraph that holds the text box, as plain blocks or a block quote, or
/// left out, for text boxes made in code and read from DOCX (DrawingML and VML, floating and in the line).
/// </summary>
public class MarkdownTextBoxTests
{
    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\""
        + " xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\""
        + " xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\""
        + " xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\""
        + " xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\""
        + " xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" xmlns:v=\"urn:schemas-microsoft-com:vml\"";

    private const string TextBoxContent = "<w:txbxContent><w:p><w:r><w:t>Boxed text</w:t></w:r></w:p></w:txbxContent>";

    [Fact]
    public void FloatingDrawingMLTextBoxIsWrittenAfterItsParagraph()
    {
        Document document = LoadDocx($"""
            <w:p><w:r><w:t>Before</w:t></w:r><w:r><w:drawing><wp:anchor behindDoc="0" relativeHeight="2"><wp:positionH relativeFrom="column"><wp:posOffset>0</wp:posOffset></wp:positionH><wp:positionV relativeFrom="paragraph"><wp:posOffset>0</wp:posOffset></wp:positionV><wp:extent cx="1270000" cy="635000"/><wp:wrapSquare wrapText="bothSides"/><wp:docPr id="1" name="Text Box 1"/>
              <a:graphic><a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"><wps:wsp><wps:spPr><a:prstGeom prst="rect"/></wps:spPr><wps:txbx>{TextBoxContent}</wps:txbx><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></w:r></w:p>
            <w:p><w:r><w:t>After</w:t></w:r></w:p>
            """);
        Assert.NotNull(document.Descendants<Shape>().Single().Floating);

        string markdown = document.ToMarkdown(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal("Before\n\nBoxed text\n\nAfter\n", markdown);
        ConversionWarning warning = Assert.Single(warnings);
        Assert.Equal(ConversionWarningKind.LayoutApproximated, warning.Kind);
        Assert.Equal("text boxes, written after their paragraph", warning.Message);
    }

    [Fact]
    public void InlineDrawingMLTextBoxIsWrittenAfterItsParagraph()
    {
        Document document = LoadDocx($"""
            <w:p><w:r><w:t>Before</w:t></w:r><w:r><w:drawing><wp:inline><wp:extent cx="1270000" cy="635000"/><wp:docPr id="1" name="Text Box 1"/>
              <a:graphic><a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"><wps:wsp><wps:spPr><a:prstGeom prst="rect"/></wps:spPr><wps:txbx>{TextBoxContent}</wps:txbx><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:inline></w:drawing></w:r><w:r><w:t> after the box</w:t></w:r></w:p>
            """);
        Assert.Null(document.Descendants<Shape>().Single().Floating);

        Assert.Equal("Before after the box\n\nBoxed text\n", document.ToMarkdown());
    }

    [Fact]
    public void VmlTextBoxIsWrittenAfterItsParagraph()
    {
        Document document = LoadDocx($"""
            <w:p><w:r><w:pict><v:shape style="position:absolute;margin-left:10pt;margin-top:10pt;width:100pt;height:80pt"><v:textbox>{TextBoxContent}</v:textbox></v:shape></w:pict></w:r></w:p>
            <w:p><w:r><w:t>After</w:t></w:r></w:p>
            """);
        Assert.NotNull(document.Descendants<Shape>().Single().TextBox);

        Assert.Equal("Boxed text\n\nAfter\n", document.ToMarkdown());
    }

    [Fact]
    public void TextBoxKeepsItsListsAndTables()
    {
        (Document document, TextBoxStory box) = BoxDocument();
        List bullets = document.Lists.AddBulleted();
        box.AddParagraph("first").SetList(bullets);
        box.AddParagraph("second").SetList(bullets);
        Table table = box.AddTable(2, 2);
        table.Rows[0].Cells[0].AddParagraph("A");
        table.Rows[0].Cells[1].AddParagraph("B");
        table.Rows[1].Cells[0].AddParagraph("1");
        table.Rows[1].Cells[1].AddParagraph("2");

        string markdown = document.ToMarkdown();

        Assert.Equal("Anchor\n\nIn the box\n\n- first\n- second\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\nAfter\n", markdown);
    }

    [Fact]
    public void QuoteWritesEachTextBoxAsABlockQuote()
    {
        (Document document, TextBoxStory box) = BoxDocument();
        box.AddParagraph("Second paragraph");
        Shape other = new(document, ShapeKind.Rectangle, 50, 20);
        other.AddTextBox().AddParagraph("Other box");
        document.Sections[0].Body.Paragraphs.First().Inlines.Add(other);

        string markdown = document.ToMarkdown(out IReadOnlyList<ConversionWarning> warnings, new MarkdownSaveOptions { TextBoxes = MarkdownTextBoxes.Quote });

        Assert.Equal("Anchor\n\n> In the box\n>\n> Second paragraph\n\n> Other box\n\nAfter\n", markdown);
        Assert.Equal(ConversionWarningKind.LayoutApproximated, Assert.Single(warnings).Kind);
        Assert.Equal(2, MarkdownFormat.Parse(markdown).Descendants<Paragraph>().Count(p => p.Style?.Id == "BlockQuote" && p.GetText().Contains("box", StringComparison.Ordinal)));
    }

    [Fact]
    public void OmitDropsTextBoxesAsBefore()
    {
        (Document document, _) = BoxDocument();

        string markdown = document.ToMarkdown(out IReadOnlyList<ConversionWarning> warnings, new MarkdownSaveOptions { TextBoxes = MarkdownTextBoxes.Omit });

        Assert.Equal("Anchor\n\nAfter\n", markdown);
        ConversionWarning warning = Assert.Single(warnings);
        Assert.Equal(ConversionWarningKind.DrawingDropped, warning.Kind);
        Assert.Equal("shapes and text boxes", warning.Message);
    }

    [Fact]
    public void ParagraphsIsTheDefault()
    {
        Assert.Equal(MarkdownTextBoxes.Paragraphs, new MarkdownSaveOptions().TextBoxes);
        (Document document, _) = BoxDocument();

        Assert.Equal(document.ToMarkdown(), document.ToMarkdown(new MarkdownSaveOptions { TextBoxes = MarkdownTextBoxes.Paragraphs }));
    }

    [Theory]
    [InlineData(MarkdownTextBoxes.Paragraphs, "Anchor\n\nIn the box\n\nInner box\n\nAfter\n")]
    [InlineData(MarkdownTextBoxes.Quote, "Anchor\n\n> In the box\n>\n> > Inner box\n\nAfter\n")]
    [InlineData(MarkdownTextBoxes.Omit, "Anchor\n\nAfter\n")]
    public void NestedTextBoxesFollowTheSameRule(MarkdownTextBoxes mode, string expected)
    {
        (Document document, TextBoxStory box) = BoxDocument();
        Shape inner = new(document, ShapeKind.Rectangle, 40, 20);
        inner.AddTextBox().AddParagraph("Inner box");
        box.Paragraphs.Single().Inlines.Add(inner);

        Assert.Equal(expected, document.ToMarkdown(new MarkdownSaveOptions { TextBoxes = mode }));
    }

    [Theory]
    [InlineData(MarkdownTextBoxes.Paragraphs, "| Cell<br>In the box<br>Inner box | B |")]
    [InlineData(MarkdownTextBoxes.Quote, "| Cell<br>In the box<br>Inner box | B |")]
    [InlineData(MarkdownTextBoxes.Omit, "| Cell | B |")]
    public void TextBoxesInTableCellsGoIntoTheCell(MarkdownTextBoxes mode, string header)
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 2);
        Paragraph cell = table.Rows[0].Cells[0].AddParagraph("Cell");
        table.Rows[0].Cells[1].AddParagraph("B");
        Shape shape = new(document, ShapeKind.Rectangle, 100, 50);
        TextBoxStory box = shape.AddTextBox();
        Paragraph boxParagraph = box.AddParagraph("In the box");
        Shape inner = new(document, ShapeKind.Rectangle, 40, 20);
        inner.AddTextBox().AddParagraph("Inner box");
        boxParagraph.Inlines.Add(inner);
        cell.Inlines.Add(shape);

        string markdown = document.ToMarkdown(out IReadOnlyList<ConversionWarning> warnings, new MarkdownSaveOptions { TextBoxes = mode });

        Assert.StartsWith(header + "\n", markdown, StringComparison.Ordinal);
        Assert.Equal(mode != MarkdownTextBoxes.Omit, warnings.Any(w => w.Kind == ConversionWarningKind.LayoutApproximated));
    }

    [Fact]
    public void ShapesWithoutTextStillWarn()
    {
        (Document document, _) = BoxDocument();
        document.Sections[0].Body.Paragraphs.Last().Inlines.Add(new Shape(document, ShapeKind.Ellipse, 20, 20));

        string markdown = document.ToMarkdown(out IReadOnlyList<ConversionWarning> warnings);

        Assert.Equal("Anchor\n\nIn the box\n\nAfter\n", markdown);
        Assert.Equal(
            [(ConversionWarningKind.DrawingDropped, "shapes"), (ConversionWarningKind.LayoutApproximated, "text boxes, written after their paragraph")],
            warnings.Select(w => (w.Kind, w.Message)));
    }

    [Fact]
    public void TextBoxInAListItemEndsTheItem()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        List numbered = document.Lists.AddNumbered();
        Paragraph first = body.AddParagraph("one");
        first.SetList(numbered);
        body.AddParagraph("two").SetList(numbered);
        Shape shape = new(document, ShapeKind.Rectangle, 100, 50);
        shape.AddTextBox().AddParagraph("Boxed");
        first.Inlines.Add(shape);

        string markdown = document.ToMarkdown();

        Assert.Equal("1. one\n\nBoxed\n\n2. two\n", markdown);
    }

    /// <summary>"Anchor" holding a floating text box with "In the box", then "After".</summary>
    private static (Document Document, TextBoxStory Box) BoxDocument()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph anchor = body.AddParagraph("Anchor");
        Shape shape = new(document, ShapeKind.Rectangle, 100, 50) { Floating = new FloatingPlacement() };
        TextBoxStory box = shape.AddTextBox();
        box.AddParagraph("In the box");
        anchor.Inlines.Add(shape);
        body.AddParagraph("After");
        return (document, box);
    }

    /// <summary>A DOCX with <paramref name="body"/> as its body, read back.</summary>
    private static Document LoadDocx(string body)
    {
        using MemoryStream stream = new();
        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
                """);
            Add(zip, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
                """);
            Add(zip, "word/document.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document " + Namespaces + "><w:body>" + body + "</w:body></w:document>");
        }

        stream.Position = 0;
        return DocxFormat.Load(stream);

        static void Add(ZipArchive zip, string name, string xml)
        {
            using Stream entry = zip.CreateEntry(name).Open();
            entry.Write(Encoding.UTF8.GetBytes(xml));
        }
    }
}
