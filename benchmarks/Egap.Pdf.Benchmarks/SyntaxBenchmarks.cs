using System.Globalization;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egap.Pdf.Content;
using Egap.Pdf.Fonts;
using Egap.Pdf.Images;
using Egap.Pdf.IO;
using Egap.Pdf.Parsing;
using Egap.Pdf.PostScript;

namespace Egap.Pdf.Benchmarks;

/// <summary>
/// The small languages inside a PDF, each read on its own: a ToUnicode and an encoding CMap, a Type 1 font of 200 glyphs, a
/// Type 4 function read and run, and a page of content. The last two benchmarks split that content into tokens with the PDF
/// lexer and with the PostScript scanner, to tell what sharing one would cost.
/// </summary>
[MemoryDiagnoser]
public class SyntaxBenchmarks
{
    private readonly double[] output = new double[4];
    private byte[] unicode = [];
    private byte[] cids = [];
    private byte[] font = [];
    private byte[] content = [];
    private PdfStream function = new();
    private PdfFunction ready = null!;

    [GlobalSetup]
    public void Setup()
    {
        unicode = MakeCMap("bf", i => string.Create(CultureInfo.InvariantCulture, $"<{(i * 3) % 0xD000:X4}>"));
        cids = MakeCMap("cid", i => i.ToString(CultureInfo.InvariantCulture));
        font = MakeFont();
        content = MakeContent();
        function = new PdfStream();
        function.Dictionary["FunctionType"] = new PdfInteger(4);
        function.Dictionary["Domain"] = new PdfArray { new PdfInteger(0), new PdfInteger(1) };
        function.Dictionary["Range"] = new PdfArray { new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1) };
        function.SetDecodedBytes("{ dup 0.5 gt { dup 0.84 mul exch 0 exch dup 0.44 mul exch 0.21 mul } { dup dup 0.31 mul exch 0.2 mul 0.1 add 3 -1 roll dup mul 0.7 exch } ifelse }"u8.ToArray());
        ready = PdfFunction.Read(function);
    }

    [Benchmark]
    public bool ToUnicodeCMap()
    {
        return CMap.Parse(unicode).HasUnicode;
    }

    [Benchmark]
    public bool EncodingCMap()
    {
        return CMap.Parse(cids).HasCids;
    }

    [Benchmark]
    public int Type1Program()
    {
        return Type1Font.Read(font).Cff.Length;
    }

    [Benchmark]
    public int Type4Read()
    {
        return PdfFunction.Read(function).Outputs;
    }

    [Benchmark]
    public double Type4Run()
    {
        double sum = 0;
        Span<double> input = stackalloc double[1];
        for (int i = 0; i < 1000; i++)
        {
            input[0] = i / 1000.0;
            ready.Evaluate(input, output);
            sum += output[0];
        }

        return sum;
    }

    [Benchmark]
    public int ContentStream()
    {
        ContentParser parser = new(content, content.Length, PdfReadOptions.Default, new WarningLog(strict: false));
        int count = 0;
        while (parser.Next() is not null)
        {
            count++;
        }

        return count;
    }

    [Benchmark]
    public int TokensByPdfLexer()
    {
        Lexer lexer = new(new SourceReader(new MemorySource(content)), new WarningLog(strict: false));
        int count = 0;
        while (lexer.Next().Kind != TokenKind.EndOfData)
        {
            count++;
        }

        return count;
    }

    [Benchmark]
    public int TokensByPostScriptScanner()
    {
        PostScriptScanner scanner = new(content);
        int count = 0;
        while (scanner.Next() != PostScriptTokenKind.EndOfData)
        {
            count++;
        }

        return count;
    }

    /// <summary>A CMap of 5,000 characters in blocks of 100 and 500 ranges.</summary>
    private static byte[] MakeCMap(string kind, Func<int, string> value)
    {
        StringBuilder cmap = new("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n"
            + "/CMapName /Test-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        for (int block = 0; block < 50; block++)
        {
            cmap.Append("100 begin").Append(kind).Append("char\n");
            for (int i = block * 100; i < (block + 1) * 100; i++)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{i:X4}> {value(i)}\n");
            }

            cmap.Append("end").Append(kind).Append("char\n10 begin").Append(kind).Append("range\n");
            for (int i = block * 10; i < (block + 1) * 10; i++)
            {
                cmap.Append(CultureInfo.InvariantCulture, $"<{0x4000 + (i * 16):X4}> <{0x400F + (i * 16):X4}> {value(i)}\n");
            }

            cmap.Append("end").Append(kind).Append("range\n");
        }

        return Encoding.ASCII.GetBytes(cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString());
    }

    /// <summary>A Type 1 program of 200 boxes with its own encoding.</summary>
    private static byte[] MakeFont()
    {
        StringBuilder clear = new("%!PS-AdobeFont-1.0: Test\n11 dict begin\n/FontInfo 4 dict dup begin\n/version (001.000) readonly def\n/Notice (Made by a benchmark) readonly def\nend readonly def\n"
            + "/FontName /Test def\n/PaintType 0 def\n/FontType 1 def\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/FontBBox {0 0 600 900} readonly def\n/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n");
        for (int i = 0; i < 200; i++)
        {
            clear.Append(CultureInfo.InvariantCulture, $"dup {i + 32} /glyph{i} put\n");
        }

        clear.Append("readonly def\ncurrentdict end\ncurrentfile eexec\n");
        byte[] box = [139, 248, 236, 13, 189, 189, 21, 239, 6, 239, 7, 39, 6, 9, 14];
        List<byte> secret = [0, 0, 0, 0, .. "dup /Private 8 dict dup begin\n/lenIV -1 def\n2 index /CharStrings 200 dict dup begin\n"u8];
        for (int i = 0; i < 200; i++)
        {
            secret.AddRange(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"/glyph{i} {box.Length} RD ")));
            secret.AddRange(box);
            secret.AddRange(" ND\n"u8);
        }

        secret.AddRange("end\nend\nmark currentfile closefile\n"u8);
        ushort r = 55665;
        for (int i = 0; i < secret.Count; i++)
        {
            secret[i] = (byte)(secret[i] ^ (r >> 8));
            r = (ushort)(((secret[i] + r) * 52845) + 22719);
        }

        return [.. Encoding.ASCII.GetBytes(clear.ToString()), .. secret];
    }

    /// <summary>A page of 2,000 lines of text and 2,000 paths.</summary>
    private static byte[] MakeContent()
    {
        StringBuilder page = new();
        for (int i = 0; i < 2000; i++)
        {
            page.Append(CultureInfo.InvariantCulture, $"BT /F{i % 4} 11.5 Tf 1 0 0 1 72 {700 - (i % 600)}.25 Tm [(Some te) -12.5 (xt \\(in {i}\\)) 20 <0041004200>] TJ ET\n");
            page.Append(CultureInfo.InvariantCulture, $"q 0.5 0 0 rg {i % 500} 10.125 m 20.5 {i % 300}.75 l 1 2 3 4 5 6 c h f* Q\n");
        }

        return Encoding.ASCII.GetBytes(page.ToString());
    }
}
