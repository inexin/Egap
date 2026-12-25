using System.Buffers.Binary;
using System.Globalization;
using System.Text;

using Egami;
using Egami.Colors;
using Egami.Pixels;

using Egap.Pdf.Images;

namespace Egap.Pdf.Xps;

/// <summary>
/// A colour: how it looks in sRGB, with its alpha, and the components to write when it is kept in a colour space of its own.
/// </summary>
internal sealed record XpsColor(RgbaF32 Shown, PdfInk? Ink = null);

/// <summary>
/// ContextColor colours and their ICC profiles (ECMA-388 15), kept as written: a gray, RGB or CMYK profile as an ICCBased
/// space, a named colour as a Separation or DeviceN space of its name, and a profile of two to eight channels as a DeviceN
/// space whose tint transform is the profile sampled. Each profile is read once, however many colours use it.
/// </summary>
internal sealed class XpsInks(XpsConverter converter)
{
    /// <summary>
    /// Each profile part read: what it came to, and whether, being of no use, a colour of several channels is read by its
    /// first alone.
    /// </summary>
    private readonly Dictionary<string, (Profile? Profile, bool FirstAlone)> profiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A colour of the markup in <paramref name="part"/> (15.2); null when the text is not a colour.</summary>
    public XpsColor? Read(string part, string text)
    {
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        if (!value.StartsWith("ContextColor ", StringComparison.Ordinal))
        {
            return XpsColors.Parse(text) is { } plain ? new XpsColor(plain) : null;
        }

        // ContextColor ProfileURI Alpha,Channel0,...
        string rest = value["ContextColor ".Length..].Trim().ToString();
        int space = rest.AsSpan().IndexOfAny(' ', '\t', '\n');
        if (space < 0)
        {
            return null;
        }

        string[] tokens = rest[space..].Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 2 or > 33)
        {
            return null;
        }

        float[] numbers = new float[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!XpsValues.TryNumber(tokens[i], out double number))
            {
                return null;
            }

            numbers[i] = (float)Math.Clamp(number, 0, 1);
        }

        float alpha = numbers[0];
        float[] channels = numbers[1..];
        (Profile? found, bool firstAlone) = Load(part, rest[..space]);
        if (found is { } profile && profile.Channels == channels.Length)
        {
            RgbaF32 shown = profile.Show(channels);
            return new XpsColor(new RgbaF32(shown.R, shown.G, shown.B, alpha), new PdfInk(profile.Space, [.. channels.Select(c => (double)c)]));
        }

        converter.Warn(PdfWarningCode.XpsFeatureIgnored, "A colour profile is missing or cannot be used; its colours are read by their number of channels.");

        // Of named colours and of two or three n-channel ones, the first alone is read, as gray (15.2).
        if (channels.Length > 1 && firstAlone)
        {
            channels = channels[..1];
        }

        return Fallback(channels, alpha);
    }

    /// <summary>The ICCBased space of a picture's profile with so many components; null when it is not one.</summary>
    public PdfReference? PictureSpace(string part, string reference, int components) =>
        Load(part, reference).Profile is { IccBased: true } profile && profile.Channels == components ? profile.Space : null;

    /// <summary>The ICCBased space of a profile embedded in a picture, with so many components; null when it is not one.</summary>
    public PdfArray? EmbeddedSpace(ReadOnlyMemory<byte> icc, int components) =>
        icc.Length >= 132 && Signature(icc.Span, 16) is var space && space == components switch { 1 => "GRAY", 3 => "RGB ", _ => "CMYK" }
            ? ImageEncoder.IccBased(converter.Pdf, icc, components)
            : null;

    /// <summary>With no usable profile, what the number of channels says (15.2).</summary>
    private static XpsColor? Fallback(float[] channels, float alpha)
    {
        switch (channels.Length)
        {
            case 3:
                return new XpsColor(new RgbaF32(XpsColors.Gamma(channels[0]), XpsColors.Gamma(channels[1]), XpsColors.Gamma(channels[2]), alpha));
            case >= 4:
                float white = 1 - channels[3];
                return new XpsColor(
                    new RgbaF32((1 - channels[0]) * white, (1 - channels[1]) * white, (1 - channels[2]) * white, alpha),
                    new PdfInk(PdfName.Get("DeviceCMYK"), [channels[0], channels[1], channels[2], channels[3]]));
            case >= 1:
                return new XpsColor(new RgbaF32(channels[0], channels[0], channels[0], alpha));
            default:
                return null;
        }
    }

    private (Profile? Profile, bool FirstAlone) Load(string part, string reference)
    {
        string name = XpsPackage.Resolve(part, reference);
        if (profiles.TryGetValue(name, out (Profile?, bool) known))
        {
            return known;
        }

        Profile? profile = null;
        bool firstAlone = false;
        if (converter.Package.Read(name) is { Length: >= 132 } data)
        {
            firstAlone = Signature(data, 12) == "nmcl" || Signature(data, 16) is "2CLR" or "3CLR";
            try
            {
                profile = Signature(data, 12) == "nmcl" ? Named(data) : Device(data);
            }
            catch (Exception e) when (e is EgamiException or ArgumentException or NotSupportedException or InvalidDataException)
            {
                profile = null;
            }
        }

        return profiles[name] = (profile, firstAlone);
    }

    private static string Signature(ReadOnlySpan<byte> icc, int at) => Encoding.Latin1.GetString(icc.Slice(at, 4));

    /// <summary>A profile of a device's colours.</summary>
    private Profile? Device(byte[] data)
    {
        ColorProfile icc = ColorProfile.FromIcc(data);
        // Relative colorimetric, the intent of profile colours that name none (ECMA-388 15.6).
        ColorTransformOptions intent = new() { Intent = RenderingIntent.RelativeColorimetric };
        ColorTransform transform = ColorTransform.Create(icc, ColorProfile.Srgb, intent, EgamiContext.Default);
        int channels = transform.InputChannels;
        if (channels is < 1 or > 8 || transform.OutputChannels != 3)
        {
            return null;
        }

        RgbaF32 Show(ReadOnlySpan<float> values)
        {
            Span<float> rgb = stackalloc float[3];
            transform.Apply(values, rgb);
            return new RgbaF32(Math.Clamp(rgb[0], 0, 1), Math.Clamp(rgb[1], 0, 1), Math.Clamp(rgb[2], 0, 1), 1);
        }

        string space = Signature(data, 16);
        if (space == "GRAY" && channels == 1)
        {
            // A named colour's profile runs from paper to its ink (15.2.6); a gray one from black to white.
            RgbaF32 none = Show([0]), full = Show([1]);
            if (none.R + none.G + none.B > 2.7f && Math.Max(full.R, Math.Max(full.G, full.B)) - Math.Min(full.R, Math.Min(full.G, full.B)) > 0.05f)
            {
                PdfArray separation = [PdfName.Get("Separation"), Colorant(icc.Name, 0), PdfName.Get("DeviceRGB"), Sampled(1, 256, Show)];
                return new Profile(1, converter.Pdf.Objects.Add(separation), false, Show);
            }

            return Based(data, 1, Show);
        }

        if ((space == "RGB " && channels == 3) || (space == "CMYK" && channels == 4))
        {
            return Based(data, channels, Show);
        }

        if (!space.EndsWith("CLR", StringComparison.Ordinal))
        {
            return null;
        }

        PdfArray names = [];
        HashSet<string> used = new(StringComparer.Ordinal);
        for (int i = 0; i < channels; i++)
        {
            // A side given an empty name among named ones is one that is not used (MS XPS 8.1.16).
            string? given = icc.ColorantNames is { } all && i < all.Count ? all[i] : null;
            if (given is { Length: 0 } && icc.ColorantNames!.Any(n => n.Length > 0))
            {
                names.Add(PdfName.Get("None"));
                continue;
            }

            PdfName colorant = Colorant(given, i);
            names.Add(used.Add(colorant.Value) ? colorant : Colorant(null, i));
        }

        // Fewer points a side the more sides there are: the table stays under 7,000 colours.
        int points = channels switch { <= 2 => 17, 3 => 9, 4 => 7, 5 => 5, 6 => 4, _ => 3 };
        PdfArray deviceN = [PdfName.Get("DeviceN"), names, PdfName.Get("DeviceRGB"), Sampled(channels, points, Show)];
        return new Profile(channels, converter.Pdf.Objects.Add(deviceN), false, Show);
    }

    private Profile Based(byte[] data, int channels, Look show)
    {
        PdfArray space = ImageEncoder.IccBased(converter.Pdf, data, channels);
        return new Profile(channels, converter.Pdf.Objects.Add(space), true, show);
    }

    private static PdfName Colorant(string? name, int index)
    {
        string clean = new([.. (name ?? "").Where(c => !char.IsControl(c)).Take(127)]);
        clean = clean.Trim();
        return PdfName.Get(clean is "" or "All" or "None" ? string.Create(CultureInfo.InvariantCulture, $"Colorant{index + 1}") : clean);
    }

    /// <summary>A function from <paramref name="channels"/> tints to sRGB, sampled at <paramref name="points"/> a side.</summary>
    private PdfReference Sampled(int channels, int points, Look show)
    {
        int count = 1;
        for (int i = 0; i < channels; i++)
        {
            count *= points;
        }

        byte[] samples = new byte[count * 3];
        Span<float> at = stackalloc float[channels];
        for (int i = 0; i < count; i++)
        {
            // The first input runs fastest.
            for (int c = 0, rest = i; c < channels; c++, rest /= points)
            {
                at[c] = (rest % points) / (float)(points - 1);
            }

            RgbaF32 color = show(at);
            samples[3 * i] = (byte)Math.Round(color.R * 255);
            samples[(3 * i) + 1] = (byte)Math.Round(color.G * 255);
            samples[(3 * i) + 2] = (byte)Math.Round(color.B * 255);
        }

        PdfStream function = new(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(0),
            ["Domain"] = new PdfArray(Enumerable.Range(0, channels).SelectMany(_ => new PdfObject[] { new PdfInteger(0), new PdfInteger(1) })),
            ["Range"] = new PdfArray([new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1)]),
            ["Size"] = new PdfArray(Enumerable.Range(0, channels).Select(_ => (PdfObject)new PdfInteger(points))),
            ["BitsPerSample"] = new PdfInteger(8),
        });
        function.SetDecodedBytes(samples);
        return converter.Pdf.Objects.Add(function);
    }

    /// <summary>
    /// A named colour profile (ICC.1 namedColor2): one to eight inks, a tint of each, written as a Separation or DeviceN
    /// space of their names so that a press can give each its own plate.
    /// </summary>
    private Profile? Named(byte[] data)
    {
        if (Tag(data, "ncl2") is not { Length: >= 84 } tag)
        {
            return null;
        }

        uint count = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(12)), device = BinaryPrimitives.ReadUInt32BigEndian(tag.AsSpan(16));
        long size = 32 + 6 + (2L * device);
        if (count is < 1 or > 8 || device > 16 || tag.Length < 84 + (count * size))
        {
            return null;
        }

        bool lab = Signature(data, 20) == "Lab ";
        string prefix = Text(tag.AsSpan(20, 32)), suffix = Text(tag.AsSpan(52, 32));
        PdfArray names = [];
        double[][] labs = new double[count][];
        RgbaF32[] inks = new RgbaF32[count];
        HashSet<string> used = new(StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = tag.AsSpan(84 + (int)(i * size), (int)size);
            PdfName colorant = Colorant(prefix + Text(entry[..32]) + suffix, i);
            names.Add(used.Add(colorant.Value) ? colorant : Colorant(null, i));
            ushort a = BinaryPrimitives.ReadUInt16BigEndian(entry[32..]), b = BinaryPrimitives.ReadUInt16BigEndian(entry[34..]), c = BinaryPrimitives.ReadUInt16BigEndian(entry[36..]);

            // namedColor2 keeps Lab in the older 16-bit encoding, and XYZ as u1Fixed15.
            double[] pcs = lab
                ? [Math.Min(a * 100.0 / 0xFF00, 100), Math.Clamp((b / 256.0) - 128, -128, 127), Math.Clamp((c / 256.0) - 128, -128, 127)]
                : ToLab(a / 32768.0, b / 32768.0, c / 32768.0);
            labs[i] = pcs;
            inks[i] = ToSrgb(pcs);
        }

        // Inks over one another, as filters are.
        RgbaF32 Show(ReadOnlySpan<float> tints)
        {
            float r = 1, g = 1, b = 1;
            for (int i = 0; i < inks.Length; i++)
            {
                r *= 1 - (tints[i] * (1 - inks[i].R));
                g *= 1 - (tints[i] * (1 - inks[i].G));
                b *= 1 - (tints[i] * (1 - inks[i].B));
            }

            return new RgbaF32(r, g, b, 1);
        }

        PdfArray space;
        if (count == 1)
        {
            PdfArray alternate = [PdfName.Get("Lab"), new PdfDictionary
            {
                ["WhitePoint"] = new PdfArray([new PdfReal(0.9642), new PdfInteger(1), new PdfReal(0.8249)]),
                ["Range"] = new PdfArray([new PdfInteger(-128), new PdfInteger(127), new PdfInteger(-128), new PdfInteger(127)]),
            }];
            PdfDictionary tint = new()
            {
                ["FunctionType"] = new PdfInteger(2),
                ["Domain"] = new PdfArray([new PdfInteger(0), new PdfInteger(1)]),
                ["C0"] = new PdfArray([new PdfInteger(100), new PdfInteger(0), new PdfInteger(0)]),
                ["C1"] = new PdfArray(labs[0].Select(v => (PdfObject)new PdfReal(Math.Round(v, 4)))),
                ["N"] = new PdfInteger(1),
            };
            space = [PdfName.Get("Separation"), names[0], alternate, tint];
        }
        else
        {
            space = [PdfName.Get("DeviceN"), names, PdfName.Get("DeviceRGB"), Calculator(inks)];
        }

        return new Profile((int)count, converter.Pdf.Objects.Add(space), false, Show);
    }

    /// <summary>The PostScript calculator function for <see cref="Named"/>'s way of laying inks over one another.</summary>
    private PdfReference Calculator(RgbaF32[] inks)
    {
        int n = inks.Length;
        StringBuilder code = new("{ 1 1 1");
        for (int i = 0; i < n; i++)
        {
            string r = Number(1 - inks[i].R), g = Number(1 - inks[i].G), b = Number(1 - inks[i].B);
            code.Append(CultureInfo.InvariantCulture, $" {n + 2 - i} index dup {r} mul 1 exch sub 5 -1 roll mul 4 1 roll dup {g} mul 1 exch sub 4 -1 roll mul 3 1 roll {b} mul 1 exch sub mul");
        }

        code.Append(CultureInfo.InvariantCulture, $" {n + 3} 3 roll").Insert(code.Length, " pop", n).Append(" }");
        PdfStream function = new(new PdfDictionary
        {
            ["FunctionType"] = new PdfInteger(4),
            ["Domain"] = new PdfArray(Enumerable.Range(0, n).SelectMany(_ => new PdfObject[] { new PdfInteger(0), new PdfInteger(1) })),
            ["Range"] = new PdfArray([new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1), new PdfInteger(0), new PdfInteger(1)]),
        });
        function.SetDecodedBytes(Encoding.ASCII.GetBytes(code.ToString()));
        return converter.Pdf.Objects.Add(function);

        static string Number(float value) => Math.Clamp(value, 0, 1).ToString("0.#####", CultureInfo.InvariantCulture);
    }

    private static string Text(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
    }

    private static byte[]? Tag(byte[] data, string name)
    {
        uint count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(128));
        for (int i = 0; i < Math.Min(count, 1000) && 132 + (12 * (i + 1)) <= data.Length; i++)
        {
            int at = 132 + (12 * i);
            if (Signature(data, at) != name)
            {
                continue;
            }

            uint offset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 4)), length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + 8));
            return (long)offset + length <= data.Length ? data[(int)offset..(int)(offset + length)] : null;
        }

        return null;
    }

    private static double[] ToLab(double x, double y, double z)
    {
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : ((24389.0 / 27 * t) + 16) / 116;
        double fx = F(x / 0.9642), fy = F(y), fz = F(z / 0.8249);
        return [Math.Clamp((116 * fy) - 16, 0, 100), Math.Clamp(500 * (fx - fy), -128, 127), Math.Clamp(200 * (fy - fz), -128, 127)];
    }

    /// <summary>A Lab colour under D50 as sRGB, adapted to D65 by Bradford's matrix.</summary>
    private static RgbaF32 ToSrgb(double[] lab)
    {
        static double F(double t) => t > 6.0 / 29 ? t * t * t : (116 * t - 16) * 27 / 24389;
        double fy = (lab[0] + 16) / 116;
        double x = 0.9642 * F(fy + (lab[1] / 500)), y = F(fy), z = 0.8249 * F(fy - (lab[2] / 200));
        return new RgbaF32(
            XpsColors.Gamma((3.1338561 * x) - (1.6168667 * y) - (0.4906146 * z)),
            XpsColors.Gamma((-0.9787684 * x) + (1.9161415 * y) + (0.0334540 * z)),
            XpsColors.Gamma((0.0719453 * x) - (0.2289914 * y) + (1.4052427 * z)),
            1);
    }

    /// <summary>How a profile's channels look in sRGB.</summary>
    private delegate RgbaF32 Look(ReadOnlySpan<float> channels);

    private sealed record Profile(int Channels, PdfReference Space, bool IccBased, Look Show);
}
