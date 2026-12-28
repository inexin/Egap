using System.IO.Compression;

namespace Egap.Documents.Tests;

/// <summary>Drawings in footnotes, endnotes and comments saved to DOCX, as Word takes them there.</summary>
public class DocxNoteDrawingTests
{
    [Fact]
    public void DrawingsInNotesAndCommentsAreWrittenAsWordTakesThem()
    {
        Document document = new();
        Paragraph body = document.AddSection().Body.AddParagraph("Body");
        Footnote footnote = new(document);
        Fill(footnote.AddParagraph("note "));
        body.Inlines.Add(footnote);
        Footnote endnote = new(document) { Kind = NoteKind.Endnote };
        Fill(endnote.AddParagraph("end "));
        body.Inlines.Add(endnote);
        Comment comment = new(document, "A");
        Fill(comment.AddParagraph("remark "));
        body.Inlines.Add(comment);

        using MemoryStream saved = new();
        DocxFormat.Save(document, saved);

        using ZipArchive zip = new(saved, ZipArchiveMode.Read);
        foreach (string part in (string[])["word/footnotes.xml", "word/endnotes.xml", "word/comments.xml"])
        {
            using StreamReader reader = new(zip.GetEntry(part)!.Open());
            string xml = reader.ReadToEnd();
            Assert.DoesNotContain("wp:anchor", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("<wps:wsp", xml, StringComparison.Ordinal);
            Assert.DoesNotContain("txbxContent", xml, StringComparison.Ordinal);
            Assert.Contains("wp:inline", xml, StringComparison.Ordinal);
            Assert.Contains("oval", xml, StringComparison.Ordinal);
            Assert.Contains("boxed one", xml, StringComparison.Ordinal);
            Assert.Contains("boxed two", xml, StringComparison.Ordinal);
        }

        void Fill(Paragraph paragraph)
        {
            paragraph.AddPicture(ImageData.FromBytes([0x89, (byte)'P', (byte)'N', (byte)'G']), 10, 10).Floating = new FloatingPlacement();
            paragraph.Inlines.Add(new Shape(document, ShapeKind.Ellipse, 30, 30) { Floating = new FloatingPlacement() });
            Shape boxed = new(document, ShapeKind.Rectangle, 90, 40);
            boxed.AddTextBox().AddParagraph("boxed one");
            boxed.TextBox!.AddParagraph("boxed two");
            paragraph.Inlines.Add(boxed);
        }
    }
}
