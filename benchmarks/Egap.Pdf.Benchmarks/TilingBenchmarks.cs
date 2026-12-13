using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// Rendering a page of 64 rectangles filled with a tiling pattern, each from a freshly opened document: cells side by side,
/// and cells four times as large as their step, so that each tile holds the parts of its neighbours; the last one on plates.
/// </summary>
[MemoryDiagnoser]
public class TilingBenchmarks
{
    private static readonly PdfRenderOptions Options = new() { Dpi = 72 };

    private byte[] plain = [];
    private byte[] overlapping = [];

    [GlobalSetup]
    public void Setup()
    {
        plain = Page(8);
        overlapping = Page(32);
    }

    [Benchmark]
    public int Plain() => Render(plain);

    [Benchmark]
    public int Overlapping() => Render(overlapping);

    [Benchmark]
    public int Plates()
    {
        using PdfDocument pdf = PdfDocument.Open(new MemoryStream(plain));
        using PdfSeparations plates = pdf.Pages[0].RenderSeparations(Options);
        return plates.Plates.Count;
    }

    private static int Render(byte[] file)
    {
        using PdfDocument pdf = PdfDocument.Open(new MemoryStream(file));
        using Raster<Rgba8> raster = pdf.Pages[0].Render(Options);
        return raster.GetPixel(10, 10).R;
    }

    /// <summary>A 512 point page whose pattern steps by 8 points, its cell in a box of the given size.</summary>
    private static byte[] Page(int box)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 512, 512));
        PdfStream cell = new(new PdfDictionary
        {
            ["PatternType"] = new PdfInteger(1),
            ["PaintType"] = new PdfInteger(1),
            ["TilingType"] = new PdfInteger(1),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(box), new PdfInteger(box) },
            ["XStep"] = new PdfInteger(8),
            ["YStep"] = new PdfInteger(8),
            ["Resources"] = new PdfDictionary(),
        });
        cell.SetDecodedBytes("0.8 0.2 0.1 rg 1 1 4 3 re f 0.1 0.3 0.7 RG 0 0 m 8 8 l S"u8.ToArray());
        page.Dictionary["Resources"] = new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = pdf.Objects.Add(cell) } };
        System.Text.StringBuilder content = new("/Pattern cs /P scn\n");
        for (int i = 0; i < 64; i++)
        {
            content.Append(System.Globalization.CultureInfo.InvariantCulture, $"{(i % 8 * 64) + 2} {(i / 8 * 64) + 2} 60 60 re f\n");
        }

        PdfStream stream = new();
        stream.SetDecodedBytes(System.Text.Encoding.ASCII.GetBytes(content.ToString()));
        page.Dictionary["Contents"] = pdf.Objects.Add(stream);
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }
}
