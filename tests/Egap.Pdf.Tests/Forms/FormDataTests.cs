using System.Text;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Forms;

/// <summary>
/// Form data in FDF (ISO 32000-2, 12.7.8), XFDF (ISO 19444-1), Acrobat's XML and tab-delimited text: fixtures written from
/// the specs, filling a form from them, and round trips through every format.
/// </summary>
public sealed class FormDataTests
{
    private static readonly PdfReadOptions Strict = new() { Strict = true };

    /// <summary>
    /// customer (10) with kids name (11, text) and city (12, text, read-only); agree (13, check box On); size (14, radio S
    /// and M); colour (15, combo r and g); extras (16, multi-select list A, B, C); note (17, multiline text); go (18, push
    /// button); pet (19, radio whose /Opt gives Cat and Dog for states 0 and 1).
    /// </summary>
    private static byte[] Blank()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R 13 0 R 14 0 R 15 0 R 16 0 R 17 0 R 18 0 R 19 0 R] /DA (/Helv 0 Tf 0 g)"
                + " /DR << /Font << /Helv 40 0 R >> >> >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Annots [11 0 R 12 0 R 13 0 R 20 0 R 21 0 R 15 0 R 16 0 R 17 0 R 18 0 R 22 0 R 23 0 R] >>")
            .Object(10, "<< /T (customer) /Kids [11 0 R 12 0 R] >>")
            .Object(11, "<< /T (name) /FT /Tx /Parent 10 0 R /Subtype /Widget /Rect [0 0 100 20] >>")
            .Object(12, "<< /T (city) /FT /Tx /Ff 1 /Parent 10 0 R /Subtype /Widget /Rect [0 30 100 50] >>")
            .Object(13, "<< /T (agree) /FT /Btn /Subtype /Widget /Rect [0 60 10 70] /AS /Off /AP << /N << /On 30 0 R /Off 30 0 R >> >> >>")
            .Object(14, "<< /T (size) /FT /Btn /Ff 49152 /Kids [20 0 R 21 0 R] >>")
            .Object(15, "<< /T (colour) /FT /Ch /Ff 131072 /Subtype /Widget /Rect [0 100 100 120] /Opt [[(r) (Red)] [(g) (Green)]] >>")
            .Object(16, "<< /T (extras) /FT /Ch /Ff 2097152 /Subtype /Widget /Rect [0 130 100 190] /Opt [(A) (B) (C)] /DA (/Helv 10 Tf 0 g) >>")
            .Object(17, "<< /T (note) /FT /Tx /Ff 4096 /Subtype /Widget /Rect [100 0 200 100] /DA (/Helv 10 Tf 0 g) >>")
            .Object(18, "<< /T (go) /FT /Btn /Ff 65536 /Subtype /Widget /Rect [100 200 150 220] >>")
            .Object(19, "<< /T (pet) /FT /Btn /Ff 49152 /Opt [(Cat) (Dog)] /Kids [22 0 R 23 0 R] >>")
            .Object(20, "<< /Type /Annot /Subtype /Widget /Parent 14 0 R /Rect [0 80 10 90] /AS /Off /AP << /N << /S 30 0 R /Off 30 0 R >> >> >>")
            .Object(21, "<< /Type /Annot /Subtype /Widget /Parent 14 0 R /Rect [20 80 30 90] /AS /Off /AP << /N << /M 30 0 R /Off 30 0 R >> >> >>")
            .Object(22, "<< /Type /Annot /Subtype /Widget /Parent 19 0 R /Rect [0 250 10 260] /AS /Off /AP << /N << /0 30 0 R /Off 30 0 R >> >> >>")
            .Object(23, "<< /Type /Annot /Subtype /Widget /Parent 19 0 R /Rect [20 250 30 260] /AS /Off /AP << /N << /1 30 0 R /Off 30 0 R >> >> >>")
            .Stream(30, "/Type /XObject /Subtype /Form /BBox [0 0 10 10]", "q Q"u8.ToArray())
            .Object(40, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        return file.StartXref(file.XrefTable("/Size 41 /Root 1 0 R /ID [<0102> <0304>]")).ToArray();
    }

    private static PdfDocument Filled()
    {
        PdfDocument pdf = PdfDocument.Open(Blank());
        Field<PdfTextField>(pdf, "customer.name").Value = "Ada Åsen";
        Field<PdfTextField>(pdf, "customer.city").Value = "Tromsø";
        Field<PdfCheckBoxField>(pdf, "agree").IsChecked = true;
        Field<PdfRadioButtonField>(pdf, "size").Value = "M";
        Field<PdfComboBoxField>(pdf, "colour").Value = "g";
        Field<PdfListBoxField>(pdf, "extras").Select("A", "C");
        Field<PdfTextField>(pdf, "note").Value = "Line one\nLine\ttwo \"quoted\"";
        Field<PdfRadioButtonField>(pdf, "pet").Value = "1";
        return pdf;
    }

    private static T Field<T>(PdfDocument pdf, string name)
        where T : PdfField
    {
        Assert.True(pdf.Form.TryGetField(name, out PdfField field), name);
        return Assert.IsType<T>(field);
    }

    private static Dictionary<string, string> Values(PdfDocument pdf)
    {
        return pdf.Form.ExportData().Fields.ToDictionary(v => v.Name, v => string.Join("|", v.Values));
    }

    private static PdfFormData Read(string text)
    {
        return PdfFormData.Read(Encoding.UTF8.GetBytes(text));
    }

    private static string Value(PdfFormData data, string name)
    {
        Assert.True(data.TryGetValue(name, out PdfFormValue value), name);
        return string.Join("|", value.Values);
    }

    [Fact]
    public void ReadsFdfWithoutACrossReference()
    {
        // 12.7.8.2: the cross-reference is optional in FDF; nested fields are /Kids, a button value is a name.
        PdfFormData data = Read("""
            %FDF-1.2
            1 0 obj
            << /FDF << /F (order.pdf) /Fields [
              << /T (customer) /Kids [ << /T (name) /V (Ada) >> << /T (city) /V <FEFF00540072006F006D007300F8> >> ] >>
              << /T (agree) /V /On >>
              << /T (extras) /V [(A) (C)] >>
              << /T (bio) /RV (<?xml version="1.0"?><body xmlns="http://www.w3.org/1999/xhtml"><p>First</p><p><b>Second</b></p></body>) >>
              << /T (empty) >>
            ] /JavaScript << /Before (app.alert\(1\)) >> >> >>
            endobj
            trailer
            << /Root 1 0 R >>
            %%EOF
            """);

        Assert.Equal(PdfFormDataFormat.Fdf, data.Format);
        Assert.Equal("order.pdf", data.FileName);
        Assert.Equal(["customer.name", "customer.city", "agree", "extras", "bio"], data.Fields.Select(f => f.Name));
        Assert.Equal("Ada", Value(data, "customer.name"));
        Assert.Equal("Tromsø", Value(data, "customer.city"));
        Assert.Equal("On", Value(data, "agree"));
        Assert.Equal("A|C", Value(data, "extras"));
        Assert.Equal("First\nSecond", Value(data, "bio"));
        PdfWarning warning = Assert.Single(data.Warnings);
        Assert.Equal(PdfWarningCode.FormDataIgnored, warning.Code);
        Assert.Contains("JavaScript", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsFdfWithACrossReferenceAndIndirectFields()
    {
        FileBuilder file = new FileBuilder("%FDF-1.2\n%âãÏÓ\n")
            .Object(1, "<< /FDF << /Fields [2 0 R] /F << /Type /Filespec /F (a.pdf) /UF (å.pdf) >> /Pages [] >> >>")
            .Object(2, "<< /T (size) /V /M /Kids [3 0 R] >>")
            .Object(3, "<< /T (inner) /V (x) >>");
        PdfFormData data = PdfFormData.Read(file.StartXref(file.XrefTable("/Size 4 /Root 1 0 R")).ToArray());

        Assert.Equal(["size", "size.inner"], data.Fields.Select(f => f.Name));
        Assert.Equal("å.pdf", data.FileName);
        Assert.Contains(data.Warnings, w => w.Message.Contains("page templates", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadsXfdf()
    {
        PdfFormData data = Read("""
            <?xml version="1.0" encoding="UTF-8"?>
            <xfdf xmlns="http://ns.adobe.com/xfdf/" xml:space="preserve">
              <f href="order.pdf"/>
              <fields>
                <field name="customer">
                  <field name="name"><value>Ada &amp; co</value></field>
                  <field name="city"><value>Troms&#xF8;</value></field>
                </field>
                <field name="extras"><value>A</value><value>C</value></field>
                <field name="bio"><value-richtext><body xmlns="http://www.w3.org/1999/xhtml"><p>One</p><p>Two</p></body></value-richtext></field>
                <field name="parent-only"><field name="kid"><value></value></field></field>
              </fields>
              <annots><text page="0"/></annots>
            </xfdf>
            """);

        Assert.Equal(PdfFormDataFormat.Xfdf, data.Format);
        Assert.Equal("order.pdf", data.FileName);
        Assert.Equal(["customer.name", "customer.city", "extras", "bio", "parent-only.kid"], data.Fields.Select(f => f.Name));
        Assert.Equal("Ada & co", Value(data, "customer.name"));
        Assert.Equal("Tromsø", Value(data, "customer.city"));
        Assert.Equal("A|C", Value(data, "extras"));
        Assert.Equal("One\nTwo", Value(data, "bio"));
        Assert.Equal("", Value(data, "parent-only.kid"));
        Assert.Contains(data.Warnings, w => w.Message.Contains("annotations", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadsAcrobatXml()
    {
        PdfFormData data = Read("""
            <?xml version="1.0" encoding="UTF-8"?>
            <fields xmlns:xfdf="http://ns.adobe.com/xfdf-transition/">
              <customer>
                <name>Ada</name>
                <city>Bergen</city>
              </customer>
              <first_x0020_name>Lin</first_x0020_name>
              <x xfdf:original="2nd line">two</x>
              <extras>A</extras>
              <extras>B</extras>
            </fields>
            """);

        Assert.Equal(PdfFormDataFormat.Xml, data.Format);
        Assert.Equal(["customer.name", "customer.city", "first name", "2nd line", "extras"], data.Fields.Select(f => f.Name));
        Assert.Equal("A|B", Value(data, "extras"));
        Assert.Equal("two", Value(data, "2nd line"));
    }

    [Fact]
    public void ReadsTabDelimitedTextWithEveryRecord()
    {
        string text = "customer.name\tagree\tnote\r\nAda\tOn\t\"two\nlines, a \"\"quote\"\"\"\r\nLin\tOff\tplain\r\n\r\n";
        byte[] utf16 = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)];

        foreach (byte[] bytes in (byte[][])[Encoding.UTF8.GetBytes(text), utf16, Encoding.Unicode.GetBytes(text)])
        {
            PdfFormData data = PdfFormData.Read(bytes);

            Assert.Equal(PdfFormDataFormat.Text, data.Format);
            Assert.Equal(2, data.Records.Count);
            Assert.Equal("two\nlines, a \"quote\"", Value(data, "note"));
            Assert.Equal(["Lin", "Off", "plain"], data.Records[1].Select(v => v.Value));
        }
    }

    [Fact]
    public void DetectsTheFormatFromTheBytes()
    {
        Assert.Equal(PdfFormDataFormat.Fdf, PdfFormData.DetectFormat("\n%FDF-1.2\n"u8));
        Assert.Equal(PdfFormDataFormat.Xfdf, PdfFormData.DetectFormat("﻿<?xml version=\"1.0\"?><!-- c --><xfdf/>"u8));
        Assert.Equal(PdfFormDataFormat.Xfdf, PdfFormData.DetectFormat("<x:xfdf xmlns:x='http://ns.adobe.com/xfdf/'/>"u8));
        Assert.Equal(PdfFormDataFormat.Xml, PdfFormData.DetectFormat("  <fields><a>1</a></fields>"u8));
        Assert.Equal(PdfFormDataFormat.Text, PdfFormData.DetectFormat("a\tb\n1\t2\n"u8));
    }

    [Fact]
    public void DamagedDataThrowsAPdfException()
    {
        Assert.Throws<PdfException>(() => Read("%FDF-1.2\n1 0 obj\n<< /Other 1 >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF"));
        Assert.Throws<PdfException>(() => Read("<xfdf><fields>"));
    }

    [Fact]
    public void ImportFillsFieldsAndRedrawsWidgets()
    {
        using PdfDocument pdf = PdfDocument.Open(Blank());
        PdfFormData data = Read("""
            <xfdf xmlns="http://ns.adobe.com/xfdf/">
              <fields>
                <field name="customer"><field name="name"><value>Ada</value></field><field name="city"><value>Oslo</value></field></field>
                <field name="agree"><value>On</value></field>
                <field name="size"><value>M</value></field>
                <field name="colour"><value>blue</value></field>
                <field name="extras"><value>B</value><value>C</value></field>
                <field name="pet"><value>Dog</value></field>
                <field name="go"><value>x</value></field>
                <field name="missing"><value>x</value></field>
              </fields>
            </xfdf>
            """);

        PdfFormImportResult result = pdf.Form.ImportData(data);

        Assert.Equal(["customer.name", "customer.city", "agree", "size", "extras", "pet"], result.Filled);
        Assert.Equal(["missing"], result.Unknown);
        Assert.Equal(["customer.city"], result.ReadOnly);
        Assert.Equal(["colour", "go"], result.Rejected);
        Assert.Equal("Oslo", Field<PdfTextField>(pdf, "customer.city").Value);
        Assert.Contains("(Ada) Tj", Encoding.Latin1.GetString(Field<PdfTextField>(pdf, "customer.name").Widgets[0].GetAppearance()!.GetDecodedBytes()), StringComparison.Ordinal);
        Assert.Equal("On", Field<PdfCheckBoxField>(pdf, "agree").Widgets[0].AppearanceState);
        Assert.Equal("M", Field<PdfRadioButtonField>(pdf, "size").Value);
        Assert.Equal("1", Field<PdfRadioButtonField>(pdf, "pet").Value);
        Assert.Equal(["B", "C"], Field<PdfListBoxField>(pdf, "extras").Values);
        Assert.Null(Field<PdfComboBoxField>(pdf, "colour").Value);
    }

    [Fact]
    public void SkipReadOnlyLeavesReadOnlyFieldsAlone()
    {
        using PdfDocument pdf = PdfDocument.Open(Blank());
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("customer.city", "Oslo"));
        data.Fields.Add(new PdfFormValue("customer.name", "Ada"));

        PdfFormImportResult result = pdf.Form.ImportData(data, new PdfFormImportOptions { SkipReadOnly = true });

        Assert.Equal(["customer.name"], result.Filled);
        Assert.Equal(["customer.city"], result.ReadOnly);
        Assert.Null(Field<PdfTextField>(pdf, "customer.city").Value);
    }

    [Fact]
    public void ImportTakesARecordOfText()
    {
        using PdfDocument pdf = PdfDocument.Open(Blank());
        PdfFormData data = PdfFormData.Read("customer.name\textras\nAda\t\"A\nB\"\nLin\t\n"u8.ToArray());

        Assert.Equal(["customer.name", "extras"], pdf.Form.ImportData(data, new PdfFormImportOptions { Record = 0 }).Filled);
        Assert.Equal(["A", "B"], Field<PdfListBoxField>(pdf, "extras").Values);
        pdf.Form.ImportData(data, new PdfFormImportOptions { Record = 1 });
        Assert.Equal("Lin", Field<PdfTextField>(pdf, "customer.name").Value);
        Assert.Empty(Field<PdfListBoxField>(pdf, "extras").Values);
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.Form.ImportData(data, new PdfFormImportOptions { Record = 2 }));
    }

    [Fact]
    public void ExportGivesEveryFieldWithAValueKind()
    {
        using PdfDocument pdf = Filled();

        PdfFormData data = pdf.Form.ExportData();

        Assert.Equal(["customer.name", "customer.city", "agree", "size", "colour", "extras", "note", "pet"], data.Fields.Select(f => f.Name));
        Assert.Equal("Dog", Value(data, "pet"));
        Assert.Equal("A|C", Value(data, "extras"));
        Assert.Equal(["customer.name", "customer.city"], pdf.Form.ExportData([pdf.Form[0]]).Fields.Select(f => f.Name));
    }

    [Fact]
    public void FdfExportNamesTheFileAndNestsFields()
    {
        using PdfDocument pdf = Filled();
        using MemoryStream output = new();

        pdf.Form.ExportData(output, PdfFormDataFormat.Fdf, fileName: "order.pdf");

        string text = Encoding.Latin1.GetString(output.ToArray());
        Assert.StartsWith("%FDF-1.2\n", text, StringComparison.Ordinal);
        Assert.Contains("/F (order.pdf)", text, StringComparison.Ordinal);
        Assert.Contains("/T (customer) /Kids [<< /T (name)", text.Replace("<</", "<< /", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("/V /On", text, StringComparison.Ordinal);
        PdfFormData back = PdfFormData.Read(output.ToArray());
        Assert.Equal("order.pdf", back.FileName);
        Assert.Empty(back.Warnings);
    }

    [Theory]
    [InlineData(PdfFormDataFormat.Fdf)]
    [InlineData(PdfFormDataFormat.Xfdf)]
    [InlineData(PdfFormDataFormat.Xml)]
    [InlineData(PdfFormDataFormat.Text)]
    public void ValuesRoundTripIntoABlankCopy(PdfFormDataFormat format)
    {
        using PdfDocument filled = Filled();
        using MemoryStream output = new();
        filled.Form.ExportData(output, format, fileName: "order.pdf");
        Assert.Equal(format, PdfFormData.DetectFormat(output.ToArray()));

        using PdfDocument blank = PdfDocument.Open(Blank());
        output.Position = 0;
        PdfFormImportResult result = blank.Form.ImportData(output);

        Assert.Empty(result.Unknown);
        Assert.Empty(result.Rejected);
        Assert.Equal(Values(filled), Values(blank));
        using MemoryStream saved = new();
        blank.Save(saved);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray(), Strict);
        Assert.Equal(Values(filled), Values(reopened));
    }

    [Theory]
    [InlineData(PdfFormDataFormat.Fdf)]
    [InlineData(PdfFormDataFormat.Xfdf)]
    [InlineData(PdfFormDataFormat.Xml)]
    [InlineData(PdfFormDataFormat.Text)]
    public void DataRoundTripsWithoutAPdf(PdfFormDataFormat format)
    {
        PdfFormData data = new() { FileName = "f.pdf" };
        data.Fields.Add(new PdfFormValue("a.b", "x < y & \"z\""));
        data.Fields.Add(new PdfFormValue("a.c", "å中\U0001F600"));
        data.Fields.Add(new PdfFormValue("list", ["1", "2"]));
        data.Fields.Add(new PdfFormValue("with space", "v"));

        PdfFormData back = PdfFormData.Read(data.ToBytes(format));

        Assert.Equal(data.Fields.Select(f => f.Name), back.Fields.Select(f => f.Name));
        Assert.Equal("x < y & \"z\"", Value(back, "a.b"));
        Assert.Equal("å中\U0001F600", Value(back, "a.c"));
        Assert.Equal(format == PdfFormDataFormat.Text ? "1\n2" : "1|2", Value(back, "list"));
        Assert.Equal(format is PdfFormDataFormat.Fdf or PdfFormDataFormat.Xfdf ? "f.pdf" : null, back.FileName);
    }

    [Fact]
    public void FdfValuesThatLookLikeObjectsReadBack()
    {
        // FDF is written with a cross-reference, so a reader does not scan and take a value for an object or a trailer.
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("a", "x\n1 0 obj\n<< /FDF << /Fields [] >> >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n"));
        data.Fields.Add(new PdfFormValue("b", "y"));

        PdfFormData back = PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Fdf));

        Assert.Equal(data.Fields.Select(f => f.Value), back.Fields.Select(f => f.Value));
    }

    /// <summary>
    /// A long run of same-named XML leaves is one field's values, gathered in one pass (rebuilding the value for each one
    /// made reading quadratic), and each value counts towards the limit on values read.
    /// </summary>
    [Fact]
    public void ManySameNamedXmlLeavesReadInOnePass()
    {
        const int count = 200_000;
        StringBuilder xml = new("<?xml version=\"1.0\"?><fields>", (count * 8) + 64);
        xml.Insert(xml.Length, "<a>x</a>", count).Append("<b>y</b><a>z</a></fields>");
        PdfFormData data = PdfFormData.Read(Encoding.UTF8.GetBytes(xml.ToString()));
        Assert.Equal(["a", "b", "a"], data.Fields.Select(f => f.Name));
        Assert.Equal(count, data.Fields[0].Values.Count);
        Assert.Equal("z", data.Fields[2].Value);
        Assert.Empty(data.Warnings);

        StringBuilder many = new("<?xml version=\"1.0\"?><fields>");
        many.Insert(many.Length, "<a/>", PdfFormData.MaxFields + 1).Append("</fields>");
        PdfFormData limited = PdfFormData.Read(Encoding.UTF8.GetBytes(many.ToString()));
        Assert.Empty(limited.Fields);
        Assert.Contains(limited.Warnings, w => w.Message.Contains("Only the first", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(PdfFormDataFormat.Fdf)]
    [InlineData(PdfFormDataFormat.Xfdf)]
    [InlineData(PdfFormDataFormat.Xml)]
    public void DeeplyNestedNamesReadBack(PdfFormDataFormat format)
    {
        // Past 32 levels the rest of the name is written as one partial name, which reads back to the same full name.
        string name = string.Join('.', Enumerable.Range(0, 200).Select(i => $"n{i}"));
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue(name, "deep"));

        PdfFormData back = PdfFormData.Read(data.ToBytes(format));

        Assert.Equal(name, Assert.Single(back.Fields).Name);
    }

    [Fact]
    public void TextThatStartsLikeFdfOrXmlStaysText()
    {
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("%FDF-1.2", "1"));
        data.Fields.Add(new PdfFormValue("<x>", "2"));
        Assert.Equal(PdfFormDataFormat.Text, PdfFormData.DetectFormat(data.ToBytes(PdfFormDataFormat.Text)));

        data.Fields.RemoveAt(0);
        PdfFormData back = PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Text));
        Assert.Equal(["<x>"], back.Fields.Select(f => f.Name));
    }

    [Fact]
    public void TextKeepsEveryRecord()
    {
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("a", "1"));
        data.AddRecord().Add(new PdfFormValue("b", "2"));

        PdfFormData back = PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Text));

        Assert.Equal(2, back.Records.Count);
        Assert.Equal(["1", ""], back.Records[0].Select(v => v.Value));
        Assert.Equal(["", "2"], back.Records[1].Select(v => v.Value));
    }

    /// <summary>With one column, an empty value would be a blank line, which reading leaves out; it is quoted instead.</summary>
    [Fact]
    public void TextWithOneColumnKeepsEmptyRecords()
    {
        PdfFormData data = new();
        data.Fields.Add(new PdfFormValue("a", "1"));
        data.AddRecord().Add(new PdfFormValue("a", ""));
        data.AddRecord().Add(new PdfFormValue("a", (string?)null));
        data.AddRecord().Add(new PdfFormValue("a", "4"));

        PdfFormData back = PdfFormData.Read(data.ToBytes(PdfFormDataFormat.Text));

        Assert.Equal(4, back.Records.Count);
        Assert.Equal(["1", "", "", "4"], back.Records.Select(r => r.Single().Value));
    }
}
