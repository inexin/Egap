using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// PostScript made into a PDF and written. <c>paths</c> is a program made here: 20,000 strokes and fills with arcs, curves,
/// dashes, clips and colour changes over 10 pages; <c>images</c> holds 1,500 by 1,000 pixel pictures read through ASCII85 and
/// Flate, through <c>readhexstring</c> in a procedure, and as a run-length stencil. A file name runs that file from the PostScript corpus folder that the
/// <c>EGAP_PS_CORPUS</c> environment variable names (a 106-page report that dvips wrote with Type 3 bitmap fonts, an 11-page one with Type 1 fonts, and a 142-page one whose
/// pages and fonts are compressed); without the folder it runs <c>paths</c> again.
/// </summary>
[MemoryDiagnoser]
public class PostScriptBenchmarks
{
    private byte[] program = [];

    [Params("paths", "images", "govdocs/009358.ps", "govdocs/008125.ps", "ps2write/009499.ps")]
    public string File { get; set; } = "paths";

    [GlobalSetup]
    public void Setup()
    {
        if (File is "paths" or "images")
        {
            program = File == "paths" ? MakePaths() : MakeImages();
            return;
        }

        string? folder = Environment.GetEnvironmentVariable("EGAP_PS_CORPUS");
        string path = folder is null ? "" : Path.Combine(folder, File);
        program = System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : MakePaths();
    }

    [Benchmark]
    public long FromPostScript()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(program);
        using MemoryStream saved = new();
        pdf.Save(saved);
        return saved.Length;
    }

    private static byte[] MakeImages()
    {
        const int Width = 1500, Height = 1000;
        Random random = new(7);
        byte[] rgb = new byte[Width * Height * 3], gray = new byte[Width * Height], runs = new byte[9400]; // 188 bytes by 800 rows in runs of 32
        for (int i = 0; i < gray.Length; i++)
        {
            int x = i % Width, y = i / Width;
            gray[i] = (byte)((x * 255 / Width) + (random.Next(8) - 4));
            rgb[i * 3] = gray[i];
            rgb[(i * 3) + 1] = (byte)(y * 255 / Height);
            rgb[(i * 3) + 2] = (byte)((x ^ y) & 255);
        }

        for (int i = 0; i < runs.Length; i += 2)
        {
            runs[i] = 257 - 32;
            runs[i + 1] = (byte)random.Next(256);
        }

        using MemoryStream flate = new();
        using (System.IO.Compression.ZLibStream z = new(flate, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(rgb);
        }

        StringBuilder ps = new("%!PS-Adobe-3.0\n%%Pages: 3\n");
        ps.Append("gsave 36 36 translate 540 360 scale /DeviceRGB setcolorspace << /ImageType 1 /Width 1500 /Height 1000 /BitsPerComponent 8\n")
            .Append("/ImageMatrix [1500 0 0 -1000 0 1000] /Decode [0 1 0 1 0 1] /DataSource currentfile /ASCII85Decode filter /FlateDecode filter >> image\n");
        Ascii85(ps, flate.ToArray());
        ps.Append("grestore showpage\ngsave 36 36 translate 540 360 scale /line 1500 string def\n")
            .Append("1500 1000 8 [1500 0 0 -1000 0 1000] { currentfile line readhexstring pop } image\n");
        for (int i = 0; i < gray.Length; i += 40)
        {
            ps.Append(Convert.ToHexString(gray.AsSpan(i, Math.Min(40, gray.Length - i)))).Append('\n');
        }

        ps.Append("grestore showpage\ngsave 36 36 translate 540 360 scale 1 0 0 setrgbcolor\n")
            .Append("1500 800 true [1500 0 0 -800 0 800] currentfile /ASCII85Decode filter /RunLengthDecode filter imagemask\n");
        Ascii85(ps, [.. runs, 128]);
        ps.Append("grestore showpage\n");
        return Encoding.ASCII.GetBytes(ps.ToString());
    }

    private static void Ascii85(StringBuilder text, byte[] data)
    {
        Span<char> group = stackalloc char[5];
        for (int i = 0; i < data.Length; i += 4)
        {
            int count = Math.Min(4, data.Length - i);
            uint value = 0;
            for (int j = 0; j < 4; j++)
            {
                value = (value << 8) | (j < count ? data[i + j] : 0u);
            }

            for (int j = 4; j >= 0; j--)
            {
                group[j] = (char)('!' + (value % 85));
                value /= 85;
            }

            text.Append(group[..(count + 1)]);
            if (i % 64 == 60)
            {
                text.Append('\n');
            }
        }

        text.Append("~>\n");
    }

    private static byte[] MakePaths()
    {
        StringBuilder ps = new("%!PS-Adobe-3.0\n%%Pages: 10\n");
        Random random = new(7);
        for (int page = 0; page < 10; page++)
        {
            ps.Append("gsave 36 36 540 720 rectclip\n");
            for (int i = 0; i < 2000; i++)
            {
                double x = random.NextDouble() * 540, y = random.NextDouble() * 720, r = 2 + (random.NextDouble() * 20);
                ps.Append(CultureInfo.InvariantCulture, $"{random.NextDouble():0.###} {random.NextDouble():0.###} {random.NextDouble():0.###} setrgbcolor ");
                switch (i % 4)
                {
                    case 0:
                        ps.Append(CultureInfo.InvariantCulture, $"newpath {x:0.##} {y:0.##} {r:0.##} 0 360 arc fill\n");
                        break;
                    case 1:
                        ps.Append(CultureInfo.InvariantCulture, $"[3 2] 0 setdash newpath {x:0.##} {y:0.##} moveto {r:0.##} {r:0.##} rlineto {r:0.##} 0 {r:0.##} {-r:0.##} 0 0 rcurveto stroke [] 0 setdash\n");
                        break;
                    case 2:
                        ps.Append(CultureInfo.InvariantCulture, $"gsave {x:0.##} {y:0.##} translate {i % 90} rotate 0 0 {r:0.##} {r / 2:0.##} rectfill grestore\n");
                        break;
                    default:
                        ps.Append(CultureInfo.InvariantCulture, $"{r / 10:0.##} setlinewidth 1 setlinejoin newpath {x:0.##} {y:0.##} moveto {r:0.##} 0 rlineto 0 {r:0.##} rlineto closepath stroke\n");
                        break;
                }
            }

            ps.Append("grestore showpage\n");
        }

        return Encoding.ASCII.GetBytes(ps.ToString());
    }
}
