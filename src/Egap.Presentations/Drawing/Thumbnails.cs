using Egami;
using Egami.Formats.Jpeg;
using Egami.Pixels;

using Egap.Documents.Docx;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Drawing;

/// <summary>
/// The package thumbnail (<c>docProps/thumbnail.jpeg</c>): the first slide drawn 256 pixels wide, as PowerPoint writes one
/// for file browsers.
/// </summary>
internal static class Thumbnails
{
    /// <summary>The thumbnail's width in pixels: PowerPoint's.</summary>
    public const int Width = 256;

    private const string PartName = "/docProps/thumbnail.jpeg";

    /// <summary>Replaces the package's thumbnail with one of the first slide, or removes it when there are no slides.</summary>
    public static void Write(Presentation presentation)
    {
        PptxPackage package = presentation.Package;
        foreach (OpcRelationship relationship in package.Relationships("/").Where(r => OpcRelationshipTypes.Same(r.Type, PptxNames.ThumbnailRelationship)).ToList())
        {
            package.RemoveRelationship("/", relationship.Id);
            if (!relationship.External && package.GetPart(relationship.TargetName) is { } old)
            {
                package.RemovePart(old.Name);
            }
        }

        if (presentation.Slides.Count == 0)
        {
            return;
        }

        using Raster<Rgba8> picture = presentation.Slides[0].Render(new SlideRenderOptions { Width = Width });
        using MemoryStream jpeg = new();
        picture.Save(jpeg, JpegFormat.Info);
        PackagePart part = package.AddPart(package.GetPart(PartName) is null ? PartName : package.UniqueName("/docProps/thumbnail", ".jpeg"), "image/jpeg", jpeg.ToArray());
        package.AddRelationship("/", PptxNames.ThumbnailRelationship, part.Name);
    }
}
