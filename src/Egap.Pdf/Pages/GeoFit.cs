using Egami.Metadata;

namespace Egap.Pdf;

/// <summary>
/// A viewport's registration fitted for conversion (ISO 32000-2, 12.10.3): the registration points' latitudes and longitudes
/// projected into the coordinate reference system, when Egami projects it, and an affine map from user space to those model
/// coordinates fitted by least squares. Without a projection the fit is to longitude and latitude themselves.
/// </summary>
internal sealed class GeoFit
{
    private readonly PdfMatrix toPage;

    private GeoFit(PdfMatrix userToModel, PdfMatrix toPage, GeoReference? projection)
    {
        UserToModel = userToModel;
        this.toPage = toPage;
        Projection = projection;
    }

    /// <summary>The fitted map from user space to model coordinates (x easting or longitude, y northing or latitude).</summary>
    public PdfMatrix UserToModel { get; }

    /// <summary>The reference that projects latitude and longitude, or null when the fit is in latitude and longitude.</summary>
    public GeoReference? Projection { get; }

    /// <summary>The fit of points in user space to their latitudes and longitudes; null with fewer than three usable points.</summary>
    public static GeoFit? Build(IReadOnlyList<PdfPoint> user, IReadOnlyList<GeoLatLong> geo, int? epsg)
    {
        int count = Math.Min(user.Count, geo.Count);
        GeoReference? projection = null;
        if (epsg is int code and > 0 and <= ushort.MaxValue and not 32767)
        {
            GeoReference candidate = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(code));
            projection = candidate.SupportsLatLong ? candidate : null;
        }

        List<PdfPoint> from = new(count), to = new(count);
        for (int i = 0; i < count; i++)
        {
            GeoLatLong point = geo[i];
            if (!double.IsFinite(point.Latitude) || !double.IsFinite(point.Longitude) || Math.Abs(point.Latitude) > 90
                || !double.IsFinite(user[i].X) || !double.IsFinite(user[i].Y))
            {
                continue;
            }

            if (projection is not null && projection.FromLatLong(point.Latitude, point.Longitude) is { } model)
            {
                to.Add(new PdfPoint(model.X, model.Y));
            }
            else if (projection is null)
            {
                to.Add(new PdfPoint(point.Longitude, point.Latitude));
            }
            else
            {
                continue;
            }

            from.Add(user[i]);
        }

        if (Affine(from, to) is not PdfMatrix matrix || !matrix.TryInvert(out PdfMatrix inverse))
        {
            return null;
        }

        return new GeoFit(matrix, inverse, projection);
    }

    public GeoLatLong? ToLatLong(double x, double y)
    {
        PdfPoint model = UserToModel.Transform(new PdfPoint(x, y));
        if (Projection is null)
        {
            return double.IsFinite(model.Y) && double.IsFinite(model.X) ? new GeoLatLong(model.Y, model.X) : null;
        }

        return double.IsFinite(model.X) && double.IsFinite(model.Y) ? Projection.ToLatLong(new GeoPoint(model.X, model.Y)) : null;
    }

    public PdfPoint? ToPage(double latitude, double longitude)
    {
        PdfPoint model;
        if (Projection is null)
        {
            model = new PdfPoint(longitude, latitude);
        }
        else if (Projection.FromLatLong(latitude, longitude) is { } projected)
        {
            model = new PdfPoint(projected.X, projected.Y);
        }
        else
        {
            return null;
        }

        return toPage.Transform(model);
    }

    /// <summary>
    /// The least-squares affine map taking each <paramref name="from"/> point to its <paramref name="to"/> point, exact for
    /// three points and for any number on one affine map; null with fewer than three points or all on one line.
    /// </summary>
    internal static PdfMatrix? Affine(IReadOnlyList<PdfPoint> from, IReadOnlyList<PdfPoint> to)
    {
        int n = from.Count;
        if (n < 3)
        {
            return null;
        }

        // Centred on the means, the 3 by 3 normal equations split into the translation and a 2 by 2 system.
        double mx = 0, my = 0, mu = 0, mv = 0;
        for (int i = 0; i < n; i++)
        {
            mx += from[i].X;
            my += from[i].Y;
            mu += to[i].X;
            mv += to[i].Y;
        }

        (mx, my, mu, mv) = (mx / n, my / n, mu / n, mv / n);
        double sxx = 0, sxy = 0, syy = 0, sxu = 0, syu = 0, sxv = 0, syv = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = from[i].X - mx, dy = from[i].Y - my, du = to[i].X - mu, dv = to[i].Y - mv;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
            sxu += dx * du;
            syu += dy * du;
            sxv += dx * dv;
            syv += dy * dv;
        }

        double det = (sxx * syy) - (sxy * sxy);
        if (!(Math.Abs(det) > 1e-12 * Math.Max(1, sxx * syy)) || !double.IsFinite(det))
        {
            return null;
        }

        double a = ((syy * sxu) - (sxy * syu)) / det, c = ((sxx * syu) - (sxy * sxu)) / det;
        double b = ((syy * sxv) - (sxy * syv)) / det, d = ((sxx * syv) - (sxy * sxv)) / det;
        PdfMatrix matrix = new(a, b, c, d, mu - (a * mx) - (c * my), mv - (b * mx) - (d * my));
        return double.IsFinite(matrix.A) && double.IsFinite(matrix.B) && double.IsFinite(matrix.C) && double.IsFinite(matrix.D)
            && double.IsFinite(matrix.E) && double.IsFinite(matrix.F) ? matrix : null;
    }
}

/// <summary>Reads the EPSG code a WKT names for the whole system: its top-level <c>AUTHORITY["EPSG", "code"]</c> (WKT1) or <c>ID["EPSG", code]</c> (WKT2).</summary>
internal static class GeoWkt
{
    /// <summary>The most characters of WKT read.</summary>
    private const int MaxLength = 1 << 16;

    public static int? Epsg(string? wkt)
    {
        if (string.IsNullOrEmpty(wkt) || wkt.Length > MaxLength)
        {
            return null;
        }

        int depth = 0;
        bool quoted = false;
        for (int i = 0; i < wkt.Length; i++)
        {
            char c = wkt[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (quoted)
            {
                continue;
            }
            else if (c is '[' or '(')
            {
                depth++;
            }
            else if (c is ']' or ')')
            {
                depth--;
            }
            else if (depth == 1 && (Keyword(wkt, i, "AUTHORITY") || Keyword(wkt, i, "ID")))
            {
                int open = wkt.IndexOfAny(['[', '('], i);
                if (open < 0)
                {
                    return null;
                }

                int close = wkt.IndexOfAny([']', ')'], open);
                if (close < 0)
                {
                    return null;
                }

                string[] parts = wkt[(open + 1)..close].Split(',');
                if (parts.Length >= 2 && parts[0].Trim().Trim('"').Equals("EPSG", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(parts[1].Trim().Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code) && code > 0)
                {
                    return code;
                }

                i = close;
            }
        }

        return null;
    }

    /// <summary>Whether the keyword starts at <paramref name="at"/> as a whole word followed by its bracket.</summary>
    private static bool Keyword(string text, int at, string keyword)
    {
        if (at > 0 && char.IsLetterOrDigit(text[at - 1]) || string.CompareOrdinal(text, at, keyword, 0, keyword.Length) != 0)
        {
            return false;
        }

        int next = at + keyword.Length;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
        {
            next++;
        }

        return next < text.Length && text[next] is '[' or '(';
    }
}
