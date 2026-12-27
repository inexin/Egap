using System.Globalization;
using System.Text;

using Egap.Pdf.Signatures;
using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Signatures;

/// <summary>
/// How single objects changed after signing are judged, on hand-made signed files: <c>base.pdf</c> with more objects, signed
/// (the signature's bytes are not a real CMS), then one incremental update.
/// </summary>
public sealed class ChangeJudgementTests
{
    private const int Size = 50;

    private const string Note = "<< /Type /Annot /Subtype /FreeText /Rect [10 10 90 40] /Contents (Note) /AP << /N 12 0 R >> >>";
    private const string Text = "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Amount) /Rect [10 60 90 80] /AP << /N 14 0 R >> /V (1) >>";

    [Fact]
    public void ALockedFieldsPermissionLevelHolds()
    {
        byte[] signed = Signed(fieldEntries: "/Lock << /Type /SigFieldLock /Action /All /P 1 >>");

        Assert.Equal(PdfVerdict.Invalid, Judge(Update(signed, f => f
            .Object(3, Page(annotations: "7 0 R 20 0 R"))
            .Object(20, "<< /Type /Annot /Subtype /FreeText /Rect [0 0 50 50] >>"))));
    }

    [Theory]
    [InlineData("Courier", PdfVerdict.Invalid)]
    [InlineData("Helvetica", PdfVerdict.Valid)]
    public void AnObjectInAReplacedObjectStreamIsCompared(string font, PdfVerdict expected)
    {
        // The page's content comes from object 10, an annotation kept in object stream 9.
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.ObjectStream(9, (10, "<< /Type /Annot /Subtype /FreeText /Rect [0 0 50 50] /BaseFont /Helvetica >>"));
        long at = builder.XrefStream(8, $"/Root 1 0 R /Prev {SignedFiles.LastStartXref(SignedFiles.Base)}", [(10, 9, 0)]);
        byte[] signed = SignedFiles.Signed(signatureEntries: Certification(1), source: builder.StartXref(at).ToArray(), annotations: "10 0 R", size: Size);

        byte[] updated = Update(signed, f => f.ObjectStream(9, (10, $"<< /Type /Annot /Subtype /FreeText /Rect [0 0 50 50] /BaseFont /{font} >>")));

        Assert.Equal(expected, Judge(updated));
    }

    [Fact]
    public void AnObjectAppendedWhereAnUnchangedEntryPointsIsCompared()
    {
        // The signed revision lists object 9 past its end, where it reads as null; the update puts an object there.
        static byte[] Build(long offset)
        {
            byte[] original = SignedFiles.Base;
            string section = string.Create(CultureInfo.InvariantCulture, $"xref\n9 1\n{offset:D10} 00000 n\r\ntrailer\n<< /Size {Size} /Root 1 0 R /Prev {SignedFiles.LastStartXref(original)} >>\nstartxref\n{original.Length}\n%%EOF\n");
            return SignedFiles.Signed(signatureEntries: Certification(2), source: [.. original, .. Encoding.ASCII.GetBytes(section)], pageContents: "[4 0 R 9 0 R]", size: Size);
        }

        byte[] signed = Build(Build(0).Length);
        FileBuilder builder = new("");
        builder.Raw(signed);
        builder.Raw("9 0 obj\n<< /Length 3 >>\nstream\nq Q\nendstream\nendobj\n");
        builder.Object(1, Catalog("/DSS << >>"));
        long xref = builder.XrefTable($"/Size {Size} /Root 1 0 R /Prev {SignedFiles.LastStartXref(signed)}", withZero: false);

        Assert.Equal(PdfVerdict.Invalid, Judge(builder.StartXref(xref).ToArray()));
    }

    [Fact]
    public void AGenerationThatChangesIsARemoval()
    {
        byte[] signed = Signed();
        string content = Encoding.Latin1.GetString(SignedFiles.Base);
        content = content[content.IndexOf("4 0 obj", StringComparison.Ordinal)..];
        content = content[..(content.IndexOf("endobj", StringComparison.Ordinal) + "endobj\n".Length)];

        FileBuilder builder = new("");
        builder.Raw(signed);
        long at = builder.Position;
        builder.Raw("4 1 obj" + content["4 0 obj".Length..]);
        long xref = builder.Position;
        builder.Raw(string.Create(CultureInfo.InvariantCulture, $"xref\n4 1\n{at:D10} 00001 n\r\ntrailer\n<< /Size {Size} /Root 1 0 R /Prev {SignedFiles.LastStartXref(signed)} >>\n"));

        Assert.Equal(PdfVerdict.Invalid, Judge(builder.StartXref(xref).ToArray()));
    }

    [Theory]
    [InlineData("ObjStm")]
    [InlineData("XRef")]
    public void APageContentThatNamesAStructuralTypeIsStillJudged(string type)
    {
        byte[] updated = Update(Signed(), f => f.Stream(4, $"/Type /{type}", "BT (Pay 99) Tj ET"u8.ToArray()));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData("12 0 R")]
    [InlineData("12 0 R 11 0 R")]
    public void ListingAnAnnotationsAppearanceInTheSecurityStoreChangesNothing(string listed)
    {
        byte[] signed = SignedWithNote(1);

        byte[] updated = Update(signed, f => f
            .Stream(12, Form, "1 0 0 rg 0 0 80 30 re f"u8.ToArray())
            .Object(1, Catalog($"/DSS << /Certs [{listed}] >>", "11 0 R")));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData(2, PdfVerdict.Invalid)]
    [InlineData(3, PdfVerdict.Valid)]
    public void AnAnnotationsAppearanceIsJudgedAsTheAnnotation(int level, PdfVerdict expected)
    {
        byte[] updated = Update(SignedWithNote(level), f => f.Stream(12, Form, "1 0 0 rg 0 0 80 30 re f"u8.ToArray()));

        Assert.Equal(expected, Judge(updated));
    }

    [Theory]
    [InlineData("", PdfVerdict.Valid)]
    [InlineData("/Reference [<< /TransformMethod /FieldMDP /TransformParams << /Action /All >> >>]", PdfVerdict.Invalid)]
    [InlineData("/Reference [<< /TransformMethod /FieldMDP /TransformParams << /Action /Include /Fields [(Amount)] >> >>]", PdfVerdict.Invalid)]
    public void AFieldsAppearanceIsJudgedAsTheField(string reference, PdfVerdict expected)
    {
        byte[] signed = SignedWithField(reference, Text);

        byte[] updated = Update(signed, f => f.Stream(14, Form, "0 g 0 0 80 20 re f"u8.ToArray()));

        Assert.Equal(expected, Judge(updated));
    }

    [Fact]
    public void TheSignaturesOwnAppearanceCannotChange()
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Stream(14, Form, []);
        byte[] signed = SignedFiles.Signed(fieldEntries: "/AP << /N 14 0 R >>", source: Section(builder, SignedFiles.Base), size: Size);

        byte[] updated = Update(signed, f => f.Stream(14, Form, "0 g 0 0 80 20 re f"u8.ToArray()));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData(1, "/Rect [0 0 0 0]", PdfVerdict.Valid)]
    [InlineData(1, "/Rect [0 0 595 842] /F 2", PdfVerdict.Valid)]
    [InlineData(1, "/Rect [0 0 595 842]", PdfVerdict.Invalid)]
    [InlineData(1, "/Rect [0 0 0 0] /A << /S /URI /URI (http://example.test) >>", PdfVerdict.Invalid)]
    [InlineData(2, "/Rect [0 0 595 842]", PdfVerdict.Valid)]
    public void OnlyATimestampFieldThatShowsNothingIsValidationData(int level, string widget, PdfVerdict expected)
    {
        byte[] updated = Update(Signed(Certification(level)), f => f
            .Object(1, Catalog("", "20 0 R"))
            .Object(3, Page(annotations: "7 0 R 20 0 R"))
            .Object(20, $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (Stamp) /V 21 0 R {widget} >>")
            .Object(21, "<< /Type /DocTimeStamp /ByteRange [0 1 2 3] /Contents <00> >>"));

        Assert.Equal(expected, Judge(updated));
    }

    [Theory]
    [InlineData("<< /Type /Annot /Subtype /Screen /Rect [0 0 10 10] /A << /S /Rendition /AN 11 0 R >> >>")]
    [InlineData("<< /Type /Annot /Subtype /Widget /FT /Btn /T (b) /Rect [0 0 10 10] /A << /S /Hide /T [11 0 R] >> >>")]
    public void AnAnnotationWhoseActionNamesItIsComparedOnce(string annotation)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(11, annotation);
        byte[] signed = SignedFiles.Signed(signatureEntries: Certification(2), source: Section(builder, SignedFiles.Base), annotations: "11 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(1, Catalog("/DSS << >>")));

        Assert.Equal(PdfVerdict.Valid, Judge(updated));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/V << /Type /DocTimeStamp >>")]
    [InlineData("/V << /Type /DocTimeStamp /ByteRange [0 1 2 3] /Contents <00> >>")]
    public void AnAnnotationThatCallsItselfASignatureFieldIsAnAnnotation(string value)
    {
        byte[] updated = Update(Signed(signatureEntries: Certification(2)), f => f
            .Object(3, Page(annotations: "7 0 R 20 0 R"))
            .Object(20, $"<< /Type /Annot /Subtype /FreeText /FT /Sig /Rect [0 0 595 842] {value} >>"));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData("<< /Type /Annot /Subtype /Link /Rect [0 0 10 10] >>", "<< /Type /Annot /Subtype /Link /Rect [0 0 500 500] >>")]
    [InlineData("<< /Type /Annot /Subtype /FreeText /Rect [0 0 10 10] /Contents (a) >>", "<< /Type /Annot /Subtype /FreeText /Rect [0 0 10 10] /Contents (b) >>")]
    public void AChangedDirectAnnotationIsNoticed(string before, string after)
    {
        byte[] signed = SignedFiles.Signed(signatureEntries: Certification(1), annotations: before, size: Size);

        byte[] updated = Update(signed, f => f.Object(3, Page(annotations: "7 0 R " + after)));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData("/V 16 0 R /Rect [10 60 90 80]", "[(1000)]", "[(9000)]", "/Action /All", PdfVerdict.Invalid)]
    [InlineData("/V 16 0 R /Rect [10 60 90 80]", "[(1000)]", "[(9000)]", "/Action /Include /Fields [(Other)]", PdfVerdict.Valid)]
    [InlineData("/Rect 16 0 R", "[10 60 90 80]", "[300 300 400 320]", "/Action /Include /Fields [(Other)]", PdfVerdict.Invalid)]
    [InlineData("/Opt 16 0 R /Rect [10 60 90 80]", "[(1000)]", "[(9000)]", "/Action /Include /Fields [(Other)]", PdfVerdict.Invalid)]
    public void AFieldsArraysAreItsValues(string entries, string before, string after, string locked, PdfVerdict expected)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(13, $"<< /Type /Annot /Subtype /Widget /FT /Ch /T (Amount) {entries} >>").Object(16, before);
        string reference = $"{Certification(2)[..^1]} << /TransformMethod /FieldMDP /TransformParams << {locked} >> >>]";
        byte[] signed = SignedFiles.Signed(signatureEntries: reference, source: Section(builder, SignedFiles.Base), annotations: "13 0 R", fields: "13 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(16, after));

        Assert.Equal(expected, Judge(updated));
    }

    [Theory]
    [InlineData(1, "/Fields [7 0 R] /SigFlags 3")]
    [InlineData(2, "/Fields [7 0 R] /SigFlags 3")]
    [InlineData(2, "/Fields [7 0 R 13 0 R] /SigFlags 3 /XFA (form)")]
    [InlineData(2, "/Fields [7 0 R 13 0 R] /SigFlags 3 /CO [13 0 R]")]
    public void AFormHeldInTheCatalogIsJudgedKeyByKey(int level, string form)
    {
        byte[] signed = SignedWithField(Certification(level), Text);

        byte[] updated = Update(signed, f => f.Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << {form} >> >>"));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData("/Action /Include /Fields [(Other)]", PdfVerdict.Valid)]
    [InlineData("/Action /All", PdfVerdict.Invalid)]
    public void AValueHeldInAnObjectOfItsOwnIsFilling(string locked, PdfVerdict expected)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(13, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V 16 0 R /Rect [10 60 90 80] >>").Object(16, "(Ann)");
        string reference = $"{Certification(2)[..^1]} << /TransformMethod /FieldMDP /TransformParams << {locked} >> >>]";
        byte[] signed = SignedFiles.Signed(signatureEntries: reference, source: Section(builder, SignedFiles.Base), annotations: "13 0 R", fields: "13 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(16, "(Bo)"));

        Assert.Equal(expected, Judge(updated));
    }

    [Fact]
    public void ANewSignatureFieldMayHoldItsLockInAnObjectOfItsOwn()
    {
        byte[] signed = Signed(signatureEntries: Certification(2));

        byte[] updated = Update(signed, f => f
            .Object(1, Catalog("", "20 0 R"))
            .Object(3, Page(annotations: "7 0 R 20 0 R"))
            .Object(20, "<< /Type /Annot /Subtype /Widget /FT /Sig /T (Second) /Rect [0 0 0 0] /Lock 22 0 R /V 21 0 R >>")
            .Object(21, "<< /Type /Sig /ByteRange [0 1 2 3] /Contents <00> >>")
            .Object(22, "<< /Type /SigFieldLock /Action /All >>"));

        Assert.Equal(PdfVerdict.Valid, Judge(updated));
    }

    [Fact]
    public void EditingACommentWithAnAuthorIsAnnotating()
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(11, "<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /T (John) /Contents (a) >>");
        byte[] signed = SignedFiles.Signed(signatureEntries: Certification(3), source: Section(builder, SignedFiles.Base), annotations: "11 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(11, "<< /Type /Annot /Subtype /Text /Rect [10 10 30 30] /T (John) /Contents (b) >>"));

        Assert.Equal(PdfVerdict.Valid, Judge(updated));
    }

    [Fact]
    public void ALaterChangeIsSeenPastALongArrayOfNumbers()
    {
        // The security store's first entry holds the page's content and then more numbers than the walk has steps.
        string store = "/DSS [4 0 R " + string.Concat(Enumerable.Repeat("1 ", 2_000_001)) + "]";
        byte[] first = Update(Signed(Certification(1)), f => f.Object(1, $"<< /Type /Catalog {store} /Pages 2 0 R /AcroForm << /Fields [7 0 R] /SigFlags 3 >> >>"));

        byte[] second = Update(first, f => f.Stream(4, "", "BT (Pay 99) Tj ET"u8.ToArray()));

        Assert.Equal(PdfVerdict.Invalid, Judge(second));
    }

    [Fact]
    public void ARevisionTooLargeToCompareInFullIsNotValid()
    {
        using PdfDocument pdf = PdfDocument.Open(Update(Signed(), f => f.Object(1, Catalog("/DSS << >>"))));

        List<PdfSignatureChange> changes = ChangeAnalyzer.Analyze(pdf, pdf.Signatures.First(s => s.Revision is not null), out bool complete, maxWalked: 3);

        Assert.False(complete);
        Assert.NotEqual(PdfVerdict.Valid, ChangeAnalyzer.Verdict(changes));
    }

    [Fact]
    public void ANewSignatureFieldMayKeepItsWidgetApart()
    {
        byte[] updated = Update(Signed(Certification(2)), f => f
            .Object(1, Catalog("", "20 0 R"))
            .Object(3, Page(annotations: "7 0 R 23 0 R"))
            .Object(20, "<< /FT /Sig /T (Second) /V 21 0 R /Kids [23 0 R] >>")
            .Object(21, "<< /Type /Sig /ByteRange [0 1 2 3] /Contents <00> >>")
            .Object(23, "<< /Type /Annot /Subtype /Widget /Parent 20 0 R /Rect [0 0 0 0] >>"));

        Assert.Equal(PdfVerdict.Valid, Judge(updated));
    }

    [Theory]
    [InlineData("<< /FT /Tx /T (Gone) /Kids [14 0 R] >>", "<< /Type /Annot /Subtype /Widget /Parent 13 0 R /Rect [10 60 90 80] >>")]
    [InlineData("<< /T (Gone) /Kids [14 0 R] >>", "<< /Type /Annot /Subtype /Widget /FT /Tx /Parent 13 0 R /Rect [10 60 90 80] >>")]
    public void AFieldWithWidgetsOfItsOwnCannotLeaveAFormsFieldsArray(string field, string widget)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(13, field).Object(14, widget).Object(20, "[7 0 R 13 0 R]");
        byte[] signed = SignedFiles.Signed(signatureEntries: Certification(3), catalogEntries: "/AcroForm << /Fields 20 0 R /SigFlags 3 >>",
            source: Section(builder, SignedFiles.Base), annotations: "14 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(20, "[7 0 R]"));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    [Theory]
    [InlineData("<< /Type /Annot /Subtype /Widget /Parent 13 0 R /T (B) /Rect [0 0 0 0] >>")]
    [InlineData("<< /Type /Annot /Subtype /Widget /Parent 13 0 R /T (B) /Rect [0 0 0 0] /V 17 0 R >>")]
    public void ASignatureUnderAParentFieldCannotBeTakenAway(string after)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(13, "<< /FT /Sig /T (G) /Kids [14 0 R] >>")
            .Object(14, "<< /Type /Annot /Subtype /Widget /Parent 13 0 R /T (B) /Rect [0 0 0 0] /V 16 0 R >>")
            .Object(16, "<< /Type /Sig /ByteRange [0 1 2 3] /Contents <00> >>")
            .Object(17, "<< /Type /Sig /ByteRange [0 1 2 3] /Contents <01> >>");
        byte[] signed = SignedFiles.Signed(source: Section(builder, SignedFiles.Base), annotations: "14 0 R", fields: "13 0 R", size: Size);

        byte[] updated = Update(signed, f => f.Object(14, after));

        Assert.Equal(PdfVerdict.Invalid, Judge(updated));
    }

    private const string Form = "/Type /XObject /Subtype /Form /BBox [0 0 80 30]";

    private static string Certification(int level) => $"/Reference [<< /TransformMethod /DocMDP /TransformParams << /P {level} >> >>]";

    private static string Page(string annotations) =>
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> /Annots [{annotations}] >>";

    private static string Catalog(string entries, string fields = "") =>
        $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [7 0 R {fields.Replace("11 0 R", "", StringComparison.Ordinal)}] /SigFlags 3 >> {entries} >>";

    private static byte[] Signed(string signatureEntries = "", string fieldEntries = "") =>
        SignedFiles.Signed(signatureEntries: signatureEntries, fieldEntries: fieldEntries, size: Size);

    /// <summary>A certified file with a free text annotation, 11, and its appearance, 12.</summary>
    private static byte[] SignedWithNote(int level)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(11, Note).Stream(12, Form, []);
        return SignedFiles.Signed(signatureEntries: Certification(level), source: Section(builder, SignedFiles.Base), annotations: "11 0 R", size: Size);
    }

    /// <summary>A signed file with a text field, 13, and its appearance, 14.</summary>
    private static byte[] SignedWithField(string signatureEntries, string field)
    {
        FileBuilder builder = new("");
        builder.Raw(SignedFiles.Base);
        builder.Object(13, field).Stream(14, Form, []);
        return SignedFiles.Signed(signatureEntries: signatureEntries, source: Section(builder, SignedFiles.Base), annotations: "13 0 R", fields: "13 0 R", size: Size);
    }

    private static byte[] Section(FileBuilder builder, byte[] previous)
    {
        long xref = builder.XrefTable($"/Size {Size} /Root 1 0 R /Prev {SignedFiles.LastStartXref(previous)}", withZero: false);
        return builder.StartXref(xref).ToArray();
    }

    /// <summary>The file with one incremental update of the objects <paramref name="add"/> writes.</summary>
    private static byte[] Update(byte[] file, Action<FileBuilder> add)
    {
        FileBuilder builder = new("");
        builder.Raw(file);
        add(builder);
        return Section(builder, file);
    }

    private static PdfVerdict Judge(byte[] file)
    {
        using PdfDocument pdf = PdfDocument.Open(file);
        // The signature that signed a revision: a new one an update adds with a made-up range is not it.
        PdfSignature signature = pdf.Signatures.First(s => s.Revision is not null);
        Assert.NotNull(signature.Revision);
        Assert.False(signature.Revision!.IsLatest);
        return ChangeAnalyzer.Verdict(ChangeAnalyzer.Analyze(pdf, signature, out _));
    }
}
