using System.Xml.Linq;

using Egami.Drawing;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Told what a page's drawing is made of as it is drawn, for a PDF: where links are, so they can be made link annotations,
/// and which shape each piece of drawing belongs to, so a tagged PDF can mark it as content or as an artifact.
/// </summary>
internal interface IDrawObserver
{
    /// <summary>Starts the page's background and the master's and layout's own shapes: decoration, not content.</summary>
    void BeginDecoration();

    /// <summary>Starts a shape of the page itself, drawn at the top level of its shape tree.</summary>
    void BeginShape(SlideShape shape);

    /// <summary>Starts a picture of <paramref name="slide"/>, on a notes page or a handout.</summary>
    void BeginSlideImage(Slide slide);

    /// <summary>Ends what the last begin started.</summary>
    void End();

    /// <summary>A link (<c>a:hlinkClick</c>) of part <paramref name="ownerPart"/> covering <paramref name="area"/>, in page points.</summary>
    void Link(RectF area, XElement hyperlink, string ownerPart);
}
