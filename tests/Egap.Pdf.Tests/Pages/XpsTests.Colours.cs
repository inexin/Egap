using System.Buffers.Binary;
using System.Text;

using Egami;
using Egami.Colors;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egap.Pdf.Tests.Pages;

public sealed partial class XpsTests
{
    private const string Profile = "application/vnd.ms-color.iccprofile";
    private const string Square = "M 0,0 L 40,0 40,40 0,40 Z";

    // 15.2.4 ContextColor, 15.1.3 CMYK profiles
    [Fact]
    public void ACmykColourKeepsItsProfileAndComponents()
    {
        XpsFile xps = new();
        xps.Add("/p.icc", Profile, ColorProfile.Fogra39.ToIcc());
        xps.Document(Page($"<Path Data=\"{Square}\" Fill=\"ContextColor /p.icc 1,0,1,1,0\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfArray space = Assert.IsType<PdfArray>(Assert.Single(Spaces(pdf.Pages[0])));
        Assert.Equal("ICCBased", ((PdfName)space[0]).Value);
        Assert.Equal(4, space.Get<PdfStream>(1)!.Dictionary.GetInt("N"));
        Assert.Contains("0 1 1 0 scn", Text(pdf.Pages[0]), StringComparison.Ordinal);
        Assert.Empty(pdf.Warnings);
        Rgba8 red = Pixel(pdf, 10, 10);
        Assert.True(red.R > 180 && red.G < 80 && red.B < 80);
    }

    // 15.2 a ContextColor in a stroke, in text and as a brush
    [Fact]
    public void ProfileColoursPaintStrokesAndText()
    {
        XpsFile xps = new();
        xps.Add("/p.icc", Profile, ColorProfile.Fogra39.ToIcc());
        xps.Document(Page(
            $"<Path Data=\"{Square}\" Stroke=\"ContextColor /p.icc 1,1,0,0,0\"/>"
            + $"<Glyphs FontUri=\"{FontName}\" FontRenderingEmSize=\"20\" OriginX=\"4\" OriginY=\"60\" UnicodeString=\"Ink\">"
            + "<Glyphs.Fill><SolidColorBrush Color=\"ContextColor /p.icc 1,0,0,0,1\"/></Glyphs.Fill></Glyphs>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        string content = Text(pdf.Pages[0]);
        Assert.Contains("1 0 0 0 SCN", content, StringComparison.Ordinal);
        Assert.Contains("0 0 0 1 scn", content, StringComparison.Ordinal);
    }

    // 15.1.3 a gray profile
    [Fact]
    public void AGrayColourKeepsItsProfile()
    {
        XpsFile xps = new();
        xps.Add("/g.icc", Profile, ColorProfile.GraySrgb.ToIcc());
        xps.Document(Page($"<Path Data=\"{Square}\" Fill=\"ContextColor /g.icc 1,0.5\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfArray space = Assert.IsType<PdfArray>(Assert.Single(Spaces(pdf.Pages[0])));
        Assert.Equal("ICCBased", ((PdfName)space[0]).Value);
        Assert.Equal(1, space.Get<PdfStream>(1)!.Dictionary.GetInt("N"));
        Assert.Contains("0.5 scn", Text(pdf.Pages[0]), StringComparison.Ordinal);
    }

    // 15.5 gradient stops in one profile are blended in it
    [Fact]
    public void AGradientOfOneColourSpaceIsShadedInIt()
    {
        XpsFile xps = new();
        xps.Add("/p.icc", Profile, ColorProfile.Fogra39.ToIcc());
        xps.Document(Page(
            $"<Path Data=\"{Square}\"><Path.Fill><LinearGradientBrush MappingMode=\"Absolute\" StartPoint=\"0,0\" EndPoint=\"40,0\"><LinearGradientBrush.GradientStops>"
            + "<GradientStop Offset=\"0\" Color=\"ContextColor /p.icc 1,1,0,0,0\"/><GradientStop Offset=\"1\" Color=\"ContextColor /p.icc 1,0,0,1,0\"/>"
            + "</LinearGradientBrush.GradientStops></LinearGradientBrush></Path.Fill></Path>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfDictionary shading = Shading(pdf.Pages[0]);
        Assert.Equal("ICCBased", ((PdfName)shading.Get<PdfArray>("ColorSpace")![0]).Value);
        PdfDictionary stitched = shading.Get<PdfDictionary>("Function")!;
        PdfDictionary first = stitched.Get<PdfArray>("Functions")!.Get<PdfDictionary>(0)!;
        Assert.Equal(4, first.Get<PdfArray>("C0")!.Count);
    }

    // 15.5 a mixture of colour spaces is blended in sRGB
    [Fact]
    public void AGradientOfMixedColourSpacesIsShadedInRgb()
    {
        XpsFile xps = new();
        xps.Add("/p.icc", Profile, ColorProfile.Fogra39.ToIcc());
        xps.Document(Page(
            $"<Path Data=\"{Square}\"><Path.Fill><LinearGradientBrush MappingMode=\"Absolute\" StartPoint=\"0,0\" EndPoint=\"40,0\"><LinearGradientBrush.GradientStops>"
            + "<GradientStop Offset=\"0\" Color=\"ContextColor /p.icc 1,1,0,0,0\"/><GradientStop Offset=\"1\" Color=\"#FF0000\"/>"
            + "</LinearGradientBrush.GradientStops></LinearGradientBrush></Path.Fill></Path>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Equal("DeviceRGB", Shading(pdf.Pages[0]).Get<PdfName>("ColorSpace")!.Value);
    }

    // 15.2.6 named colours: a Named Color profile
    [Theory]
    [InlineData(1, "Separation")]
    [InlineData(2, "DeviceN")]
    public void ANamedColourKeepsItsName(int inks, string kind)
    {
        XpsFile xps = new();
        xps.Add("/n.icc", Profile, NamedColours(inks));
        xps.Document(Page($"<Path Data=\"{Square}\" Fill=\"ContextColor /n.icc 1,{string.Join(',', Enumerable.Repeat("1", inks))}\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfArray space = Assert.IsType<PdfArray>(Assert.Single(Spaces(pdf.Pages[0])));
        Assert.Equal(kind, ((PdfName)space[0]).Value);
        string names = inks == 1 ? ((PdfName)space[1]).Value : string.Join(',', space.Get<PdfArray>(1)!.Select(n => ((PdfName)n).Value));
        Assert.Equal(inks == 1 ? "Egap Ink1" : "Egap Ink1,Egap Ink2", names);
        Assert.Empty(pdf.Warnings);
        Rgba8 pixel = Pixel(pdf, 10, 10);
        Assert.True(pixel.R > 150 && pixel.B < 100, pixel.ToString());
    }

    // 15.1.3 n-colour profiles
    [Fact]
    public void AFiveChannelColourBecomesDeviceN()
    {
        XpsFile xps = new();
        xps.Add("/five.icc", Profile, FiveChannels());
        xps.Document(Page($"<Path Data=\"{Square}\" Fill=\"ContextColor /five.icc 1,0,0,0,0,1\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfArray space = Assert.IsType<PdfArray>(Assert.Single(Spaces(pdf.Pages[0])));
        Assert.Equal("DeviceN", ((PdfName)space[0]).Value);
        Assert.Equal(5, space.Get<PdfArray>(1)!.Count);
        Assert.Contains("0 0 0 0 1 scn", Text(pdf.Pages[0]), StringComparison.Ordinal);
    }

    // 15.2 with no usable profile the number of channels says what the colour is
    [Fact]
    public void WithoutAProfileFourChannelsAreCmyk()
    {
        XpsFile xps = new();
        xps.Document(Page($"<Path Data=\"{Square}\" Fill=\"ContextColor /missing.icc 1,0,1,1,0\"/>", 96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        Assert.Contains("/DeviceCMYK cs", Text(pdf.Pages[0]), StringComparison.Ordinal);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.XpsFeatureIgnored);
    }

    // 15.3.7 ColorConvertedBitmap, and 15.3.1 a profile embedded in a picture
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APictureKeepsItsProfile(bool separate)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        byte[] icc = ColorProfile.DisplayP3.ToIcc();
        if (!separate)
        {
            raster.Metadata.IccProfile = icc;
        }

        using MemoryStream jpeg = new();
        raster.Save(jpeg, JpegFormat.Info, new JpegWriterOptions());
        XpsFile xps = new();
        xps.Add("/a.jpg", "image/jpeg", jpeg.ToArray());
        xps.Add("/p.icc", Profile, icc);
        string source = separate ? "{ColorConvertedBitmap /a.jpg /p.icc}" : "/a.jpg";
        xps.Document(Page(
            $"<Path Data=\"{Square}\"><Path.Fill><ImageBrush ImageSource=\"{source}\" Viewbox=\"0,0,8,8\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,40,40\" ViewportUnits=\"Absolute\"/></Path.Fill></Path>",
            96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfStream image = Image(pdf.Pages[0]);
        Assert.Equal("DCTDecode", image.Dictionary.Get<PdfName>("Filter")!.Value);
        Assert.Equal("ICCBased", ((PdfName)image.Dictionary.Get<PdfArray>("ColorSpace")![0]).Value);
        Assert.Empty(pdf.Warnings);
    }

    // 15.3 CMYK pictures stay CMYK
    [Fact]
    public void ACmykPictureStaysCmyk()
    {
        using Raster<Cmyk8> raster = Raster.Create<Cmyk8>(8, 8);
        raster.Row(0).Fill(new Cmyk8(255, 0, 0, 0));
        using MemoryStream tiff = new();
        raster.Save(tiff, Egami.Formats.Tiff.TiffFormat.Info);
        XpsFile xps = new();
        xps.Add("/a.tif", "image/tiff", tiff.ToArray());
        xps.Document(Page(
            $"<Path Data=\"{Square}\"><Path.Fill><ImageBrush ImageSource=\"/a.tif\" Viewbox=\"0,0,8,8\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,40,40\" ViewportUnits=\"Absolute\"/></Path.Fill></Path>",
            96, 96));

        using PdfDocument pdf = PdfDocument.FromXps(xps.Bytes());

        PdfStream image = Image(pdf.Pages[0]);
        Assert.Equal("DeviceCMYK", image.Dictionary.Get<PdfName>("ColorSpace")!.Value);
        Assert.Equal(8, image.Dictionary.GetInt("Width"));
    }

    private static string Text(PdfPage page) => Encoding.Latin1.GetString(page.GetContent().ToBytes()).ReplaceLineEndings(" ");

    private static List<PdfObject> Spaces(PdfPage page) =>
        [.. page.Resources!.Get<PdfDictionary>("ColorSpace")!.Entries.Select(e => e.Value.Resolve())];

    private static PdfDictionary Shading(PdfPage page)
    {
        PdfObject found = page.Resources!.Get<PdfDictionary>("Shading")!.Entries.First().Value.Resolve();
        return found is PdfStream stream ? stream.Dictionary : (PdfDictionary)found;
    }

    private static PdfStream Image(PdfPage page) =>
        page.Resources!.Get<PdfDictionary>("XObject")!.Entries.Select(e => e.Value.Resolve()).OfType<PdfStream>().Single();

    // An ICC.1 namedColor2 profile of so many red inks.
    private static byte[] NamedColours(int count)
    {
        byte[] tag = new byte[84 + (count * 38)];
        "ncl2"u8.CopyTo(tag);
        BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(12), (uint)count);
        "Egap "u8.CopyTo(tag.AsSpan(20));
        for (int i = 0; i < count; i++)
        {
            Span<byte> entry = tag.AsSpan(84 + (i * 38), 38);
            Encoding.ASCII.GetBytes($"Ink{i + 1}").CopyTo(entry);

            // L* 50, a* 70, b* 50 in the profile's 16-bit Lab.
            BinaryPrimitives.WriteUInt16BigEndian(entry[32..], 0x7F80);
            BinaryPrimitives.WriteUInt16BigEndian(entry[34..], (128 + 70) * 256);
            BinaryPrimitives.WriteUInt16BigEndian(entry[36..], (128 + 50) * 256);
        }

        return Icc("nmcl", "RGB ", ("ncl2", tag));
    }

    // A lut16 profile of five inks, each darkening: enough for a transform to read.
    private static byte[] FiveChannels()
    {
        const int Inputs = 5, Outputs = 3, Grid = 2, Entries = 2;
        int cells = 1 << Inputs;
        byte[] lut = new byte[52 + (Inputs * Entries * 2) + (cells * Outputs * 2) + (Outputs * Entries * 2)];
        "mft2"u8.CopyTo(lut);
        (lut[8], lut[9], lut[10]) = (Inputs, Outputs, Grid);
        foreach (int diagonal in new[] { 0, 4, 8 })
        {
            BinaryPrimitives.WriteInt32BigEndian(lut.AsSpan(12 + (diagonal * 4)), 0x10000);
        }

        BinaryPrimitives.WriteUInt16BigEndian(lut.AsSpan(48), Entries);
        BinaryPrimitives.WriteUInt16BigEndian(lut.AsSpan(50), Entries);
        int at = 52;
        void Put(int value)
        {
            BinaryPrimitives.WriteUInt16BigEndian(lut.AsSpan(at), (ushort)value);
            at += 2;
        }

        for (int i = 0; i < Inputs; i++)
        {
            Put(0);
            Put(0xFFFF);
        }

        for (int i = 0; i < cells; i++)
        {
            Put(0xFF00 * (Inputs - int.PopCount(i)) / Inputs);
            Put(0x8000);
            Put(0x8000);
        }

        for (int i = 0; i < Outputs; i++)
        {
            Put(0);
            Put(0xFFFF);
        }

        return Icc("prtr", "5CLR", ("A2B0", lut));
    }

    private static byte[] Icc(string kind, string space, params (string Name, byte[] Data)[] tags)
    {
        int offset = 132 + (12 * tags.Length);
        byte[] icc = new byte[offset + tags.Sum(t => (t.Data.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt32BigEndian(icc, (uint)icc.Length);
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(8), 0x02400000);
        Encoding.ASCII.GetBytes(kind + space + "Lab ").CopyTo(icc, 12);
        "acsp"u8.CopyTo(icc.AsSpan(36));
        BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(68), 0xF6D6);
        BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(72), 0x10000);
        BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(76), 0xD32D);
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(128), (uint)tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            Encoding.ASCII.GetBytes(tags[i].Name).CopyTo(icc, 132 + (12 * i));
            BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(136 + (12 * i)), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(140 + (12 * i)), (uint)tags[i].Data.Length);
            tags[i].Data.CopyTo(icc, offset);
            offset += (tags[i].Data.Length + 3) & ~3;
        }

        return icc;
    }
}
