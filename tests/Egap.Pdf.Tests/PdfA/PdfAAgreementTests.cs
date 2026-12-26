using System.Text;

using Egami.Colors;

namespace Egap.Pdf.Tests.PdfA;

/// <summary>What conversion checks before it changes anything, and what it keeps.</summary>
public sealed class PdfAAgreementTests
{
    private const string Plain = "BT /F1 12 Tf 72 700 Td (x) Tj ET";

    private static PdfDocument Open(string content = Plain, string version = "1.6")
    {
        return PdfDocument.Open(PdfAConvertTests.Breaking(content, version));
    }

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }

    private static PdfArray Numbers(params double[] values)
    {
        PdfArray array = [];
        foreach (double value in values)
        {
            array.Add(new PdfReal(value));
        }

        return array;
    }

    private static PdfStream Stream(PdfDictionary dictionary, string data)
    {
        PdfStream stream = new(dictionary);
        stream.SetDecodedBytes(Encoding.Latin1.GetBytes(data));
        return stream;
    }

    private static void ShowType3(PdfDocument pdf, string procedure)
    {
        pdf.Pages[0].Resources!.Get<PdfDictionary>("Font")!["T3"] = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type3"),
            ["FontBBox"] = Numbers(0, 0, 10, 10),
            ["FontMatrix"] = Numbers(0.1, 0, 0, 0.1, 0, 0),
            ["CharProcs"] = new PdfDictionary { ["a"] = pdf.Objects.Add(Stream(new PdfDictionary(), procedure)) },
            ["Encoding"] = new PdfDictionary { ["Differences"] = new PdfArray { new PdfInteger(97), PdfName.Get("a") } },
            ["FirstChar"] = new PdfInteger(97),
            ["LastChar"] = new PdfInteger(97),
            ["Widths"] = Numbers(10),
        });
    }

    [Theory]
    [InlineData("10 0 d0 0 0 0 1 k 0 0 10 10 re f", false)]
    [InlineData("10 0 0 0 10 10 d1 0 0 0 1 k 0 0 10 10 re f", true)]
    public void TheColoursOfType3GlyphsAreChecked(string procedure, bool succeeds)
    {
        using PdfDocument pdf = Open("BT /T3 12 Tf 72 700 Td (a) Tj ET");
        ShowType3(pdf, procedure);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.Equal(succeeds, report.Succeeded);
        Assert.Equal(!succeeds, report.Issues.Any(i => i.Clause == "6.2.4.3"));
    }

    [Fact]
    public void AnAppearanceThatWouldNeedTransparencyIsSeenBeforeAnythingChanges()
    {
        using PdfDocument pdf = Open(version: "1.4");
        pdf.Pages[0].Dictionary.Get<PdfArray>("Annots")!.Add(pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Annot"),
            ["Subtype"] = PdfName.Get("Highlight"),
            ["Rect"] = Numbers(10, 10, 60, 30),
            ["QuadPoints"] = Numbers(10, 30, 60, 30, 10, 10, 60, 10),
            ["F"] = new PdfInteger(4),
            ["C"] = Numbers(1, 1, 0),
        }));
        byte[] before = Save(pdf);
        using PdfDocument fresh = PdfDocument.Open(before);

        PdfAReport report = PdfAConverter.Convert(fresh, PdfAConformance.PdfA1b);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Unmet, i => !i.Fixable && i.Description.Contains("transparency", StringComparison.Ordinal));
        Assert.False(fresh.IsChanged);
        Assert.Equal(before, Save(fresh));
    }

    [Fact]
    public void IdenticalTintTransformsWithTheirOwnReferencesAgree()
    {
        using PdfDocument pdf = Open("/A cs 1 sc 0 0 10 10 re f /B cs 1 sc 0 0 10 10 re f");
        PdfDictionary spaces = new();
        foreach ((string name, int decimals) in new[] { ("A", 0), ("B", 1) })
        {
            PdfReference part = pdf.Objects.Add(new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = Numbers(0, 1),
                ["N"] = decimals == 0 ? new PdfInteger(1) : new PdfReal(1),
                ["C0"] = Numbers(0, 0, 0),
                ["C1"] = Numbers(1, 0, 0),
            });
            PdfReference transform = pdf.Objects.Add(new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(3),
                ["Domain"] = Numbers(0, 1),
                ["Functions"] = new PdfArray { part },
                ["Bounds"] = new PdfArray(),
                ["Encode"] = Numbers(0, 1),
            });
            spaces[name] = new PdfArray { PdfName.Get("Separation"), PdfName.Get("Spot"), PdfName.Get("DeviceRGB"), transform };
        }

        pdf.Pages[0].Resources!["ColorSpace"] = spaces;

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1b, true)]
    [InlineData(PdfAConformance.PdfA2b, false)]
    public void SpotColourantDefinitionsAreAskedForFromPart2(PdfAConformance conformance, bool succeeds)
    {
        using PdfDocument pdf = Open("/A cs 1 1 sc 0 0 10 10 re f", "1.4");
        PdfStream transform = Stream(new PdfDictionary { ["FunctionType"] = new PdfInteger(4), ["Domain"] = Numbers(0, 1, 0, 1), ["Range"] = Numbers(0, 1, 0, 1, 0, 1) }, "{ pop pop 0 0 0 }");
        pdf.Pages[0].Resources!["ColorSpace"] = new PdfDictionary
        {
            ["A"] = new PdfArray { PdfName.Get("DeviceN"), new PdfArray { PdfName.Get("Black"), PdfName.Get("Spot") }, PdfName.Get("DeviceRGB"), pdf.Objects.Add(transform) },
        };

        PdfAReport report = PdfAConverter.Convert(pdf, conformance);

        Assert.Equal(succeeds, report.Succeeded);
    }

    [Theory]
    [InlineData(3000, 10, true)]
    [InlineData(20000, 0.5, false)]
    public void ThePageSizeLimitIsInDefaultUserSpaceUnits(int width, double unit, bool succeeds)
    {
        using PdfDocument pdf = Open();
        pdf.Pages[0].Dictionary["MediaBox"] = Numbers(0, 0, width, 800);
        pdf.Pages[0].Dictionary["UserUnit"] = new PdfReal(unit);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.Equal(succeeds, report.Succeeded);
    }

    private static PdfReference Intent(PdfDocument pdf, string subtype, ColorProfile profile, int components)
    {
        PdfStream stream = new(new PdfDictionary { ["N"] = new PdfInteger(components) });
        stream.SetDecodedBytes(profile.ToIcc());
        PdfReference intent = pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("OutputIntent"),
            ["S"] = PdfName.Get(subtype),
            ["OutputConditionIdentifier"] = PdfString.FromText("Press"),
            ["DestOutputProfile"] = pdf.Objects.Add(stream),
        });
        if (pdf.Catalog.Get<PdfArray>("OutputIntents") is not PdfArray intents)
        {
            pdf.Catalog["OutputIntents"] = intents = [];
        }

        intents.Add(intent);
        return intent;
    }

    private static List<PdfDictionary> Intents(PdfDocument pdf)
    {
        return [.. pdf.Catalog.Get<PdfArray>("OutputIntents")!.Select(i => (PdfDictionary)i.Resolve()!)];
    }

    private static void AssertOneProfile(PdfDocument pdf)
    {
        List<PdfDictionary> intents = Intents(pdf);
        Assert.Single(intents, i => i.GetName("S")?.Value == "GTS_PDFA1");
        Assert.Single(intents.Where(i => i.ContainsKey("DestOutputProfile")).Select(i => i.Get<PdfStream>("DestOutputProfile")).Distinct());
    }

    [Theory]
    [InlineData(Plain)]
    [InlineData("0 0 0 1 k 0 0 10 10 re f")]
    public void OtherOutputIntentsEndUpWithTheSameProfileOrNone(string content)
    {
        using PdfDocument pdf = Open(content);

        // The base file's square is drawn in RGB, which a CMYK intent does not allow.
        pdf.Pages[0].Dictionary.Remove("Annots");
        Intent(pdf, "GTS_PDFX", ColorProfile.Fogra39, 4);
        if (content == Plain)
        {
            Intent(pdf, "GTS_PDFA1", ColorProfile.Srgb, 3);
        }

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        AssertOneProfile(pdf);
        Assert.True(PdfAConverter.Check(pdf, PdfAConformance.PdfA2b).Succeeded);
    }

    [Fact]
    public void OfTwoDifferingPdfAIntentsTheOneThatSuitsTheContentStays()
    {
        using PdfDocument pdf = Open("0 0 0 1 k 0 0 10 10 re f");
        pdf.Pages[0].Dictionary.Remove("Annots");
        Intent(pdf, "GTS_PDFA1", ColorProfile.Fogra39, 4);
        Intent(pdf, "GTS_PDFA1", ColorProfile.Fogra39, 4);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        AssertOneProfile(pdf);
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA2b, false)]
    [InlineData(PdfAConformance.PdfA3b, true)]
    public void FilesOfFileAttachmentAnnotationsAreAttachments(PdfAConformance conformance, bool succeeds)
    {
        using PdfDocument pdf = Open();
        PdfStream file = Stream(new PdfDictionary { ["Type"] = PdfName.Get("EmbeddedFile") }, "not a PDF");
        PdfDictionary specification = new()
        {
            ["Type"] = PdfName.Get("Filespec"),
            ["F"] = PdfString.FromText("data.bin"),
            ["UF"] = PdfString.FromText("data.bin"),
            ["EF"] = new PdfDictionary { ["F"] = pdf.Objects.Add(file) },
        };
        pdf.Pages[0].Dictionary.Get<PdfArray>("Annots")!.Add(pdf.Objects.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Annot"),
            ["Subtype"] = PdfName.Get("FileAttachment"),
            ["Rect"] = Numbers(10, 10, 30, 30),
            ["F"] = new PdfInteger(4),
            ["FS"] = specification,
        }));

        PdfAReport report = PdfAConverter.Convert(pdf, conformance);

        Assert.Equal(succeeds, report.Succeeded);
        if (succeeds)
        {
            PdfDictionary held = (PdfDictionary)pdf.Catalog.Get<PdfArray>("AF")![0].Resolve()!;
            Assert.Equal("Unspecified", held.GetName("AFRelationship")?.Value);
            Assert.True(PdfAConverter.Check(pdf, conformance).Succeeded);
        }
        else
        {
            Assert.Contains(report.Unmet, i => i.Description.Contains("data.bin", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ANamedPropertyListCanCarryTheMarkedContentId()
    {
        using PdfDocument pdf = Open("/P /MC0 BDC BT /F1 12 Tf 72 700 Td (x) Tj ET EMC");
        pdf.Pages[0].Resources!["Properties"] = new PdfDictionary { ["MC0"] = new PdfDictionary { ["MCID"] = new PdfInteger(0) } };

        // The page is only looked through in a document that has a structure tree.
        pdf.Catalog["StructTreeRoot"] = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("StructTreeRoot") });

        PdfAReport report = PdfAConverter.CheckUniversalAccessibility(pdf);

        Assert.DoesNotContain(report.Issues, i => i.Description.Contains("neither tagged", StringComparison.Ordinal));
    }

    [Fact]
    public void AStandardFontKeepsWidthsThatDifferFromItsMetrics()
    {
        using PdfDocument pdf = Open("BT /F1 12 Tf 72 700 Td (abc) Tj ET");
        PdfDictionary font = pdf.Pages[0].Resources!.Get<PdfDictionary>("Font")!.Get<PdfDictionary>("F1")!;
        font["FirstChar"] = new PdfInteger(97);
        font["LastChar"] = new PdfInteger(99);
        font["Widths"] = Numbers(700, 710, 720);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        PdfArray widths = font.Get<PdfArray>("Widths")!;
        int first = (int)font.GetInt("FirstChar")!.Value;
        Assert.Equal(700, widths.GetNumber(97 - first));
        Assert.Equal(720, widths.GetNumber(99 - first));
    }

    [Fact]
    public void ALigatureGlyphNameEmbedsTheLigature()
    {
        using PdfDocument pdf = Open("BT /F1 12 Tf 72 700 Td <01> Tj ET");
        PdfDictionary font = pdf.Pages[0].Resources!.Get<PdfDictionary>("Font")!.Get<PdfDictionary>("F1")!;
        font["Encoding"] = new PdfDictionary { ["Differences"] = new PdfArray { new PdfInteger(1), PdfName.Get("f_i") } };

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        PdfArray differences = font.Get<PdfDictionary>("Encoding")!.Get<PdfArray>("Differences")!;
        Assert.Equal("fi", ((PdfName)differences[1]).Value);
        Assert.Equal("fi", pdf.Pages[0].ExtractText().Trim());
    }
}
