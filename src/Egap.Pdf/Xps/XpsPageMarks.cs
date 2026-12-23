using System.Numerics;

using Egami.Drawing;

namespace Egap.Pdf.Xps;

/// <summary>A hyperlink in effect, the areas it covers so far, and its Link element under the one its content is in.</summary>
internal sealed class XpsLinkScope(XpsTarget target)
{
    public XpsTarget Target => target;

    public List<RectF> Areas { get; } = [];

    public PdfStructureElement? Parent { get; set; }

    public PdfStructureElement? Element { get; set; }
}

/// <summary>
/// What a page's elements leave besides their drawing (ECMA-388 16): the areas of hyperlinks, the places of names and the
/// structure elements their content belongs to. A visual brush's content has none of these.
/// </summary>
internal sealed class XpsPageMarks(PdfCanvas canvas, PdfPage page, int index, XpsNavigation? navigation, XpsStructure? structure, Dictionary<string, XpsTag>? names)
{
    /// <summary>The most areas one link keeps apart; past it they are joined.</summary>
    private const int MaxAreas = 1000;

    private PdfStructureElement? unreferenced;

    /// <summary>The hyperlink in effect.</summary>
    private XpsLinkScope? link;

    /// <summary>What has been covered inside the named element being drawn.</summary>
    private RectF? covered;

    private bool placing;

    public int Index => index;

    public XpsNavigation? Navigation => navigation;

    /// <summary>Whether content is marked with the structure element it belongs to.</summary>
    public bool Tagging => structure is not null;

    /// <summary>Whether marked content is open, so that what is inside is part of it.</summary>
    public bool Open { get; private set; }

    /// <summary>The structure element a canvas gives what is inside it.</summary>
    public XpsTag? Inherited { get; set; }

    /// <summary>Whether anything wants to know where elements are drawn.</summary>
    public bool Wants => link is not null || placing;

    public XpsTag? Named(string? name) => name is not null && names is not null && names.TryGetValue(name, out XpsTag tag) ? tag : null;

    /// <summary>Starts an element with a name or a hyperlink of its own.</summary>
    public State Enter(string? name, XpsTarget? target)
    {
        State before = new(link, covered, placing, Inherited, navigation?.Links ?? 0);
        if (target is not null)
        {
            link = new XpsLinkScope(target);
        }

        if (name is not null)
        {
            covered = null;
            placing = navigation is not null;
        }

        Inherited = Named(name) ?? Inherited;
        return before;
    }

    public void Leave(State before, string? name)
    {
        if (name is not null && covered is { } area)
        {
            PdfRectangle there = canvas.ToPage(area);
            navigation?.Place(index, name, there.Left, there.Top);
        }

        if (link != before.Link && link is not null && navigation is not null)
        {
            int at = before.Links;
            foreach (RectF each in link.Areas)
            {
                navigation.Link(at++, page, canvas.ToPage(each), link.Target, link.Element);
            }
        }

        if (name is not null)
        {
            covered = Join(before.Covered, covered);
        }

        (link, placing, Inherited) = (before.Link, before.Placing, before.Inherited);
    }

    /// <summary>Takes in the area of something drawn: a rectangle in an element's space, and what takes it to the canvas's.</summary>
    public void Cover(RectF local, Matrix3x2 transform)
    {
        Vector2 a = Vector2.Transform(new Vector2(local.Left, local.Top), transform), b = Vector2.Transform(new Vector2(local.Right, local.Top), transform);
        Vector2 c = Vector2.Transform(new Vector2(local.Right, local.Bottom), transform), d = Vector2.Transform(new Vector2(local.Left, local.Bottom), transform);
        Vector2 low = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), high = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
        RectF clip = canvas.DeviceClipBounds;
        float left = Math.Max(low.X, clip.Left), top = Math.Max(low.Y, clip.Top);
        float right = Math.Min(high.X, clip.Right), bottom = Math.Min(high.Y, clip.Bottom);
        if (!(right > left && bottom > top))
        {
            return;
        }

        RectF area = new(left, top, right - left, bottom - top);
        covered = Join(covered, area);
        if (link is null)
        {
            return;
        }

        // The runs of a line of text make one area.
        List<RectF> areas = link.Areas;
        if (areas.Count > 0 && (areas.Count == MaxAreas || Touch(areas[^1], area)))
        {
            areas[^1] = Join(areas[^1], area)!.Value;
        }
        else
        {
            areas.Add(area);
        }
    }

    /// <summary>
    /// Starts the marked content of an element: in the structure element its name, or a canvas around it, is referred to by;
    /// else, for text and pictures, after what is referred to, so that nothing is lost to reading (16.1.3).
    /// </summary>
    public void Begin(string? name, bool text, bool figure, string? alternate)
    {
        XpsTag? tag = Named(name) ?? Inherited;
        PdfStructureElement? element = tag?.Element;
        if (tag is null)
        {
            if (figure)
            {
                element = structure!.Root.Add(PdfStructureType.Figure);
            }
            else if (text)
            {
                element = unreferenced ??= structure!.Root.Add(PdfStructureType.Div);
            }
        }

        Open = true;
        if (element is null)
        {
            canvas.BeginArtifact();
            return;
        }

        if (element.Type == PdfStructureType.Figure && alternate is not null && element.AlternateText is null)
        {
            element.AlternateText = alternate;
        }

        if (link is not null)
        {
            if (link.Parent != element)
            {
                (link.Parent, link.Element) = (element, element.Add(PdfStructureType.Link));
            }

            element = link.Element!;
        }

        canvas.BeginTag(element);
    }

    public void End()
    {
        canvas.EndTag();
        Open = false;
    }

    private static bool Touch(RectF a, RectF b) =>
        a.Left <= b.Right + 4 && b.Left <= a.Right + 4 && a.Top < b.Bottom && b.Top < a.Bottom;

    private static RectF? Join(RectF? a, RectF? b)
    {
        if (a is not { } x)
        {
            return b;
        }

        if (b is not { } y)
        {
            return a;
        }

        float left = Math.Min(x.Left, y.Left), top = Math.Min(x.Top, y.Top);
        return new RectF(left, top, Math.Max(x.Right, y.Right) - left, Math.Max(x.Bottom, y.Bottom) - top);
    }

    /// <summary>What an element's start changed, to be put back at its end.</summary>
    internal readonly record struct State(XpsLinkScope? Link, RectF? Covered, bool Placing, XpsTag? Inherited, int Links);
}
