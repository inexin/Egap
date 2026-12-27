using System.Text;

namespace Egap.Pdf.Tests.Print;

/// <summary>Preflight and PDF/X checks and conversion on content in less usual places.</summary>
public sealed class PdfXCasesTests
{
    private static readonly CancellationToken Cancel = TestContext.Current.CancellationToken;

    private static PdfName Name(string value) => PdfName.Get(value);

    private static PdfArray Numbers(params int[] values) => new([.. values.Select(v => (PdfObject)new PdfInteger(v))]);

    private static PdfStream Stream(PdfDictionary dictionary, byte[] data)
    {
        PdfStream stream = new(dictionary);
        stream.SetDecodedBytes(data, compress: false);
        return stream;
    }

    private static PdfStream Form(string content, PdfDictionary? resources = null)
    {
        PdfDictionary dictionary = new() { ["Type"] = Name("XObject"), ["Subtype"] = Name("Form"), ["BBox"] = Numbers(0, 0, 200, 200) };
        if (resources is not null)
        {
            dictionary["Resources"] = resources;
        }

        return Stream(dictionary, Encoding.ASCII.GetBytes(content));
    }

    private static PdfStream Image(int size, string space, int components)
    {
        PdfDictionary dictionary = new()
        {
            ["Type"] = Name("XObject"),
            ["Subtype"] = Name("Image"),
            ["Width"] = new PdfInteger(size),
            ["Height"] = new PdfInteger(size),
            ["ColorSpace"] = Name(space),
            ["BitsPerComponent"] = new PdfInteger(8),
        };
        return Stream(dictionary, new byte[size * size * components]);
    }

    private static PdfDocument Page(string content, Action<PdfDocument, PdfPage>? setup = null)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        page.AddContent(Encoding.ASCII.GetBytes(content));
        setup?.Invoke(pdf, page);
        return pdf;
    }

    private static PdfDictionary Named(PdfDocument pdf, string name, PdfObject value) => new() { [name] = pdf.Objects.Add(value) };

    [Fact]
    public void ARuleOfTheNarrowestWidthInDeviceUnitsIsNoHairline()
    {
        using PdfDocument pdf = Page("0.12 0 0 0.12 0 0 cm 2.08333 w 0 0 0 1 K 0 0 m 1000 0 l S");

        PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.SheetfedCoated, Cancel);

        Assert.DoesNotContain(report.Items, i => i.Kind == PdfPreflightItemKind.Hairline);
    }

    [Fact]
    public void AStencilMaskHasItsResolutionChecked()
    {
        using PdfDocument pdf = Page("q 72 0 0 72 0 0 cm 0 0 0 1 k /Im Do Q", (d, page) =>
        {
            PdfStream mask = Stream(new PdfDictionary
            {
                ["Subtype"] = Name("Image"),
                ["Width"] = new PdfInteger(72),
                ["Height"] = new PdfInteger(72),
                ["ImageMask"] = PdfBoolean.True,
            }, new byte[9 * 72]);
            page.Resources!["XObject"] = Named(d, "Im", mask);
        });

        PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.SheetfedCoated, Cancel);

        PdfPreflightItem image = Assert.Single(report.Items, i => i.Kind == PdfPreflightItemKind.Image);
        Assert.Equal(72, image.Dpi);
        Assert.Equal(1, image.BitsPerComponent);
    }

    [Fact]
    public void APatternInsideAScaledFormIsMeasuredAtTheFormsScale()
    {
        using PdfDocument pdf = Page("q 0.5 0 0 0.5 0 0 cm /Fm Do Q", (d, page) =>
        {
            PdfStream pattern = Stream(new PdfDictionary
            {
                ["PatternType"] = new PdfInteger(1),
                ["PaintType"] = new PdfInteger(1),
                ["TilingType"] = new PdfInteger(1),
                ["BBox"] = Numbers(0, 0, 100, 100),
                ["XStep"] = new PdfInteger(100),
                ["YStep"] = new PdfInteger(100),
                ["Resources"] = new PdfDictionary { ["XObject"] = Named(d, "Im", Image(100, "DeviceGray", 1)) },
            }, "q 100 0 0 100 0 0 cm /Im Do Q"u8.ToArray());
            PdfStream form = Form("/Pattern cs /P scn 0 0 200 200 re f", new PdfDictionary { ["Pattern"] = Named(d, "P", pattern) });
            page.Resources!["XObject"] = Named(d, "Fm", form);
        });

        PdfPreflightReport report = PdfPreflight.Run(pdf, PdfPrintProfile.SheetfedCoated, Cancel);

        Assert.Equal(144, Assert.Single(report.Items, i => i.Kind == PdfPreflightItemKind.Image).Dpi);
    }

    private static PdfDictionary Intent(PdfDocument pdf, string? identifier)
    {
        PdfStream profile = Stream(new PdfDictionary { ["N"] = new PdfInteger(4) }, PrintSamples.Fogra39());
        PdfDictionary intent = new() { ["Type"] = Name("OutputIntent"), ["S"] = Name("GTS_PDFX"), ["DestOutputProfile"] = pdf.Objects.Add(profile) };
        if (identifier is not null)
        {
            intent["OutputConditionIdentifier"] = PdfString.FromText(identifier);
        }

        return intent;
    }

    [Theory]
    [InlineData("Press sheet 7", 2, "Press sheet 7")]
    [InlineData(null, 1, "Custom")]
    public void AUsableOutputIntentIsKeptWhateverItsName(string? identifier, int intents, string kept)
    {
        using PdfDocument pdf = Page("0 0 0 1 k 0 0 10 10 re f");
        pdf.Catalog["OutputIntents"] = new PdfArray([.. Enumerable.Range(0, intents).Select(_ => (PdfObject)pdf.Objects.Add(Intent(pdf, identifier)))]);

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        PdfArray written = pdf.Catalog.Get<PdfArray>("OutputIntents")!;
        Assert.Equal(kept, Assert.IsType<PdfDictionary>(Assert.Single(written).Resolve()).GetText("OutputConditionIdentifier"));
    }

    private static PdfDocument Spot(string alternate, int components) => Page("/S cs 1 scn 0 0 10 10 re f", (d, page) =>
    {
        PdfDictionary function = new()
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = Numbers(0, 1),
            ["C0"] = Numbers(new int[components]),
            ["C1"] = Numbers([.. Enumerable.Repeat(1, components)]),
            ["N"] = new PdfInteger(1),
        };
        PdfObject space = alternate == "Lab"
            ? new PdfArray { Name("Lab"), new PdfDictionary { ["WhitePoint"] = Numbers(1, 1, 1) } }
            : Name(alternate);
        page.Resources!["ColorSpace"] = new PdfDictionary { ["S"] = new PdfArray { Name("Separation"), Name("Gold"), space, function } };
    });

    [Theory]
    [InlineData("DeviceRGB", PdfXConformance.PdfX1a)]
    [InlineData("Lab", PdfXConformance.PdfX1a)]
    [InlineData("DeviceRGB", PdfXConformance.PdfX4)]
    public void ASpotColoursAlternateIsCheckedAndConverted(string alternate, PdfXConformance conformance)
    {
        using PdfDocument pdf = Spot(alternate, 3);

        Assert.Contains(PdfXConverter.Check(pdf, conformance, Cancel).Issues, i => i.Clause == "ColorSpace" && i.Fixable);
        PdfAReport report = PdfXConverter.Convert(pdf, conformance, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        PdfArray space = pdf.Pages[0].Resources!.Get<PdfDictionary>("ColorSpace")!.Get<PdfArray>("S")!;
        Assert.Equal("DeviceCMYK", space.GetName(2)?.Value);
    }

    [Theory]
    [InlineData("All", "DeviceRGB", 3)]
    [InlineData("All", "DeviceCMYK", 4)]
    [InlineData("Black", "DeviceGray", 1)]
    public void ProcessInkSeparationsAreJudgedByTheirAlternate(string colorant, string alternate, int components)
    {
        using PdfDocument pdf = Page("/S cs 1 scn 0 0 10 10 re f", (d, page) =>
        {
            PdfDictionary function = new()
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = Numbers(0, 1),
                ["C0"] = Numbers(new int[components]),
                ["C1"] = Numbers([.. Enumerable.Repeat(1, components)]),
                ["N"] = new PdfInteger(1),
            };
            page.Resources!["ColorSpace"] = new PdfDictionary { ["S"] = new PdfArray { Name("Separation"), Name(colorant), Name(alternate), function } };
        });

        // An RGB printing condition: the sRGB profile as an output device's.
        byte[] data = [.. Egap.Pdf.PdfA.SrgbProfile.Data];
        "prtr"u8.CopyTo(data.AsSpan(12));
        PdfStream profile = Stream(new PdfDictionary { ["N"] = new PdfInteger(3) }, data);
        pdf.Catalog["OutputIntents"] = new PdfArray
        {
            new PdfDictionary { ["Type"] = Name("OutputIntent"), ["S"] = Name("GTS_PDFX"), ["OutputConditionIdentifier"] = PdfString.FromText("RGB press"), ["DestOutputProfile"] = pdf.Objects.Add(profile) },
        };

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        Assert.DoesNotContain(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, Cancel).Issues, i => i.Clause == "ColorSpace");
    }

    [Fact]
    public void AnImageOnlyAPatternDrawsIsChecked()
    {
        using PdfDocument pdf = Page("/Pattern cs /P scn 0 0 10 10 re f", (d, page) =>
        {
            PdfStream image = Image(1, "DeviceGray", 1);
            image.Dictionary["Filter"] = Name("JPXDecode");
            PdfStream pattern = Stream(new PdfDictionary
            {
                ["PatternType"] = new PdfInteger(1),
                ["PaintType"] = new PdfInteger(1),
                ["TilingType"] = new PdfInteger(1),
                ["BBox"] = Numbers(0, 0, 10, 10),
                ["XStep"] = new PdfInteger(10),
                ["YStep"] = new PdfInteger(10),
                ["Resources"] = new PdfDictionary { ["XObject"] = Named(d, "Im", image) },
            }, "/Im Do"u8.ToArray());
            page.Resources!["Pattern"] = Named(d, "P", pattern);
        });

        Assert.Contains(PdfXConverter.Check(pdf, PdfXConformance.PdfX1a, Cancel).Issues, i => i.Description.Contains("JPEG 2000", StringComparison.Ordinal));
    }

    [Fact]
    public void APostScriptObjectIsLeftEmpty()
    {
        using PdfDocument pdf = Page("/Ps Do", (d, page) =>
        {
            PdfStream postScript = Stream(new PdfDictionary { ["Type"] = Name("XObject"), ["Subtype"] = Name("PS") }, "0 0 m 100 100 l S"u8.ToArray());
            page.Resources!["XObject"] = Named(d, "Ps", postScript);
        });

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream left = pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("Ps")!;
        Assert.Empty(left.GetDecodedBytes());
        Assert.Equal(4, left.Dictionary.Get<PdfArray>("BBox")?.Count);
    }

    [Theory]
    [InlineData(PdfXConformance.PdfX1a)]
    [InlineData(PdfXConformance.PdfX3)]
    public void AColourKeyStaysAHardMaskWhereThereIsNoTransparency(PdfXConformance conformance)
    {
        using PdfDocument pdf = Page("q 100 0 0 100 0 0 cm /Im Do Q", (d, page) =>
        {
            PdfStream image = Image(4, "DeviceRGB", 3);
            image.Dictionary["Mask"] = Numbers(0, 0, 0, 0, 0, 0);
            page.Resources!["XObject"] = Named(d, "Im", image);
        });

        // Under a gray or CMYK intent the image is converted for both versions.
        PdfAReport report = PdfXConverter.Convert(pdf, conformance, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream converted = pdf.Pages[0].Resources!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("Im")!;
        Assert.Null(converted.Dictionary.Get("SMask"));
        PdfStream mask = converted.Dictionary.Get<PdfStream>("Mask")!;
        Assert.Equal(true, mask.Dictionary.GetBool("ImageMask"));
        Assert.Equal([0xF0, 0xF0, 0xF0, 0xF0], mask.GetDecodedBytes());
    }

    [Fact]
    public void TransparencyGroupsAreRemovedWhereverTheFormsAre()
    {
        PdfDocument pdf = Page("q Q");
        using PdfDocument owned = pdf;
        PdfPage second = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 200, 200));
        second.AddContent("/Fm Do"u8);
        PdfStream form = Form("0 0 0 1 k 0 0 10 10 re f");
        form.Dictionary["Group"] = new PdfDictionary { ["S"] = Name("Transparency") };
        PdfReference shared = pdf.Objects.Add(new PdfDictionary { ["XObject"] = Named(pdf, "Fm", form) });
        pdf.Pages[0].Dictionary["Resources"] = shared;
        second.Dictionary["Resources"] = shared;

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX1a, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        Assert.Null(second.Resources!.Get<PdfDictionary>("XObject")!.Get<PdfStream>("Fm")!.Dictionary.Get("Group"));
    }

    [Fact]
    public void OnlyWhatPrintsIsFlattenedFieldsIncluded()
    {
        using PdfDocument pdf = Page("q Q", (d, page) =>
        {
            PdfReference look = d.Objects.Add(Form("0 0 0 1 k 0 0 10 10 re f"));
            PdfReference Annotation(string subtype, int flags, int at) => d.Objects.Add(new PdfDictionary
            {
                ["Type"] = Name("Annot"),
                ["Subtype"] = Name(subtype),
                ["F"] = new PdfInteger(flags),
                ["Rect"] = Numbers(at, at, at + 20, at + 20),
                ["AP"] = new PdfDictionary { ["N"] = look },
            });
            PdfReference stamp = Annotation("Stamp", 4, 10), note = Annotation("Square", 0, 40), widget = Annotation("Widget", 4, 70);
            PdfDictionary field = (PdfDictionary)widget.Resolve();
            field["FT"] = Name("Tx");
            field["T"] = PdfString.FromText("name");
            page.Dictionary["Annots"] = new PdfArray { stamp, note, widget };
            d.Catalog["AcroForm"] = new PdfDictionary { ["Fields"] = new PdfArray { widget } };
        });

        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        Assert.Equal("Square", Assert.Single(pdf.Pages[0].Annotations).Subtype);
        Assert.Null(pdf.Catalog.Get("AcroForm"));
    }

    [Fact]
    public void ScriptsOnPagesAnnotationsFieldsAndChainsAreRemoved()
    {
        using PdfDocument pdf = Page("q Q", (d, page) =>
        {
            static PdfDictionary Script() => new() { ["S"] = Name("JavaScript"), ["JS"] = PdfString.FromText("x") };
            page.Dictionary["AA"] = new PdfDictionary { ["O"] = Script() };
            page.Dictionary["Annots"] = new PdfArray
            {
                d.Objects.Add(new PdfDictionary { ["Type"] = Name("Annot"), ["Subtype"] = Name("Link"), ["Rect"] = Numbers(0, 0, 10, 10), ["A"] = Script() }),
                d.Objects.Add(new PdfDictionary
                {
                    ["Type"] = Name("Annot"),
                    ["Subtype"] = Name("Link"),
                    ["Rect"] = Numbers(0, 20, 10, 30),
                    ["AA"] = new PdfDictionary { ["E"] = Script() },
                    ["A"] = new PdfDictionary { ["S"] = Name("URI"), ["URI"] = PdfString.FromText("https://example.com/"), ["Next"] = Script() },
                }),
            };
            d.Catalog["AcroForm"] = new PdfDictionary
            {
                ["Fields"] = new PdfArray { d.Objects.Add(new PdfDictionary { ["FT"] = Name("Tx"), ["T"] = PdfString.FromText("hidden"), ["AA"] = new PdfDictionary { ["C"] = Script() } }) },
            };
            d.Catalog["OpenAction"] = new PdfDictionary { ["S"] = Name("GoTo"), ["D"] = new PdfArray { page.Reference!, Name("Fit") }, ["Next"] = Script() };
        });

        Assert.Contains(PdfXConverter.Check(pdf, PdfXConformance.PdfX4, Cancel).Issues, i => i.Clause == "Actions");
        PdfAReport report = PdfXConverter.Convert(pdf, PdfXConformance.PdfX4, cancellationToken: Cancel);

        Assert.True(report.Succeeded, report.ToString());
        PdfDictionary[] links = [.. pdf.Pages[0].Annotations.Select(a => a.Dictionary)];
        Assert.Null(pdf.Pages[0].Dictionary.Get("AA"));
        Assert.Null(links[0].Get("A"));
        Assert.Null(links[1].Get("AA"));
        Assert.Null(links[1].Get<PdfDictionary>("A")!.Get("Next"));
        Assert.Null(pdf.Catalog.Get<PdfDictionary>("AcroForm")!.Get<PdfArray>("Fields")!.Get<PdfDictionary>(0)!.Get("AA"));
        Assert.Null(pdf.Catalog.Get<PdfDictionary>("OpenAction")!.Get("Next"));
        Assert.NotNull(pdf.Catalog.Get<PdfDictionary>("OpenAction"));
        Assert.Equal("URI", links[1].Get<PdfDictionary>("A")!.GetName("S")!.Value);
    }
}
