using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Metadata;
using Egami.Pixels;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// A TIFF made into a one-page PDF and saved, plain and as a GeoTIFF: the georeferenced page adds a geospatial viewport and
/// should cost little more than the plain one.
/// </summary>
[MemoryDiagnoser]
public class ImagePageBenchmarks
{
    private byte[] tiff = [];

    [Params(false, true)]
    public bool Geo { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(512, 512, new Rgb8(30, 90, 160));
        if (Geo)
        {
            raster.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 10, -10), GeoCrs.FromEpsg(32633));
        }

        using MemoryStream stream = new();
        raster.Save(stream, "tif");
        tiff = stream.ToArray();
    }

    [Benchmark]
    public long FromImagesAndSave()
    {
        using PdfDocument pdf = PdfDocument.FromImages([(ReadOnlyMemory<byte>)tiff]);
        using MemoryStream output = new();
        pdf.Save(output);
        return output.Length;
    }
}
