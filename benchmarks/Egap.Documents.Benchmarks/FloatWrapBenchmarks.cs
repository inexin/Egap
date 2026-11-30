using BenchmarkDotNet.Attributes;

using Egap.Documents.Layout;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Laying out text that wraps around floats, line by line: forty paragraphs, each with a square-wrapped picture a third of
/// the column wide a little in from the left, the text on both sides of it (<see cref="WrapSide.Both"/>) or on the side with
/// more room (<see cref="WrapSide.Largest"/>), with portable fonts.
/// </summary>
[MemoryDiagnoser]
public class FloatWrapBenchmarks
{
    private readonly LayoutOptions options = new() { Fonts = FontSettings.Portable };
    private Document document = null!;

    [Params(WrapSide.Both, WrapSide.Largest)]
    public WrapSide Side { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        document = new Document();
        Body body = document.AddSection().Body;
        string text = string.Join(" ", Enumerable.Repeat("Text that flows around a floating picture on both of its sides, line by line.", 12));
        ImageData pixel = new(new byte[] { 1 }, "image/png");
        for (int i = 0; i < 40; i++)
        {
            Paragraph paragraph = body.AddParagraph();
            Picture picture = paragraph.AddPicture(pixel, 150, 120);
            picture.Floating = new FloatingPlacement
            {
                HorizontalAnchor = HorizontalAnchor.Margin,
                HorizontalOffset = 90,
                VerticalAnchor = VerticalAnchor.Paragraph,
                Wrap = WrapMode.Square,
                WrapSide = Side,
            };
            paragraph.AddRun(text);
        }
    }

    [Benchmark]
    public int Layout() => document.Layout(options).Pages.Count;
}
