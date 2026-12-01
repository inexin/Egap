using BenchmarkDotNet.Attributes;

using Egap.Documents.Layout;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Laying out a table of sixty rows and three columns with a paragraph in each cell, with portable fonts: without floats,
/// and with a square-wrapped picture in each row's first cell that the cell's text wraps around on both sides.
/// </summary>
[MemoryDiagnoser]
public class CellFloatBenchmarks
{
    private readonly LayoutOptions options = new() { Fonts = FontSettings.Portable };
    private Document document = null!;

    [Params(false, true)]
    public bool Floats { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        document = new Document();
        Body body = document.AddSection().Body;
        string text = string.Join(" ", Enumerable.Repeat("Words in a table cell, some beside a picture.", 6));
        ImageData pixel = new(new byte[] { 1 }, "image/png");
        Table table = body.AddTable(60, 3);
        table.Grid = [156, 156, 156];
        table.Format.Layout = TableLayoutKind.Fixed;
        foreach (Row row in table.Rows)
        {
            foreach (Cell cell in row.Cells)
            {
                Paragraph paragraph = cell.Paragraphs.Single();
                if (Floats && cell == row.Cells[0])
                {
                    Picture picture = paragraph.AddPicture(pixel, 60, 60);
                    picture.Floating = new FloatingPlacement
                    {
                        HorizontalAnchor = HorizontalAnchor.Column,
                        HorizontalOffset = 30,
                        VerticalAnchor = VerticalAnchor.Paragraph,
                        Wrap = WrapMode.Square,
                    };
                }

                paragraph.AddRun(text);
            }
        }
    }

    [Benchmark]
    public int Layout() => document.Layout(options).Pages.Count;
}
