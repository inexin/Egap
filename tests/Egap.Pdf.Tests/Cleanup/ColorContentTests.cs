using System.Text;

using Egami.Colors;

namespace Egap.Pdf.Tests.Cleanup;

/// <summary>Colour conversion keeps content valid and paints what the page painted before.</summary>
public sealed class ColorContentTests
{
    private static readonly string[] PathOperators = ["m", "l", "c", "v", "y", "h", "re", "W", "W*"];

    [Fact]
    public void PureBlackForAThinRuleIsSetBeforeThePathStarts()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "0 0 0 RG 0.25 w 10 10 m 200 10 l S", null);

        PdfColorConverter.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        PdfOperation[] ops = [.. page.GetContent()];
        int start = Array.FindIndex(ops, o => o.Operator == "m"), end = Array.FindIndex(ops, o => o.Operator == "S");
        Assert.All(ops[start..end], o => Assert.Contains(o.Operator, PathOperators));
        Assert.Equal([0.0, 0, 0, 1], ops[start - 1].Operands.Select(o => ((PdfReal)o).Value));
    }

    [Fact]
    public void DeviceColorOperatorsGoThroughTheDefaultSpace()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "0.5 0.25 0.75 rg 0 0 9 9 re f /DeviceRGB cs 0.5 0.25 0.75 sc 0 0 9 9 re f",
            new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["DefaultRGB"] = LinearRgb() } });

        PdfColorConverter.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        PdfOperation[] ops = [.. page.GetContent()];
        string first = string.Join(' ', ops.First(o => o.Operator == "k").Operands.Select(o => ((PdfReal)o).Value));
        string second = string.Join(' ', ops.Last(o => o.Operator == "sc").Operands.Select(o => ((PdfReal)o).Value));
        Assert.Equal(second, first);
    }

    [Fact]
    public void ADefaultSpaceDoesNotReadTheConvertedColorsAgain()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "0.5 0.25 0.75 rg 0 0 9 9 re f", new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["DefaultRGB"] = LinearRgb() } });

        PdfColorConverter.Convert(pdf, new PdfColorConversionOptions { Target = ColorProfile.Srgb }, TestContext.Current.CancellationToken);

        Assert.False(page.Resources!.Get<PdfDictionary>("ColorSpace")!.ContainsKey("DefaultRGB"));
    }

    [Fact]
    public void ASpotUnderAPatternSpaceGetsItsAlternateConverted()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfArray spot = [PdfName.Get("Separation"), PdfName.Get("Brand"), PdfName.Get("DeviceRGB"), Tint(3)];
        Page(pdf, "/P cs 1 /Pat scn 0 0 9 9 re f", new PdfDictionary { ["ColorSpace"] = new PdfDictionary { ["P"] = new PdfArray { PdfName.Get("Pattern"), spot } } });

        PdfColorConverter.Convert(pdf, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("DeviceCMYK", spot.GetName(2)!.Value);
    }

    [Fact]
    public void AFormWithoutResourcesUsesThoseOfTheContentThatDrawsIt()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream form = new(new PdfDictionary { ["Type"] = PdfName.Get("XObject"), ["Subtype"] = PdfName.Get("Form"), ["BBox"] = Numbers(0, 0, 10, 10) });
        form.SetDecodedBytes("1 0 0 rg /CS0 cs 0.2 0.4 0.6 sc 0 0 9 9 re f"u8);
        Page(pdf, "/Fm Do", new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["CS0"] = LinearRgb() },
            ["XObject"] = new PdfDictionary { ["Fm"] = pdf.Objects.Add(form) },
        });

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);

        Assert.DoesNotContain("0.2 0.4 0.6", Encoding.Latin1.GetString(form.GetDecodedBytes()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/DeviceCMYK cs 10 10 100 100 re f")]
    [InlineData("/CMYK cs 10 10 100 100 re f")]
    public void DeviceCmykStartsAsBlack(string content)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, content, null);

        pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);

        PdfOperation sc = page.GetContent().Single(o => o.Operator == "sc");
        Assert.True(((PdfReal)sc.Operands[0]).Value < 0.2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhatIsPaintedInTheNoneColorantStaysUnpainted(bool gray)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfArray none = [PdfName.Get("Separation"), PdfName.Get("None"), PdfName.Get("DeviceCMYK"), Tint(4)];
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(1),
            ["Height"] = new PdfInteger(1),
            ["ColorSpace"] = none.Clone(),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        image.SetDecodedBytes([255]);
        PdfPage page = Page(pdf, "/CS0 cs 1 scn 0 0 200 200 re f q /Im Do Q", new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["CS0"] = none },
            ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) },
        });

        if (gray)
        {
            pdf.ConvertToGray(cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            PdfColorConverter.Convert(pdf, new PdfColorConversionOptions { Spots = PdfSpotConversion.Convert }, TestContext.Current.CancellationToken);
        }

        Assert.Contains("/CS0 cs\n1 scn", Content(page), StringComparison.Ordinal);
        Assert.IsType<PdfArray>(image.Dictionary.Get("ColorSpace")!.Resolve());
    }

    private static PdfPage Page(PdfDocument pdf, string content, PdfDictionary? resources)
    {
        PdfPage page = pdf.Pages.AddBlank();
        if (resources is not null)
        {
            page.Resources = resources;
        }

        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        return page;
    }

    private static string Content(PdfPage page) => Encoding.Latin1.GetString(page.GetContent().ToBytes()).ReplaceLineEndings("\n");

    /// <summary>A calibrated RGB space with a linear gamma, so its colours differ clearly from sRGB's.</summary>
    private static PdfArray LinearRgb() => [PdfName.Get("CalRGB"), new PdfDictionary { ["WhitePoint"] = Numbers(0.9505, 1, 1.089), ["Gamma"] = Numbers(1, 1, 1) }];

    private static PdfDictionary Tint(int outputs) => new()
    {
        ["FunctionType"] = new PdfInteger(2),
        ["Domain"] = Numbers(0, 1),
        ["C0"] = Numbers([.. Enumerable.Repeat(0.0, outputs)]),
        ["C1"] = Numbers([.. Enumerable.Repeat(1.0, outputs)]),
        ["N"] = new PdfInteger(1),
    };

    private static PdfArray Numbers(params double[] values) => [.. values.Select(v => (PdfObject)new PdfReal(v))];
}
