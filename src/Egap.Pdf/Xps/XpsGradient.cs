using System.Numerics;

using Egami;
using Egami.Drawing;
using Egami.Pixels;

namespace Egap.Pdf.Xps;

/// <summary>
/// A linear or radial gradient brush (ECMA-388 13.5 to 13.8), its stops pre-processed as 18.3.1.1 says. A radial one is in
/// the space where its ellipse is a circle, which <see cref="Transform"/> takes back to the element's.
/// </summary>
internal sealed record XpsGradient(
    bool Radial,
    Vector2 From,
    Vector2 To,
    float Radius,
    GradientStop[] Stops,
    TileMode Spread,
    bool LinearLight,
    Matrix3x2 Transform,
    float Opacity,
    PdfGradientInk? Ink = null)
{
    /// <summary>Whether a radial gradient's origin is outside its ellipse, so that it leaves part of the plane uncovered.</summary>
    public bool Cone => Radial && Vector2.Distance(From, To) >= Radius;

    /// <summary>The stops' inks in the order <see cref="Paint"/> writes the stops.</summary>
    public PdfGradientInk? PaintInk => Ink is not null && Cone ? Ink with { Stops = [.. Ink.Stops.Reverse()] } : Ink;

    /// <summary>The paint of the gradient at an element's opacity.</summary>
    public Gradient Paint(float opacity)
    {
        GradientInterpolation interpolation = LinearLight ? GradientInterpolation.LinearSrgb : GradientInterpolation.Encoded;
        if (!Radial)
        {
            return new LinearGradient(From, To, Stops) { Tile = Spread, Interpolation = interpolation, Premultiplied = false, LocalMatrix = Transform, Opacity = Opacity * opacity };
        }

        // A point in the cone of an outside origin lies on two ellipses and takes the smaller one's colour (18.3.3); PDF takes
        // the later circle, so there the gradient runs from the ellipse to the origin, its stops turned about.
        ConicalGradient radial = Cone
            ? new ConicalGradient(To, Radius, From, 0, [.. Stops.Reverse().Select(s => new GradientStop(1 - s.Offset, s.Color))])
            : new ConicalGradient(From, 0, To, Radius, Stops);
        return radial with { Tile = Spread, Interpolation = interpolation, Premultiplied = false, LocalMatrix = Transform, Opacity = Opacity * opacity };
    }

    /// <summary>The same gradient as an opacity mask: its alpha as gray, which a luminosity mask reads.</summary>
    public XpsGradient AsMask(float opacity) => this with
    {
        Stops = [.. Stops.Select(s => (s.Color.A * Opacity * opacity) is var a ? new GradientStop(s.Offset, new RgbaF32(a, a, a, 1)) : default)],
        LinearLight = false,
        Opacity = 1,
        Ink = null,
    };

    /// <summary>The stops' plain average, for a gradient with no room or length to run.</summary>
    public RgbaF32 Average()
    {
        Vector4 sum = default;
        foreach (GradientStop stop in Stops)
        {
            sum += new Vector4(stop.Color.R, stop.Color.G, stop.Color.B, stop.Color.A);
        }

        sum /= Stops.Length;
        return new RgbaF32(sum.X, sum.Y, sum.Z, sum.W);
    }

    /// <summary>
    /// The stops in order within 0 to 1 (ECMA-388 18.3.1.1): sorted keeping the order of equal offsets, only the first and
    /// last of more than two at one offset, and an end that no stop has taken or interpolated from what lies around it.
    /// </summary>
    public static (GradientStop[] Stops, PdfGradientInk? Ink) Prepare(List<(float Offset, XpsColor Color)> stops, bool linear = false)
    {
        // Inks are kept when every stop is in one colour space; a mixture is blended in sRGB (15.5), and so is a blend in
        // linear light, which inks have no such thing as.
        PdfInk? first = stops[0].Color.Ink;
        bool inks = !linear && first is not null && stops.TrueForAll(s => s.Color.Ink is { } ink && ink.Space.Equals(first.Space));

        List<(float Offset, XpsColor Color)> sorted = [.. stops.OrderBy(s => s.Offset)];
        List<(float Offset, XpsColor Color)> kept = [];
        if (!sorted.Exists(s => s.Offset == 0))
        {
            kept.Add((0, At(sorted, 0, inks, linear)));
        }

        for (int i = 0; i < sorted.Count; i++)
        {
            float offset = sorted[i].Offset;
            if (offset is < 0 or > 1 || (i > 0 && i + 1 < sorted.Count && sorted[i - 1].Offset == offset && sorted[i + 1].Offset == offset))
            {
                continue;
            }

            kept.Add(sorted[i]);
        }

        if (!sorted.Exists(s => s.Offset == 1))
        {
            kept.Add((1, At(sorted, 1, inks, linear)));
        }

        return (
            [.. kept.Select(s => new GradientStop(s.Offset, s.Color.Shown))],
            inks ? new PdfGradientInk(first!.Space, [.. kept.Select(s => s.Color.Ink!.Components)]) : null);
    }

    /// <summary>The colour at an offset that no stop has, between the stops around it or that of the nearest.</summary>
    private static XpsColor At(List<(float Offset, XpsColor Color)> sorted, float offset, bool inks, bool linear)
    {
        int above = sorted.FindIndex(s => s.Offset > offset);
        if (above <= 0)
        {
            return sorted[above < 0 ? sorted.Count - 1 : 0].Color;
        }

        (float low, XpsColor from) = sorted[above - 1];
        (float high, XpsColor to) = sorted[above];
        float f = (offset - low) / (high - low);
        RgbaF32 a = from.Shown, b = to.Shown;
        float Blend(float x, float y) => linear ? XpsColors.Gamma(XpsColors.Linear(x) + ((XpsColors.Linear(y) - XpsColors.Linear(x)) * f)) : x + ((y - x) * f);
        return new XpsColor(
            new RgbaF32(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B), a.A + ((b.A - a.A) * f)),
            inks ? from.Ink! with { Components = [.. from.Ink!.Components.Select((v, i) => v + ((to.Ink!.Components[i] - v) * f))] } : null);
    }
}
