using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Tests.Rendering;

/// <summary>Functions and colour spaces that ask for more than real files do.</summary>
public sealed class FunctionLimitTests
{
    [Fact]
    public void FunctionsWithTooManyOutputsAreRefused()
    {
        PdfDictionary function = Exponential(1000);

        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(function));
        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(new PdfArray(Enumerable.Range(0, 100).Select(_ => (PdfObject)Exponential(1)))));
        Assert.Equal(64, PdfFunction.Read(Exponential(64)).Outputs);
    }

    [Fact]
    public void DeviceNSpacesWithTooManyColorantsAreRefused()
    {
        PdfArray names = new(Enumerable.Range(0, 100).Select(_ => (PdfObject)PdfName.Get("A")));
        PdfArray space = [PdfName.Get("DeviceN"), names, PdfName.Get("DeviceGray"), Exponential(1)];

        Assert.Throws<InvalidDataException>(() => ImageColorSpace.Read(space, null, null));
    }

    [Theory]
    [InlineData(65536, 65536, 65536, 65536)]
    [InlineData(65536, 65536, 65536, 32768)]
    public void ASampleCountThatOverflowsIsRefused(int a, int b, int c, int d)
    {
        PdfStream function = Sampled([0, 1, 0, 1, 0, 1, 0, 1], [a, b, c, d], [1, 2, 3]);

        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(function));
    }

    [Fact]
    public void InputsWithOneSampleCostNothing()
    {
        PdfStream function = Sampled([.. Enumerable.Range(0, 31).SelectMany(_ => new double[] { 0, 1 })], [.. Enumerable.Repeat(1, 31)], [255]);
        double[] output = new double[1];

        PdfFunction.Read(function).Evaluate(new double[31], output);

        Assert.Equal(1, output[0]);
    }

    [Fact]
    public void ASampledFunctionWithTooManyInputsToInterpolateIsRefused()
    {
        PdfStream function = Sampled([.. Enumerable.Range(0, 13).SelectMany(_ => new double[] { 0, 1 })], [.. Enumerable.Repeat(2, 13)], [1]);

        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(function));
    }

    [Fact]
    public void SharedSubFunctionsAreReadOnce()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfObject next = pdf.Objects.Add(Exponential(1));
        for (int level = 0; level < 4; level++)
        {
            next = pdf.Objects.Add(new PdfDictionary
            {
                ["FunctionType"] = new PdfInteger(3),
                ["Domain"] = Numbers(0, 1),
                ["Functions"] = new PdfArray(Enumerable.Repeat(next, 20)),
                ["Bounds"] = Numbers([.. Enumerable.Range(1, 19).Select(i => i / 20.0)]),
                ["Encode"] = Numbers([.. Enumerable.Range(0, 20).SelectMany(_ => new double[] { 0, 1 })]),
            });
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfFunction function = PdfFunction.Read(next);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1, function.Outputs);
        Assert.InRange(allocated, 0, 1 << 19);
    }

    [Fact]
    public void TheSamplesOfOneFunctionTreeAreLimitedTogether()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfArray parts = [.. Enumerable.Range(0, 3).Select(_ => (PdfObject)pdf.Objects.Add(Sampled([0, 1, 0, 1], [3000, 3000], [1])))];

        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(parts));
    }

    [Fact]
    public void AnArrayInsideAFunctionArrayIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => PdfFunction.Read(new PdfArray { new PdfArray { Exponential(1) } }));
    }

    [Theory]
    [InlineData("{ pop -1e30 -1 idiv }")]
    [InlineData("{ pop -1e30 -1 mod }")]
    public void DividingByMinusOneDoesNotOverflow(string program)
    {
        PdfStream function = new(new PdfDictionary { ["FunctionType"] = new PdfInteger(4), ["Domain"] = Numbers(0, 1), ["Range"] = Numbers(0, 1) });
        function.SetDecodedBytes(Encoding.ASCII.GetBytes(program));
        double[] output = new double[1];

        PdfFunction.Read(function).Evaluate([0.5], output);
    }

    [Fact]
    public void AReversedLabRangeFallsBackToTheDefault()
    {
        ImageColorSpace space = ImageColorSpace.Read(new PdfArray { PdfName.Get("Lab"), new PdfDictionary { ["WhitePoint"] = Numbers(0.95, 1, 1.08), ["Range"] = Numbers(100, -100, 100, -100) } }, null, null);
        double[] rgb = new double[3];

        space.ToRgb([50, 0, 0], rgb);

        Assert.Equal([0, 100, -100, 100, -100, 100], space.DefaultDecode(8));
    }

    private static PdfDictionary Exponential(int outputs)
    {
        return new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(2),
            ["Domain"] = Numbers(0, 1),
            ["C0"] = Numbers(new double[outputs]),
            ["C1"] = Numbers(new double[outputs]),
            ["N"] = new PdfInteger(1),
        };
    }

    private static PdfStream Sampled(double[] domain, int[] size, byte[] data)
    {
        PdfStream stream = new(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(0),
            ["Domain"] = Numbers(domain),
            ["Range"] = Numbers(0, 1),
            ["Size"] = Numbers([.. size.Select(s => (double)s)]),
            ["BitsPerSample"] = new PdfInteger(8),
        });
        stream.SetDecodedBytes(data);
        return stream;
    }

    private static PdfArray Numbers(params double[] values)
    {
        return [.. values.Select(v => (PdfObject)new PdfReal(v))];
    }
}
