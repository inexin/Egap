using Egami.Drawing;

namespace Egap.Pdf;

/// <summary>Tagging while drawing (Phase 5 task 18, design Q14).</summary>
public sealed partial class PdfCanvas
{
    /// <summary>The first element tagged inside the layer being recorded, which gets the image the layer is drawn as.</summary>
    private PdfStructureElement? recordedTag;

    /// <summary>
    /// Starts content that belongs to a structure element: the drawing until <see cref="EndTag"/> is marked with the
    /// element's type and the page's next marked-content id, and the element records that content, so the structure tree
    /// and the parent tree lead to it.
    /// </summary>
    /// <remarks>
    /// Inside a layer the element refers to the content through the layer's own stream. A layer with a filter is drawn as an
    /// image, which becomes the content of the first element tagged inside it.
    /// </remarks>
    /// <example>
    /// <code>
    /// PdfStructureElement heading = pdf.Structure.Add(PdfStructureType.Document).Add(PdfStructureType.H1);
    /// canvas.BeginTag(heading);
    /// canvas.DrawText("Annual report", new Vector2(72, 72), titleFont, black);
    /// canvas.EndTag();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">The canvas draws a form XObject, whose content cannot be tagged here.</exception>
    public void BeginTag(PdfStructureElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (formTarget)
        {
            throw new InvalidOperationException("Tagging is for page content; a form XObject's content is tagged where the form is used.");
        }

        // In a layer that is being recorded nothing is written yet; inside a soft mask's drawing nothing is page content.
        if (recorder is not null || frames.Any(f => f.Layer is null))
        {
            recordedTag ??= recorder is null ? null : element;
            BeginMarkedContent(new MarkedContent(Tag(element.Type.Name)));
            return;
        }

        int mcid = Page.Document.Structure.NextMcid(Page);
        BeginMarkedContent(new MarkedContent(Tag(element.Type.Name)) { NodeId = mcid });
        if (frames.TryPeek(out Frame? layer))
        {
            // A layer's content is a stream of its own: the element refers to it through that stream, not the page's.
            (layer.Tagged ??= []).Add(Page.Document.Structure.AddStreamContent(element, Page, mcid));
        }
        else
        {
            element.AddMarkedContent(Page, mcid);
        }
    }

    /// <summary>
    /// Starts content that is not part of the document's logical content, such as a page number, a running header or a
    /// decorative rule (14.8.2.2): assistive technology skips it. Ends with <see cref="EndTag"/>.
    /// </summary>
    public void BeginArtifact()
    {
        BeginMarkedContent(new MarkedContent("Artifact"));
    }

    /// <summary>Ends the content <see cref="BeginTag"/> or <see cref="BeginArtifact"/> started.</summary>
    public void EndTag()
    {
        EndMarkedContent();
    }

    /// <summary>A type usable as a marked-content tag: a name without spaces, slashes or control characters.</summary>
    private static string Tag(string type)
    {
        return string.IsNullOrEmpty(type) || type.Any(c => c <= ' ' || c == '/' || c == 0x7f) ? "Span" : type;
    }
}
