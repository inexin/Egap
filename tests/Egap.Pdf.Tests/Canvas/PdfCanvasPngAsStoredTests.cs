using System.Buffers.Binary;

using Egami;
using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;
using Egami.Quantization;

using Egap.Pdf.Images;

namespace Egap.Pdf.Tests.Canvas;

/// <summary>A PNG goes into the PDF with its compressed data as stored, behind the PNG predictors.</summary>
public sealed class PdfCanvasPngAsStoredTests
{
    [Fact]
    public void AnIndexedPictureKeepsItsStoredData()
    {
        byte[] file = Indexed(64, 16);
        EncodedImage image = EncodedImage.Load(file);

        PdfStream stream = Single(image);

        Assert.Equal("Indexed", stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
        PdfDictionary parms = stream.Dictionary.Get<PdfDictionary>("DecodeParms")!;
        Assert.Equal(15, parms.GetInt("Predictor"));
        Assert.Equal(1, parms.GetInt("Colors"));
        Assert.Equal(64, parms.GetInt("Columns"));
        Assert.True(stream.GetEncodedBytes().AsSpan().SequenceEqual(Idat(file)));
        SamePixels(image, stream);
    }

    [Fact]
    public void AnRgbOrGrayPictureIsLeftToTheOtherWriters()
    {
        // Their stored rows can be far larger than what the other writers find, so they are not copied.
        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(Rgb(24, 16))));
        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(Gray(30, 20))));
    }

    [Fact]
    public void WeaklyCompressedDataIsDeflatedAgain()
    {
        byte[] file = Indexed(64, 64, System.IO.Compression.CompressionLevel.NoCompression);
        EncodedImage image = EncodedImage.Load(file);

        PdfStream stream = PngPassThrough.TryEncode(image)!;

        Assert.True(stream.GetEncodedBytes().Length < Idat(file).Length / 2, $"{stream.GetEncodedBytes().Length} against {Idat(file).Length}");
        Assert.Equal(15, stream.Dictionary.Get<PdfDictionary>("DecodeParms")!.GetInt("Predictor"));
        SamePixels(image, stream);
    }

    [Fact]
    public void ADamagedPictureIsLeftToTheOtherWriters()
    {
        byte[] file = Indexed(64, 16);
        int at = IdatStart(file) + 12;
        file[at] ^= 0xFF;
        file[at + 1] ^= 0x5A;

        // The probe still reads the header, so the picture loads; the stored data is not used as it fails its check.
        EncodedImage image = EncodedImage.Load(file);

        Assert.Null(PngPassThrough.TryEncode(image));
    }

    [Fact]
    public void ATruncatedStreamIsLeftToTheOtherWriters()
    {
        byte[] file = Indexed(64, 16);
        int idat = IdatStart(file);
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(idat));
        // Cuts the one IDAT chunk's data short and fixes its length (the chunk checksum is not read).
        byte[] cut = [.. file[..(idat + 8 + (length / 2))], .. file[(idat + 8 + length)..]];
        BinaryPrimitives.WriteUInt32BigEndian(cut.AsSpan(idat), (uint)(length / 2));

        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(cut)));
    }

    [Fact]
    public void AnInterlacedPictureIsLeftToTheOtherWriters()
    {
        byte[] file = Indexed(64, 16);
        file[8 + 8 + 12] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8 + 8 + 13), Crc(file.AsSpan(8 + 4, 4 + 13)));

        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(file)));
    }

    [Fact]
    public void APictureWithAnAlphaChannelIsLeftToTheOtherWriters()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(10, 10, new Rgba8(10, 20, 30, 128));
        using MemoryStream file = new();
        raster.Save(file, "png");

        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(file.ToArray())));
    }

    [Fact]
    public void ATransparentColourIsLeftToTheOtherWriters()
    {
        byte[] file = Indexed(64, 16);
        // A tRNS chunk before the data: palette entries that are not solid, which a soft mask shows.
        byte[] chunk = Chunk("tRNS", [0, 1, 0, 2, 0, 3]);
        int idat = IdatStart(file);
        byte[] withKey = [.. file[..idat], .. chunk, .. file[idat..]];

        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(withKey)));
    }

    [Fact]
    public void AStreamWithAPresetDictionaryOrJunkAfterItIsLeftToTheOtherWriters()
    {
        byte[] file = Indexed(64, 16);
        int idat = IdatStart(file);
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(idat));

        // The preset dictionary bit of the zlib header (the header check fails whether or not the checksum could).
        byte[] preset = (byte[])file.Clone();
        preset[idat + 9] |= 0x20;
        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(preset)));

        // Four more bytes in the data, as if the Adler-32 were damaged or the stream had junk after it.
        byte[] junk = [.. file[..(idat + 8 + length)], 1, 2, 3, 4, .. file[(idat + 8 + length)..]];
        BinaryPrimitives.WriteUInt32BigEndian(junk.AsSpan(idat), (uint)(length + 4));
        Assert.Null(PngPassThrough.TryEncode(EncodedImage.Load(junk)));
    }

    [Fact]
    public void BytesAfterTheEndChunkAreIgnored()
    {
        byte[] file = Indexed(64, 16);
        byte[] more = [.. file, .. Chunk("IDAT", new byte[] { 1, 2, 3 }), 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00];

        EncodedImage image = EncodedImage.Load(more);

        Assert.NotNull(PngPassThrough.TryEncode(image));
    }

    [Fact]
    public void APaletteIsWrittenOverIndexedAtItsBitDepth()
    {
        Rgba8[] colors = [.. Enumerable.Range(0, 16).Select(i => new Rgba8((byte)(i * 16), (byte)(255 - (i * 9)), (byte)(i * 5), 255))];
        byte[] indices = new byte[20 * 12];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = (byte)((i * 7) % 16);
        }

        using IndexedImage indexed = IndexedImage.Create(20, 12, Palette.FromColors(colors), indices, EgamiContext.Default);
        using MemoryStream saved = new();
        indexed.Save(saved, EgamiContext.Default.Formats.First(f => f.Extensions.Contains("png")));
        EncodedImage image = EncodedImage.Load(saved.ToArray());

        PdfStream stream = Single(image);

        Assert.Equal("Indexed", stream.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
        Assert.Equal(4, stream.Dictionary.GetInt("BitsPerComponent"));
        SamePixels(image, stream);
    }

    /// <summary>An 8-bit palette PNG over all 256 entries, written by hand with the Sub filter on every row (Egami writes none).</summary>
    private static byte[] Indexed(int width, int height, System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Optimal)
    {
        byte[] palette = new byte[768];
        for (int i = 0; i < 256; i++)
        {
            palette[i * 3] = (byte)i;
            palette[(i * 3) + 1] = (byte)(255 - (i * 3));
            palette[(i * 3) + 2] = (byte)(i * 5);
        }

        byte[] rows = new byte[(width + 1) * height];
        for (int y = 0; y < height; y++)
        {
            rows[y * (width + 1)] = 1;
            byte previous = 0;
            for (int x = 0; x < width; x++)
            {
                byte index = (byte)((x * 4) + (y % 4));
                rows[(y * (width + 1)) + 1 + x] = (byte)(index - previous);
                previous = index;
            }
        }

        using MemoryStream zlib = new();
        using (System.IO.Compression.ZLibStream deflate = new(zlib, level, true))
        {
            deflate.Write(rows);
        }

        byte[] header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;
        header[9] = 3;

        using MemoryStream file = new();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach ((string type, byte[] body) in new (string, byte[])[] { ("IHDR", header), ("PLTE", palette), ("IDAT", zlib.ToArray()), ("IEND", []) })
        {
            byte[] chunk = Chunk(type, body);
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), Crc(chunk.AsSpan(4, chunk.Length - 8)));
            file.Write(chunk);
        }

        return file.ToArray();
    }

    private static byte[] Rgb(int width, int height)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgb8((byte)((x * 9) + y), (byte)((y * 13) ^ x), (byte)(x * y));
            }
        }

        using MemoryStream file = new();
        raster.Save(file, "png");
        return file.ToArray();
    }

    private static byte[] Gray(int width, int height)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Gray8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Gray8((byte)((x * 7) + (y * 3)));
            }
        }

        using MemoryStream file = new();
        raster.Save(file, "png");
        return file.ToArray();
    }

    /// <summary>Where the first IDAT chunk starts (its length field).</summary>
    private static int IdatStart(byte[] file)
    {
        int at = 8;
        while (at + 12 <= file.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            if (file.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                return at;
            }

            at += 12 + length;
        }

        throw new InvalidOperationException("No IDAT.");
    }

    /// <summary>The data of all IDAT chunks, joined.</summary>
    private static byte[] Idat(byte[] file)
    {
        List<byte> data = [];
        int at = 8;
        while (at + 12 <= file.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            if (file.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8))
            {
                data.AddRange(file.AsSpan(at + 8, length).ToArray());
            }

            at += 12 + length;
        }

        return [.. data];
    }

    /// <summary>The CRC-32 of a chunk's type and data (PNG specification, annex D).</summary>
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>A chunk with a length and type; the checksum is left zero, which the writer does not read.</summary>
    private static byte[] Chunk(string type, byte[] body)
    {
        byte[] chunk = new byte[12 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)body.Length);
        System.Text.Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        body.CopyTo(chunk, 8);
        return chunk;
    }

    private static void SamePixels(EncodedImage image, PdfStream stream)
    {
        using Raster<Rgba8> want = image.Decode().As<Rgba8>();
        using Raster<Rgba8> got = new PdfImage(stream, null).ToRaster<Rgba8>();
        Assert.Equal((want.Width, want.Height), (got.Width, got.Height));
        for (int y = 0; y < want.Height; y++)
        {
            for (int x = 0; x < want.Width; x++)
            {
                Assert.Equal(want.GetPixel(x, y), got.GetPixel(x, y));
            }
        }
    }

    private static PdfStream Single(EncodedImage image)
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        using (PdfCanvas canvas = new(page))
        {
            canvas.DrawImage(image, new RectF(0, 0, 50, 50));
            Assert.Empty(canvas.Warnings);
        }

        return (PdfStream)Assert.Single(page.Resources!.Get<PdfDictionary>("XObject")!.Entries).Value.Resolve();
    }
}
