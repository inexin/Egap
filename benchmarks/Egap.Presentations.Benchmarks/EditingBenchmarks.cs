using System.Globalization;

using BenchmarkDotNet.Attributes;

namespace Egap.Presentations.Benchmarks;

/// <summary>
/// Slide editing on a 20-slide deck made with Egap (titles, bullets, five shapes, a picture, a 4x4 table, notes and a comment
/// a slide): each slide duplicated, and every slide imported into a new deck taking its look and keeping their own (the
/// master copied), each from a freshly loaded deck, whose load is measured alone too.
/// </summary>
[MemoryDiagnoser]
public class EditingBenchmarks
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private byte[] file = [];
    private Presentation source = null!;

    [GlobalSetup]
    public void Setup()
    {
        Presentation deck = Presentation.Create();
        SlideMaster master = deck.SlideMasters[0];

        // A master of its own, so that keeping the source's look copies it.
        master.Shapes.AddShape("ellipse", ShapeTransform.FromPoints(10, 10, 40, 40));
        CommentAuthor author = deck.CommentAuthors.Add("Ada");
        for (int i = 0; i < 20; i++)
        {
            Slide slide = deck.Slides.Add(master.GetLayout(SlideLayoutType.TitleAndContent)!);
            ((AutoShape)slide.Shapes[0]).TextBody!.Text = "Slide " + (i + 1).ToString(CultureInfo.InvariantCulture);
            ((AutoShape)slide.Shapes[1]).TextBody!.Text = "First point\rSecond point\rThird point with a longer line of text";
            for (int s = 0; s < 5; s++)
            {
                slide.Shapes.AddShape("roundRect", ShapeTransform.FromPoints(60 + (s * 120), 400, 100, 60), "Box " + s.ToString(CultureInfo.InvariantCulture));
            }

            slide.Shapes.AddPicture(Png, ShapeTransform.FromPoints(800, 30, 100, 100));
            SlideTable table = slide.Shapes.AddTable(4, 4, ShapeTransform.FromPoints(500, 120, 400, 160)).Table!;
            table.Cell(0, 0).Text = "Cell";
            slide.NotesText = "Speaker notes for this slide.";
            slide.Comments.Add(author, "A comment");
        }

        using MemoryStream stream = new();
        deck.Save(stream);
        file = stream.ToArray();
        source = Presentation.Load(new MemoryStream(file, writable: false));
    }

    [Benchmark(Baseline = true, Description = "Load 20 slides")]
    public int Load() => Presentation.Load(new MemoryStream(file, writable: false)).Slides.Count;

    [Benchmark(Description = "Load and duplicate 20 slides")]
    public int Duplicate()
    {
        Presentation deck = Presentation.Load(new MemoryStream(file, writable: false));
        for (int i = deck.Slides.Count - 1; i >= 0; i--)
        {
            deck.Slides.Duplicate(deck.Slides[i]);
        }

        return deck.Slides.Count;
    }

    [Benchmark(Description = "Import 20 slides, destination's look")]
    public int ImportUsingDestination()
    {
        Presentation deck = Presentation.Create();
        return deck.Slides.ImportRange(source.Slides).Count;
    }

    [Benchmark(Description = "Import 20 slides, keeping their look")]
    public int ImportKeepingSource()
    {
        Presentation deck = Presentation.Create();
        return deck.Slides.ImportRange(source.Slides, new SlideImportOptions { Formatting = SlideFormatting.KeepSource }).Count;
    }

    [Benchmark(Description = "Load and resize 20 slides to 4:3")]
    public int Resize()
    {
        Presentation deck = Presentation.Load(new MemoryStream(file, writable: false));
        deck.SetSlideSize(new SlideSize(9_144_000, 6_858_000), SlideScaling.Fit);
        return deck.Slides.Count;
    }
}
