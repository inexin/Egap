using System.Buffers.Binary;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egami;
using Egami.Formats.Tiff;
using Egami.Pixels;

using Egap.Documents.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// A DOCX file with four pages of text read and saved as PDF: without a picture, with an EPS figure (a plot of 2,000 lines with
/// labels and a 600 by 400 pixel TIFF preview) drawn from its PostScript, and with the same figure whose PostScript fails at
/// its end, so the preview is drawn.
/// </summary>
[MemoryDiagnoser]
public class EpsPictureBenchmarks
{
    private byte[] file = null!;

    [Params("none", "postscript", "preview")]
    public string Picture { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        string text = string.Join(" ", Enumerable.Repeat("Text around a figure, which the report comes back to a little later on.", 10));
        for (int i = 0; i < 20; i++)
        {
            body.AddParagraph(text);
            if (i == 5 && Picture != "none")
            {
                body.AddParagraph().AddPicture(new ImageData(Eps(Picture == "preview"), "application/postscript"), 300, 200);
            }
        }

        using MemoryStream stream = new();
        document.SaveAsDocx(stream);
        file = stream.ToArray();
    }

    [Benchmark]
    public long DocxToPdf()
    {
        using MemoryStream pdf = new();
        Document.Load(new MemoryStream(file)).SaveAsPdf(pdf);
        return pdf.Length;
    }

    private static byte[] Eps(bool fails)
    {
        byte[] program = Encoding.ASCII.GetBytes("%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 300 200\n%%EndComments\n/Helvetica findfont 8 scalefont setfont\n"
            + "0 1 1999 { /i exch def i 2000 div dup 1 exch sub exch 0 exch setrgbcolor i 300 mul 2000 div dup i sin 80 mul 100 add moveto i cos 80 mul 100 add lineto stroke } for\n"
            + "0 setgray 0 20 280 { dup 5 moveto 10 string cvs show } for\n" + (fails ? "nosuchoperator\n" : ""));
        using Raster<Rgba8> preview = Raster.Create(600, 400, new Rgba8(90, 120, 200, 255));
        using MemoryStream tiff = new();
        preview.Save(tiff, TiffFormat.Info);
        byte[] eps = new byte[30 + program.Length + (int)tiff.Length];
        BinaryPrimitives.WriteUInt32BigEndian(eps, 0xC5D0D3C6);
        BinaryPrimitives.WriteInt32LittleEndian(eps.AsSpan(4), 30);
        BinaryPrimitives.WriteInt32LittleEndian(eps.AsSpan(8), program.Length);
        BinaryPrimitives.WriteInt32LittleEndian(eps.AsSpan(20), 30 + program.Length);
        BinaryPrimitives.WriteInt32LittleEndian(eps.AsSpan(24), (int)tiff.Length);
        eps[28] = eps[29] = 0xFF;
        program.CopyTo(eps, 30);
        tiff.ToArray().CopyTo(eps, 30 + program.Length);
        return eps;
    }
}
