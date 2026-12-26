using System.Diagnostics;
using System.Text;

using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Forms;

/// <summary>Filling, adding and flattening fields, and form data and comments read and written.</summary>
public sealed class FormEditingTests
{
    private const string XfaData = "http://www.xfa.org/schema/xfa-data/1.0/";

    private static PdfDocument Open(string fields, string extra, params (int Number, string Body)[] objects)
    {
        FileBuilder file = new FileBuilder()
            .Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{fields}] {extra} >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        foreach ((int number, string body) in objects)
        {
            file.Object(number, body);
        }

        return PdfDocument.Open(file.StartXref(file.XrefTable($"/Size {objects.Max(o => o.Number) + 1} /Root 1 0 R")).ToArray());
    }

    private static string Page(string annots)
    {
        return $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [{annots}] >>";
    }

    private static byte[] Written(PdfFormData data, PdfFormDataFormat format)
    {
        using MemoryStream output = new();
        data.Write(output, format);
        return output.ToArray();
    }

    private static PdfFormData Comments(string annots)
    {
        return PdfFormData.Read(Encoding.UTF8.GetBytes($"<xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots>{annots}</annots></xfdf>"));
    }

    [Fact]
    public void FdfRepliesNameTheCommentTheyReplyTo()
    {
        PdfFormData data = Comments("<text page=\"0\" rect=\"0,0,9,9\" name=\"a\"/><text page=\"0\" rect=\"0,0,9,9\" inreplyto=\"a\"/>");

        byte[] fdf = Written(data, PdfFormDataFormat.Fdf);
        PdfFormData read = PdfFormData.Read(fdf);

        Assert.Contains("/IRT (a)", Encoding.Latin1.GetString(fdf), StringComparison.Ordinal);
        Assert.Same(read.Comments[0], read.Comments[1].InReplyTo);

        data.Comments.RemoveAt(0);
        data.Comments[0].InReplyTo = null;
        data.Comments[0].InReplyToName = "elsewhere";
        Assert.Equal("elsewhere", Assert.Single(PdfFormData.Read(Written(data, PdfFormDataFormat.Fdf)).Comments).InReplyToName);
    }

    [Fact]
    public void XfdfRepliesAreToTheCommentOfThatNameOnTheirPage()
    {
        PdfFormData data = Comments("<text page=\"0\" rect=\"0,0,9,9\" name=\"a\"/><text page=\"1\" rect=\"0,0,9,9\" name=\"a\"/>"
            + "<text page=\"1\" rect=\"0,0,9,9\" name=\"b\" inreplyto=\"a\"/>");

        Assert.Same(data.Comments[1], data.Comments[2].InReplyTo);
    }

    [Fact]
    public void XfdfKeepsACloudyBorderBesideABorderStyle()
    {
        PdfFormData data = Comments("<square page=\"0\" rect=\"0,0,90,90\" width=\"1\"/>");
        PdfDictionary square = data.Comments[0].Annotation.Dictionary;
        square["BS"] = new PdfDictionary { ["W"] = new PdfInteger(1), ["S"] = PdfName.Get("S") };
        square["BE"] = new PdfDictionary { ["S"] = PdfName.Get("C"), ["I"] = new PdfInteger(2) };

        PdfDictionary read = PdfFormData.Read(Written(data, PdfFormDataFormat.Xfdf)).Comments[0].Annotation.Dictionary;

        Assert.Equal("C", read.Get<PdfDictionary>("BE")?.GetName("S")?.Value);
        Assert.Equal(2, read.Get<PdfDictionary>("BE")?.GetNumber("I"));
    }

    [Fact]
    public void XfdfAddsNoSpaceInsideRichText()
    {
        const string rich = "<body xmlns=\"http://www.w3.org/1999/xhtml\"><p><span style=\"font-weight:bold\">Ega</span><span>p</span></p></body>";
        PdfFormData data = Comments("<text page=\"0\" rect=\"0,0,9,9\"/>");
        data.Comments[0].Annotation.Dictionary["RC"] = PdfString.FromText(rich);

        PdfFormData read = PdfFormData.Read(Written(data, PdfFormDataFormat.Xfdf));

        Assert.Equal(rich, ((PdfMarkupAnnotation)read.Comments[0].Annotation).RichContents);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TabDataWithManyEmptyNamesIsReadInItsOwnTime()
    {
        const int Count = 50_000;
        byte[] bytes = Encoding.ASCII.GetBytes(new string('\t', Count) + "\r\n" + string.Concat(Enumerable.Repeat("x\r\n", Count)));
        Stopwatch watch = Stopwatch.StartNew();

        PdfFormData data = PdfFormData.Read(bytes);

        Assert.Empty(data.Fields);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }

    [Theory]
    [InlineData("12", true)]
    [InlineData("Total 5", false)]
    public void AFieldsOwnFontIsUsedOnlyForTheCharactersItHasWidthsFor(string value, bool own)
    {
        const string digits = "<< /Type /Font /Subtype /TrueType /BaseFont /ABCDEF+Digits /Encoding /WinAnsiEncoding /FirstChar 48 /LastChar 57 /Widths [500 500 500 500 500 500 500 500 500 500] >>";
        using PdfDocument pdf = Open("10 0 R", $"/DR << /Font << /F1 {digits} >> >>",
            (3, Page("10 0 R")), (10, "<< /T (t) /FT /Tx /DA (/F1 12 Tf 0 g) /Subtype /Widget /Rect [0 0 150 20] >>"));
        PdfTextField field = Assert.IsType<PdfTextField>(pdf.Form[0]);

        field.Value = value;

        PdfDictionary fonts = field.Widgets[0].GetAppearance()!.Dictionary.Get<PdfDictionary>("Resources")!.Get<PdfDictionary>("Font")!;
        Assert.Equal(own ? "ABCDEF+Digits" : "Helvetica", fonts.Keys.Select(k => fonts.Get<PdfDictionary>(k)!.GetName("BaseFont")!.Value).Single());
    }

    [Fact]
    public void AKidThatRepeatsTheFieldTypeIsAWidgetOfItsParent()
    {
        using PdfDocument pdf = Open("10 0 R", "",
            (3, Page("11 0 R 12 0 R")),
            (10, "<< /T (name) /FT /Tx /Kids [11 0 R 12 0 R] >>"),
            (11, "<< /FT /Tx /Parent 10 0 R /Subtype /Widget /Rect [0 0 50 20] >>"),
            (12, "<< /FT /Tx /Parent 10 0 R /Subtype /Widget /Rect [0 30 50 50] >>"));

        PdfField field = ((PdfWidgetAnnotation)pdf.Pages[0].Annotations[0]).Field!;

        Assert.Equal(pdf.Form[0], field);
        ((PdfTextField)field).Value = "x";
        Assert.Equal("x", Assert.IsType<PdfTextField>(pdf.Form[0]).Value);
        Assert.NotNull(pdf.Pages[0].Annotations[1].GetAppearance());
    }

    [Fact]
    public void RenderingWidgetsWithoutAFieldWalksTheFormOnce()
    {
        const int Count = 2_000;
        List<(int, string)> objects =
        [
            (3, Page(string.Join(' ', Enumerable.Range(0, Count).Select(i => $"{10_000 + i} 0 R")))),
        ];
        for (int i = 0; i < Count; i++)
        {
            objects.Add((100 + i, $"<< /T (f{i}) /FT /Tx >>"));
            objects.Add((10_000 + i, "<< /Subtype /Widget /Rect [0 0 9 9] >>"));
        }

        using PdfDocument pdf = Open(string.Join(' ', Enumerable.Range(0, Count).Select(i => $"{100 + i} 0 R")), "", [.. objects]);
        long before = GC.GetAllocatedBytesForCurrentThread();

        using (pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken))
        {
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void FlatteningAWidgetsFieldTakesItOutFromUnderItsParent()
    {
        using PdfDocument pdf = Open("10 0 R", "",
            (3, Page("11 0 R")),
            (10, "<< /T (customer) /Kids [11 0 R] >>"),
            (11, "<< /T (name) /FT /Tx /V (x) /Parent 10 0 R /Subtype /Widget /Rect [0 0 50 20] >>"));
        PdfField field = ((PdfWidgetAnnotation)pdf.Pages[0].Annotations[0]).Field!;
        Assert.Equal(pdf.Form[0], field.Parent);

        pdf.Form.Flatten([field]);

        Assert.Empty(pdf.Form.GetAllFields());
    }

    [Fact]
    public void AFieldThatCannotBeAddedLeavesNothingBehind()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        pdf.Form.AddTextField("a", 0, new PdfRectangle(0, 0, 50, 20));
        PdfRectangle at = new(0, 30, 50, 50);

        Assert.Throws<ArgumentException>(() => pdf.Form.AddTextField("a.b", 0, at));
        Assert.Throws<ArgumentOutOfRangeException>(() => pdf.Form.AddRadioGroup("r", [(0, at, "x"), (99, at, "y")]));
        Assert.Throws<ArgumentException>(() => pdf.Form.AddRadioGroup("r", [(0, at, "x"), (0, default, "y")]));

        Assert.Single(pdf.Pages[0].Annotations);
        Assert.Equal("a", Assert.Single(pdf.Form.GetAllFields()).FullName);
        pdf.Form.AddRadioGroup("r", [(0, at, "x")]);
    }

    [Fact]
    public void APushButtonCaptionMayHaveLineBreaksAndOtherCharacters()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));

        PdfPushButtonField button = pdf.Form.AddPushButton("b", 0, new PdfRectangle(0, 0, 100, 20), "Print\nGr\u00F6\u00DFe \u2192");

        string drawn = Encoding.Latin1.GetString(button.Widgets[0].GetAppearance()!.GetDecodedBytes());
        Assert.Contains("(Print Gr\u00F6\u00DFe ?)", drawn, StringComparison.Ordinal);
    }

    /// <summary>A static XFA form of text fields <c>f[0].t0[0]</c> and on, and a multi-select list box <c>f[0].list[0]</c>.</summary>
    private static PdfDocument XfaForm(int texts, int padding)
    {
        string data = $"<xfa:datasets xmlns:xfa=\"{XfaData}\"><xfa:data><f><list/><pad>{new string('p', padding)}</pad></f></xfa:data></xfa:datasets>";
        string[] fields = [.. Enumerable.Range(0, texts).Select(i => $"{100 + i} 0 R")];
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [10 0 R] /XFA [(datasets) 30 0 R] >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, Page("11 0 R"))
            .Object(10, $"<< /T (f[0]) /Kids [11 0 R {string.Join(' ', fields)}] >>")
            .Object(11, "<< /T (list[0]) /Parent 10 0 R /FT /Ch /Ff 2097152 /Opt [(a) (b) (c)] /Subtype /Widget /Rect [0 0 50 60] >>")
            .Stream(30, "", Encoding.UTF8.GetBytes(data));
        for (int i = 0; i < texts; i++)
        {
            file.Object(100 + i, $"<< /T (t{i}[0]) /Parent 10 0 R /FT /Tx >>");
        }

        return PdfDocument.Open(file.StartXref(file.XrefTable($"/Size {100 + texts} /Root 1 0 R")).ToArray());
    }

    [Fact]
    public void FillingManyFieldsOfAnXfaFormWritesItsDataOnce()
    {
        const int Count = 200;
        using PdfDocument pdf = XfaForm(Count, padding: 200_000);
        PdfFormData data = new();
        for (int i = 0; i < Count; i++)
        {
            data.Fields.Add(new PdfFormValue($"f[0].t{i}[0]", $"v{i}"));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();

        pdf.Form.ImportData(data);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("v7", pdf.Form.Xfa!.GetDataValue("f[0].t7[0]"));
        Assert.Equal($"v{Count - 1}", pdf.Form.Xfa!.GetDataValue($"f[0].t{Count - 1}[0]"));
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes allocated");

        pdf.Form.Reset();
        Assert.Equal("", pdf.Form.Xfa!.GetDataValue("f[0].t7[0]"));
    }

    [Fact]
    public void EverySelectionOfAListBoxIsInTheXfaData()
    {
        using PdfDocument pdf = XfaForm(0, padding: 0);
        Assert.True(pdf.Form.TryGetField("f[0].list[0]", out PdfField field));
        PdfListBoxField list = (PdfListBoxField)field;

        list.Select("a", "c");

        Assert.Contains("<list><value>a</value><value>c</value></list>", pdf.Form.Xfa!.GetDatasets(), StringComparison.Ordinal);
        Assert.Equal("a\nc", pdf.Form.Xfa!.GetDataValue("f[0].list[0]"));

        list.Dictionary.Remove("V");
        list.Dictionary.Remove("I");
        Assert.True(pdf.Form.Xfa!.ConvertToAcroForm());
        Assert.Equal(["a", "c"], list.Values);
    }

    [Fact]
    public void AnIndexOfOtherDigitsInAFieldNameIsNotReadAsOne()
    {
        using PdfDocument pdf = XfaForm(0, padding: 0);

        Assert.Null(pdf.Form.Xfa!.GetDataValue("list[\u0661]"));
        Assert.False(pdf.Form.Xfa!.SetDataValue("list[\u0661]", "x"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FieldsAreAddedWhereTheFormHoldsItsFontsDirectly(bool asArray)
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        static PdfDictionary Font(string name) => new() { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get(name) };
        pdf.Catalog["AcroForm"] = new PdfDictionary
        {
            ["Fields"] = new PdfArray(),
            ["DR"] = new PdfDictionary
            {
                ["Font"] = new PdfDictionary
                {
                    // An array is no font, but a damaged file may hold one there.
                    ["Helv"] = asArray ? new PdfArray { Font("Helvetica") } : Font("Helvetica"),
                    ["ZaDb"] = Font("ZapfDingbats"),
                },
            },
        };

        pdf.Form.AddPushButton("go", 0, new PdfRectangle(10, 10, 60, 30), "Go");
        pdf.Form.AddCheckBox("check", 0, new PdfRectangle(10, 40, 30, 60));

        Assert.Equal(2, pdf.Form.GetTerminalFields().Count);
    }
}
