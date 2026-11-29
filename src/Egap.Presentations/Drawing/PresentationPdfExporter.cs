using System.Globalization;
using System.Xml.Linq;

using Egami.Drawing;

using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>
/// Writes a presentation to a new PDF, as PowerPoint's export does: a page per slide, notes page or handout page, drawn
/// through the PDF canvas so text stays text in embedded font subsets. Links become link annotations (web addresses, and
/// jumps to slides, first, last, next and previous), slide titles the outline. A tagged PDF gets a section per page with
/// the slide's title as a heading, each text shape a paragraph, each picture, table, chart and slide picture a figure with
/// its alternative text; backgrounds, the master's and layout's shapes, headers, footers, dates and numbers are artifacts.
/// </summary>
internal sealed class PresentationPdfExporter : IDrawObserver
{
    private const string SlideJump = "ppaction://hlinksldjump";
    private const string ShowJump = "ppaction://hlinkshowjump?jump=";

    private readonly Presentation presentation;
    private readonly PresentationPdfOptions options;
    private readonly bool tagged;
    private readonly Dictionary<string, PdfPage> pageOfSlide = new(StringComparer.Ordinal);
    private readonly List<(PdfPage Page, double Height, RectF Area, XElement Link, string Owner, int Index, PdfStructureElement? Parent)> links = [];
    private readonly Stack<PdfStructureElement?> open = new();
    private List<Slide> slides = [];
    private PdfCanvas? canvas;
    private PdfStructureElement? section;
    private int current;

    public PresentationPdfExporter(Presentation presentation, PresentationPdfOptions options)
    {
        this.presentation = presentation;
        this.options = options;
        tagged = options.IsTagged;
    }

    public PdfDocument Export(string? fileTitle)
    {
        PdfDocument pdf = PdfDocument.Create(new PdfCreateOptions { Conformance = options.Conformance, UniversalAccessibility = options.UniversalAccessibility });
        try
        {
            string? language = options.Language ?? Language();
            if (options.UniversalAccessibility && string.IsNullOrEmpty(language))
            {
                language = "en-US";
            }

            PdfStructureElement? root = null;
            if (tagged)
            {
                root = pdf.Structure.Add(PdfStructureType.Document);
                if (!string.IsNullOrWhiteSpace(language))
                {
                    root.Language = language;
                }
            }

            SlideRenderOptions render = (options.Render ?? new SlideRenderOptions()).With(this);
            slides = Handouts.Slides(presentation, options.IncludeHiddenSlides);
            if (options.Content == PresentationPdfContent.Handouts)
            {
                int pages = Handouts.PageCount(slides.Count, options.SlidesPerPage);
                SlideSize size = presentation.NotesSize;
                for (int i = 0; i < pages; i++)
                {
                    PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, size.WidthPoints, size.HeightPoints));
                    section = root?.Add(PdfStructureType.Sect);
                    for (int s = i * options.SlidesPerPage; s < Math.Min(slides.Count, (i + 1) * options.SlidesPerPage); s++)
                    {
                        pageOfSlide.TryAdd(slides[s].PartName, page);
                    }

                    Draw(page, c => Handouts.Draw(presentation, c, i, slides, options.SlidesPerPage, render));
                }
            }
            else
            {
                SlideSize size = options.Content == PresentationPdfContent.NotesPages ? presentation.NotesSize : presentation.SlideSize;
                for (current = 0; current < slides.Count; current++)
                {
                    Slide slide = slides[current];
                    PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, size.WidthPoints, size.HeightPoints));
                    pageOfSlide[slide.PartName] = page;
                    if (root is not null)
                    {
                        section = root.Add(PdfStructureType.Sect);
                        section.Dictionary["T"] = PdfString.FromText(Title(slide, presentation.Slides.IndexOf(slide)));
                    }

                    Draw(page, c =>
                    {
                        if (options.Content == PresentationPdfContent.NotesPages)
                        {
                            slide.DrawNotesPage(c, render);
                        }
                        else
                        {
                            new SlideRenderer(slide, c, render).Draw();
                        }
                    });
                }

                if (options.Bookmarks)
                {
                    for (int i = 0; i < slides.Count; i++)
                    {
                        pdf.Outline.Add(Bookmark(slides[i]), PdfDestination.ToPage(pageOfSlide[slides[i].PartName], PdfDestinationFit.Xyz) with { Left = 0, Top = size.HeightPoints });
                    }
                }
            }

            if (pdf.Pages.Count == 0)
            {
                SlideSize size = options.Content == PresentationPdfContent.Slides ? presentation.SlideSize : presentation.NotesSize;
                pdf.Pages.AddBlank(new PdfRectangle(0, 0, size.WidthPoints, size.HeightPoints));
            }

            AddLinks();
            PdfMetadata metadata = pdf.Metadata;
            PresentationProperties properties = presentation.Properties;
            metadata.Title = options.Title ?? (string.IsNullOrWhiteSpace(properties.Title) ? fileTitle ?? (slides.Count > 0 ? Title(slides[0], 0) : null) : properties.Title);
            metadata.Author = string.IsNullOrWhiteSpace(properties.Author) ? null : properties.Author;
            metadata.Subject = string.IsNullOrWhiteSpace(properties.Subject) ? null : properties.Subject;
            metadata.Keywords = string.IsNullOrWhiteSpace(properties.Keywords) ? null : properties.Keywords;
            metadata.Creator = "Egap.Presentations";
            if (!string.IsNullOrWhiteSpace(language))
            {
                pdf.Catalog["Lang"] = PdfString.FromText(language);
            }

            return pdf;
        }
        catch
        {
            pdf.Dispose();
            throw;
        }
    }

    /// <summary>A slide's title for the outline and its section: its title placeholder's text, or "Slide n".</summary>
    internal static string Title(Slide slide, int index)
    {
        foreach (AutoShape shape in slide.Shapes.OfType<AutoShape>())
        {
            if (shape.Placeholder?.Type is PlaceholderType.Title or PlaceholderType.CenteredTitle && shape.TextBody is { } body)
            {
                string text = string.Join(" ", body.Text.Split(['\r', '\n', '\v', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (text.Length > 0)
                {
                    return text;
                }
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"Slide {index + 1}");
    }

    /// <summary>A slide's bookmark, as PowerPoint names it: "Slide 3: Results", by the slide's number, or "Slide 3" untitled.</summary>
    private string Bookmark(Slide slide)
    {
        int index = presentation.Slides.IndexOf(slide);
        int number = (int)(PptxNames.Long(presentation.Main.Root, "firstSlideNum") ?? 1) + index;
        string title = Title(slide, index);
        string plain = string.Create(CultureInfo.InvariantCulture, $"Slide {index + 1}");
        return title == plain ? string.Create(CultureInfo.InvariantCulture, $"Slide {number}") : string.Create(CultureInfo.InvariantCulture, $"Slide {number}: {title}");
    }

    public void BeginDecoration() => Begin(null);

    public void BeginShape(SlideShape shape)
    {
        if (!tagged || section is null)
        {
            Begin(null);
            return;
        }

        PdfStructureElement? element = null;
        switch (shape)
        {
            case AutoShape auto when auto.Placeholder?.Type is PlaceholderType.Date or PlaceholderType.Footer or PlaceholderType.SlideNumber or PlaceholderType.Header:
                break;
            case AutoShape auto when auto.Placeholder?.Type is PlaceholderType.Title or PlaceholderType.CenteredTitle && HasText(auto):
                element = section.Add(PdfStructureType.H1);
                break;
            case AutoShape auto when HasText(auto):
                element = section.Add(PdfStructureType.P);
                break;
            case PictureShape or GraphicFrame or GroupShape:
                element = section.Add(PdfStructureType.Figure);
                element.AlternateText = shape.Description.Length > 0 ? shape.Description : shape.Name.Length > 0 ? shape.Name : "Picture";
                break;
        }

        Begin(element);
    }

    public void BeginSlideImage(Slide slide)
    {
        PdfStructureElement? figure = null;
        if (tagged && section is not null)
        {
            figure = section.Add(PdfStructureType.Figure);
            int index = presentation.Slides.IndexOf(slide);
            figure.AlternateText = string.Create(CultureInfo.InvariantCulture, $"Slide {index + 1}: {Title(slide, index)}");
        }

        Begin(figure);
    }

    public void End()
    {
        if (open.Count > 0)
        {
            open.Pop();
            if (tagged)
            {
                canvas?.EndTag();
            }
        }
    }

    public void Link(RectF area, XElement hyperlink, string ownerPart)
    {
        if (canvas is null || area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        PdfStructureElement? parent = open.Count > 0 ? open.Peek() : null;
        links.Add((canvas.Page, canvas.Page.MediaBox.Top, area, hyperlink, ownerPart, current, parent ?? section));
    }

    private static bool HasText(AutoShape shape) => shape.TextBody is { } body && !string.IsNullOrWhiteSpace(body.Text);

    private void Begin(PdfStructureElement? element)
    {
        open.Push(element);
        if (!tagged || canvas is null)
        {
            return;
        }

        if (element is null)
        {
            canvas.BeginArtifact();
        }
        else
        {
            canvas.BeginTag(element);
        }
    }

    private void Draw(PdfPage page, Action<Canvas> draw)
    {
        using PdfCanvas pageCanvas = new(page);
        canvas = pageCanvas;
        open.Clear();
        try
        {
            draw(pageCanvas);
        }
        finally
        {
            canvas = null;
        }

        if (tagged)
        {
            page.Dictionary["Tabs"] = PdfName.Get("S");
        }
    }

    /// <summary>The link annotations, once every page exists for jumps to point at.</summary>
    private void AddLinks()
    {
        if (!options.Links)
        {
            return;
        }

        foreach ((PdfPage page, double height, RectF area, XElement link, string owner, int index, PdfStructureElement? parent) in links)
        {
            if (Action(link, owner, index) is not { } action)
            {
                continue;
            }

            PdfLinkAnnotation annotation = new(new PdfRectangle(area.X, height - area.Bottom, area.Right, height - area.Y), action)
            {
                BorderWidth = 0,
                Contents = (string?)link.Attribute("tooltip") ?? (action as PdfUriAction)?.Uri,
            };
            page.Annotations.Add(annotation);
            if (tagged && parent is not null)
            {
                parent.Add(PdfStructureType.Link).AddAnnotation(page, annotation);
            }
        }
    }

    /// <summary>What a link does in the PDF: opens its web address or goes to a page; null for what a PDF cannot do.</summary>
    private PdfAction? Action(XElement link, string owner, int index)
    {
        string action = (string?)link.Attribute("action") ?? "";
        string id = (string?)link.Attribute(PptxNames.R + "id") ?? "";
        PdfPage? target = null;
        if (action.StartsWith(SlideJump, StringComparison.Ordinal))
        {
            if (presentation.Package.Target(owner, id) is { } part)
            {
                pageOfSlide.TryGetValue(part.Name, out target);
            }
        }
        else if (action.StartsWith(ShowJump, StringComparison.Ordinal))
        {
            int to = action[ShowJump.Length..] switch
            {
                "firstslide" => 0,
                "lastslide" => slides.Count - 1,
                "nextslide" => index + 1,
                "previousslide" => index - 1,
                _ => -1,
            };
            if (to >= 0 && to < slides.Count)
            {
                pageOfSlide.TryGetValue(slides[to].PartName, out target);
            }
        }
        else if (action.Length == 0 && id.Length > 0 && presentation.Package.Relationship(owner, id) is { } relationship)
        {
            if (relationship.External)
            {
                return Uri.TryCreate(relationship.Target, UriKind.Absolute, out _) ? new PdfUriAction(relationship.Target) : null;
            }

            pageOfSlide.TryGetValue(relationship.TargetName, out target);
        }

        return target is null ? null : new PdfGoToAction(PdfDestination.ToPage(target, PdfDestinationFit.Fit));
    }

    /// <summary>The language the presentation's text is in: the default text style's, if it names one.</summary>
    private string? Language() =>
        (string?)presentation.Main.Root.Element(PptxNames.P + "defaultTextStyle")?.Descendants(PptxNames.A + "defRPr").Select(r => r.Attribute("lang")).FirstOrDefault(a => a is not null);
}
