using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// PostScript made into a PDF and written. <c>paths</c> is a program made here: 20,000 strokes and fills with arcs, curves,
/// dashes, clips and colour changes over 10 pages. A file name runs that file from the PostScript corpus folder that the
/// <c>EGAP_PS_CORPUS</c> environment variable names (a 106-page report that dvips wrote with Type 3 bitmap fonts, and an 11-page one with Type 1 fonts); without the folder it runs <c>paths</c> again.
/// </summary>
[MemoryDiagnoser]
public class PostScriptBenchmarks
{
    private byte[] program = [];

    [Params("paths", "govdocs/009358.ps", "govdocs/008125.ps")]
    public string File { get; set; } = "paths";

    [GlobalSetup]
    public void Setup()
    {
        if (File == "paths")
        {
            program = MakePaths();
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
