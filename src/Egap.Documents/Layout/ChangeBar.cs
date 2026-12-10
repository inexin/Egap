using Egami.Pixels;

namespace Egap.Documents.Layout;

/// <summary>
/// A change bar beside a paragraph's lines (XSL-FO's fo:change-bar-begin, XSL 1.1, 6.13.1): its colour, width, distance
/// from the column's edge, side and line style.
/// </summary>
/// <param name="Color">The bar's colour.</param>
/// <param name="Width">Its width in points.</param>
/// <param name="Offset">The distance from the column's edge to the bar's middle, in points.</param>
/// <param name="Placement">start, end, left, right, inside, outside or alternate.</param>
/// <param name="Style">solid, dotted, dashed or double.</param>
internal sealed record ChangeBar(Rgba8 Color, double Width, double Offset, string Placement, string Style);
