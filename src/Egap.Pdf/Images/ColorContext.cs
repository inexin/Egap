using System.Runtime.CompilerServices;

using Egami.Colors;

namespace Egap.Pdf.Images;

/// <summary>
/// How colour spaces turn into sRGB (Phase 4 design Q7): the profiles device spaces stand for (an output intent's, or a
/// CMYK profile the caller gives, else FOGRA39 for CMYK), the rendering intent with black point compensation for relative colorimetric as Acrobat
/// does, and the ICC profiles and transforms read so far, shared by every colour space made with this context.
/// </summary>
internal sealed class ColorContext
{
    private readonly Shared shared;

    public ColorContext()
    {
        shared = new Shared();
    }

    /// <summary>A context shared by every DeviceCMYK space that goes through FOGRA39, so its transforms are made once; it holds nothing else.</summary>
    public static ColorContext Plain { get; } = new();

    private ColorContext(ColorContext other, RenderingIntent intent)
    {
        shared = other.shared;
        Gray = other.Gray;
        Rgb = other.Rgb;
        Cmyk = other.Cmyk;
        DefaultCmyk = other.DefaultCmyk;
        Intent = intent;
    }

    /// <summary>The profile DeviceGray stands for; null for gray as it is.</summary>
    public ColorProfile? Gray { get; init; }

    /// <summary>The profile DeviceRGB stands for; null for sRGB.</summary>
    public ColorProfile? Rgb { get; init; }

    /// <summary>The profile DeviceCMYK stands for, from an output intent or the caller; null for <see cref="DefaultCmyk"/>.</summary>
    public ColorProfile? Cmyk { get; init; }

    /// <summary>The profile DeviceCMYK goes through when <see cref="Cmyk"/> is null: FOGRA39 unless the caller picks another.</summary>
    public ColorProfile DefaultCmyk { get; init; } = ColorProfile.Fogra39;

    public RenderingIntent Intent { get; private init; } = RenderingIntent.RelativeColorimetric;

    /// <summary>The same profiles and caches with another rendering intent.</summary>
    public ColorContext WithIntent(RenderingIntent intent)
    {
        return intent == Intent ? this : new ColorContext(this, intent);
    }

    /// <summary>The rendering intent a PDF name gives (8.6.5.8); relative colorimetric for an unknown one, as the spec says.</summary>
    public static RenderingIntent IntentOf(PdfName? name)
    {
        return name?.Value switch
        {
            "Perceptual" => RenderingIntent.Perceptual,
            "Saturation" => RenderingIntent.Saturation,
            "AbsoluteColorimetric" => RenderingIntent.AbsoluteColorimetric,
            _ => RenderingIntent.RelativeColorimetric,
        };
    }

    /// <summary>An ICCBased stream's profile, read once; null when Egami cannot read it.</summary>
    public ColorProfile? Profile(PdfStream stream)
    {
        return shared.Profiles.GetValue(stream, s =>
        {
            try
            {
                return ColorProfile.FromIcc(s.GetDecodedBytes());
            }
            catch (Exception e) when (e is Egami.EgamiException or ArgumentException or InvalidDataException or PdfException)
            {
                return null;
            }
        });
    }

    /// <summary>The transform from a profile to sRGB at this context's intent, made once per profile and intent.</summary>
    public ColorTransform Transform(ColorProfile profile)
    {
        lock (shared.Transforms)
        {
            if (!shared.Transforms.TryGetValue((profile, Intent), out ColorTransform? transform))
            {
                transform = Between(profile, ColorProfile.Srgb, Intent);
                shared.Transforms[(profile, Intent)] = transform;
            }

            return transform;
        }
    }

    /// <summary>
    /// A transform between two profiles, relative colorimetric with black point compensation where their tables allow it.
    /// Compensation reads a profile both ways, which one that only converts from itself cannot.
    /// </summary>
    public static ColorTransform Between(ColorProfile from, ColorProfile to, RenderingIntent intent)
    {
        if (intent == RenderingIntent.RelativeColorimetric)
        {
            try
            {
                return ColorTransform.Create(from, to, new ColorTransformOptions { Intent = intent, BlackPointCompensation = true });
            }
            catch (Egami.UnsupportedFormatException)
            {
                // Converted without compensation below.
            }
        }

        return ColorTransform.Create(from, to, new ColorTransformOptions { Intent = intent });
    }

    /// <summary>
    /// The context a document's output intent gives (14.11.5): its destination profile stands for the device space with as
    /// many components. Without one, or when <paramref name="useOutputIntent"/> is false, device spaces are as they are and
    /// DeviceCMYK goes through <paramref name="defaultCmyk"/>, FOGRA39 when null.
    /// </summary>
    public static ColorContext ForDocument(PdfDocument document, bool useOutputIntent, ColorProfile? defaultCmyk = null)
    {
        ColorProfile fallback = defaultCmyk ?? ColorProfile.Fogra39;
        if (!useOutputIntent)
        {
            return new ColorContext { DefaultCmyk = fallback };
        }

        ColorContext probe = new();
        foreach (PdfObject item in document.Catalog.Get<PdfArray>("OutputIntents") ?? [])
        {
            // The profile's own colour model says which device space it stands for; one whose stream says otherwise, or
            // with more inks than a device space has, is not used.
            if (item.Resolve() is PdfDictionary intent && intent.Get("DestOutputProfile")?.Resolve() is PdfStream stream && probe.Profile(stream) is ColorProfile profile
                && profile.Model != ColorModel.NColor && (stream.Dictionary.GetInt("N") ?? profile.ChannelCount) == profile.ChannelCount)
            {
                return profile.ChannelCount switch
                {
                    1 => new ColorContext { Gray = profile, DefaultCmyk = fallback },
                    4 => new ColorContext { Cmyk = profile, DefaultCmyk = fallback },
                    _ => new ColorContext { Rgb = profile, DefaultCmyk = fallback },
                };
            }
        }

        return new ColorContext { DefaultCmyk = fallback };
    }

    private sealed class Shared
    {
        public ConditionalWeakTable<PdfStream, ColorProfile?> Profiles { get; } = [];

        public Dictionary<(ColorProfile, RenderingIntent), ColorTransform> Transforms { get; } = [];
    }
}
