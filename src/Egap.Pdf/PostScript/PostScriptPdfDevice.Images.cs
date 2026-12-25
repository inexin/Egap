using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Egami.Formats.Ccitt;

using Egap.Pdf.Content;
using Egap.Pdf.Filters;
using Egap.Pdf.Images;
using Egap.Pdf.Objects;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Images on the PDF device: image XObjects, or inline images for small ones, in the colour space the program gave. Samples
/// keep their bits (12 become 16, which PDF has), a JPEG stays a JPEG, and an image drawn again is written once. Samples in
/// CIE-based spaces become Lab, as other colours in those spaces do.
/// </summary>
internal sealed partial class PostScriptPdfDevice
{
    /// <summary>The largest image written inline in the content, in bytes of samples; larger ones become XObjects.</summary>
    private const int MaxInlineImage = 4096;

    /// <summary>Images by their parameters and data: a program that draws the same one again gets the same object.</summary>
    private readonly Dictionary<string, (string Name, PdfReference Image)> images = [];

    /// <summary>
    /// Draws an image or stencil mask: the rows its source gave, the rest of its area left unpainted. A stencil is painted in
    /// the fill colour.
    /// </summary>
    public void Image(PostScriptInterpreter interpreter, PsGraphicsState state, PsImage image)
    {
        if (!image.Matrix.TryInvert(out PsMatrix imageToUser))
        {
            return;
        }

        // With a mask of another height the rows that did not come are masked out instead.
        int rows = image.Mask is null ? image.Rows : image.Height;
        PsMatrix unit = new PsMatrix(image.Width, 0, 0, -rows, 0, rows).Multiply(imageToUser).Multiply(state.Matrix);
        if (!unit.IsFinite || unit.Determinant == 0)
        {
            return;
        }

        EndText();
        if (capture is { } toGlyph)
        {
            unit = Snap(unit.Multiply(toGlyph));
            if (!unit.IsFinite || unit.Determinant == 0)
            {
                return;
            }
        }

        PdfDictionary parameters = [];
        byte[]? data = image.Jpeg, mask = null;
        int components = image.Components;
        bool converted = false;
        PsImage? stencil = image.Mask;

        // A straight transfer function goes into the Decode array, another into the colour space or the palette.
        PsTransfer? transfer = image.Space is null ? null : TransferOf(interpreter, state);
        double[]? decoding = image.Decode;
        if (transfer is not null && image.Space is { Cie: null, Family: not PsColorFamily.Indexed } direct && transfer.Decode(direct, decoding) is { } straight)
        {
            (decoding, transfer) = (straight, null);
        }

        if (stencil is not null && (mask = MaskRows(interpreter, image, stencil)) is null)
        {
            NoRoom(interpreter);
            return;
        }

        if (data is null)
        {
            data = Samples(interpreter, image, transfer, parameters, out components, out converted);
            if (data is not null && rows > image.Rows)
            {
                data = Padded(interpreter, data, image.Rows, rows);
            }

            if (data is null)
            {
                NoRoom(interpreter);
                return;
            }
        }
        else
        {
            parameters["ColorSpace"] = image.Space!.Family == PsColorFamily.Indexed ? IndexedSpace(interpreter, image.Space, transfer)
                : transfer is null ? SpaceObject(interpreter, image.Space) : TransferSpace(interpreter, image.Space, transfer);
            parameters["BitsPerComponent"] = 8;
        }

        if (converted && image.MaskColor is not null)
        {
            // The key's values are no longer in the samples: the pixels it picks become a mask.
            stencil = new PsImage { Width = image.Width, Height = image.Rows, Bits = 1, Matrix = image.Matrix, Sources = [] };
            mask = KeyMask(interpreter, image);
            if (mask is null)
            {
                NoRoom(interpreter);
                return;
            }
        }

        Account(interpreter);
        ApplyClip(state.Clip);
        if (image.Space is null && !SetColor(interpreter, state, stroke: false))
        {
            return;
        }

        SetGraphicsState(state);
        if (image.Space is null)
        {
            parameters["ImageMask"] = true;
        }
        else if (image.MaskColor is { } key && !converted)
        {
            parameters["Mask"] = new PdfArray(key.Select(v => (PdfObject)new PdfInteger(image.Bits == 12 ? (v << 4) | (v >> 8) : v)));
        }

        if (decoding is { } decode && !converted && parameters["Decode"] is null && !IsUsualDecode(image, decode))
        {
            parameters["Decode"] = new PdfArray(decode.Select(v => (PdfObject)new PdfReal(v)));
        }

        if (image.Interpolate)
        {
            parameters["Interpolate"] = true;
        }

        parameters["Width"] = image.Width;
        parameters["Height"] = rows;
        content.Save();
        content.Transform(unit.A, unit.B, unit.C, unit.D, unit.E, unit.F);
        if (image is { Jpeg: null, Mask: null, MaskColor: null } && data.Length <= MaxInlineImage && parameters["ColorSpace"] is null or PdfName)
        {
            content.InlineImage(new PdfInlineImage(Abbreviate(parameters), data));
        }
        else
        {
            (string Name, PdfReference Image) drawn = ImageObject(interpreter, image, parameters, data, components, stencil, mask);
            xObjects[drawn.Name] = drawn.Image;
            content.Draw(PdfName.Get(drawn.Name));
        }

        content.Restore();
        marks = visible = true;
        interpreter.Charge(data.Length / 64);
    }

    private static void NoRoom(PostScriptInterpreter interpreter)
    {
        interpreter.Warn(PdfWarningCode.PostScriptLimitReached, "image:room", "An image needs more memory than the job's budget has left; it was left out.");
    }

    /// <summary>Samples of <paramref name="rows"/> rows with empty rows after them, <paramref name="height"/> in all; null when there is no room.</summary>
    private static byte[]? Padded(PostScriptInterpreter interpreter, byte[] data, int rows, int height)
    {
        long size = (long)(data.Length / rows) * height;
        if (interpreter.CheckRoom(size) != PsError.None)
        {
            return null;
        }

        byte[] padded = new byte[size];
        data.CopyTo(padded, 0);
        return padded;
    }

    /// <summary>Whether a Decode array is the one the space's samples have without any.</summary>
    private static bool IsUsualDecode(PsImage image, double[] decode)
    {
        double top = image.Space?.Family == PsColorFamily.Indexed ? (1 << image.Bits) - 1 : 1;
        for (int i = 0; i < decode.Length; i += 2)
        {
            if (decode[i] != 0 || decode[i + 1] != top)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>An inline image's dictionary, with the short keys (ISO 32000-2, tables 91 to 93).</summary>
    private static PdfDictionary Abbreviate(PdfDictionary parameters)
    {
        PdfDictionary brief = [];
        foreach ((string key, string abbreviation) in new[] { ("Width", "W"), ("Height", "H"), ("ImageMask", "IM"), ("ColorSpace", "CS"), ("BitsPerComponent", "BPC"), ("Decode", "D"), ("Interpolate", "I") })
        {
            if (parameters[key] is { } value)
            {
                brief[abbreviation] = value is PdfName { Value: var name }
                    ? PdfName.Get(name switch { "DeviceGray" => "G", "DeviceRGB" => "RGB", "DeviceCMYK" => "CMYK", _ => name })
                    : value is PdfArray array ? array.Clone() : value;
            }
        }

        return brief;
    }

    /// <summary>
    /// The rows that came as a PDF image holds them, what they mean in <paramref name="parameters"/> and the components of a
    /// pixel; null when there is no room for them. They are <paramref name="converted"/> when they became other colours, with
    /// the image's Decode already in them.
    /// </summary>
    private byte[]? Samples(PostScriptInterpreter interpreter, PsImage image, PsTransfer? transfer, PdfDictionary parameters, out int components, out bool converted)
    {
        PsColorSpace? space = image.Space;
        components = image.Components;
        converted = false;
        int rowBytes = (int)image.RowBytes(image.Components);
        byte[] data = image.Data;
        if (data.Length != (long)rowBytes * image.Rows)
        {
            data = data[..(rowBytes * image.Rows)];
        }

        if (space is null)
        {
            return data;
        }

        int bits = image.Bits;
        if (space.Cie is not null && (space.Components > 1 || bits > 8))
        {
            parameters["ColorSpace"] = SpaceObject(interpreter, space);
            parameters["BitsPerComponent"] = 8;
            parameters["Decode"] = new PdfArray { 0, 100, -128, 127, -128, 127 };
            components = 3;
            converted = true;
            return interpreter.CieSamples(image) is { } lab ? Transferred(interpreter, lab, space, transfer) : null;
        }

        if (space.Cie is not null || (space.Family == PsColorFamily.Indexed && (space.HighValue > 255 || bits > 8)))
        {
            // Few enough values to look each one up: a table of the colours of every sample.
            return Looked(interpreter, image, transfer, data, parameters, out components, out converted);
        }

        parameters["ColorSpace"] = space.Family == PsColorFamily.Indexed ? IndexedSpace(interpreter, space, transfer)
            : transfer is null ? SpaceObject(interpreter, space) : TransferSpace(interpreter, space, transfer);
        parameters["BitsPerComponent"] = bits == 12 ? 16 : bits;
        if (bits != 12)
        {
            return data;
        }

        long perRow = (long)image.Width * image.Components;
        if (interpreter.CheckRoom(perRow * 2 * image.Rows) != PsError.None)
        {
            return null;
        }

        byte[] wide = new byte[perRow * 2 * image.Rows];
        for (int y = 0; y < image.Rows; y++)
        {
            ReadOnlySpan<byte> row = data.AsSpan(y * rowBytes, rowBytes);
            for (int x = 0; x < perRow; x++)
            {
                int v = PsSamples.Get(row, x, 12);
                BinaryPrimitives.WriteUInt16BigEndian(wide.AsSpan((int)(((y * perRow) + x) * 2)), (ushort)((v << 4) | (v >> 8)));
            }
        }

        return wide;
    }

    /// <summary>
    /// A one-component image whose samples select colours PDF has no space for: CIEBasedA, or an Indexed space with more than
    /// 256 entries. Up to 8 bits become a palette, more the colours themselves.
    /// </summary>
    private byte[]? Looked(PostScriptInterpreter interpreter, PsImage image, PsTransfer? transfer, byte[] data, PdfDictionary parameters, out int components, out bool converted)
    {
        components = 1;
        converted = false;
        PsColorSpace space = image.Space!;
        PsColorSpace target = space.Family == PsColorFamily.Indexed ? space.Base! : space;
        int count = 1 << image.Bits, n = target.Cie is not null ? 3 : target.Components;
        byte[] table = new byte[count * n];
        double lo = image.Decode?[0] ?? 0, hi = image.Decode?[1] ?? (space.Family == PsColorFamily.Indexed ? count - 1 : 1);
        for (int i = 0; i < count; i++)
        {
            double v = lo + (i * (hi - lo) / (count - 1));
            WriteBytes(interpreter, target, space.Family == PsColorFamily.Indexed ? PostScriptInterpreter.IndexedColor(space, v) : [v], table.AsSpan(i * n, n), transfer);
        }

        // The table has the decoding in it.
        if (count <= 256)
        {
            parameters["ColorSpace"] = new PdfArray { PdfName.Get("Indexed"), SpaceObject(interpreter, target), count - 1, PdfString.FromBytes(table) };
            parameters["BitsPerComponent"] = image.Bits;
            parameters["Decode"] = new PdfArray { 0, count - 1 };
            return data;
        }

        long size = (long)image.Width * image.Rows * n;
        if (interpreter.CheckRoom(size) != PsError.None)
        {
            return null;
        }

        components = n;
        converted = true;
        if (target.Cie is not null)
        {
            parameters["Decode"] = new PdfArray { 0, 100, -128, 127, -128, 127 };
        }

        parameters["ColorSpace"] = SpaceObject(interpreter, target);
        parameters["BitsPerComponent"] = 8;
        byte[] colors = new byte[size];
        int rowBytes = (int)image.RowBytes(1);
        for (int y = 0; y < image.Rows; y++)
        {
            ReadOnlySpan<byte> row = data.AsSpan(y * rowBytes, rowBytes);
            Span<byte> to = colors.AsSpan(y * image.Width * n);
            for (int x = 0; x < image.Width; x++)
            {
                table.AsSpan(PsSamples.Get(row, x, image.Bits) * n, n).CopyTo(to[(x * n)..]);
            }
        }

        return colors;
    }

    /// <summary>Lab samples through the transfer functions, in place.</summary>
    private static byte[] Transferred(PostScriptInterpreter interpreter, byte[] lab, PsColorSpace space, PsTransfer? transfer)
    {
        if (transfer is null)
        {
            return lab;
        }

        interpreter.Charge(lab.Length / 8);
        double[] white = space.Cie!.WhitePoint;
        Dictionary<int, (byte, byte, byte)> seen = [];
        for (int i = 0; i + 2 < lab.Length; i += 3)
        {
            int key = (lab[i] << 16) | (lab[i + 1] << 8) | lab[i + 2];
            if (!seen.TryGetValue(key, out (byte L, byte A, byte B) color))
            {
                double fy = ((lab[i] / 2.55) + 16) / 116, fx = fy + ((lab[i + 1] - 128) / 500.0), fz = fy - ((lab[i + 2] - 128) / 200.0);
                (double x, double y, double z) = Transferred(Cube(fx) * white[0], Cube(fy) * white[1], Cube(fz) * white[2], white, transfer);
                (double l, double a, double b) = PostScriptInterpreter.XyzToLab(x, y, z, white);
                color = (PsSamples.LabByte(l, 0, 100), PsSamples.LabByte(a, -128, 127), PsSamples.LabByte(b, -128, 127));
                if (seen.Count < 1 << 16)
                {
                    seen[key] = color;
                }
            }

            (lab[i], lab[i + 1], lab[i + 2]) = color;
        }

        return lab;

        static double Cube(double f) => f > 6.0 / 29 ? f * f * f : ((116 * f) - 16) * 27 / 24389;
    }

    /// <summary>A colour's components as bytes over their ranges, Lab for a CIE-based space.</summary>
    private static void WriteBytes(PostScriptInterpreter interpreter, PsColorSpace space, double[] color, Span<byte> bytes, PsTransfer? transfer)
    {
        if (space.Cie is not null)
        {
            (double l, double a, double b) = LabOf(interpreter, space, color, transfer);
            (bytes[0], bytes[1], bytes[2]) = (PsSamples.LabByte(l, 0, 100), PsSamples.LabByte(a, -128, 127), PsSamples.LabByte(b, -128, 127));
            return;
        }

        if (transfer is not null)
        {
            color = transfer.Apply(space, color);
        }

        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = PsSamples.LabByte(color[i], 0, 1);
        }
    }

    /// <summary>The PDF Indexed space for one with up to 256 entries.</summary>
    private PdfArray IndexedSpace(PostScriptInterpreter interpreter, PsColorSpace space, PsTransfer? transfer)
    {
        PsColorSpace target = space.Base!;
        int n = target.Cie is not null ? 3 : target.Components;
        byte[] table = new byte[(space.HighValue + 1) * n];
        for (int i = 0; i <= space.HighValue; i++)
        {
            WriteBytes(interpreter, target, PostScriptInterpreter.IndexedColor(space, i), table.AsSpan(i * n, n), transfer);
        }

        return [PdfName.Get("Indexed"), SpaceObject(interpreter, target), space.HighValue, PdfString.FromBytes(table)];
    }

    /// <summary>The image XObject for samples and their parameters, made the first time they are drawn.</summary>
    private (string Name, PdfReference Image) ImageObject(PostScriptInterpreter interpreter, PsImage image, PdfDictionary parameters, byte[] data, int components, PsImage? stencil, byte[]? mask)
    {
        StringBuilder key = new();
        key.Append(image.Jpeg is not null ? 'J' : 'S').Append(Convert.ToHexString(SHA256.HashData(data)));
        foreach (PdfName entry in parameters.Keys.OrderBy(k => k.Value, StringComparer.Ordinal))
        {
            key.Append(entry.Value).Append('=').Append(ValueText(parameters[entry.Value]!)).Append(';');
        }

        if (mask is not null)
        {
            key.Append(CultureInfo.InvariantCulture, $"M{stencil!.Width}x{stencil.Height}{(stencil.Polarity ? '+' : '-')}").Append(Convert.ToHexString(SHA256.HashData(mask)));
        }

        string text = key.ToString();
        if (images.TryGetValue(text, out (string Name, PdfReference Image) made))
        {
            return made;
        }

        PdfStream stream = image.Jpeg is not null
            ? ImageEncoder.JpegStream(data, image.Width, image.Height, gray: true)
            : SampleStream(data, image.Width, (int)((PdfInteger)parameters["Height"]!).Value, components, parameters["BitsPerComponent"] is PdfInteger b ? (int)b.Value : 1);
        foreach (PdfName entry in parameters.Keys)
        {
            stream.Dictionary[entry.Value] = parameters[entry.Value] is PdfArray array ? array.Clone() : parameters[entry.Value]!;
        }

        if (mask is not null)
        {
            PdfStream explicitMask = SampleStream(mask, stencil!.Width, stencil.Height, 1, 1);
            explicitMask.Dictionary["ImageMask"] = true;
            explicitMask.Dictionary["Width"] = stencil.Width;
            explicitMask.Dictionary["Height"] = stencil.Height;
            if (stencil.Polarity)
            {
                explicitMask.Dictionary["Decode"] = new PdfArray { 1, 0 };
            }

            if (stencil.Interpolate)
            {
                explicitMask.Dictionary["Interpolate"] = true;
            }

            interpreter.Allocate(explicitMask.EncodedLength + 256, global: true);
            stream.Dictionary["Mask"] = ParentDocument.Objects.Add(explicitMask);
        }

        // Held by the document until it is written, whatever the program restores.
        interpreter.Allocate(stream.EncodedLength + 256, global: true);
        made = ("Im" + images.Count.ToString(CultureInfo.InvariantCulture), ParentDocument.Objects.Add(stream));
        images[text] = made;
        return made;
    }

    private static string ValueText(PdfObject value)
    {
        IO.ByteWriter text = new(64);
        ObjectWriter.Write(value, text);
        return Encoding.Latin1.GetString(text.ToArray());
    }

    /// <summary>A mask of the pixels a type 4 image's MaskColor picks, which are left unpainted; null when there is no room for it.</summary>
    private static byte[]? KeyMask(PostScriptInterpreter interpreter, PsImage image)
    {
        int[] key = image.MaskColor!;
        int n = image.Components, to = (image.Width + 7) / 8, from = (int)image.RowBytes(n);
        if (interpreter.CheckRoom((long)to * image.Rows) != PsError.None)
        {
            return null;
        }

        byte[] mask = new byte[(long)to * image.Rows];
        for (int y = 0; y < image.Rows; y++)
        {
            ReadOnlySpan<byte> row = image.Data.AsSpan(y * from, from);
            for (int x = 0; x < image.Width; x++)
            {
                bool picked = true;
                for (int c = 0; c < n && picked; c++)
                {
                    int v = PsSamples.Get(row, ((long)x * n) + c, image.Bits);
                    picked = v >= key[2 * c] && v <= key[(2 * c) + 1];
                }

                if (picked)
                {
                    mask[(y * to) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        interpreter.Charge(image.Data.Length / 16);
        return mask;
    }

    /// <summary>The mask's rows, those that did not come and those over missing image rows masked out; null when there is no room for them.</summary>
    private static byte[]? MaskRows(PostScriptInterpreter interpreter, PsImage image, PsImage mask)
    {
        // One bit a pixel, also when the program interleaved the mask with samples of more bits.
        long row = (mask.Width + 7L) / 8;
        int whole = image.Rows == image.Height ? mask.Rows : (int)Math.Min(mask.Rows, (long)image.Rows * mask.Height / image.Height);
        if (whole == mask.Height && mask.Data.Length == row * mask.Height)
        {
            return mask.Data;
        }

        if (row > int.MaxValue || interpreter.CheckRoom(row * mask.Height) != PsError.None)
        {
            return null;
        }

        byte[] rows = new byte[row * mask.Height];
        int came = (int)(row * whole);
        mask.Data.AsSpan(0, Math.Min(mask.Data.Length, came)).CopyTo(rows);
        rows.AsSpan(came).Fill(mask.Polarity ? (byte)0 : (byte)0xFF);
        return rows;
    }

    /// <summary>An image stream of samples in rows of whole bytes: CCITT group 4 for one bit a pixel when that is smaller, else Flate with a predictor.</summary>
    private static PdfStream SampleStream(byte[] data, int width, int height, int components, int bits)
    {
        // The predictor adds a byte to each row.
        if (bits >= 8 && data.Length + (long)height <= Array.MaxLength)
        {
            return ImageEncoder.ImageStream(data, width, height, components, PdfNull.Instance, bits);
        }

        PdfStream stream = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Filter"] = PdfName.Get("FlateDecode"),
        });
        byte[] flate = FlateFilter.Encode(data);
        if (bits == 1 && components == 1)
        {
            byte[] fax = CcittFax.Encode(data, new CcittFaxParameters { K = -1, Columns = width, Rows = height });
            if (fax.Length < flate.Length)
            {
                stream.Dictionary["Filter"] = PdfName.Get("CCITTFaxDecode");
                stream.Dictionary["DecodeParms"] = new PdfDictionary { ["K"] = -1, ["Columns"] = width, ["Rows"] = height };
                flate = fax;
            }
        }

        stream.SetEncodedBytes(flate);
        return stream;
    }
}
