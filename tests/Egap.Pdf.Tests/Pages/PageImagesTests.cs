using System.Globalization;
using System.Text;

using Egami;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

/// <summary>What <see cref="PdfPage.GetImages"/> and the image viewports do with content that is out of the ordinary.</summary>
public sealed class PageImagesTests
{
    [Fact]
    public void AnImagePlacedByAnOverflowingMatrixHasNoViewport()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = MeasuredImagePage(pdf, string.Concat(Enumerable.Repeat("1000000000000000000 0 0 1000000000000000000 0 0 cm ", 20)) + "/Im0 Do");

        Assert.Empty(page.GetImageGeoViewports());
        using Raster<Rgba8> render = page.Render(new PdfRenderOptions { Dpi = 9 }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void TheViewportsOfOneImageShareOneCopyOfItsMeasure()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = MeasuredImagePage(pdf, "q 10 0 0 10 0 0 cm /Im0 Do Q q 10 0 0 10 50 50 cm /Im0 Do Q");

        IReadOnlyList<PdfGeoViewport> viewports = page.GetImageGeoViewports();

        Assert.Equal(2, viewports.Count);
        Assert.Same(viewports[0].Dictionary["Measure"], viewports[1].Dictionary["Measure"]);
        Assert.Equal(viewports[0].GeoPoints, viewports[1].GeoPoints);
    }

    [Fact]
    public void PatternsThatPaintEachOtherAreWalkedOnce()
    {
        // Sixteen levels of two patterns, each painting both of the next level: 2 to the 16th ways down, 32 patterns.
        const int Levels = 16;
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference image = Image(pdf, []);
        PdfReference a = default!, b = default!;
        for (int level = Levels - 1; level >= 0; level--)
        {
            PdfDictionary resources = level == Levels - 1
                ? new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = image } }
                : new PdfDictionary { ["Pattern"] = new PdfDictionary { ["A"] = a, ["B"] = b } };
            string content = level == Levels - 1 ? "/Im0 Do" : "/Pattern cs /A scn 0 0 1 1 re f /B scn 0 0 1 1 re f";
            (a, b) = (Pattern(pdf, content, resources.Clone()), Pattern(pdf, content, resources.Clone()));
        }

        PdfPage page = Page(pdf, "/Pattern cs /A scn 0 0 1 1 re f", new PdfDictionary { ["Pattern"] = new PdfDictionary { ["A"] = a } });

        // The two patterns of the last level draw the image once each.
        Assert.Equal(2, page.GetImages().Count);
    }

    [Fact]
    public void PatternsNestNoDeeperThanTheNestingLimit()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference next = Pattern(pdf, "/Im0 Do", new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = Image(pdf, []) } });
        for (int level = 0; level < 200; level++)
        {
            next = Pattern(pdf, "/Pattern cs /P scn 0 0 1 1 re f", new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = next } });
        }

        PdfPage page = Page(pdf, "/Pattern cs /P scn 0 0 1 1 re f", new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = next } });

        Assert.Empty(page.GetImages());
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent);
    }

    [Fact]
    public void TheNumberOfPatternsWalkedIsLimited()
    {
        // One pattern painted in 10,001 spaces, each a form with its own matrix.
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference pattern = Pattern(pdf, "/Im0 Do", new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = Image(pdf, []) } });
        PdfDictionary forms = [];
        StringBuilder content = new();
        for (int i = 0; i <= 10_000; i++)
        {
            PdfStream form = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { 0L, 0L, 1L, 1L },
                ["Matrix"] = new PdfArray { 1L, 0L, 0L, 1L, (long)i, 0L },
                ["Resources"] = new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = pattern } },
            });
            form.SetDecodedBytes("/Pattern cs /P scn 0 0 1 1 re f"u8);
            forms[string.Create(CultureInfo.InvariantCulture, $"F{i}")] = pdf.Objects.Add(form);
            content.Append(CultureInfo.InvariantCulture, $"/F{i} Do ");
        }

        PdfPage page = Page(pdf, content.ToString(), new PdfDictionary { ["XObject"] = forms });

        Assert.Equal(10_000, page.GetImages().Count);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent);
    }

    [Fact]
    public void WalkingAPatternAgainAndAgainIsLimited()
    {
        // A long pattern painted in 15 spaces holds 15 million operators, past the 10 million walked again.
        using PdfDocument pdf = PdfDocument.Create();
        PdfReference pattern = Pattern(
            pdf,
            "/Im0 Do " + string.Concat(Enumerable.Repeat("n ", 1_000_000)),
            new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = Image(pdf, []) } });
        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { 0L, 0L, 1L, 1L },
            ["Resources"] = new PdfDictionary { ["Pattern"] = new PdfDictionary { ["P"] = pattern } },
        });
        form.SetDecodedBytes("/Pattern cs /P scn 0 0 1 1 re f"u8);
        string content = string.Concat(Enumerable.Range(1, 15).Select(i => $"q 1 0 0 1 {i} 0 cm /F Do Q "));
        PdfPage page = Page(pdf, content, new PdfDictionary { ["XObject"] = new PdfDictionary { ["F"] = pdf.Objects.Add(form) } });

        Assert.InRange(page.GetImages().Count, 1, 12);
        Assert.Contains(pdf.Warnings, w => w.Message.Contains("painted again", StringComparison.Ordinal));
    }

    private static PdfPage Page(PdfDocument pdf, string content, PdfDictionary resources)
    {
        PdfPage page = pdf.Pages.AddBlank();
        PdfStream stream = new(new PdfDictionary());
        stream.SetDecodedBytes(Encoding.ASCII.GetBytes(content));
        page.Dictionary["Contents"] = pdf.Objects.Add(stream);
        page.Dictionary["Resources"] = resources;
        return page;
    }

    private static PdfPage MeasuredImagePage(PdfDocument pdf, string content)
    {
        PdfReference image = Image(pdf, new PdfDictionary
        {
            ["Measure"] = new PdfDictionary
            {
                ["Type"] = PdfName.Get("Measure"),
                ["Subtype"] = PdfName.Get("GEO"),
                ["GPTS"] = new PdfArray { 60L, 10L, 61L, 10L, 61L, 11L, 60L, 11L },
            },
        });
        return Page(pdf, content, new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im0"] = image } });
    }

    private static PdfReference Image(PdfDocument pdf, PdfDictionary extra)
    {
        PdfDictionary dictionary = extra.Clone();
        dictionary["Type"] = PdfName.Get("XObject");
        dictionary["Subtype"] = PdfName.Get("Image");
        dictionary["Width"] = 1L;
        dictionary["Height"] = 1L;
        dictionary["ColorSpace"] = PdfName.Get("DeviceGray");
        dictionary["BitsPerComponent"] = 8L;
        PdfStream image = new(dictionary);
        image.SetDecodedBytes([128]);
        return pdf.Objects.Add(image);
    }

    private static PdfReference Pattern(PdfDocument pdf, string content, PdfDictionary resources)
    {
        PdfStream pattern = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("Pattern"),
            ["PatternType"] = 1L,
            ["PaintType"] = 1L,
            ["TilingType"] = 1L,
            ["BBox"] = new PdfArray { 0L, 0L, 1L, 1L },
            ["XStep"] = 1L,
            ["YStep"] = 1L,
            ["Resources"] = resources,
        });
        pattern.SetDecodedBytes(Encoding.ASCII.GetBytes(content));
        return pdf.Objects.Add(pattern);
    }
}
