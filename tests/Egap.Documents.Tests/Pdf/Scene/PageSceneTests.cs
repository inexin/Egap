using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

using Egap.Documents.Pdf;
using Egap.Documents.Tests.Pdf.Synthetic;
using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf.Scene;

/// <summary>The page scene the converters from PDF build on: shapes, text runs, links, cell fills and backgrounds in displayed page points.</summary>
public sealed class PageSceneTests
{
    private static readonly SolidPaint Ink = new(new RgbaF32(0, 0, 0, 1));
    private static readonly SolidPaint Red = new(new RgbaF32(1, 0, 0, 1));
    private static readonly SolidPaint Grey = new(new RgbaF32(0.8f, 0.8f, 0.8f, 1));

    [Fact]
    public void PathsAreRectanglesRoundedRectanglesEllipsesLinesOrOther()
    {
        PageScene scene = Scene(c =>
        {
            c.FillRect(new RectF(20, 20, 100, 40), Red);
            c.StrokeRoundRect(new RoundRect(new RectF(150, 20, 100, 50), 8), new Stroke(1), Ink);
            c.FillOval(new RectF(20, 100, 80, 50), Grey);
            c.StrokeCircle(new Vector2(200, 130), 25, new Stroke(1), Ink);
            c.DrawLine(new Vector2(20, 200), new Vector2(300, 220), new Stroke(2), Ink);
            PathBuilder triangle = new();
            triangle.MoveTo(50, 250);
            triangle.LineTo(100, 280);
            triangle.LineTo(20, 280);
            triangle.Close();
            c.FillPath(triangle.ToPath(), Ink);
        });

        List<SceneShape> shapes = [.. scene.Shapes];
        Assert.Equal(6, shapes.Count);

        SceneShape rect = shapes[0];
        Assert.Equal(SceneShapeKind.Rectangle, rect.Kind);
        Assert.Equal(new Rgba8(255, 0, 0, 255), rect.Fill);
        Assert.Null(rect.Stroke);
        AssertBox((20, 20, 120, 60), rect.Bounds);

        SceneShape rounded = shapes[1];
        Assert.Equal(SceneShapeKind.RoundedRectangle, rounded.Kind);
        Assert.InRange(rounded.CornerRadius, 7.5, 8.5);
        Assert.Equal(new Rgba8(0, 0, 0, 255), rounded.Stroke);
        Assert.Null(rounded.Fill);

        Assert.Equal(SceneShapeKind.Ellipse, shapes[2].Kind);
        Assert.Equal(new Rgba8(204, 204, 204, 255), shapes[2].Fill);
        Assert.Equal(SceneShapeKind.Ellipse, shapes[3].Kind);
        AssertBox((175, 105, 225, 155), shapes[3].Bounds);

        SceneShape line = shapes[4];
        Assert.Equal(SceneShapeKind.Line, line.Kind);
        Assert.Equal((20, 200, 300, 220), (Math.Round(line.Start.X), Math.Round(line.Start.Y), Math.Round(line.End.X), Math.Round(line.End.Y)));
        Assert.Equal(2, line.LineWidth, 2);

        Assert.Equal(SceneShapeKind.Other, shapes[5].Kind);
        Assert.All(shapes, s => Assert.Equal(SceneShapeRole.None, s.Role));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void RotatedPagesAreInDisplayedPoints(int rotate)
    {
        PageScene scene = Scene(c =>
        {
            c.FillRect(new RectF(50, 60, 100, 40), Red);
            c.DrawText("Upright text", new Vector2(60, 150), SyntheticDocument.FontOf(SyntheticDocument.Sans, 12), Ink);
        }, rotate: rotate);

        bool turned = rotate is 90 or 270;
        Assert.Equal(turned ? (600.0, 400.0) : (400.0, 600.0), (scene.Width, scene.Height));
        Assert.Equal(rotate / 90, scene.QuarterTurns);

        SceneShape rect = Assert.Single(scene.Shapes);
        Assert.Equal(SceneShapeKind.Rectangle, rect.Kind);
        AssertBox((50, 60, 150, 100), rect.Bounds);

        SceneTextRun run = Assert.Single(scene.Text);
        Assert.Equal("Upright text", run.Text);
        Assert.InRange(run.Box.Left, 59.5, 60.5);
        Assert.InRange(run.Baseline, 149, 151);
    }

    [Fact]
    public void TextComesAsRunsOfOneStyle()
    {
        PageScene scene = Scene(c =>
        {
            Egami.Fonts.Font regular = SyntheticDocument.FontOf(SyntheticDocument.Sans, 11);
            Egami.Fonts.Font bold = SyntheticDocument.FontOf(SyntheticDocument.Sans, 11, bold: true);
            c.DrawText("Plain words", new Vector2(40, 80), regular, Ink);
            // "Plain words" in Liberation Sans 11 is about 57 points wide; a space later the bold words start.
            c.DrawText("bold red", new Vector2(100, 80), bold, Red);
        });

        List<SceneTextRun> runs = [.. scene.Text];
        Assert.Equal(2, runs.Count);
        Assert.Equal("Plain words bold red", string.Concat(runs.Select(r => r.Text)));
        Assert.Same(runs[0].Line, runs[1].Line);
        Assert.Equal(("Liberation Sans", false, false), (runs[0].Style.Family, runs[0].Style.Bold, runs[0].Style.Italic));
        Assert.Equal(11, runs[0].Style.Size, 1);
        Assert.Null(runs[0].Style.ModelColor);
        Assert.True(runs[1].Style.Bold);
        Assert.Equal(new Rgba8(255, 0, 0, 255), runs[1].Style.Color);
        Assert.StartsWith(" ", runs[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LinksGoToAUriOrAPage()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage first = created.Pages.AddBlank(new PdfRectangle(0, 0, 300, 400));
        PdfPage second = created.Pages.AddBlank(new PdfRectangle(0, 0, 300, 400));
        first.Annotations.Add(new PdfLinkAnnotation(new PdfRectangle(10, 360, 110, 380), new PdfUriAction("https://example.com/")));
        first.Annotations.Add(new PdfLinkAnnotation(new PdfRectangle(10, 300, 110, 320), PdfDestination.ToPage(second, PdfDestinationFit.Xyz) with { Left = 0, Top = 250 }));
        first.Annotations.Add(new PdfTextAnnotation(new PdfRectangle(200, 200, 220, 220), "Not a link"));

        PageScene scene = Scenes(created)[0];

        Assert.Equal(2, scene.Links.Count);
        SceneLink web = scene.Links.Single(l => l.Uri is not null);
        Assert.Equal("https://example.com/", web.Uri);
        AssertBox((10, 20, 110, 40), web.Box);
        SceneLink inside = scene.Links.Single(l => l.Uri is null);
        Assert.Equal(1, inside.TargetPage);
        Assert.Equal(150, inside.TargetTop!.Value, 1);
        AssertBox((10, 80, 110, 100), inside.Box);
    }

    [Fact]
    public void FillsBehindTableCellsAndTheTableRules()
    {
        PageScene scene = Scene(c =>
        {
            // A ruled table of 3 rows by 3 columns whose header row is shaded.
            c.FillRect(new RectF(50, 50, 300, 20), Grey);
            for (int r = 0; r <= 3; r++)
            {
                c.DrawLine(new Vector2(50, 50 + (r * 20)), new Vector2(350, 50 + (r * 20)), new Stroke(0.5f), Ink);
            }

            for (int k = 0; k <= 3; k++)
            {
                c.DrawLine(new Vector2(50 + (k * 100), 50), new Vector2(50 + (k * 100), 110), new Stroke(0.5f), Ink);
            }

            for (int r = 0; r < 3; r++)
            {
                for (int k = 0; k < 3; k++)
                {
                    c.DrawText(r == 0 ? $"Head {k}" : $"Cell {r}{k}", new Vector2(55 + (k * 100), 64 + (r * 20)), SyntheticDocument.Body, Ink);
                }
            }
        });

        TableDraft table = Assert.Single(scene.Tables);
        Assert.Equal((3, 3), (table.Rows, table.Columns));
        Assert.Equal(SceneShapeRole.CellFill, scene.Shapes[0].Role);
        Assert.All(scene.Shapes.Skip(1), s => Assert.Equal(SceneShapeRole.TableRule, s.Role));
        Assert.All(table.Cells.Where(c => c.Row == 0), c => Assert.Equal(new Rgba8(204, 204, 204, 255), scene.FillOf(c)?.Fill));
        Assert.All(table.Cells.Where(c => c.Row > 0), c => Assert.Null(scene.FillOf(c)));
    }

    [Fact]
    public void APageColourIsTheBackgroundAndAnUnderlineDecoratesText()
    {
        PageScene scene = Scene(c =>
        {
            c.FillRect(new RectF(0, 0, 400, 600), new SolidPaint(new RgbaF32(1, 1, 0.8f, 1)));
            c.DrawText("Underlined words", new Vector2(40, 100), SyntheticDocument.Body, Ink);
            c.FillRect(new RectF(40, 101.5f, 70, 0.6f), Ink);
            c.StrokeRect(new RectF(200, 300, 80, 60), new Stroke(1), Ink);
        });

        Assert.Equal(SceneShapeRole.Background, scene.Background?.Role);
        Assert.Same(scene.Shapes[0], scene.Background);
        Assert.Equal(new Rgba8(255, 255, 204, 255), scene.Background!.Fill);
        Assert.Equal(SceneShapeRole.TextDecoration, scene.Shapes[1].Role);
        Assert.True(scene.Shapes[1].IsHorizontalBar);
        Assert.Equal((SceneShapeKind.Rectangle, SceneShapeRole.None), (scene.Shapes[2].Kind, scene.Shapes[2].Role));
    }

    [Fact]
    public void ABlankPageHasNoBackgroundAndNoScan()
    {
        PageScene scene = Scene(c => c.StrokeRect(new RectF(10, 10, 50, 50), new Stroke(1), Ink));

        Assert.Null(scene.Background);
        Assert.Null(scene.Scan);
        Assert.Empty(scene.Links);
        Assert.Empty(scene.Text);
    }

    private static void AssertBox((double Left, double Top, double Right, double Bottom) expected, PageBox box)
    {
        Assert.Equal(expected, (Math.Round(box.Left, 1), Math.Round(box.Top, 1), Math.Round(box.Right, 1), Math.Round(box.Bottom, 1)));
    }

    private static PageScene Scene(Action<Canvas> draw, int rotate = 0)
    {
        using PdfDocument created = PdfDocument.Create();
        PdfPage page = created.Pages.AddBlank(new PdfRectangle(0, 0, 400, 600));
        page.Rotate = rotate;
        using (PdfCanvas canvas = new(page))
        {
            draw(canvas);
        }

        return Scenes(created)[0];
    }

    private static List<PageScene> Scenes(PdfDocument created)
    {
        using MemoryStream saved = new();
        created.Save(saved);
        using PdfDocument pdf = PdfDocument.Open(saved.ToArray());
        (List<PageDraft> drafts, _) = PdfLayoutAnalyzer.Drafts(pdf, Enumerable.Range(0, pdf.Pages.Count), PdfLayoutOptions.Default, default);
        List<PageScene> scenes = [.. drafts.Select(PageScene.Of)];

        // Read everything while the document is open.
        foreach (PageScene scene in scenes)
        {
            _ = (scene.Shapes, scene.Text, scene.Links, scene.Scan);
        }

        return scenes;
    }
}
