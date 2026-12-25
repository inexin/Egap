using System.Text;

using Egap.Documents.Docx;

namespace Egap.Documents.Tests;

/// <summary>Edits made to a node while it is out of the tree count once it is back.</summary>
public class DetachedEditTests
{
    private static Document Load()
    {
        const string xml = "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>"
            + "<w:p/><w:tbl><w:tblGrid><w:gridCol w:w=\"3000\"/></w:tblGrid><w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl><w:p/></w:body></w:document>";
        return DocxFormat.Load(DocxSeedPackage.Wrap(Encoding.UTF8.GetBytes(xml)));
    }

    private static string SavedText(Document document)
    {
        MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        stream.Position = 0;
        return DocxFormat.Load(stream).GetText();
    }

    [Fact]
    public void AParagraphEditedWhileTakenOutIsSaved()
    {
        Document document = Load();
        Body body = document.Sections[0].Body;
        Paragraph paragraph = body.Paragraphs.First();
        paragraph.Remove();
        paragraph.AddRun("EDITED");
        body.Blocks.Insert(0, paragraph);

        Assert.Contains("EDITED", SavedText(document));
    }

    [Fact]
    public void ATableEditedWhileTakenOutIsSaved()
    {
        Document document = Load();
        Body body = document.Sections[0].Body;
        Table table = body.Blocks.OfType<Table>().Single();
        int at = table.IndexInParent;
        table.Remove();
        ((Paragraph)table.Rows[0].Cells[0].Blocks[0]).AddRun("EDITED");
        body.Blocks.Insert(at, table);

        Assert.Contains("EDITED", SavedText(document));
    }

    [Fact]
    public void AClonedRowEditedBeforeItIsAddedIsSaved()
    {
        Document document = Load();
        Table table = document.Sections[0].Body.Blocks.OfType<Table>().Single();
        Row row = table.Rows[0].Clone();
        ((Paragraph)row.Cells[0].Blocks[0]).AddRun("EDITED");
        table.Rows.Add(row);

        Assert.Contains("EDITED", SavedText(document));
    }

    [Fact]
    public void ACloneOfAnEditedParagraphIsSavedWithTheEdit()
    {
        Document document = Load();
        Body body = document.Sections[0].Body;
        Paragraph paragraph = body.Paragraphs.First();
        paragraph.AddRun("EDITED");
        Paragraph copy = paragraph.Clone();
        paragraph.Remove();
        body.Blocks.Insert(0, copy);

        Assert.Contains("EDITED", SavedText(document));
    }

    [Fact]
    public void ResolvedFormattingAndLayoutFollowEditsMadeOutOfTheTree()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph paragraph = new(document);
        Assert.Equal(ParagraphAlignment.Left, paragraph.GetEffectiveFormat().Alignment);
        paragraph.Format.Alignment = ParagraphAlignment.Center;
        Assert.Equal(ParagraphAlignment.Center, paragraph.GetEffectiveFormat().Alignment);

        body.Blocks.Add(paragraph);
        long version = paragraph.Version;
        paragraph.Remove();
        paragraph.AddRun("new");

        Assert.True(paragraph.Version > version);
    }

    [Fact]
    public void ChangedIsRaisedOutOfTheTreeAndNotByCopying()
    {
        Document document = new();
        document.AddSection().Body.AddParagraph("x");
        List<DocumentChangedEventArgs> changes = [];
        document.Changed += (_, e) => changes.Add(e);

        Paragraph copy = document.Sections[0].Body.Paragraphs.First().Clone();
        Assert.Empty(changes);

        copy.AddRun("y");

        DocumentChangedEventArgs change = Assert.Single(changes);
        Assert.Null(change.Parent);
        Assert.Equal(document.Version, copy.Version);
    }
}
