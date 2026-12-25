using System.Text;

namespace Egap.Pdf.Tests.Annotations;

/// <summary>What one annotation's appearance is drawn with and from.</summary>
public sealed class AppearanceLimitTests
{
    private static (PdfDocument Pdf, PdfPage Page) NewPage()
    {
        PdfDocument pdf = PdfDocument.Create();
        return (pdf, pdf.Pages.AddBlank(new PdfRectangle(0, 0, 300, 300)));
    }

    private static string Drawn(PdfAnnotation annotation)
    {
        return Encoding.Latin1.GetString(Assert.IsType<PdfStream>(annotation.GetAppearance()).GetDecodedBytes());
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Theory]
    [InlineData("square")]
    [InlineData("width")]
    [InlineData("font")]
    public void HugeNumbersLeaveTheAnnotationUndrawn(string kind)
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfAnnotation annotation = page.Annotations.Add<PdfAnnotation>(kind switch
            {
                "square" => new PdfSquareAnnotation(new PdfRectangle(0, 0, 10, 10)) { Color = PdfRgbColor.Black },
                "width" => new PdfLineAnnotation(new PdfPoint(1, 1), new PdfPoint(9, 9)) { Color = PdfRgbColor.Black },
                _ => new PdfFreeTextAnnotation(new PdfRectangle(10, 10, 100, 100), "a\nb\nc"),
            });
            annotation.Dictionary.Remove("AP");
            if (kind == "square")
            {
                annotation.Dictionary["Rect"] = new PdfArray(new PdfObject[] { new PdfReal(-1e308), new PdfInteger(0), new PdfReal(1e308), new PdfInteger(10) });
            }
            else if (kind == "width")
            {
                annotation.Dictionary["BS"] = new PdfDictionary { ["W"] = new PdfReal(1e308) };
            }
            else
            {
                annotation.Dictionary["DA"] = PdfString.FromText("/Helv 1e308 Tf 0 g");
            }

            using (page.Render(new PdfRenderOptions { Dpi = 36 }, TestContext.Current.CancellationToken))
            {
            }

            Assert.False(annotation.UpdateAppearance());
            Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.AppearanceNotDrawn);
        }
    }

    [Fact]
    public void SquigglesShareOneSegmentBudget()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            List<PdfPoint> quad = [new(0, 8), new(100_000, 8), new(0, 0), new(100_000, 0)];
            PdfAnnotation annotation = page.Annotations.Add(new PdfSquigglyAnnotation(Enumerable.Repeat(quad, 20).SelectMany(q => q).ToList()));

            Assert.InRange(Count(Drawn(annotation), " l\n"), 20, 50_000);
        }
    }

    [Fact]
    public void AnInkStrokeListedAgainAndAgainIsReadAndDrawnOnce()
    {
        (PdfDocument pdf, PdfPage page) = NewPage();
        using (pdf)
        {
            PdfReference stroke = pdf.Objects.Add(new PdfArray(Enumerable.Range(0, 2000).Select(i => (PdfObject)new PdfInteger(i % 200))));
            PdfInkAnnotation ink = new([[new PdfPoint(1, 1), new PdfPoint(2, 2)]]) { Color = PdfRgbColor.Black };
            page.Annotations.Add(ink);
            ink.Dictionary["InkList"] = new PdfArray(Enumerable.Repeat((PdfObject)stroke, 500));

            IReadOnlyList<IReadOnlyList<PdfPoint>> strokes = ink.Strokes;
            Assert.Same(strokes[0], strokes[499]);
            Assert.True(ink.UpdateAppearance());
            Assert.Equal(999, Count(Drawn(ink), " l\n"));
        }
    }
}
