using System.Text;

using Egap.Documents.Docx;

namespace Egap.Documents.Tests;

/// <summary>Links in stories anchored in links, and the plain text of containers in table cells.</summary>
public class NestedLinkAndCellTextTests
{
    [Fact]
    public void ALinkInANoteCommentOrTextBoxAnchoredInALinkLoads()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Hyperlink outer = paragraph.AddHyperlink("x", "https://example.com/outer");
        Footnote note = outer.Inlines.Add(new Footnote(document, NoteKind.Footnote));
        note.AddParagraph().AddHyperlink("note", "https://example.com/note");
        Comment comment = outer.Inlines.Add(new Comment(document, "a"));
        comment.AddParagraph().AddHyperlink("comment", "https://example.com/comment");
        Shape shape = outer.Inlines.Add(new Shape(document, ShapeKind.Rectangle, 10, 10));
        shape.AddTextBox().AddParagraph().AddHyperlink("box", "https://example.com/box");

        MemoryStream stream = new();
        DocxFormat.Save(document, stream);
        stream.Position = 0;

        Assert.Equal(4, DocxFormat.Load(stream).Descendants<Hyperlink>().Count());
    }

    [Fact]
    public void ALinkStillCannotGoIntoALinkOfTheSameStory()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        Hyperlink outer = paragraph.AddHyperlink("x", "https://example.com/");

        Assert.Throws<ArgumentException>(() => outer.Inlines.Add(new Hyperlink(document)));
    }

    [Fact]
    public void ContainersInACellWriteTheTextAParagraphWould()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Cell cell = body.AddTable(1, 1).Rows[0].Cells[0];
        ContentControl control = cell.Blocks.Add(new ContentControl(document));
        Paragraph paragraph = control.Blocks.Add(new Paragraph(document));
        paragraph.AddRun("price ");
        paragraph.AddRun("100").Revision = new Revision(RevisionKind.Deletion, "a", null);
        paragraph.AddRun("200 ");
        paragraph.AddRun("unseen").Format.Hidden = true;
        paragraph.AddField("DATE", "today");
        FlexContainer flex = cell.Blocks.Add(new FlexContainer(document));
        flex.AddItem().Blocks.Add(new Paragraph(document)).AddRun("flex");
        GridContainer grid = cell.Blocks.Add(new GridContainer(document));
        grid.AddItem().Blocks.Add(new Paragraph(document)).AddFootnote("noted");

        string text = TextFormat.ToText(document);

        Assert.Equal("price 200 today flex [1]\n[1] noted\n", text);
    }
}
