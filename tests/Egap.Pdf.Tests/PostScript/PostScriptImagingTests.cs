using System.Globalization;
using System.Text;

using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Pdf.PostScript;

namespace Egap.Pdf.Tests.PostScript;

/// <summary>
/// Images, patterns, shadings, forms and filters of PostScript programs (PLRM 3rd ed. 3.8, 4.7, 4.9, 4.10) as they come out
/// on the page: each program draws on a page of 100 by 100 points, and the test reads points of its picture.
/// </summary>
public sealed class PostScriptImagingTests
{
    private const string Page = "%!PS\n<< /PageSize [100 100] >> setpagedevice\n";
    private const string RedToBlue = "<< /FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1 >>";

    private static PdfDocument Convert(string program, PdfPostScriptOptions? options = null)
    {
        PdfDocument pdf = PdfDocument.FromPostScript(Encoding.Latin1.GetBytes(Page + program), options);
        CheckImages(pdf);
        return pdf;
    }

    /// <summary>Checks what ISO 32000-2, 8.9.5 asks of every image in the file: Decode, Mask and the data fit the colour space.</summary>
    private static void CheckImages(PdfDocument pdf)
    {
        foreach (PdfStream stream in pdf.Objects.Select(r => r.Resolve()).OfType<PdfStream>())
        {
            if (stream.Dictionary.Get<PdfName>(PdfName.Get("Subtype"))?.Value == "Image")
            {
                bool flate = stream.Dictionary.Get<PdfName>(PdfName.Get("Filter"))?.Value == "FlateDecode";
                CheckImage(stream.Dictionary, flate ? stream.GetDecodedBytes().Length : null);
            }
        }

        InlineImages inline = new();
        foreach (PdfPage page in pdf.Pages)
        {
            inline.Walk(page);
        }
    }

    private static void CheckImage(PdfDictionary image, long? length)
    {
        // Inline images have short keys.
        T? Entry<T>(string key, string brief)
            where T : PdfObject => image.Get<T>(PdfName.Get(key)) ?? image.Get<T>(PdfName.Get(brief));

        bool stencil = Entry<PdfObject>("ImageMask", "IM") is not null;
        int n = stencil ? 1 : Components(Entry<PdfObject>("ColorSpace", "CS")!);
        long bits = stencil ? 1 : Entry<PdfInteger>("BitsPerComponent", "BPC")!.Value;
        if (Entry<PdfArray>("Decode", "D") is { } decode)
        {
            Assert.Equal(2 * n, decode.Count);
        }

        if (image.Get<PdfObject>(PdfName.Get("Mask")) is PdfArray key)
        {
            Assert.Equal(2 * n, key.Count);
            Assert.All(key, v => Assert.InRange(((PdfInteger)v).Value, 0, (1L << (int)bits) - 1));
        }

        if (length is not null)
        {
            Assert.Equal(((Entry<PdfInteger>("Width", "W")!.Value * n * bits) + 7) / 8 * Entry<PdfInteger>("Height", "H")!.Value, length);
        }
    }

    private sealed class InlineImages : PdfContentWalker
    {
        protected override void OnImage(PdfStream? image, PdfInlineImage? inlineImage, PdfName? name)
        {
            if (inlineImage is not null)
            {
                CheckImage(inlineImage.Parameters, inlineImage.Data.Length);
            }
        }
    }

    private static int Components(PdfObject space)
    {
        string family = space is PdfName name ? name.Value : ((PdfArray)space).GetName(0)!.Value;
        return family switch
        {
            "DeviceGray" or "G" or "CalGray" or "Indexed" or "Separation" => 1,
            "DeviceRGB" or "RGB" or "CalRGB" or "Lab" => 3,
            "DeviceCMYK" or "CMYK" => 4,
            "DeviceN" => ((PdfArray)space).Get<PdfArray>(1)!.Count,
            _ => throw new InvalidOperationException("No component count for " + family),
        };
    }

    /// <summary>Checks points given as <c>x,y=rrggbb</c>, in points from the page's lower left corner, against the picture.</summary>
    private static void Check(string program, string points, int tolerance = 6)
    {
        using PdfDocument pdf = Convert(program + "\nshowpage\n");
        Assert.DoesNotContain(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
        using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        StringBuilder wrong = new();
        foreach (string point in points.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = point.Split(',', '=');
            Rgba8 c = page.GetPixel(int.Parse(parts[0], CultureInfo.InvariantCulture), 99 - int.Parse(parts[1], CultureInfo.InvariantCulture));
            int want = int.Parse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (Math.Abs(c.R - (want >> 16)) > tolerance || Math.Abs(c.G - ((want >> 8) & 255)) > tolerance || Math.Abs(c.B - (want & 255)) > tolerance)
            {
                wrong.Append(CultureInfo.InvariantCulture, $"{point} is {c.R:x2}{c.G:x2}{c.B:x2}; ");
            }
        }

        Assert.True(wrong.Length == 0, wrong.ToString());
    }

    // ----- images -----

    [Theory]
    [InlineData("2 2 8 [2 0 0 -2 0 2] <00 80 C0 FF> image", "25,75=000000 75,75=808080 25,25=c0c0c0 75,25=ffffff")]
    [InlineData("2 2 8 [2 0 0 2 0 0] <00 80 C0 FF> image", "25,25=000000 75,25=808080 25,75=c0c0c0 75,75=ffffff")]
    [InlineData("2 2 8 [-2 0 0 -2 2 2] <00 80 C0 FF> image", "75,75=000000 25,75=808080 75,25=c0c0c0 25,25=ffffff")]
    [InlineData("2 2 1 [2 0 0 -2 0 2] <40 80> image", "25,75=000000 75,75=ffffff 25,25=ffffff 75,25=000000")]
    [InlineData("2 2 2 [2 0 0 -2 0 2] <10 B0> image", "25,75=000000 75,75=555555 25,25=aaaaaa 75,25=ffffff")]
    [InlineData("2 2 4 [2 0 0 -2 0 2] <05 AF> image", "25,75=000000 75,75=555555 25,25=aaaaaa 75,25=ffffff")]
    [InlineData("2 2 12 [2 0 0 -2 0 2] <000 555 AAA FFF> image", "25,75=000000 75,75=555555 25,25=aaaaaa 75,25=ffffff")]
    [InlineData("2 2 8 [2 0 0 -2 0 2] { <00 80 C0 FF> } image", "25,75=000000 75,75=808080 25,25=c0c0c0 75,25=ffffff")]
    [InlineData("/i 0 def 2 2 8 [2 0 0 -2 0 2] { <00 80 C0 FF> i 1 getinterval /i i 1 add def } image", "25,75=000000 75,75=808080 25,25=c0c0c0 75,25=ffffff")]
    [InlineData("2 2 8 [2 0 0 -2 0 2] <80> image", "25,75=808080 75,25=808080")] // a string is used again when it ends
    [InlineData("1 0 0 setrgbcolor 2 2 true [2 0 0 -2 0 2] <40 80> imagemask", "25,75=ffffff 75,75=ff0000 25,25=ff0000 75,25=ffffff")]
    [InlineData("1 0 0 setrgbcolor 2 2 false [2 0 0 -2 0 2] <40 80> imagemask", "25,75=ff0000 75,75=ffffff 25,25=ffffff 75,25=ff0000")]
    [InlineData("2 2 8 [2 0 0 -2 0 2] <FF0000 00FF00 0000FF FFFF00> false 3 colorimage", "25,75=ff0000 75,75=00ff00 25,25=0000ff 75,25=ffff00")]
    [InlineData("2 2 8 [2 0 0 -2 0 2] <FF0000FF> <00FF00FF> <0000FF00> true 3 colorimage", "25,75=ff0000 75,75=00ff00 25,25=0000ff 75,25=ffff00")]
    [InlineData("2 1 8 [2 0 0 1 0 0] <00 FF> false 1 colorimage", "25,50=000000 75,50=ffffff")]
    public void ImagesOfEachForm(string image, string points)
    {
        Check("100 100 scale " + image, points);
    }

    [Theory]
    [InlineData("/DeviceGray", "/BitsPerComponent 8 /Decode [1 0] /DataSource <00 FF 80 40>", "25,75=ffffff 75,75=000000 25,25=7f7f7f 75,25=bfbfbf")]
    [InlineData("/DeviceGray", "/BitsPerComponent 8 /Decode [.5 1] /DataSource <00 FF 80 40>", "25,75=808080 75,75=ffffff")]
    [InlineData("/DeviceGray", "/BitsPerComponent 16 /Decode [0 1] /DataSource <0000 FFFF 8000 4000>", "25,75=000000 75,75=ffffff 25,25=808080 75,25=404040")]
    [InlineData("[/Indexed /DeviceRGB 3 <FF0000 00FF00 0000FF FFFF00>]", "/BitsPerComponent 2 /Decode [0 3] /DataSource <10 B0>", "25,75=ff0000 75,75=00ff00 25,25=0000ff 75,25=ffff00")]
    [InlineData("[/Indexed /DeviceRGB 3 <FF0000 00FF00 0000FF FFFF00>]", "/BitsPerComponent 2 /Decode [3 0] /DataSource <10 B0>", "25,75=ffff00 75,75=0000ff 25,25=00ff00 75,25=ff0000")]
    [InlineData("/DeviceRGB", "/BitsPerComponent 8 /Decode [0 1 0 1 0 1] /MultipleDataSources true /DataSource [<FF0000FF> <00FF00FF> <0000FF00>]", "25,75=ff0000 75,75=00ff00 25,25=0000ff 75,25=ffff00")]
    [InlineData("[/Separation /Foo /DeviceRGB { dup 1 exch sub exch 0 exch pop 0 }]", "/BitsPerComponent 8 /Decode [0 1] /DataSource <00 FF 00 FF>", "25,75=ff0000 75,75=000000")]
    public void ImageDictionaries(string space, string entries, string points)
    {
        Check($"100 100 scale {space} setcolorspace << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] {entries} >> image", points);
    }

    [Theory]
    [InlineData("<< /ImageType 4 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /MaskColor [128] /DataSource <00 80 FF 80> >>")]
    [InlineData("<< /ImageType 4 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /MaskColor [100 200] /DataSource <00 80 FF 80> >>")]
    [InlineData("<< /ImageType 3 /InterleaveType 3 /DataDict << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /DataSource <00 80 FF 80> >>\n"
        + "/MaskDict << /ImageType 1 /Width 4 /Height 2 /ImageMatrix [4 0 0 -2 0 2] /BitsPerComponent 1 /Decode [0 1] /DataSource <30 30> >> >>")]
    [InlineData("<< /ImageType 3 /InterleaveType 1 /DataDict << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /DataSource <0000 FF80 00FF FF80> >>\n"
        + "/MaskDict << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] >> >>")]
    [InlineData("<< /ImageType 3 /InterleaveType 2 /DataDict << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /DataSource <40 0080 40 FF80> >>\n"
        + "/MaskDict << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 1 /Decode [0 1] >> >>")]
    public void MaskedImagesShowWhatIsUnder(string dictionary)
    {
        // The right half is masked out: the yellow under it stays.
        Check("1 1 0 setrgbcolor 0 0 100 100 rectfill 100 100 scale /DeviceGray setcolorspace " + dictionary + " image", "25,75=000000 75,75=ffff00 25,25=ffffff 75,25=ffff00");
    }

    [Fact]
    public void ImageDataInTheProgramIsFollowedByTheProgram()
    {
        // Each filter takes its end of data, so what follows is run again (PLRM 3.13.2).
        Check("100 100 scale gsave .5 .5 scale 1 1 8 [1 0 0 1 0 0] currentfile /ASCIIHexDecode filter image\n80>\n"
            + "grestore gsave .5 0 translate .5 .5 scale 1 1 8 [1 0 0 1 0 0] currentfile /ASCII85Decode filter /RunLengthDecode filter image\n!/gk~>\n"
            + "grestore 1 0 0 setrgbcolor 0 .5 1 .5 rectfill", "25,25=808080 25,75=ff0000 75,75=ff0000");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JpegDataInAText85FilterIsFollowedByTheProgram(bool trailing)
    {
        // The JPEG ends before its text does: the filter under it still takes the marker, and the program goes on after it.
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(8, 8, new Rgb8(255, 0, 0));
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        byte[] bytes = trailing ? [.. jpeg.ToArray(), 10] : jpeg.ToArray();
        StringBuilder text = new();
        foreach (byte b in bytes)
        {
            text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }

        Check($"gsave 100 50 scale /DeviceRGB setcolorspace << /ImageType 1 /Width 8 /Height 8 /ImageMatrix [8 0 0 -8 0 8] /BitsPerComponent 8 /Decode [0 1 0 1 0 1]\n"
            + $"/DataSource currentfile /ASCIIHexDecode filter << >> /DCTDecode filter >> image\n{text}>\ngrestore 0 0 1 setrgbcolor 0 50 100 50 rectfill", "50,25=ff0000 50,75=0000ff", 12);
    }

    [Fact]
    public void JpegStaysAJpeg()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(16, 16, new Rgb8(200, 100, 50));
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        string hex = System.Convert.ToHexString(jpeg.ToArray());
        using PdfDocument pdf = Convert($"/DeviceRGB setcolorspace 100 100 scale << /ImageType 1 /Width 16 /Height 16 /ImageMatrix [16 0 0 -16 0 16] /BitsPerComponent 8 /Decode [0 1 0 1 0 1]\n"
            + $"/DataSource currentfile /ASCIIHexDecode filter /DCTDecode filter >> image\n{hex}>\nshowpage\n");
        using MemoryStream saved = new();
        pdf.Save(saved);
        Assert.Contains("/DCTDecode", Encoding.Latin1.GetString(saved.ToArray()), StringComparison.Ordinal);
    }

    private const string Gray2 = "100 100 scale 2 2 8 [2 0 0 -2 0 2] <00 80 C0 FF> image", Invert = "{1 exch sub} settransfer ", Square = "{dup mul} settransfer ";

    [Theory]
    [InlineData(Invert + "0 setgray 0 0 50 100 rectfill 1 0 0 setrgbcolor 50 0 50 100 rectfill", "25,50=ffffff 75,50=00ffff")]
    [InlineData("gsave " + Invert + "1 setgray 0 0 50 100 rectfill grestore 1 0 0 setrgbcolor 50 0 50 100 rectfill", "25,50=000000 75,50=ff0000")]
    [InlineData(Square + ".5 setgray 0 0 50 100 rectfill 0 0 0 .5 setcmykcolor 50 0 50 100 rectfill", "25,50=404040 75,50=646463")] // ink .5 is light .5, .25 after the function: ink .75
    [InlineData("{1 exch sub} {} {} {} setcolortransfer 1 1 0 setrgbcolor 0 0 50 100 rectfill 0 setgray 50 0 50 100 rectfill", "25,50=00ff00 75,50=000000")]
    [InlineData("{1 exch sub} {} {} {} setcolortransfer {} settransfer 1 1 0 setrgbcolor 0 0 100 100 rectfill", "25,50=ffff00")]
    [InlineData(Square + "[/Separation /Foo /DeviceGray {1 exch sub}] setcolorspace .5 setcolor 0 0 100 100 rectfill", "25,50=404040")]
    [InlineData(Invert + "[/Indexed /DeviceRGB 1 <FF000000FF00>] setcolorspace 1 setcolor 0 0 100 100 rectfill", "25,50=ff00ff")]
    [InlineData(Invert + "[/CIEBasedA << /WhitePoint [.9505 1 1.089] >>] setcolorspace 0 setcolor 0 0 50 100 rectfill 1 setcolor 50 0 50 100 rectfill", "25,50=ffffff 75,50=000000", 12)]
    [InlineData(Invert + Gray2, "25,75=ffffff 75,75=7f7f7f 25,25=3f3f3f 75,25=000000")]
    [InlineData(Square + Gray2, "25,75=000000 75,75=404040 25,25=919191 75,25=ffffff")]
    [InlineData(Invert + "1 setgray 100 100 scale 2 2 true [2 0 0 -2 0 2] <40 80> imagemask 0 0 .1 .1 rectfill", "25,75=ffffff 75,75=000000")]
    [InlineData(Square + "100 100 scale 2 2 8 [2 0 0 -2 0 2] <FF0000 808000 008080 FFFF80> false 3 colorimage", "25,75=ff0000 75,75=404000 25,25=004040 75,25=ffff40", 10)]
    [InlineData(Invert + "100 100 scale 2 2 8 [2 0 0 -2 0 2] <FF0000 808000 008080 FFFF80> false 3 colorimage", "25,75=00ffff 75,75=7f7fff 25,25=ff7f7f 75,25=00007f")]
    [InlineData(Invert + "100 100 scale [/Indexed /DeviceRGB 3 <FF0000 00FF00 0000FF FFFF00>] setcolorspace << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 2 /Decode [0 3] /DataSource <10 B0> >> image", "25,75=00ffff 75,75=ff00ff 25,25=ffff00 75,25=0000ff")]
    [InlineData(Square + "100 100 scale [/Separation /Foo /DeviceGray {1 exch sub}] setcolorspace << /ImageType 1 /Width 2 /Height 2 /ImageMatrix [2 0 0 -2 0 2] /BitsPerComponent 8 /Decode [0 1] /DataSource <00 FF 80 80> >> image", "25,75=ffffff 75,75=000000 25,25=3f3f3f")]
    [InlineData(Invert + "100 100 scale [/CIEBasedABC << /WhitePoint [.9505 1 1.089] >>] setcolorspace << /ImageType 1 /Width 2 /Height 1 /ImageMatrix [2 0 0 -1 0 1] /BitsPerComponent 8 /Decode [0 1 0 1 0 1] /DataSource <000000 FFFFFF> >> image", "25,50=ffffff 75,50=000000", 24)]
    [InlineData(Invert + "<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> >> shfill", "25,50=bebebe 75,50=3f3f3f")]
    [InlineData("<< /ShadingType 2 /ColorSpace [/CIEBasedA << /WhitePoint [.9505 1 1.089] >>] /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> /Extend [true true] >> shfill", "25,50=978784 75,50=f5dcd8", 8)]
    [InlineData(Invert + "<< /ShadingType 2 /ColorSpace [/CIEBasedA << /WhitePoint [.9505 1 1.089] >>] /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> /Extend [true true] >> shfill", "25,50=68787b 75,50=0a2327", 8)]
    [InlineData(Invert + "<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace [/CIEBasedA << /WhitePoint [.9505 1 1.089] >>] /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> /Extend [true true] >> >> matrix makepattern setpattern 0 0 100 100 rectfill", "25,50=68787b 75,50=0a2327", 8)]
    [InlineData("<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace [/CIEBasedA << /WhitePoint [.9505 1 1.089] >>] /Coords [0 0 100 0] /Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1 >> /Extend [true true] >> >> matrix makepattern " + Invert + "setpattern 0 0 100 50 rectfill {} settransfer 0 50 100 50 rectfill", "25,25=68787b 75,25=0a2327 25,75=978784 75,75=f5dcd8", 8)]
    [InlineData("<< /HalftoneType 1 /Frequency 60 /Angle 0 /SpotFunction {pop} /TransferFunction {1 exch sub} >> sethalftone {} settransfer 0 setgray 0 0 50 100 rectfill 60 45 {pop} setscreen 50 0 50 100 rectfill", "25,50=ffffff 75,50=000000")]
    [InlineData("<< /HalftoneType 5 /Default << /HalftoneType 1 /Frequency 60 /Angle 0 /SpotFunction {pop} /TransferFunction {1 exch sub} >> /Cyan << /HalftoneType 1 /Frequency 60 /Angle 0 /SpotFunction {pop} /TransferFunction {} >> >> sethalftone 1 1 0 setrgbcolor 0 0 100 100 rectfill", "25,50=ff00ff")]
    [InlineData("{0 0 10 10 rectfill 1 exch sub} settransfer 0 setgray 50 0 50 100 rectfill", "75,50=ffffff")] // a function that paints, which it may not
    [InlineData("{stop} settransfer 0 setgray 50 0 50 100 rectfill", "75,50=000000")]
    public void TransferFunctionsAreApplied(string program, string points, int tolerance = 6)
    {
        Check(program, points, tolerance);
    }

    [Fact]
    public void AStraightTransferFunctionKeepsAJpeg()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(16, 16, new Rgb8(200, 100, 50));
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        string image = "/DeviceRGB setcolorspace 100 100 scale << /ImageType 1 /Width 16 /Height 16 /ImageMatrix [16 0 0 -16 0 16] /BitsPerComponent 8 /Decode [0 1 0 1 0 1]\n"
            + $"/DataSource currentfile /ASCIIHexDecode filter /DCTDecode filter >> image\n{System.Convert.ToHexString(jpeg.ToArray())}>\n";
        Check(Invert + image, "50,50=379bcd", 10);
        Check(Square + image, "50,50=9d270a", 14);
        using PdfDocument pdf = Convert(Square + image + "showpage\n");
        using MemoryStream saved = new();
        pdf.Save(saved);
        Assert.Contains("/DCTDecode", Encoding.Latin1.GetString(saved.ToArray()), StringComparison.Ordinal);
    }

    private static string HexFile(string hex) => $"({hex}>) /ASCIIHexDecode filter";

    private static (PdfStream Image, PdfDocument Pdf) OnlyImage(string program)
    {
        PdfDocument pdf = Convert(program + " showpage\n");
        Assert.DoesNotContain(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptError or PdfWarningCode.PostScriptLimitReached);
        PdfDictionary images = pdf.Pages[0].Dictionary.Get<PdfDictionary>(PdfName.Get("Resources"))!.Get<PdfDictionary>(PdfName.Get("XObject"))!;
        return (images.Get<PdfStream>(Assert.Single(images.Keys))!, pdf);
    }

    [Theory]
    [InlineData("/DeviceRGB", 1, 3)]
    [InlineData("/DeviceRGB", 2, 3)]
    [InlineData("/DeviceRGB", 4, 3)]
    [InlineData("/DeviceRGB", 8, 3)]
    [InlineData("/DeviceRGB", 12, 3)]
    [InlineData("/DeviceRGB", 16, 3)]
    [InlineData("/DeviceGray", 1, 1)]
    [InlineData("/DeviceGray", 8, 1)]
    [InlineData("/DeviceCMYK", 8, 4)]
    [InlineData("[/Indexed /DeviceRGB 1 <FFFFFF FF0000>]", 1, 1)]
    [InlineData("[/Indexed /DeviceRGB 4095 { pop 1 0 0 }]", 12, 1)]
    [InlineData("[/CIEBasedABC << /WhitePoint [.95 1 1.09] >>]", 8, 3)]
    [InlineData("[/CIEBasedA << /WhitePoint [.95 1 1.09] >>]", 16, 1)]
    public void MaskedImageWhoseDataEndsEarlyKeepsItsLayout(string space, int bits, int components)
    {
        // 10 by 10 with 5, then 1, of the rows: the rest is masked out, and the rows that came are what they are without a mask.
        int row = ((10 * components * bits) + 7) / 8;
        string decode = string.Concat(Enumerable.Repeat(space.Contains("Indexed", StringComparison.Ordinal) ? $"0 {(1 << bits) - 1} " : "0 1 ", components));
        foreach (int rows in (int[])[5, 1])
        {
            string data = string.Concat(Enumerable.Range(0, row * rows).Select(i => ((i * 37) & 255).ToString("X2", CultureInfo.InvariantCulture)));
            string plain = $"<< /ImageType 1 /Width 10 /Height 10 /BitsPerComponent {bits} /ImageMatrix [10 0 0 -10 0 10] /Decode [{decode}] /DataSource {HexFile(data)} >>";
            string mask = "<< /ImageType 1 /Width 10 /Height 10 /BitsPerComponent 1 /ImageMatrix [10 0 0 -10 0 10] /Decode [0 1] /DataSource <0000> >>";
            string setUp = $"100 100 scale {space} setcolorspace ";
            using PdfDocument bare = Convert(setUp + plain + " image showpage\n"), masked = Convert(setUp + $"<< /ImageType 3 /InterleaveType 3 /DataDict {plain} /MaskDict {mask} >> image showpage\n");
            Assert.Empty(masked.Warnings);
            using Raster<Rgba8> expected = bare.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }), page = masked.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
            for (int i = 0; i < 100; i++)
            {
                int x = ((i % 10) * 10) + 5, y = ((i / 10) * 10) + 5;
                Rgba8 want = expected.GetPixel(x, y), got = page.GetPixel(x, y);
                Assert.True(Math.Abs(want.R - got.R) < 3 && Math.Abs(want.G - got.G) < 3 && Math.Abs(want.B - got.B) < 3, $"{rows} rows: ({x}, {y}) is {got}, not {want}.");
            }
        }
    }

    public static TheoryData<string, int, int> SpacesAndBits()
    {
        TheoryData<string, int, int> data = [];
        foreach (int bits in (int[])[1, 2, 4, 8, 12, 16])
        {
            data.Add("/DeviceGray", bits, 1);
            data.Add("/DeviceRGB", bits, 3);
            data.Add("/DeviceCMYK", bits, 4);
            data.Add("[/Separation (Spot) /DeviceRGB { dup 1 exch sub exch 0.5 mul 0.2 }]", bits, 1);
            data.Add("[/DeviceN [(One) (Two)] /DeviceRGB { 0.3 }]", bits, 2);
            data.Add("[/CIEBasedA << /WhitePoint [.95 1 1.09] >>]", bits, 1);
            data.Add("[/CIEBasedABC << /WhitePoint [.95 1 1.09] >>]", bits, 3);
            data.Add("[/CIEBasedDEF << /WhitePoint [.95 1 1.09] /Table [2 2 2 [<000000 0000FF 00FF00 00FFFF> <FF0000 FF00FF FFFF00 FFFFFF>]] >>]", bits, 3);
            if (bits <= 12)
            {
                // Every entry another colour, over each kind of base.
                int most = (1 << bits) - 1;
                data.Add($"[/Indexed /DeviceGray {most} {{ {most} div }}]", bits, 1);
                data.Add($"[/Indexed /DeviceRGB {most} {{ {most} div dup 1 exch sub 0.4 }}]", bits, 1);
                data.Add($"[/Indexed /DeviceCMYK {most} {{ {most} div dup 1 exch sub 0.4 0 }}]", bits, 1);
                data.Add($"[/Indexed [/Separation (Spot) /DeviceRGB {{ 0 0.5 }}] {most} {{ {most} div }}]", bits, 1);
                data.Add($"[/Indexed [/CIEBasedABC << /WhitePoint [.95 1 1.09] >>] {most} {{ {most} div dup 1 exch sub 0.4 }}]", bits, 1);
            }
        }

        return data;
    }

    /// <summary>The samples of a 6 by 6 image as a file, taken from the top for an inverted one.</summary>
    private static string Samples(int bits, int components, bool inverted, int x0 = -1)
    {
        StringBuilder rows = new();
        int most = (1 << bits) - 1;
        for (int y = 0; y < 6; y++)
        {
            StringBuilder row = new();
            for (int x = 0; x < 6 * components; x++)
            {
                int pixel = (y * 6) + (x / components), v = pixel == x0 ? most / 2 : (int)(((pixel * 2654435761L) + ((x % components) * 40503L)) >> 7) & most;
                row.Append(System.Convert.ToString(inverted ? most - v : v, 2).PadLeft(bits, '0'));
            }

            while (row.Length % 8 != 0)
            {
                row.Append('0');
            }

            for (int i = 0; i < row.Length; i += 8)
            {
                rows.Append(System.Convert.ToByte(row.ToString(i, 8), 2).ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return HexFile(rows.ToString());
    }

    private static double Top(string space, int bits) => space.StartsWith("[/Indexed", StringComparison.Ordinal) ? (1 << bits) - 1 : 1;

    [Theory]
    [MemberData(nameof(SpacesAndBits))]
    public void DecodeIsAppliedOnceInEverySpace(string space, int bits, int components)
    {
        // Inverted samples with an inverted Decode are the same picture.
        string Program(bool inverted)
        {
            string decode = string.Create(CultureInfo.InvariantCulture, $"{(inverted ? Top(space, bits) : 0)} {(inverted ? 0 : Top(space, bits))} ");
            return $"100 100 scale {space} setcolorspace << /ImageType 1 /Width 6 /Height 6 /BitsPerComponent {bits} /ImageMatrix [6 0 0 -6 0 6]\n"
                + $"/Decode [{string.Concat(Enumerable.Repeat(decode, components))}] /DataSource {Samples(bits, components, inverted)} >> image showpage\n";
        }

        using PdfDocument plain = Convert(Program(false)), inverse = Convert(Program(true));
        Assert.Empty(plain.Warnings);
        Assert.Empty(inverse.Warnings);
        using Raster<Rgba8> expected = plain.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }), page = inverse.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
        HashSet<Rgba8> colors = [];
        for (int i = 0; i < 36; i++)
        {
            int x = (int)(((i % 6) + 0.5) * 100 / 6), y = (int)(((i / 6) + 0.5) * 100 / 6);
            Rgba8 want = expected.GetPixel(x, y), got = page.GetPixel(x, y);
            colors.Add(want);
            Assert.True(Math.Abs(want.R - got.R) < 3 && Math.Abs(want.G - got.G) < 3 && Math.Abs(want.B - got.B) < 3, $"({x}, {y}) is {got}, not {want}.");
        }

        Assert.True(colors.Count > 1, "The image has one colour only.");
    }

    [Theory]
    [MemberData(nameof(SpacesAndBits))]
    public void MaskColorIsComparedWithTheSamplesInEverySpace(string space, int bits, int components)
    {
        // Pixel 14 alone has samples of half the range, except with few bits, where others can have them too.
        int key = ((1 << bits) - 1) / 2, inverseKey = (1 << bits) - 1 - key;
        foreach (bool inverted in (bool[])[false, true])
        {
            string decode = string.Create(CultureInfo.InvariantCulture, $"{(inverted ? Top(space, bits) : 0)} {(inverted ? 0 : Top(space, bits))} ");
            string Program(bool masked) => $"0.1 0.9 0.3 setrgbcolor 0 0 100 100 rectfill 100 100 scale {space} setcolorspace << /ImageType {(masked ? 4 : 1)} /Width 6 /Height 6 /BitsPerComponent {bits}\n"
                + $"/ImageMatrix [6 0 0 -6 0 6] /Decode [{string.Concat(Enumerable.Repeat(decode, components))}] /DataSource {Samples(bits, components, inverted, 14)}\n"
                + $"/MaskColor [{string.Concat(Enumerable.Repeat((inverted ? inverseKey : key) + " ", components))}] >> image showpage\n";
            using PdfDocument plain = Convert(Program(false)), keyed = Convert(Program(true));
            Assert.Empty(keyed.Warnings);
            using Raster<Rgba8> expected = plain.Pages[0].Render(new PdfRenderOptions { Dpi = 72 }), page = keyed.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
            for (int i = 0; i < 36; i++)
            {
                int x = (int)(((i % 6) + 0.5) * 100 / 6), y = (int)(((i / 6) + 0.5) * 100 / 6);
                Rgba8 want = expected.GetPixel(x, y), got = page.GetPixel(x, y);
                bool background = Math.Abs(got.R - 26) < 4 && Math.Abs(got.G - 230) < 4 && Math.Abs(got.B - 77) < 4;
                if (i == 14)
                {
                    Assert.True(background, $"The masked pixel is {got}.");
                }
                else if (bits >= 8 || !background)
                {
                    Assert.True(Math.Abs(want.R - got.R) < 3 && Math.Abs(want.G - got.G) < 3 && Math.Abs(want.B - got.B) < 3, $"({x}, {y}) is {got}, not {want}.");
                }
            }
        }
    }

    [Theory]
    [InlineData(1, "/DataSource (00FF0000 00FF0000 00FF0000 00FF0000>) /ASCIIHexDecode filter", "/BitsPerComponent 8")]
    [InlineData(2, "/DataSource (00 FF0000FF0000 00 FF0000FF0000>) /ASCIIHexDecode filter", "/BitsPerComponent 1")]
    public void InterleavedMaskWhoseDataEndsEarlyKeepsItsLayout(int interleave, string source, string maskBits)
    {
        Check($"1 1 0 setrgbcolor 0 0 100 100 rectfill 100 100 scale /DeviceRGB setcolorspace << /ImageType 3 /InterleaveType {interleave}\n"
            + $"/DataDict << /ImageType 1 /Width 2 /Height 4 /BitsPerComponent 8 /ImageMatrix [2 0 0 -4 0 4] /Decode [0 1 0 1 0 1] {source} >>\n"
            + $"/MaskDict << /ImageType 1 /Width 2 /Height 4 {maskBits} /ImageMatrix [2 0 0 -4 0 4] /Decode [0 1] >> >> image", "25,90=ff0000 75,60=ff0000 25,40=ffff00 75,10=ffff00");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void NarrowOneBitColourImageKeepsItsComponents(int width)
    {
        // A row of one byte holds the three components of each pixel; it is not a row of one-component pixels.
        (PdfStream image, PdfDocument pdf) = OnlyImage($"100 100 scale /DeviceRGB setcolorspace << /ImageType 4 /Width {width} /Height 200 /BitsPerComponent 1 /ImageMatrix [{width} 0 0 -200 0 200]\n"
            + "/Decode [0 1 0 1 0 1] /MaskColor [1 1 1] /DataSource <48> >> image");
        using (pdf)
        {
            Assert.Equal(Enumerable.Repeat((byte)0x48, 200), image.GetDecodedBytes().ToArray());
            using Raster<Rgba8> page = pdf.Pages[0].Render(new PdfRenderOptions { Dpi = 72 });
            Assert.Equal(new Rgba8(0, 255, 0, 255), page.GetPixel(20, 50));
        }
    }

    [Theory]
    [InlineData("/Height 2147483647", "/Height 2147483647")]
    [InlineData("/Height 4", "/Height 2147483647")]
    [InlineData("/Height 2147483647", "/Height 4")]
    public void MaskedImageOfHugeHeightWithLittleDataIsLeftOut(string height, string maskHeight)
    {
        foreach (long memory in (long[])[64 << 20, long.MaxValue])
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            using PdfDocument pdf = Convert("/DeviceRGB setcolorspace << /ImageType 3 /InterleaveType 3\n"
                + $"/DataDict << /ImageType 1 /Width 100 {height} /BitsPerComponent 8 /ImageMatrix matrix /Decode [0 1 0 1 0 1] /DataSource {HexFile(new string('0', 2400))} >>\n"
                + $"/MaskDict << /ImageType 1 /Width 100 {maskHeight} /BitsPerComponent 1 /ImageMatrix matrix /Decode [0 1] /DataSource {HexFile(new string('0', 104))} >> >> image 0 0 10 10 rectfill showpage\n",
                new PdfPostScriptOptions { MaxMemory = memory });
            Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.PostScriptLimitReached);
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 256L << 20);
        }
    }

    // ----- patterns and forms -----

    private const string Checks = "<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /PaintProc { pop 1 0 0 setrgbcolor 0 0 10 20 rectfill 0 0 1 setrgbcolor 10 0 10 20 rectfill } >> matrix makepattern";
    private const string Stencil = "<< /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 20 /PaintProc { pop 0 0 10 20 rectfill } >> matrix makepattern";

    [Theory]
    [InlineData(Checks + " setpattern 0 0 100 50 rectfill", "5,25=ff0000 15,25=0000ff 25,25=ff0000 5,75=ffffff")]
    [InlineData("[/Pattern] setcolorspace " + Checks + " setcolor 0 0 100 50 rectfill", "5,25=ff0000 15,25=0000ff 25,25=ff0000 5,75=ffffff")]
    [InlineData("0 1 0 setrgbcolor 0 1 0 " + Stencil + " setpattern 0 0 100 50 rectfill", "5,25=00ff00 15,25=ffffff 25,25=00ff00")]
    [InlineData("/p " + Stencil + " def [/Pattern /DeviceRGB] setcolorspace 1 0 0 p setcolor 0 0 100 50 rectfill 0 0 1 p setcolor 0 50 100 50 rectfill", "5,25=ff0000 5,75=0000ff 15,75=ffffff")]
    [InlineData(Checks + " setpattern 40 setlinewidth 0 50 moveto 100 50 lineto stroke", "5,50=ff0000 15,50=0000ff 5,10=ffffff")]
    [InlineData(Checks + " setpattern 1 1 true [.01 0 0 .01 0 0] <80> imagemask", "5,50=ff0000 15,50=0000ff")]
    [InlineData(Checks + " setpattern /Helvetica-Bold 130 selectfont 5 3 moveto (H) show", "22,50=ff0000 14,50=0000ff")]
    [InlineData("50 0 translate " + Checks + " -50 0 translate setpattern 0 0 100 100 rectfill", "55,50=ff0000 65,50=0000ff 45,50=0000ff")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 20 20] /XStep 20 /YStep 1e-38 /PaintProc { pop 1 0 0 setrgbcolor 0 8 10 4 rectfill } >> matrix makepattern setpattern 0 0 100 100 rectfill", "5,5=ff0000 5,50=ff0000 15,50=ffffff 45,95=ff0000")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 50 /YStep 50 /PaintProc { pop 1 0 0 setrgbcolor -50 -50 200 200 rectfill } >> matrix makepattern setpattern 0 0 100 100 rectfill", "5,5=ff0000 25,25=ffffff 55,55=ff0000")]
    [InlineData("gsave " + Checks + " setpattern grestore 0 0 100 100 rectfill", "5,50=000000")]
    [InlineData("<< /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [20 0 80 0] /Background [1 1 0] /Function " + RedToBlue + " >> >> matrix makepattern setpattern 0 0 100 50 rectfill", "10,25=ffff00 21,25=fa0004 50,25=7e0081 90,25=ffff00 50,75=ffffff")]
    public void PatternsPaintWhatIsPainted(string program, string points)
    {
        Check(program, points);
    }

    [Fact]
    public void PatternProcedureRunsOnce()
    {
        Check("/n 0 def << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /PaintProc { pop /n n 1 add store 0 0 10 10 rectfill } >> matrix makepattern\n"
            + "setpattern 0 0 10 10 rectfill 20 0 10 10 rectfill n 1 eq { 1 0 0 setrgbcolor 50 50 50 50 rectfill } if", "5,5=000000 25,5=000000 75,75=ff0000");
    }

    [Fact]
    public void FormsAreDrawnAndClipped()
    {
        Check("/f << /FormType 1 /BBox [0 0 20 20] /Matrix [1 0 0 1 10 10] /PaintProc { pop 1 0 0 setrgbcolor -50 -50 500 500 rectfill } >> def f execform 50 50 translate f execform 0 0 5 5 rectfill",
            "20,20=ff0000 5,5=ffffff 35,35=ffffff 70,70=ff0000 52,52=000000");
    }

    private const string Solid = "/S << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /PaintProc { pop 0 0 10 10 rectfill } >> matrix makepattern def\n";

    private static byte Plate(PdfSeparations plates, string ink, int x, int y) => plates.Plates.Single(p => p.Name == ink).Raster.GetPixel(x, 99 - y).L;

    [Fact]
    public void PatternCellFollowsTheOverprintItIsUsedWith()
    {
        // craft-ps's idea: the same cell in gold over cyan, once overprinting and once knocking out.
        using PdfDocument pdf = Convert("1 0 0 0 setcmykcolor 0 0 100 100 rectfill " + Solid
            + "[/Pattern [/Separation /Gold /DeviceCMYK { dup dup dup }]] setcolorspace 1 S setcolor\n"
            + "true setoverprint 10 10 30 30 rectfill false setoverprint 60 10 30 30 rectfill showpage\n");
        using PdfSeparations plates = pdf.Pages[0].RenderSeparations(new PdfRenderOptions { Dpi = 72 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal((255, 255), (Plate(plates, "Gold", 25, 25), Plate(plates, "Gold", 75, 25)));
        Assert.Equal((255, 0), (Plate(plates, "Cyan", 25, 25), Plate(plates, "Cyan", 75, 25)));
    }

    [Fact]
    public void UncolouredPatternPaintsInEachInkItIsUsedWith()
    {
        string[] inks = ["Gold", "Teal", "Plum"];
        StringBuilder program = new(Solid);
        for (int i = 0; i < 30; i++)
        {
            program.Append(CultureInfo.InvariantCulture, $"[/Pattern [/Separation /{inks[i % 3]} /DeviceCMYK {{ dup dup dup }}]] setcolorspace 1 S setcolor {i % 10 * 10} {i / 10 * 10} 8 8 rectfill /DeviceGray setcolorspace\n");
        }

        using PdfDocument pdf = Convert(program + "showpage\n");
        using PdfSeparations plates = pdf.Pages[0].RenderSeparations(new PdfRenderOptions { Dpi = 72 }, cancellationToken: TestContext.Current.CancellationToken);
        for (int i = 0; i < 30; i++)
        {
            Assert.All(inks, ink => Assert.Equal(ink == inks[i % 3] ? 255 : 0, Plate(plates, ink, (i % 10 * 10) + 4, (i / 10 * 10) + 4)));
        }
    }

    // ----- shadings -----

    [Theory]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function " + RedToBlue + " >>", "10,50=e4001b 50,50=7e0081 90,50=1800e7")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [40 0 60 0] /Extend [true false] /Function " + RedToBlue + " >>", "10,50=ff0000 90,50=ffffff")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /BBox [0 0 100 50] /Function " + RedToBlue + " >>", "50,25=7e0081 50,75=ffffff")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function << /FunctionType 3 /Domain [0 1] /Bounds [.5] /Encode [0 1 0 1]\n"
        + "/Functions [<< /FunctionType 0 /Domain [0 1] /Range [0 1 0 1 0 1] /Size [2] /BitsPerSample 8 /DataSource <FF0000 00FF00> >> << /FunctionType 0 /Domain [0 1] /Range [0 1 0 1 0 1] /Size [2] /BitsPerSample 8 /DataSource <0000FF 0000FF> >>] >> >>", "2,50=f20c00 25,50=7d8100 75,50=0000ff")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function [ 3 { << /FunctionType 0 /Domain [0 1] /Range [0 1] /Size [2] /BitsPerSample 8 /DataSource <00FF> >> } repeat ] >>", "25,50=414141 75,50=c0c0c0")]
    [InlineData("<< /ShadingType 3 /ColorSpace /DeviceRGB /Coords [50 50 0 50 50 40] /Function " + RedToBlue + " >>", "50,50=fc0003 70,50=7e0081 95,95=ffffff")]
    [InlineData("<< /ShadingType 1 /ColorSpace /DeviceRGB /Domain [0 1 0 1] /Matrix [100 0 0 100 0 0] /Function << /FunctionType 0 /Domain [0 1 0 1] /Range [0 1 0 1 0 1] /Size [2 2] /BitsPerSample 8 /DataSource <FF0000 00FF00 0000FF FFFFFF> >> >>", "2,2=f50505 97,2=0cf906 2,97=0c06f9 97,97=f5faf5")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceRGB /DataSource [0 0 0 1 0 0 0 100 0 1 0 0 0 0 100 1 0 0] >>", "20,20=ff0000 80,80=ffffff")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceRGB /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8 /Decode [0 100 0 100 0 1 0 1 0 1] /DataSource <00 00 00 0000FF 00 FF 00 0000FF 00 00 FF 0000FF 01 FF FF 0000FF> >>", "20,20=0000ff 80,80=0000ff")]
    [InlineData("<< /ShadingType 5 /VerticesPerRow 2 /ColorSpace /DeviceGray /DataSource [0 0 .5 100 0 .5 0 100 .5 100 100 .5] >>", "20,20=808080 80,80=808080")]
    [InlineData("<< /ShadingType 6 /ColorSpace /DeviceRGB /DataSource [0 0 0 0 30 0 70 0 100 30 100 70 100 100 100 100 70 100 30 100 0 70 0 30 0 1 0 0 1 0 0 1 0 0 1 0 0] >>", "20,20=ff0000 80,80=ff0000")]
    [InlineData("<< /ShadingType 7 /ColorSpace /DeviceRGB /DataSource [0 0 0 0 30 0 70 0 100 30 100 70 100 100 100 100 70 100 30 100 0 70 0 30 0 30 30 30 70 70 70 70 30 1 0 0 1 0 0 1 0 0 1 0 0] >>", "20,20=ff0000 80,80=ff0000")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceRGB /Function " + RedToBlue + " /DataSource [0 0 0 1 0 200 0 1 0 0 200 1] >>", "20,20=0000ff 80,80=0000ff")]
    public void ShadingsOfEachType(string shading, string points)
    {
        Check(shading + " shfill", points);
    }

    // ----- what the corpus found -----

    [Fact]
    public void ControlDAroundAJobIsNotPartOfIt()
    {
        using PdfDocument pdf = PdfDocument.FromPostScript(Encoding.Latin1.GetBytes("\u0004%!PS\n0 0 10 10 rectfill showpage\n\u0004\u0004\r\n"));
        Assert.Empty(pdf.Warnings);
        Assert.Single(pdf.Pages);
    }

    [Fact]
    public void BitmapFontsAreDrawnAndTheirPixelsChange()
    {
        // A CIDFont of type 4 (PLRM 5.11.3): 2 by 2 pixels at 25 points each, and the glyph replaced between two shows.
        Check("/C << /CIDFontType 4 /FontMatrix [25 0 0 25 0 0] /FontBBox [0 0 0 0] >> /CIDFont defineresource /c exch def\n"
            + "/BitmapFontInit /ProcSet findresource begin [2 0 0 0 2 2] <40 80> 1 c addglyph end /F /Identity-H [c] composefont 1 scalefont setfont\n"
            + "1 0 0 setrgbcolor 0 0 moveto <0001> show /BitmapFontInit /ProcSet findresource begin [2 0 0 0 2 2] <C0 00> 1 c addglyph end <0001> show", "37,12=ff0000 12,37=ff0000 12,12=ffffff 62,12=ff0000 87,12=ff0000 62,37=ffffff");
    }

    [Fact]
    public void FreeHandFilesKeepTheirOwnSetColor()
    {
        Check("/FreeHandDict 5 dict def FreeHandDict begin /ndf { 1 index where { pop pop pop } { def } ifelse } bind def\n/setcolor { aload pop setcmykcolor } ndf [0 1 1 0] setcolor 0 0 100 100 rectfill", "50,50=ee1d23", 24);
    }

    // ----- filters -----

    [Theory]
    [InlineData("/ASCIIHexEncode filter", "/ASCIIHexDecode filter")]
    [InlineData("/ASCII85Encode filter", "/ASCII85Decode filter")]
    [InlineData("/LZWEncode filter", "/LZWDecode filter")]
    [InlineData("<< /EarlyChange 0 >> /LZWEncode filter", "<< /EarlyChange 0 >> /LZWDecode filter")]
    [InlineData("<< /Predictor 2 /Columns 7 >> /LZWEncode filter", "<< /Predictor 2 /Columns 7 >> /LZWDecode filter")]
    [InlineData("/FlateEncode filter", "/FlateDecode filter")]
    [InlineData("<< /Predictor 15 /Columns 5 /Colors 3 >> /FlateEncode filter", "<< /Predictor 15 /Columns 5 /Colors 3 >> /FlateDecode filter")]
    [InlineData("0 /RunLengthEncode filter", "/RunLengthDecode filter")]
    [InlineData("11 /RunLengthEncode filter", "/RunLengthDecode filter")]
    [InlineData("<< /Columns 16 /K 0 >> /CCITTFaxEncode filter", "<< /Columns 16 /K 0 >> /CCITTFaxDecode filter")]
    [InlineData("<< /Columns 16 /K -1 >> /CCITTFaxEncode filter", "<< /Columns 16 /K -1 >> /CCITTFaxDecode filter")]
    [InlineData("/ASCII85Encode filter << /CloseTarget true >> /FlateEncode filter << /CloseTarget true >> /LZWEncode filter", "/ASCII85Decode filter /FlateDecode filter /LZWDecode filter")]
    public void FiltersDecodeWhatTheyEncode(string encode, string decode)
    {
        // Runs, then noise, then runs: each form of every encoding.
        string program = "/data 30000 string def 7 srand 0 1 29999 { data exch dup dup 10000 lt { 97 idiv } { dup 20000 lt { pop rand 8 bitshift 255 and } { pop 170 } ifelse } ifelse put } for\n"
            + "/coded 100000 string def /e coded /NullEncode filter def /f e " + encode + " def\n0 1000 29000 { data exch 1000 getinterval f exch writestring } for f closefile e closefile\n"
            + "/d coded " + decode + " def /back 30000 string def d back readstring exch length 30000 eq and back data eq and d 1 string readstring pop length 0 eq and =";
        Assert.Equal("true\n", PostScriptTestRunner.Output(program));
    }

    [Theory]
    [InlineData("<41424>", "/ASCIIHexDecode filter", "AB@")]
    [InlineData("(87cURD]~>rest)", "/ASCII85Decode filter", "Hello")]
    [InlineData("(abcENDdef)", "0 (END) /SubFileDecode filter", "abc")]
    [InlineData("(abcENDdefENDghi)", "1 (END) /SubFileDecode filter", "abcEND")]
    [InlineData("(abcdef)", "4 () /SubFileDecode filter", "abcd")]
    [InlineData("<02414243 FE44 80 414141>", "/RunLengthDecode filter", "ABCDDD")]
    public void DecodersStopAtTheirEnd(string source, string filter, string expected)
    {
        string hex = source[0] == '<' && filter.Contains("Hex", StringComparison.Ordinal) ? "(" + source[1..] + ")" : source;
        Assert.Equal(expected + "\n", PostScriptTestRunner.Output($"{hex} {filter} 100 string readstring pop ="));
    }

    [Theory]
    [InlineData("<7A7A3E> /ASCIIHexDecode")]
    [InlineData("<7F7E3E> /ASCII85Decode")]
    [InlineData("<789CFFFF> /FlateDecode")]
    [InlineData("<FFFFFF> /LZWDecode")]
    [InlineData("<FFD8FF> /DCTDecode")]
    [InlineData("<00> << /K -1 /Columns 99999 >> /CCITTFaxDecode")]
    public void DamagedDataIsAnErrorTheProgramCanCatch(string source)
    {
        Assert.Equal("done\n", PostScriptTestRunner.Output($"{{ {source} filter 100 string readstring }} stopped clear (done) ="));
    }

    [Fact]
    public void FilterThatIsDroppedTakesNothing()
    {
        // A filter nothing reads leaves its source where it is (PLRM 3.13); one that is run hands over the program after it.
        Check("currentfile 0 () /SubFileDecode filter pop 1 0 0 setrgbcolor 0 0 50 100 rectfill\n"
            + "currentfile 0 (%%End) /SubFileDecode filter 1 copy pop cvx exec 0 0 1 setrgbcolor 50 0 50 50 rectfill\n%%End\n50 50 50 50 rectfill", "25,50=ff0000 75,25=0000ff 75,75=0000ff");
    }

    [Fact]
    public void ReusableStreamIsDrawnTwice()
    {
        // As image resources are written by programs that use one picture many times.
        Check("{ /Src currentfile /ASCII85Decode filter def /Im Src << /Intent 1 /CloseSource false >> /ReusableStreamDecode filter def Src flushfile } exec\n!/gk~>\n"
            + "/draw { Im resetfile << /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /ImageMatrix matrix /Decode [0 1] /DataSource Im /RunLengthDecode filter >> image } def\n"
            + "gsave 50 100 scale draw grestore gsave 50 0 translate 50 50 scale draw grestore", "25,50=8b8b8b 75,25=8b8b8b 75,75=ffffff");
    }

    [Fact]
    public void ManyEmptyFiltersCountAgainstTheMemory()
    {
        using PdfDocument pdf = Convert("[ 10000000 { () 0 () /SubFileDecode filter } repeat showpage\n", new PdfPostScriptOptions { MaxMemory = 8 << 20 });
        Assert.Contains(pdf.Warnings, w => w.Code is PdfWarningCode.PostScriptLimitReached or PdfWarningCode.PostScriptError);
    }

    // ----- limits -----

    [Theory]
    [InlineData("2147483647 2147483647 8 matrix { (a) } image")]
    [InlineData("60000 60000 8 matrix { (a) } false 4 colorimage")]
    [InlineData("<< /ImageType 1 /Width 2000000000 /Height 1 /BitsPerComponent 16 /ImageMatrix matrix /Decode [0 1] /DataSource (a) >> image")]
    [InlineData("/z 65535 string def /f 200000 string dup /NullEncode filter /FlateEncode filter def pop 10 { f z writestring } repeat")]
    [InlineData("/f (a) def 100000 { /f f 1000000000 () /SubFileDecode filter def } repeat f 1 string readstring")]
    [InlineData("<< /ShadingType 4 /ColorSpace /DeviceRGB /BitsPerCoordinate 8 /BitsPerComponent 8 /BitsPerFlag 8 /Decode [0 1 0 1 0 1 0 1 0 1] /DataSource { 65535 string } >> shfill")]
    [InlineData("<< /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 1 0] /Function << /FunctionType 0 /Domain [0 1 0 1 0 1] /Range [0 1] /Size [60000 60000 60000] /BitsPerSample 32 /DataSource (a) >> >> shfill")]
    [InlineData("/p << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 9 9] /XStep 9 /YStep 9 /PaintProc { pop 100 { p matrix makepattern setpattern 0 0 9 9 rectfill } repeat } >> def p matrix makepattern setpattern 0 0 9 9 rectfill")]
    [InlineData("/f << /FormType 1 /BBox [0 0 9 9] /Matrix matrix /PaintProc { pop f execform } >> def f execform")]
    public void HostileProgramsEndSoon(string program)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        using PdfDocument pdf = Convert(program + " showpage\n", new PdfPostScriptOptions { MaxSteps = 20_000_000, MaxMemory = 64 << 20 });
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 512L << 20, $"The job made {allocated:N0} bytes.");
    }
}
