using System.Text;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Forms;

/// <summary>Field trees, field appearances, rich text, flattening, button export values and XFA check boxes.</summary>
public sealed class FormRobustnessTests
{
    private static PdfDocument Open(string fields, params (int Number, string Body)[] objects)
    {
        FileBuilder file = new FileBuilder()
            .Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << {fields} >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [{string.Join(' ', objects.Where(o => o.Body.Contains("/Widget", StringComparison.Ordinal)).Select(o => $"{o.Number} 0 R"))}] >>");
        foreach ((int number, string body) in objects)
        {
            file.Object(number, body);
        }

        return PdfDocument.Open(file.StartXref(file.XrefTable($"/Size {objects.Max(o => o.Number) + 1} /Root 1 0 R")).ToArray());
    }

    private static PdfDocument Text(string entries, string rect = "[10 10 210 110]", string form = "")
    {
        return Open($"/Fields [10 0 R] /DA (/Helv 10 Tf 0 g) {form}", (10, $"<< /T (a) /FT /Tx /Subtype /Widget /Rect {rect} {entries} >>"));
    }

    private static PdfTextField Field(PdfDocument pdf) => Assert.IsType<PdfTextField>(pdf.Form[0]);

    private static string Appearance(PdfField field)
    {
        return Encoding.Latin1.GetString(Assert.IsType<PdfStream>(field.Widgets[0].GetAppearance()).GetDecodedBytes());
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void FieldsThatSeveralParentsListAreTakenOnce()
    {
        // Two fields a level, each listing both fields of the next: 2 to the 14th paths through 29 fields.
        const int levels = 14;
        List<(int, string)> objects = [(10, "<< /T (root) /Kids [11 0 R 12 0 R] >>")];
        for (int level = 0; level < levels; level++)
        {
            int a = 11 + (2 * level);
            string kids = level + 1 < levels ? $"/Kids [{a + 2} 0 R {a + 3} 0 R]" : "/FT /Tx";
            objects.Add((a, $"<< /T (a) {kids} >>"));
            objects.Add((a + 1, $"<< /T (b) {kids} >>"));
        }

        using PdfDocument pdf = Open("/Fields [10 0 R]", [.. objects]);

        Assert.Equal((2 * levels) + 1, pdf.Form.GetAllFields().Count);
        Assert.Equal(2, pdf.Form.GetTerminalFields().Count);
        pdf.Form.Reset([pdf.Form[0]]);
    }

    private const string SharedWidget = "<< /Type /Annot /Subtype /Widget /Rect [10 10 50 50] >>";

    [Fact]
    [Trait("Category", "Timing")]
    public void FieldsThatShareOneLongKidsArrayReadItOnce()
    {
        string fields = string.Concat(Enumerable.Repeat("<< /T (a) /FT /Tx /Kids 11 0 R >>", 4000));
        string kids = "[" + string.Concat(Enumerable.Repeat("12 0 R ", 100_000)) + "]";
        using PdfDocument pdf = Open($"/Fields [{fields}]", (11, kids), (12, SharedWidget));

        Bounded.Ends(
            () =>
            {
                Assert.Equal(4000, pdf.Form.GetAllFields().Count);
                Assert.Equal(4000, pdf.Form.GetTerminalFields().Count);
                Assert.True(pdf.Form.TryGetField("a", out PdfField field));
                Assert.Single(field.Widgets);
                pdf.Form.Flatten();
            },
            seconds: 15);
        Assert.False(pdf.Form.Exists);
    }

    [Fact]
    public void ALongKidsArrayIsReadAgainAfterAChange()
    {
        string kids = string.Join(' ', Enumerable.Range(11, 40).Select(n => $"{n} 0 R"));
        using PdfDocument pdf = Open(
            "/Fields [10 0 R]",
            [(10, $"<< /T (a) /FT /Tx /Kids [{kids}] >>"), .. Enumerable.Range(11, 40).Select(n => (n, SharedWidget))]);
        PdfField field = pdf.Form[0];
        Assert.Equal(40, field.Widgets.Count);
        Assert.True(field.IsTerminal);

        PdfArray array = field.Dictionary.Get<PdfArray>("Kids")!;
        array.RemoveAt(0);
        Assert.Equal(39, field.Widgets.Count);

        array.Get<PdfDictionary>(0)!["T"] = PdfString.FromText("b");
        Assert.False(field.IsTerminal);
        Assert.Equal("b", Assert.Single(field.Kids).PartialName);
        Assert.Equal(38, field.Widgets.Count);

        pdf.Objects.Set((PdfReference)array[1], new PdfInteger(1));
        Assert.Equal(37, field.Widgets.Count);
    }

    [Fact]
    public void AMultiLineValueWithBreaksAndTabsIsDrawn()
    {
        using PdfDocument pdf = Text("/Ff 4096");
        Field(pdf).Value = "Line one\r\nLine\ttwo";

        string drawn = Appearance(Field(pdf));
        Assert.Contains("(Line one) Tj", drawn, StringComparison.Ordinal);
        Assert.Contains("(Line two) Tj", drawn, StringComparison.Ordinal);
        Assert.Empty(pdf.Warnings);
    }

    [Fact]
    public void WrappingALongValueAllocatesInProportionToIt()
    {
        using PdfDocument pdf = Text("/Ff 4096 /DA (/Helv 0.001 Tf 0 g)");
        long before = GC.GetAllocatedBytesForCurrentThread();
        Field(pdf).Value = new string('i', 20_000);

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20_000_000);
        Assert.Equal(1, Count(Appearance(Field(pdf)), " Tj"));
    }

    [Fact]
    public void AMultiLineFieldDrawsNoMoreThanTenThousandLines()
    {
        using PdfDocument pdf = Text("/Ff 4096", rect: "[10 10 11 110]");
        Field(pdf).Value = new string('i', 12_000);

        Assert.Equal(10_000, Count(Appearance(Field(pdf)), " Tj"));
    }

    [Fact]
    public void WordsWrapBetweenSpaces()
    {
        using PdfDocument pdf = Text("/Ff 4096", rect: "[0 0 40 100]");
        Field(pdf).Value = "alpha beta gamma";

        string drawn = Appearance(Field(pdf));
        Assert.Contains("(alpha) Tj", drawn, StringComparison.Ordinal);
        Assert.Contains("(beta) Tj", drawn, StringComparison.Ordinal);
        Assert.Contains("(gamma) Tj", drawn, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[-1e308 0 1e308 10]", "/DA (/Helv 10 Tf 0 g)")]
    [InlineData("[10 10 110 30]", "/DA (/Helv 1e308 Tf 0 g)")]
    public void AWidgetWithHugeNumbersIsNotDrawn(string rect, string appearance)
    {
        using PdfDocument pdf = Text($"/V (x\\ny) /Ff 4096 {appearance}", rect, "/NeedAppearances true");

        using (pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken))
        {
        }

        Field(pdf).Value = "new";
        Assert.Null(Field(pdf).Widgets[0].GetAppearance());
    }

    [Fact]
    public void SettingTextRemovesRichText()
    {
        using PdfDocument pdf = Text("/Ff 33554432 /V (first) /RV (<body><p>first</p></body>)");
        Field(pdf).Value = "second";

        Assert.Null(Field(pdf).RichValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResetKeepsSignaturesAndPushButtons(bool named)
    {
        using PdfDocument pdf = Open(
            "/Fields [10 0 R 11 0 R 12 0 R] /DA (/Helv 10 Tf 0 g)",
            (10, "<< /T (a) /FT /Tx /Ff 33554432 /V (typed) /RV (<body><p>typed</p></body>) /Subtype /Widget /Rect [0 0 100 20] >>"),
            (11, "<< /T (signed) /FT /Sig /V 13 0 R /Subtype /Widget /Rect [0 30 100 50] >>"),
            (12, "<< /T (go) /FT /Btn /Ff 65536 /V (kept) /Subtype /Widget /Rect [0 60 100 80] >>"),
            (13, "<< /Type /Sig /Filter /Adobe.PPKLite /Contents <00> >>"));

        pdf.Form.Reset(named ? [pdf.Form[0], pdf.Form[1], pdf.Form[2]] : null);

        Assert.Null(Field(pdf).Value);
        Assert.Null(Field(pdf).RichValue);
        Assert.True(Assert.IsType<PdfSignatureField>(pdf.Form[1]).IsSigned);
        Assert.NotNull(pdf.Form[2].RawValue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FlattenKeepsAnAppearanceItCannotDrawAnew(bool needAppearances)
    {
        // A second widget without an appearance has Flatten draw the field even when NeedAppearances is not asked.
        using PdfDocument pdf = Open(
            $"/Fields [10 0 R] /DA (/Helv 10 Tf 0 g) /NeedAppearances {(needAppearances ? "true" : "false")}",
            (10, "<< /T (a) /FT /Tx /V <FEFF041F04400438> /Kids [11 0 R 12 0 R] >>"),
            (11, "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [10 10 110 30] /AP << /N 13 0 R >> >>"),
            (12, "<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [10 50 110 70] >>"),
            (13, "<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] /Length 0 >>\nstream\n\nendstream"));

        Assert.Equal(1, pdf.Form.Flatten());
        Assert.Single(pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!);
    }

    [Fact]
    public void NumericExportValuesRoundTrip()
    {
        const string states = "/AP << /N << /{0} 20 0 R /Off 20 0 R >> >>";
        static string Widget(int state) => $"<< /Type /Annot /Subtype /Widget /Parent 10 0 R /Rect [0 {state * 20} 10 {(state * 20) + 10}] {string.Format(System.Globalization.CultureInfo.InvariantCulture, states, state)} >>";
        using PdfDocument pdf = Open(
            "/Fields [10 0 R]",
            (10, "<< /T (rating) /FT /Btn /Ff 49152 /Opt [(1) (2) (3)] /V /0 /Kids [11 0 R 12 0 R 13 0 R] >>"),
            (11, Widget(0)),
            (12, Widget(1)),
            (13, Widget(2)),
            (20, "<< /Length 0 >>\nstream\n\nendstream"));
        PdfFormData data = pdf.Form.ExportData();
        Assert.Equal("1", data.Fields[0].Value);

        pdf.Form.ImportData(data);

        Assert.Equal("0", Assert.IsType<PdfRadioButtonField>(pdf.Form[0]).Value);
    }

    private static PdfDocument Xfa(string value, bool isOn, string items = "<items><text>Y</text><text>N</text></items>")
    {
        string template = $"<template xmlns=\"http://www.xfa.org/schema/xfa-template/3.3/\"><subform name=\"form1\"><subform><field name=\"agree\"><ui><checkButton/></ui>{items}</field></subform></subform></template>";
        string datasets = $"<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><form1><agree>{value}</agree></form1></xfa:data></xfa:datasets>";
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /XFA [(template) 30 0 R (datasets) 31 0 R] >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [11 0 R] >>")
            .Object(10, "<< /T (form1[0]) /Kids [11 0 R] >>")
            .Object(11, $"<< /T (agree[0]) /Parent 10 0 R /FT /Btn /V /{(isOn ? "1" : "Off")} /Subtype /Widget /Rect [0 30 10 40] /AP << /N << /1 32 0 R /Off 32 0 R >> >> >>")
            .Stream(30, "", Encoding.UTF8.GetBytes(template))
            .Stream(31, "", Encoding.UTF8.GetBytes(datasets))
            .Stream(32, "/Type /XObject /Subtype /Form /BBox [0 0 10 10]", "q Q"u8.ToArray());
        return PdfDocument.Open(file.StartXref(file.XrefTable("/Size 33 /Root 1 0 R")).ToArray());
    }

    [Theory]
    [InlineData("N", false, false)]
    [InlineData("N", true, false)]
    [InlineData("Y", false, true)]
    [InlineData("other", true, true)]
    [InlineData("other", false, false)]
    public void ConvertingReadsACheckBoxThroughTheTemplatesValues(string data, bool before, bool after)
    {
        using PdfDocument pdf = Xfa(data, before);
        Assert.True(pdf.Form.Xfa!.ConvertToAcroForm());

        Assert.Equal(after, Assert.IsType<PdfCheckBoxField>(pdf.Form.GetTerminalFields()[0]).IsChecked);
    }

    [Theory]
    [InlineData("0", true, false)]
    [InlineData("Off", true, false)]
    [InlineData("1", false, true)]
    public void ATemplateThatGivesOnlyTheOnValueStillReadsOff(string data, bool before, bool after)
    {
        using PdfDocument pdf = Xfa(data, before, "<items><integer>1</integer></items>");
        Assert.True(pdf.Form.Xfa!.ConvertToAcroForm());

        Assert.Equal(after, Assert.IsType<PdfCheckBoxField>(pdf.Form.GetTerminalFields()[0]).IsChecked);
    }

    [Theory]
    [InlineData(true, "Y")]
    [InlineData(false, "N")]
    public void SettingACheckBoxWritesTheTemplatesValue(bool check, string written)
    {
        using PdfDocument pdf = Xfa("", !check);
        Assert.IsType<PdfCheckBoxField>(pdf.Form.GetTerminalFields()[0]).IsChecked = check;

        Assert.Equal(written, pdf.Form.Xfa!.GetDataValue("form1[0].agree[0]"));
    }

    [Theory]
    [InlineData("N", false)]
    [InlineData("Y", false)]
    [InlineData("1", true)]
    public void WithoutItemsInTheTemplateOnlyKnownValuesCheckABox(string data, bool after)
    {
        using PdfDocument pdf = Xfa(data, isOn: false, items: "");
        pdf.Form.Xfa!.ConvertToAcroForm();

        Assert.Equal(after, Assert.IsType<PdfCheckBoxField>(pdf.Form.GetTerminalFields()[0]).IsChecked);
    }

    [Theory]
    [InlineData(1100, false)]
    [InlineData(100, true)]
    public void XfaDataNestedTooDeeplyIsNotWritten(int depth, bool written)
    {
        string deep = string.Concat(Enumerable.Repeat("<b>", depth)) + string.Concat(Enumerable.Repeat("</b>", depth));
        string xdp = $"<xdp><xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\"><xfa:data><a><name/>{deep}</a></xfa:data></xfa:datasets></xdp>";
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /XFA 30 0 R >> >>")
            .Object(2, "<< /Type /Pages /Kids [] /Count 0 >>")
            .Stream(30, "", Encoding.UTF8.GetBytes(xdp));
        using PdfDocument pdf = PdfDocument.Open(file.StartXref(file.XrefTable("/Size 31 /Root 1 0 R")).ToArray());

        Assert.Equal(written, pdf.Form.Xfa!.SetDataValue("a[0].name[0]", "x"));
        Assert.Equal(written ? "x" : null, pdf.Form.Xfa!.GetDataValue("a[0].name[0]"));
    }
}
