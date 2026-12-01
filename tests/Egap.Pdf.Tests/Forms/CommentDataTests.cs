using System.Text;

namespace Egap.Pdf.Tests.Forms;

/// <summary>
/// Comments in FDF (ISO 32000-2, 12.7.8.3, <c>/Annots</c> with <c>/Page</c>) and XFDF (ISO 19444-1, <c>&lt;annots&gt;</c>):
/// fixtures written from the specs, and round trips from a PDF through each format into another.
/// </summary>
public sealed class CommentDataTests
{
    private static readonly PdfReadOptions Strict = new() { Strict = true };

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }

    private static PdfDocument Blank(int pages)
    {
        PdfDocument pdf = PdfDocument.Create();
        for (int i = 0; i < pages; i++)
        {
            pdf.Pages.AddBlank();
        }

        return pdf;
    }

    /// <summary>A note with a popup and a reply, a highlight, ink, a line and free text, over two pages.</summary>
    private static PdfDocument Commented()
    {
        PdfDocument pdf = Blank(2);
        PdfAnnotationCollection first = pdf.Pages[0].Annotations;
        PdfTextAnnotation note = first.Add(new PdfTextAnnotation(new PdfRectangle(10, 700, 30, 720), "Check this"));
        note.Name = "note-1";
        note.Author = "Ada";
        note.Color = new PdfRgbColor(1, 0.8, 0);
        note.Icon = "Comment";
        first.AddPopup(note, new PdfRectangle(40, 600, 240, 720), open: true);
        PdfTextAnnotation reply = first.Add(new PdfTextAnnotation(new PdfRectangle(10, 700, 30, 720), "Done"));
        reply.Author = "Grace";
        reply.InReplyTo = note;
        PdfLineAnnotation line = first.Add(new PdfLineAnnotation(new PdfPoint(50, 50), new PdfPoint(150, 80)));
        line.EndEnding = PdfLineEnding.OpenArrow;

        PdfAnnotationCollection second = pdf.Pages[1].Annotations;
        PdfHighlightAnnotation highlight = second.Add(new PdfHighlightAnnotation(PdfTextMarkupAnnotation.Quad(new PdfRectangle(72, 700, 200, 712))));
        highlight.Opacity = 0.5;
        highlight.Contents = "Key point";
        second.Add(new PdfInkAnnotation([[new PdfPoint(10, 10), new PdfPoint(20, 30), new PdfPoint(40, 15)]]));
        second.Add(new PdfFreeTextAnnotation(new PdfRectangle(100, 100, 300, 140), "Typed text") { Alignment = PdfTextAlignment.Center });
        second.Add(new PdfLinkAnnotation(new PdfRectangle(0, 0, 10, 10), new PdfUriAction("https://example.com/")));
        return pdf;
    }

    [Theory]
    [InlineData(PdfFormDataFormat.Fdf)]
    [InlineData(PdfFormDataFormat.Xfdf)]
    public void CommentsGoFromOnePdfToAnotherThroughEachFormat(PdfFormDataFormat format)
    {
        using PdfDocument source = Commented();
        using MemoryStream exported = new();
        source.ExportComments(exported, format, fileName: "review.pdf");

        PdfFormData data = PdfFormData.Read(exported.ToArray());
        Assert.Equal(format, data.Format);
        Assert.Equal("review.pdf", data.FileName);
        Assert.Empty(data.Warnings);
        Assert.Equal(["Text", "Text", "Line", "Highlight", "Ink", "FreeText"], data.Comments.Select(c => c.Annotation.Subtype));
        Assert.Equal([0, 0, 0, 1, 1, 1], data.Comments.Select(c => c.PageIndex));
        Assert.Same(data.Comments[0], data.Comments[1].InReplyTo);

        using PdfDocument target = Blank(2);
        PdfCommentImportResult result = target.ImportComments(data);
        Assert.Equal(6, result.Added.Count);
        Assert.Empty(result.AlreadyPresent);
        Assert.Empty(result.NotOnAPage);

        using PdfDocument reopened = PdfDocument.Open(Save(target), Strict);
        List<PdfAnnotation> page1 = [.. reopened.Pages[0].Annotations];
        PdfTextAnnotation note = Assert.IsType<PdfTextAnnotation>(page1[0]);
        Assert.Equal("Check this", note.Contents);
        Assert.Equal("note-1", note.Name);
        Assert.Equal("Ada", note.Author);
        Assert.Equal("Comment", note.Icon);
        Assert.Equal(new PdfRgbColor(1, 0.8, 0), Round(note.Color!.Value));
        Assert.NotNull(note.Popup);
        Assert.True(note.Popup!.IsOpen);
        Assert.Equal(new PdfRectangle(40, 600, 240, 720), note.Popup.Rectangle);

        PdfTextAnnotation reply = Assert.Single(page1.OfType<PdfTextAnnotation>(), a => a.Contents == "Done");
        Assert.Equal(note, reply.InReplyTo);
        Assert.Equal("Grace", reply.Author);
        PdfLineAnnotation line = Assert.Single(page1.OfType<PdfLineAnnotation>());
        Assert.Equal(new PdfPoint(150, 80), line.End);
        Assert.Equal(PdfLineEnding.OpenArrow, line.EndEnding);
        Assert.NotNull(line.GetAppearance());

        List<PdfAnnotation> page2 = [.. reopened.Pages[1].Annotations];
        PdfHighlightAnnotation highlight = Assert.Single(page2.OfType<PdfHighlightAnnotation>());
        Assert.Equal(0.5, highlight.Opacity, 3);
        Assert.Equal("Key point", highlight.Contents);
        Assert.Equal(PdfTextMarkupAnnotation.Quad(new PdfRectangle(72, 700, 200, 712)), highlight.QuadPoints);
        Assert.NotNull(highlight.GetAppearance());
        PdfInkAnnotation ink = Assert.Single(page2.OfType<PdfInkAnnotation>());
        Assert.Equal([new PdfPoint(10, 10), new PdfPoint(20, 30), new PdfPoint(40, 15)], ink.Strokes.Single());
        PdfFreeTextAnnotation free = Assert.Single(page2.OfType<PdfFreeTextAnnotation>());
        Assert.Equal("Typed text", free.Contents);
        Assert.Equal(PdfTextAlignment.Center, free.Alignment);
        Assert.Equal("/Helv 12 Tf 0 g", free.DefaultAppearance);
        Assert.DoesNotContain(page2, a => a is PdfLinkAnnotation);
    }

    [Fact]
    public void ImportingTwiceAddsNamedCommentsOnce()
    {
        using PdfDocument source = Commented();
        PdfFormData data = source.ExportComments([0]);
        using PdfDocument target = Blank(1);
        Assert.Equal(3, target.ImportComments(data).Added.Count);
        PdfCommentImportResult again = target.ImportComments(data);

        // The note has a name; the reply and the line do not, so they come again, the reply pointing at the note there.
        Assert.Equal([data.Comments[0]], again.AlreadyPresent);
        Assert.Equal(2, again.Added.Count);
        PdfMarkupAnnotation note = target.Pages[0].Annotations.OfType<PdfTextAnnotation>().First();
        Assert.All(again.Added.Where(a => a.Contents == "Done"), a => Assert.Equal(note, a.InReplyTo));
    }

    [Fact]
    public void CommentsForMissingPagesAreReported()
    {
        PdfFormData data = new();
        data.Comments.Add(new PdfFormComment(0, new PdfSquareAnnotation(new PdfRectangle(0, 0, 50, 50))));
        data.Comments.Add(new PdfFormComment(3, new PdfCircleAnnotation(new PdfRectangle(0, 0, 50, 50))));
        using PdfDocument pdf = Blank(1);
        PdfCommentImportResult result = pdf.ImportComments(data);
        Assert.IsType<PdfSquareAnnotation>(Assert.Single(result.Added));
        Assert.Equal([data.Comments[1]], result.NotOnAPage);
    }

    [Fact]
    public void ACommentHoldsOnlyANewMarkupAnnotation()
    {
        using PdfDocument pdf = Commented();
        PdfMarkupAnnotation stored = pdf.Pages[0].Annotations.OfType<PdfMarkupAnnotation>().First();
        Assert.Throws<ArgumentException>(() => new PdfFormComment(0, stored));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfFormComment(-1, new PdfCaretAnnotation(new PdfRectangle(0, 0, 5, 5))));
        Assert.Throws<ArgumentException>(() => pdf.ExportComments(new MemoryStream(), PdfFormDataFormat.Xml));
    }

    /// <summary>XFDF written by hand from ISO 19444-1: a note with rich text and a popup, a reply, a highlight and a polygon.</summary>
    [Fact]
    public void ReadsXfdfAnnotsFromTheSpec()
    {
        const string xfdf = """
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve">
              <f href="contract.pdf"/>
              <annots>
                <text page="0" rect="100,500,120,520" name="c1" title="Ada" subject="Note" color="#FF0000"
                      date="D:20261201103000+01'00'" flags="print,nozoom,norotate" icon="Help" opacity="0.75">
                  <contents-richtext><body xmlns="http://www.w3.org/1999/xhtml"><p>Read <b>this</b></p></body></contents-richtext>
                  <popup page="0" rect="130,420,330,520" open="yes"/>
                </text>
                <text page="0" rect="100,500,120,520" name="c2" title="Grace" inreplyto="c1" replyType="reply">
                  <contents>Agreed</contents>
                </text>
                <highlight page="1" rect="72,700,200,712" color="#FFFF00" coords="72,712,200,712,72,700,200,700"/>
                <polygon page="1" rect="0,0,100,100" width="2" style="dash" dashes="3,2" interior-color="#00FF00">
                  <vertices>10,10;90,10;50,90</vertices>
                </polygon>
                <text page="0" rect="0,0,10,10" inreplyto="already-in-the-pdf"><contents>Late reply</contents></text>
                <fileattachment page="0" rect="0,0,10,10"/>
                <square rect="0,0,10,10"/>
              </annots>
            </xfdf>
            """;
        PdfFormData data = PdfFormData.Read(Encoding.UTF8.GetBytes(xfdf));
        Assert.Equal("contract.pdf", data.FileName);
        Assert.Equal(5, data.Comments.Count);
        PdfWarning warning = Assert.Single(data.Warnings);
        Assert.Contains("2 of the XFDF's annotations", warning.Message, StringComparison.Ordinal);

        PdfTextAnnotation note = Assert.IsType<PdfTextAnnotation>(data.Comments[0].Annotation);
        Assert.Equal("Read this", note.Contents);
        Assert.Contains("<b>this</b>", note.RichContents, StringComparison.Ordinal);
        Assert.Equal("Ada", note.Author);
        Assert.Equal("Note", note.Subject);
        Assert.Equal("Help", note.Icon);
        Assert.Equal(new PdfRgbColor(1, 0, 0), note.Color);
        Assert.Equal(0.75, note.Opacity);
        Assert.Equal(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate, note.Flags);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(1)), note.ModificationDate);
        Assert.Equal(new PdfRectangle(130, 420, 330, 520), data.Comments[0].PopupRectangle);
        Assert.True(data.Comments[0].PopupOpen);
        Assert.Same(data.Comments[0], data.Comments[1].InReplyTo);

        PdfHighlightAnnotation highlight = Assert.IsType<PdfHighlightAnnotation>(data.Comments[2].Annotation);
        Assert.Equal(1, data.Comments[2].PageIndex);
        Assert.Equal(PdfTextMarkupAnnotation.Quad(new PdfRectangle(72, 700, 200, 712)), highlight.QuadPoints);
        PdfPolygonAnnotation polygon = Assert.IsType<PdfPolygonAnnotation>(data.Comments[3].Annotation);
        Assert.Equal([new PdfPoint(10, 10), new PdfPoint(90, 10), new PdfPoint(50, 90)], polygon.Vertices);
        Assert.Equal(2, polygon.BorderWidth);
        Assert.Equal(PdfBorderStyle.Dashed, polygon.BorderStyle);
        Assert.Equal([3.0, 2.0], polygon.BorderDash);
        Assert.Equal(new PdfRgbColor(0, 1, 0), polygon.InteriorColor);

        // A reply to an annotation not in the file goes to the one of that name on the page, when there is one.
        using PdfDocument pdf = Blank(2);
        PdfTextAnnotation existing = pdf.Pages[0].Annotations.Add(new PdfTextAnnotation(new PdfRectangle(0, 0, 10, 10), "Original") { Name = "already-in-the-pdf" });
        PdfCommentImportResult result = pdf.ImportComments(data);
        Assert.Equal(5, result.Added.Count);
        Assert.Equal(existing, result.Added[4].InReplyTo);
        Assert.Equal(result.Added[0], result.Added[1].InReplyTo);
    }

    /// <summary>FDF written by hand from ISO 32000-2, 12.7.8.3: annotations as objects with /Page, a popup and a reply.</summary>
    [Fact]
    public void ReadsFdfAnnotsFromTheSpec()
    {
        const string fdf = "%FDF-1.2\n"
            + "1 0 obj\n<< /FDF << /F (memo.pdf) /Annots [2 0 R 3 0 R 4 0 R 5 0 R 6 0 R] >> >>\nendobj\n"
            + "2 0 obj\n<< /Type /Annot /Subtype /Square /Page 0 /Rect [10 10 110 60] /C [0 0 1] /IC [1 1 0] /T (Ada) /NM (sq) /Contents (Box) /Popup 3 0 R"
            + " /AP << /N 7 0 R >> >>\nendobj\n"
            + "3 0 obj\n<< /Type /Annot /Subtype /Popup /Page 0 /Rect [120 10 320 110] /Parent 2 0 R >>\nendobj\n"
            + "4 0 obj\n<< /Type /Annot /Subtype /Text /Page 0 /Rect [10 70 30 90] /IRT 2 0 R /RT /Group /Contents (Grouped) >>\nendobj\n"
            + "5 0 obj\n<< /Type /Annot /Subtype /Link /Page 0 /Rect [0 0 5 5] >>\nendobj\n"
            + "6 0 obj\n<< /Type /Annot /Subtype /StrikeOut /Rect [0 0 5 5] /QuadPoints [0 5 5 5 0 0 5 0] >>\nendobj\n"
            + "7 0 obj\n<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length 3 >>\nstream\nq Q\nendstream\nendobj\n"
            + "trailer\n<< /Root 1 0 R >>\n%%EOF\n";
        PdfFormData data = PdfFormData.Read(Encoding.Latin1.GetBytes(fdf));
        Assert.Equal("memo.pdf", data.FileName);
        Assert.Equal(2, data.Comments.Count);
        Assert.Contains(data.Warnings, w => w.Message.Contains("2 of the FDF's annotations", StringComparison.Ordinal));

        PdfSquareAnnotation square = Assert.IsType<PdfSquareAnnotation>(data.Comments[0].Annotation);
        Assert.Equal(new PdfRgbColor(1, 1, 0), square.InteriorColor);
        Assert.Null(square.GetAppearance());
        Assert.False(square.Dictionary.ContainsKey("Page"));
        Assert.Equal(new PdfRectangle(120, 10, 320, 110), data.Comments[0].PopupRectangle);
        Assert.Same(data.Comments[0], data.Comments[1].InReplyTo);
        Assert.Equal(PdfReplyType.Group, data.Comments[1].Annotation.ReplyType);

        // Written back as XFDF, the group reply keeps its type and points at the square by name.
        string xfdf = Encoding.UTF8.GetString(data.ToBytes(PdfFormDataFormat.Xfdf));
        Assert.Contains("inreplyto=\"sq\"", xfdf, StringComparison.Ordinal);
        Assert.Contains("replyType=\"group\"", xfdf, StringComparison.Ordinal);
        Assert.Contains("interior-color=\"#FFFF00\"", xfdf, StringComparison.Ordinal);
    }

    [Fact]
    public void RepliesToUnnamedCommentsGetANameInXfdf()
    {
        PdfFormData data = new();
        PdfFormComment parent = new(0, new PdfTextAnnotation(new PdfRectangle(0, 0, 10, 10), "Question"));
        data.Comments.Add(parent);
        data.Comments.Add(new PdfFormComment(0, new PdfTextAnnotation(new PdfRectangle(0, 0, 10, 10), "Answer")) { InReplyTo = parent });

        PdfFormData back = PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Xfdf));
        Assert.Same(back.Comments[0], back.Comments[1].InReplyTo);
        Assert.NotNull(back.Comments[0].Annotation.Name);
        Assert.Null(parent.Annotation.Name);
    }

    [Fact]
    public void XmlAndTextLeaveCommentsOut()
    {
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("a", "1"));
        data.Comments.Add(new PdfFormComment(0, new PdfCaretAnnotation(new PdfRectangle(0, 0, 5, 5))));
        Assert.Empty(PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Xml)).Comments);
        Assert.Empty(PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Text)).Comments);
    }

    private static PdfRgbColor Round(PdfRgbColor color)
    {
        return new PdfRgbColor(Math.Round(color.Red, 2), Math.Round(color.Green, 2), Math.Round(color.Blue, 2));
    }
}
