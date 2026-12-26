using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

using Egap.Documents.Docx;

namespace Egap.Documents.Tests;

/// <summary>What RTF reading keeps of a file, and what saving keeps of a document.</summary>
public sealed class RtfFidelityTests
{
    // The smallest PNG there is: one pixel.
    private const string Pixel = "89504e470d0a1a0a0000000d4948445200000001000000010806000000"
        + "1f15c4890000000d49444154789c6360606060000000050001a5f645400000000049454e44ae426082";

    private static Document Read(string body) => RtfFormat.Parse(@"{\rtf1\ansi\deff0" + body + "}", out _);

    private static (string Rtf, Document Back) Reread(Document document)
    {
        using MemoryStream stream = new();
        RtfFormat.Save(document, stream);
        string rtf = Encoding.Latin1.GetString(stream.ToArray());
        stream.Position = 0;
        return (rtf, RtfFormat.Load(stream));
    }

    private static List<Paragraph> Paragraphs(Document document) => [.. document.Sections[0].Body.Blocks.OfType<Paragraph>()];

    [Fact]
    public void AFailedSaveLeavesAFileThatIsAlreadyThere()
    {
        Document document = new();
        Table table = document.AddSection().Body.AddTable(2, 2);
        table.Grid = [100, 100];
        table.Rows[0].Cells[1].Format.GridSpan = int.MaxValue;
        string path = Path.Combine(Path.GetTempPath(), $"egap-rtf-{Guid.NewGuid():N}.rtf");
        File.WriteAllText(path, "kept");
        try
        {
            Assert.ThrowsAny<Exception>(() => RtfFormat.Save(document, path));
            Assert.Equal("kept", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IndexAndContentsEntriesAreReadAsFields()
    {
        Document document = Read(@"Text{\xe\pard\plain {Fruit\:Apple: red}{\txe See pears}\bxe} more{\tc\pard {A ""quoted"" heading}\tcl2\tcf67}{\tcn Silent}\par");

        List<string> codes = [.. document.GetFields().Select(f => f.Code.Trim())];
        Assert.Equal(
            [@"XE ""Fruit:Apple\: red"" \t ""See pears"" \b", @"TC ""A \""quoted\"" heading"" \l 2 \f ""C""", @"TC ""Silent"" \n"],
            codes);
        Assert.Equal(FieldKind.IndexEntry, document.GetFields().First().Kind);
        Assert.Equal("Text more", Paragraphs(document)[0].Runs.Aggregate("", (text, run) => text + (run.Text.Contains('"') ? "" : run.Text)));
        Assert.Equal(codes, Reread(document).Back.GetFields().Select(f => f.Code.Trim()));
    }

    [Fact]
    public void AnEntrysBytesAreReadInItsFontsCharacterSet()
    {
        Document document = Read(@"{\fonttbl{\f0\fcharset0 A;}{\f1\fcharset204 B;}}{\xe\pard\plain {\f1 \'cf\'f0}}\par");

        Assert.Equal("XE \"\u041F\u0440\"", document.GetFields().Single().Code.Trim());
    }

    [Fact]
    public void ANegativeCropAddsSpaceAndIsKept()
    {
        Document document = Read(@"{\pict\pngblip\picwgoal1440\pichgoal1440\piccropl-720 " + Pixel + "}");

        foreach (Document read in new[] { document, Reread(document).Back })
        {
            Picture picture = read.Descendants<Picture>().Single();
            Assert.Equal(108, picture.Width);
            Assert.Equal(72, picture.Height);
            Assert.Equal(-0.5, picture.Crop.Left, 3);
        }
    }

    [Fact]
    public void PlainEndsATrackedInsertionAndDeletion()
    {
        Document document = Read(@"{\*\revtbl{Unknown;}{Ann;}}\pard\plain\revised\revauth1 Added\par\pard\plain Normal\par\plain\deleted\revauthdel1 Gone\par\plain Kept\par");

        List<Paragraph> paragraphs = Paragraphs(document);
        Assert.NotNull(paragraphs[0].Runs.Single().Revision);
        Assert.Null(paragraphs[1].Runs.Single().Revision);
        Assert.NotNull(paragraphs[2].Runs.Single().Revision);
        Assert.Null(paragraphs[3].Runs.Single().Revision);
    }

    [Fact]
    public void ARowThatStartsInsideTheTableKeepsItsGridColumns()
    {
        Document document = Read(@"\trowd\trleft0\cellx2000\cellx4000\cellx6000\intbl A\cell B\cell C\cell\row "
            + @"\trowd\trleft2000\cellx4000\intbl D\cell\row");

        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        Assert.Equal([100, 100, 100], table.Grid);
        Assert.Null(table.Rows[0].Format.GridBefore);
        Assert.Equal(1, table.Rows[1].Format.GridBefore);
        Assert.Equal(1, table.Rows[1].Format.GridAfter);
    }

    [Fact]
    public void TheIndentGoesToTheLeftmostRowsEdge()
    {
        Document document = Read(@"\trowd\trleft2000\cellx4000\cellx6000\intbl D\cell E\cell\row "
            + @"\trowd\trleft0\cellx2000\cellx4000\cellx6000\intbl A\cell B\cell C\cell\row");

        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        Assert.Equal(0, table.Format.Indent);
        Assert.Equal(1, table.Rows[0].Format.GridBefore);
        Assert.Null(table.Rows[1].Format.GridBefore);
    }

    [Fact]
    public void ARowsEmptyGridColumnsAreWritten()
    {
        Document document = new();
        Section section = document.AddSection();
        Table table = section.Body.AddTable(2, 3);
        table.Grid = [100, 200, 100];
        Row row = table.Rows[1];
        row.Cells[2].Remove();
        row.Format.GridBefore = 1;

        Table back = Reread(document).Back.Sections[0].Body.Blocks.OfType<Table>().Single();

        Assert.Equal([100, 200, 100], back.Grid);
        Assert.Equal(1, back.Rows[1].Format.GridBefore);
    }

    [Fact]
    public void ARowWithACellPastItsDefinitionWritesTheSameRtfAgain()
    {
        Document document = Read(@"\trowd\cellx2000\intbl A\cell B\cell\row \trowd\cellx1000\cellx2000\intbl C\cell D\cell\row\pard E\par");

        (string rtf, Document back) = Reread(document);

        Assert.Equal(rtf, Reread(back).Rtf);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ManyCharactersSplitOverTwoRunsAreJoinedInOnePass()
    {
        string body = string.Concat(Enumerable.Repeat(@"\u-10179?{}\u-8704?{}", 20_000));
        Stopwatch watch = Stopwatch.StartNew();

        Document document = Read(body + @"\par");

        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(string.Concat(Enumerable.Repeat("\U0001F600", 20_000)), Paragraphs(document)[0].GetText());
    }

    [Fact]
    public void ALineSpacingWithoutARuleIsWrittenAsAMultiple()
    {
        // A document read from RTF has no default rule to take.
        Document document = Read(@"Text\par");
        Paragraphs(document)[0].Format.LineSpacing = 2;

        Paragraph back = Paragraphs(Reread(document).Back)[0];

        Assert.Equal(LineSpacingRule.Multiple, back.GetEffectiveFormat().LineSpacingRule);
        Assert.Equal(2, back.GetEffectiveFormat().LineSpacing);
    }

    [Fact]
    public void ALaterSectionWithoutAPageSizeOrGutterDoesNotTakeTheFirstSections()
    {
        Document document = new();
        Section first = document.AddSection();
        first.PageSetup.PageWidth = 1190;
        first.PageSetup.PageHeight = 842;
        first.PageSetup.Gutter = 36;
        first.Body.AddParagraph("One");
        document.AddSection().Body.AddParagraph("Two");

        PageSetup second = Reread(document).Back.Sections[1].PageSetup;

        Assert.Equal(612, second.PageWidth);
        Assert.Equal(792, second.PageHeight);
        Assert.Equal(0, second.Gutter);
    }

    [Fact]
    public void ADrawnShapeKeepsItsTrackedChange()
    {
        const string xml = """
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing"
              xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:wps="http://schemas.microsoft.com/office/word/2010/wordprocessingShape">
              <w:body><w:p><w:del w:id="1" w:author="Ann"><w:r><w:drawing><wp:inline><wp:extent cx="1270000" cy="1270000"/><wp:docPr id="1" name="s"/><a:graphic>
                <a:graphicData uri="http://schemas.microsoft.com/office/word/2010/wordprocessingShape"><wps:wsp>
                  <wps:spPr><a:prstGeom prst="star5"><a:avLst/></a:prstGeom><a:solidFill><a:srgbClr val="FF0000"/></a:solidFill></wps:spPr><wps:bodyPr/>
                </wps:wsp></a:graphicData>
              </a:graphic></wp:inline></w:drawing></w:r></w:del></w:p></w:body></w:document>
            """;
        OpcPackageWriter writer = new();
        writer.AddXmlPart("/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", XDocument.Parse(xml));
        writer.AddRelationship("/", "rId1", OpcRelationshipTypes.OfficeDocument, "word/document.xml");
        using MemoryStream stream = new();
        writer.Save(stream);
        stream.Position = 0;
        Document document = DocxFormat.Load(stream);

        (string rtf, Document back) = Reread(document);

        Assert.Contains(@"\emfblip", rtf, StringComparison.Ordinal);
        Picture picture = back.Descendants<Picture>().Single();
        Assert.Equal(RevisionKind.Deletion, picture.Revision?.Kind);
    }
}
