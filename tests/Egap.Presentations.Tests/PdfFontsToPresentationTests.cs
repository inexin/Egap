using System.Buffers.Binary;
using System.Xml.Linq;

using Egap.Documents;
using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;
using Egap.Presentations.Pptx;

namespace Egap.Presentations.Tests;

/// <summary>A PDF's fonts embedded in the deck made of it, as PowerPoint embeds fonts.</summary>
public sealed class PdfFontsToPresentationTests
{
    private static readonly XNamespace P = PptxNames.P;

    /// <summary>A page of text in Calibri, which the portable font settings set in Carlito and the PDF embeds.</summary>
    private static MemoryStream Letter()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("Quarterly report");
        body.AddParagraph("Sales rose in every region.");
        using PdfDocument made = document.ToPdf(new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable } });
        MemoryStream bytes = new();
        made.Save(bytes);
        bytes.Position = 0;
        return bytes;
    }

    [Fact]
    public void EmbedFontsPutsTheFontProgramsInTheDeckAsEmbeddedOpenType()
    {
        Presentation deck = Presentation.FromPdf(Letter(), new PdfToPresentationOptions { EmbedFonts = true });

        MemoryStream saved = new();
        deck.Save(saved);
        saved.Position = 0;
        Presentation again = Presentation.Load(saved);

        string family = Assert.Single(again.EmbeddedFontNames);
        Assert.Contains(family, again.GetFontNames());
        Assert.Equal("1", (string?)again.Main.Root.Attribute("embedTrueTypeFonts"));
        XElement regular = again.Main.Root.Element(P + "embeddedFontLst")!.Element(P + "embeddedFont")!.Element(P + "regular")!;
        PackagePart part = again.Package.Target(again.Main.Part.Name, (string)regular.Attribute(PptxNames.R + "id")!)!;
        Assert.Equal("application/x-fontdata", part.ContentType);
        Assert.EndsWith(".fntdata", part.Name, StringComparison.Ordinal);

        // An EOT header: its size first, and the magic number at 34.
        Assert.Equal((uint)part.Data.Length, BinaryPrimitives.ReadUInt32LittleEndian(part.Data));
        Assert.Equal(0x504C, BinaryPrimitives.ReadUInt16LittleEndian(part.Data.AsSpan(34)));
    }

    [Fact]
    public void ByDefaultTheDeckOnlyNamesItsFonts()
    {
        Presentation deck = Presentation.FromPdf(Letter());

        Assert.Empty(deck.EmbeddedFontNames);
        Assert.NotEmpty(deck.GetFontNames());
    }
}
