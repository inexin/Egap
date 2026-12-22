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
    float Opacity)
{
    /// <summary>Whether a radial gradient's origin is outside its ellipse, so that it leaves part of the plane uncovered.</summary>
    public bool Cone => Radial && Vector2.Distance(From, To) >= Radius;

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
    public static GradientStop[] Prepare(List<(float Offset, RgbaF32 Color)> stops)
    {
        List<(float Offset, RgbaF32 Color)> sorted = [.. stops.OrderBy(s => s.Offset)];
        List<GradientStop> kept = [];
        if (!sorted.Exists(s => s.Offset == 0))
        {
            kept.Add(new GradientStop(0, At(sorted, 0)));
        }

        for (int i = 0; i < sorted.Count; i++)
        {
            float offset = sorted[i].Offset;
            if (offset is < 0 or > 1 || (i > 0 && i + 1 < sorted.Count && sorted[i - 1].Offset == offset && sorted[i + 1].Offset == offset))
            {
                continue;
            }

            kept.Add(new GradientStop(offset, sorted[i].Color));
        }

        if (!sorted.Exists(s => s.Offset == 1))
        {
            kept.Add(new GradientStop(1, At(sorted, 1)));
        }

        return [.. kept];
    }

    /// <summary>The colour at an offset that no stop has, between the stops around it or that of the nearest.</summary>
    private static RgbaF32 At(List<(float Offset, RgbaF32 Color)> sorted, float offset)
    {
        int above = sorted.FindIndex(s => s.Offset > offset);
        if (above <= 0)
        {
            return sorted[above < 0 ? sorted.Count - 1 : 0].Color;
        }

        (float low, RgbaF32 a) = sorted[above - 1];
        (float high, RgbaF32 b) = sorted[above];
        float f = (offset - low) / (high - low);
        return new RgbaF32(a.R + ((b.R - a.R) * f), a.G + ((b.G - a.G) * f), a.B + ((b.B - a.B) * f), a.A + ((b.A - a.A) * f));
    }
}
