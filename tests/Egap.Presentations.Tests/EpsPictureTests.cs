using System.IO.Compression;
using System.Text;

using Egami;
using Egami.Pixels;

using Egap.Documents;
using Egap.Pdf;

namespace Egap.Presentations.Tests;

/// <summary>EPS pictures on slides: their PostScript's drawing, as vectors and text in a PDF.</summary>
public sealed class EpsPictureTests
{
    private const string Eps = "%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 100 50\n%%EndComments\n1 0 0 setrgbcolor 0 0 50 50 rectfill 0 0 1 setrgbcolor 50 0 50 50 rectfill 1 setgray /Helvetica findfont 12 scalefont setfont 5 5 moveto (Slide figure) show\n";

    /// <summary>A deck whose one picture, 4 by 2 inches at 1 by 1 inch, is an EPS part, as an old PowerPoint saved them.</summary>
    private static Presentation Deck()
    {
        Presentation deck = Presentation.Create();
        Slide slide = deck.Slides.Add(deck.SlideMasters[0].GetLayout(SlideLayoutType.Blank)!);
        using Raster<Rgba8> dot = Raster.Create(1, 1, new Rgba8(0, 0, 0, 255));
        using MemoryStream png = new();
        dot.Save(png, "png");
        slide.Shapes.AddPicture(png.ToArray(), new ShapeTransform(914400, 914400, 3657600, 1828800));
        using MemoryStream file = new();
        deck.Save(file, new PresentationSaveOptions { Format = PresentationFormat.Pptx });
        using (ZipArchive zip = new(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            ZipArchiveEntry media = zip.Entries.Single(e => e.FullName.StartsWith("ppt/media/", StringComparison.Ordinal));
            string name = media.FullName;
            media.Delete();
            using (Stream written = zip.CreateEntry(name).Open())
            {
                written.Write(Encoding.ASCII.GetBytes(Eps));
            }

            ZipArchiveEntry types = zip.GetEntry("[Content_Types].xml")!;
            string xml;
            using (StreamReader reader = new(types.Open()))
            {
                xml = reader.ReadToEnd();
            }

            types.Delete();
            using StreamWriter writer = new(zip.CreateEntry("[Content_Types].xml").Open());
            writer.Write(xml.Replace("image/png", "image/x-eps", StringComparison.Ordinal));
        }

        file.Position = 0;
        return Presentation.Load(file);
    }

    [Fact]
    public void ASlideDrawsThePostScript()
    {
        using Raster<Rgba8> slide = Deck().Slides[0].Render(new SlideRenderOptions { Dpi = 72 });
        Assert.Equal(new Rgba8(255, 0, 0, 255), slide.Row(80)[100]);
        Assert.Equal(new Rgba8(0, 0, 255, 255), slide.Row(80)[300]);
    }

    [Fact]
    public void APdfKeepsItsTextAndVectors()
    {
        using MemoryStream file = new();
        Deck().SaveAsPdf(file);
        using PdfDocument pdf = PdfDocument.Open(file.ToArray());
        Assert.Contains("Slide figure", pdf.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Empty(pdf.Pages[0].GetImages());
    }

    [Fact]
    public void AnOdpDeckKeepsAndDrawsIt()
    {
        using MemoryStream file = new();
        Deck().Save(file, new PresentationSaveOptions { Format = PresentationFormat.Odp });
        file.Position = 0;
        using Raster<Rgba8> slide = Presentation.Load(file).Slides[0].Render(new SlideRenderOptions { Dpi = 72 });
        Assert.Equal(new Rgba8(255, 0, 0, 255), slide.Row(80)[100]);
        Assert.Equal(new Rgba8(0, 0, 255, 255), slide.Row(80)[300]);
    }
}
