using System.Globalization;
using System.Text;

using Egami.Metadata;

namespace Egap.Pdf;

/// <summary>
/// The registration of a georeferenced raster for a GEO measure dictionary (ISO 32000-2, 12.10.3): pixel positions with
/// their latitude and longitude, and the coordinate reference system dictionary (<c>/GCS</c>) they were made in.
/// </summary>
internal sealed record GeoRegistration((double X, double Y)[] Pixels, GeoLatLong[] LatLongs, PdfDictionary Crs, string LinearUnit, string AreaUnit)
{
    private const string Wgs84Geogcs =
        "GEOGCS[\"WGS 84\",DATUM[\"WGS_1984\",SPHEROID[\"WGS 84\",6378137,298.257223563,AUTHORITY[\"EPSG\",\"7030\"]],AUTHORITY[\"EPSG\",\"6326\"]],"
        + "PRIMEM[\"Greenwich\",0,AUTHORITY[\"EPSG\",\"8901\"]],UNIT[\"degree\",0.0174532925199433,AUTHORITY[\"EPSG\",\"9122\"]],AUTHORITY[\"EPSG\",\"4326\"]]";

    private const string Etrs89Geogcs =
        "GEOGCS[\"ETRS89\",DATUM[\"European_Terrestrial_Reference_System_1989\",SPHEROID[\"GRS 1980\",6378137,298.257222101,AUTHORITY[\"EPSG\",\"7019\"]],"
        + "TOWGS84[0,0,0,0,0,0,0],AUTHORITY[\"EPSG\",\"6258\"]],PRIMEM[\"Greenwich\",0,AUTHORITY[\"EPSG\",\"8901\"]],"
        + "UNIT[\"degree\",0.0174532925199433,AUTHORITY[\"EPSG\",\"9122\"]],AUTHORITY[\"EPSG\",\"4258\"]]";

    /// <summary>GeoTIFF's code for a user-defined system, which names no EPSG entry.</summary>
    private const int UserDefined = 32767;

    private const string Metre = "UNIT[\"metre\",1,AUTHORITY[\"EPSG\",\"9001\"]]";

    /// <summary>
    /// The registration of a raster: its four outer corners, and the middles of its edges when the map is turned or sheared
    /// on the page; null with the reason when it cannot be made.
    /// </summary>
    public static GeoRegistration? Build(GeoReference geo, int width, int height, Func<GeoPoint, GeoLatLong>? toLatLong, out string? problem)
    {
        GeoCrs crs = geo.Crs;
        bool geographic = crs.ModelType == GeoModelType.Geographic;
        int? epsg = geographic ? crs.GeodeticCrs : crs.ProjectedCrs ?? (crs.ModelType == GeoModelType.Projected ? null : crs.GeodeticCrs);
        if (epsg is not int code || code is <= 0 or UserDefined)
        {
            problem = "its coordinate reference system has no EPSG code.";
            return null;
        }

        bool builtIn = geo.SupportsLatLong;
        if (!builtIn && toLatLong is null)
        {
            problem = $"Egap cannot turn EPSG:{code.ToString(CultureInfo.InvariantCulture)} into latitude and longitude; pass a converter to keep them.";
            return null;
        }

        if (geo.PixelToModel(0, 0) is not { } origin || geo.PixelToModel(width, 0) is not { } right || geo.PixelToModel(0, height) is not { } down)
        {
            problem = "it has no transform from pixels to the map.";
            return null;
        }

        bool turned = right.Y != origin.Y || down.X != origin.X;
        (double, double)[] pixels = turned
            ? [(0, 0), (width / 2.0, 0), (width, 0), (width, height / 2.0), (width, height), (width / 2.0, height), (0, height), (0, height / 2.0)]
            : [(0, 0), (width, 0), (width, height), (0, height)];
        GeoLatLong[] latLongs = new GeoLatLong[pixels.Length];
        for (int i = 0; i < pixels.Length; i++)
        {
            (double px, double py) = pixels[i];
            GeoLatLong? latLong = geo.PixelToModel(px, py) is { } model ? (toLatLong is not null && !builtIn ? toLatLong(model) : geo.ToLatLong(model)) : null;
            if (latLong is not { } value || !double.IsFinite(value.Latitude) || !double.IsFinite(value.Longitude) || Math.Abs(value.Latitude) > 90)
            {
                problem = "a corner of the map has no valid latitude and longitude.";
                return null;
            }

            latLongs[i] = value;
        }

        PdfDictionary gcs = new()
        {
            ["Type"] = PdfName.Get(geographic ? "GEOGCS" : "PROJCS"),
            ["EPSG"] = (long)code,
        };
        if (builtIn && Wkt(code) is { } wkt)
        {
            gcs["WKT"] = PdfString.FromBytes(Encoding.ASCII.GetBytes(wkt));
        }

        (string linear, string area) = (geographic ? null : crs.LinearUnits) switch
        {
            9002 => ("FT", "SQFT"),
            9003 => ("USFT", "SQFT"),
            _ => ("M", "SQM"),
        };
        problem = null;
        return new GeoRegistration(pixels, latLongs, gcs, linear, area);
    }

    /// <summary>
    /// The OGC 01-009 well-known text (WKT1) of a coordinate reference system Egami converts itself, from its published
    /// parameters; null for any other.
    /// </summary>
    public static string? Wkt(int epsg)
    {
        return epsg switch
        {
            4326 => Wgs84Geogcs,
            3857 => "PROJCS[\"WGS 84 / Pseudo-Mercator\"," + Wgs84Geogcs + ",PROJECTION[\"Mercator_1SP\"],PARAMETER[\"central_meridian\",0],"
                + "PARAMETER[\"scale_factor\",1],PARAMETER[\"false_easting\",0],PARAMETER[\"false_northing\",0]," + Metre
                + ",AXIS[\"Easting\",EAST],AXIS[\"Northing\",NORTH],EXTENSION[\"PROJ4\",\"+proj=merc +a=6378137 +b=6378137 +lat_ts=0 +lon_0=0 +x_0=0 +y_0=0 +k=1 +units=m +nadgrids=@null +wktext +no_defs\"],"
                + "AUTHORITY[\"EPSG\",\"3857\"]]",
            >= 32601 and <= 32660 => Utm("WGS 84", Wgs84Geogcs, epsg, epsg - 32600, south: false),
            >= 32701 and <= 32760 => Utm("WGS 84", Wgs84Geogcs, epsg, epsg - 32700, south: true),
            >= 25828 and <= 25838 => Utm("ETRS89", Etrs89Geogcs, epsg, epsg - 25800, south: false),
            _ => null,
        };
    }

    private static string Utm(string datum, string geogcs, int epsg, int zone, bool south)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"PROJCS[\"{datum} / UTM zone {zone}{(south ? 'S' : 'N')}\",{geogcs},PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"latitude_of_origin\",0],"
            + $"PARAMETER[\"central_meridian\",{(6 * zone) - 183}],PARAMETER[\"scale_factor\",0.9996],PARAMETER[\"false_easting\",500000],"
            + $"PARAMETER[\"false_northing\",{(south ? 10000000 : 0)}],{Metre},AXIS[\"Easting\",EAST],AXIS[\"Northing\",NORTH],AUTHORITY[\"EPSG\",\"{epsg}\"]]");
    }
}
