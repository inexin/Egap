using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>HTML form controls and DOCX content controls exported as PDF form fields.</summary>
public sealed class FormFieldExportTests
{
    private static readonly PdfExportOptions WithFields = new()
    {
        FormFields = true,
        Layout = new LayoutOptions { Fonts = new FontSettings { UseSystemFonts = false } },
    };

    [Fact]
    public void DocxContentControlsBecomeFields()
    {
        Document word = new();
        Paragraph paragraph = word.AddSection().Body.AddParagraph("City: ");
        InlineContentControl city = new(word);
        city.Properties.Kind = ContentControlKind.PlainText;
        city.Properties.Tag = "city";
        city.AddRun("Oslo");
        paragraph.Inlines.Add(city);
        InlineContentControl choice = new(word);
        choice.Properties.Kind = ContentControlKind.DropDownList;
        choice.Properties.Tag = "colour";
        choice.Properties.Items = ["Red", "Green"];
        choice.AddRun("Green");
        paragraph.Inlines.Add(choice);

        // The list items survive a DOCX round trip.
        using MemoryStream docx = new();
        DocxFormat.Save(word, docx);
        docx.Position = 0;
        Document reread = DocxFormat.Load(docx);
        Assert.Equal(["Red", "Green"], reread.Descendants().OfType<InlineContentControl>().Single(c => c.Properties.Tag == "colour").Properties.Items);

        using PdfDocument pdf = Reopen(reread.ToPdf(WithFields));
        Assert.Equal("Oslo", Assert.IsType<PdfTextField>(pdf.Form.GetTerminalFields().Single(f => f.FullName == "city")).Value);
        Assert.Equal("Green", Assert.IsType<PdfComboBoxField>(pdf.Form.GetTerminalFields().Single(f => f.FullName == "colour")).Value);
    }

    [Theory]
    [InlineData(ContentControlKind.PlainText)]
    [InlineData(ContentControlKind.RichText)]
    public void ALineBreakInAControlIsKeptInItsValue(ContentControlKind kind)
    {
        Document word = new();
        Paragraph paragraph = word.AddSection().Body.AddParagraph("Address: ");
        InlineContentControl control = new(word);
        control.Properties.Kind = kind;
        control.AddRun("Street 1");
        control.Inlines.Add(new Break(word));
        control.AddRun("Oslo");
        paragraph.Inlines.Add(control);

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        PdfTextField field = Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields()));
        Assert.Equal("Street 1\nOslo", field.Value);
        Assert.True((field.Flags & PdfFieldFlags.Multiline) != 0);
        Assert.DoesNotContain("Oslo", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Contains("Address:", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public void AControlRunningOntoTheNextPageLeavesNoTextThere()
    {
        Document word = new();
        Section section = word.AddSection();
        for (int i = 0; i < 40; i++)
        {
            section.Body.AddParagraph("filler");
        }

        ContentControl block = new(word);
        block.Properties.Kind = ContentControlKind.RichText;
        for (int i = 0; i < 30; i++)
        {
            block.AddParagraph("inside " + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        section.Body.Blocks.Add(block);

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        Assert.True(pdf.Pages.Count > 1);
        Assert.All(pdf.Pages, p => Assert.DoesNotContain("inside", p.ExtractText(), StringComparison.Ordinal));
        Assert.Contains("inside 29", Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields())).Value, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeletedTrackedChangeIsNotPartOfTheValue()
    {
        Document word = new();
        InlineContentControl control = new(word);
        control.Properties.Kind = ContentControlKind.PlainText;
        control.AddRun("new");
        Run old = control.AddRun("old");
        old.Revision = new Revision(RevisionKind.Deletion, "A");
        word.AddSection().Body.AddParagraph().Inlines.Add(control);

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        Assert.Equal("new", Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields())).Value);
    }

    private static InlineContentControl Plain(Document word, string text)
    {
        InlineContentControl control = new(word);
        control.Properties.Kind = ContentControlKind.PlainText;
        control.AddRun(text);
        return control;
    }

    [Fact]
    public void AControlInAHeaderKeepsItsTextOnLaterPages()
    {
        Document word = new();
        Section section = word.AddSection();
        section.HeadersFooters.GetOrAdd(HeaderFooterKind.HeaderPrimary).AddParagraph().Inlines.Add(Plain(word, "Quarterly"));
        for (int i = 0; i < 100; i++)
        {
            section.Body.AddParagraph("filler");
        }

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        Assert.True(pdf.Pages.Count > 1);
        Assert.DoesNotContain("Quarterly", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.All(pdf.Pages.Skip(1), p => Assert.Contains("Quarterly", p.ExtractText(), StringComparison.Ordinal));
        Assert.Single(pdf.Form.GetTerminalFields());
    }

    [Fact]
    public void AControlInARepeatedFooterRowKeepsItsTextOnLaterPages()
    {
        Document word = new();
        Table table = word.AddSection().Body.AddTable(120, 1);
        table.Rows[^1].Format.IsFooter = true;
        table.Rows[^1].Cells[0].Paragraphs.Single().Inlines.Add(Plain(word, "Quarterly"));

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        Assert.True(pdf.Pages.Count > 1);
        Assert.DoesNotContain("Quarterly", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.All(pdf.Pages.Skip(1), p => Assert.Contains("Quarterly", p.ExtractText(), StringComparison.Ordinal));
        Assert.Single(pdf.Form.GetTerminalFields());
    }

    [Fact]
    public void ABlockControlLeavesTheTextBetweenItAndItsFootnote()
    {
        Document word = new();
        Section section = word.AddSection();
        ContentControl block = new(word);
        block.Properties.Kind = ContentControlKind.RichText;
        Paragraph inside = block.AddParagraph("inside");
        inside.AddFootnote("footnote words");
        section.Body.Blocks.Add(block);
        section.Body.AddParagraph("after the control");

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        string text = pdf.Pages[0].ExtractText();
        Assert.DoesNotContain("inside", text, StringComparison.Ordinal);
        Assert.Contains("after the control", text, StringComparison.Ordinal);
        Assert.Contains("footnote words", text, StringComparison.Ordinal);
        PdfTextField field = Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields()));
        Assert.Equal("inside", field.Value);
    }

    [Fact]
    public void ACommentInAControlIsNoPartOfItsValue()
    {
        Document word = new();
        InlineContentControl control = Plain(word, "Acme");
        Comment comment = new(word, "Reviewer");
        comment.Story.Blocks.Add(new Paragraph(word) { Inlines = { new Run(word, "Ask first") } });
        control.Inlines.Add(comment);
        word.AddSection().Body.AddParagraph().Inlines.Add(control);

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        Assert.Equal("Acme", Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields())).Value);
    }

    private static PdfDocument Reopen(PdfDocument pdf)
    {
        using (pdf)
        {
            using MemoryStream saved = new();
            pdf.Save(saved);
            return PdfDocument.Open(saved.ToArray());
        }
    }

    [Fact]
    public void AControlWrappingOverTwoLinesLeavesTheTextBesideItAlone()
    {
        Document word = new();
        Paragraph paragraph = word.AddSection().Body.AddParagraph(string.Concat(Enumerable.Repeat("lead ", 14)) + "BEFORE ");
        InlineContentControl control = new(word);
        control.Properties.Kind = ContentControlKind.PlainText;
        control.Properties.Tag = "long";
        control.AddRun(string.Join(' ', Enumerable.Repeat("value", 10)));
        paragraph.Inlines.Add(control);
        paragraph.AddRun(" AFTER end");

        using PdfDocument pdf = Reopen(word.ToPdf(WithFields));

        string text = pdf.Pages[0].ExtractText();
        Assert.Contains("BEFORE", text, StringComparison.Ordinal);
        Assert.Contains("AFTER end", text, StringComparison.Ordinal);
        Assert.DoesNotContain("value", text, StringComparison.Ordinal);
        Assert.Equal(string.Join(' ', Enumerable.Repeat("value", 10)), Assert.IsType<PdfTextField>(Assert.Single(pdf.Form.GetTerminalFields())).Value);
    }
}
