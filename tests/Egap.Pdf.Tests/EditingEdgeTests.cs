using System.Text;

using Egap.Pdf.Optimizing;
using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests;

/// <summary>Attachments, portfolios, metadata, text to outlines, optimizing and name trees on unusual files.</summary>
public sealed class EditingEdgeTests
{
    private static byte[] Document(string catalogEntries, params (int Number, string Body)[] objects)
    {
        FileBuilder file = new FileBuilder()
            .Object(1, $"<< /Type /Catalog /Pages 2 0 R {catalogEntries} >>")
            .Object(2, "<< /Type /Pages /Kids [] /Count 0 >>");
        foreach ((int number, string body) in objects)
        {
            file.Object(number, body);
        }

        int size = objects.Select(o => o.Number).DefaultIfEmpty(2).Max() + 1;
        return file.StartXref(file.XrefTable($"/Size {size} /Root 1 0 R")).ToArray();
    }

    [Fact]
    public void AnAssociatedFileJoinsAnIndirectArray()
    {
        using PdfDocument pdf = PdfDocument.Open(Document("/AF 3 0 R", (3, "[]")));

        pdf.Attachments.Add("data.csv", [1, 2, 3], PdfAttachmentRelationship.Data);

        Assert.Single(pdf.Catalog.Get<PdfArray>("AF")!);
        Assert.Equal("3 0 R", pdf.Catalog["AF"]!.ToString());
    }

    [Fact]
    public void AnEmptySortDirectionArrayMeansAscending()
    {
        using PdfDocument pdf = PdfDocument.Open(Document("/Collection << /Sort << /S /name /A [] >> >>"));

        Assert.Equal([new PdfPortfolioSortKey("name", true)], pdf.Portfolio.Sort);
    }

    [Fact]
    public void CreateSetsTheViewOfAnIndirectCollection()
    {
        using PdfDocument pdf = PdfDocument.Open(Document("/Collection 3 0 R", (3, "<< /Type /Collection >>")));

        pdf.Portfolio.Create(PdfPortfolioView.Tile);

        Assert.Equal(PdfPortfolioView.Tile, pdf.Portfolio.View);
    }

    [Fact]
    public void PortfolioFoldersNestToALimit()
    {
        const int Count = 3000;
        (int, string)[] folders = [.. Enumerable.Range(0, Count).Select(i => (i + 3, $"<< /ID {i} /Name (f){(i + 1 < Count ? $" /Child {i + 4} 0 R" : "")} >>"))];
        using PdfDocument pdf = PdfDocument.Open(Document("/Collection << /Folders 3 0 R >>", folders));
        _ = pdf.Objects.Get(Count).ToString();
        long before = GC.GetAllocatedBytesForCurrentThread();

        IReadOnlyList<PdfPortfolioFolder> all = pdf.Portfolio.AllFolders();

        Assert.Equal(257, all.Count);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20L * 1024 * 1024);
        Assert.Throws<InvalidOperationException>(() => pdf.Portfolio.AddFolder("deeper", all[^1]));
    }

    [Fact]
    public void ADateInOtherDigitsIsNotADate()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Trailer["Info"] = pdf.Objects.Add(new PdfDictionary { ["CreationDate"] = PdfString.FromText("D:\u0662\u0660\u0662\u0664") });

        Assert.Null(pdf.Metadata.CreationDate);
    }

    [Fact]
    public void XmpNestedFarDeeperThanAnyMetadataIsNotRead()
    {
        const int Depth = 300;
        string xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
            + string.Concat(Enumerable.Repeat("<a>", Depth)) + string.Concat(Enumerable.Repeat("</a>", Depth)) + "</rdf:RDF></x:xmpmeta>";
        using PdfDocument pdf = PdfDocument.Open(Document("/Metadata 3 0 R", (3, $"<< /Length {xmp.Length} >>\nstream\n{xmp}\nendstream")));

        Assert.Null(pdf.Metadata.GetXmp());
    }

    [Fact]
    public void TextInFormsNestedPastTheLimitIsLeft()
    {
        using PdfDocument created = PdfDocument.Create();
        PdfReference font = created.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") });
        PdfReference? inner = null;
        for (int i = 0; i < 8; i++)
        {
            PdfDictionary resources = new() { ["Font"] = new PdfDictionary { ["F1"] = font } };
            if (inner is not null)
            {
                resources["XObject"] = new PdfDictionary { ["Fm"] = inner };
            }

            PdfStream form = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(100) },
                ["Resources"] = resources,
            });
            form.SetDecodedBytes("BT /F1 12 Tf (A) Tj ET"u8);
            inner = created.Objects.Add(form);
        }

        created.Pages.AddBlank().Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Fm"] = inner! } };
        using MemoryStream saved = new();
        created.Save(saved);
        using PdfDocument pdf = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { MaxNestingDepth = 4 });

        int glyphs = pdf.Pages[0].ConvertTextToOutlines();

        Assert.Equal(4, glyphs);
        Assert.Contains(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedContent);
    }

    [Fact]
    public void AGlyphPlacedBeyondAnyPageIsDropped()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("Font"), ["Subtype"] = PdfName.Get("Type1"), ["BaseFont"] = PdfName.Get("Helvetica") }) } };
        page.SetContent(PdfContent.Parse("BT /F1 12 Tf 1 0 0 1 1000000000000000000000000000000000000000 0 Tm (A) Tj ET"u8));

        Assert.Equal(0, page.ConvertTextToOutlines());
    }

    [Fact]
    public void OptimizeLeavesAnImageWhoseStatedSizeItsDataCannotFill()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(65536),
            ["Height"] = new PdfInteger(262145),
            ["BitsPerComponent"] = new PdfInteger(1),
            ["ColorSpace"] = PdfName.Get("DeviceGray"),
        });
        image.SetDecodedBytes([0, 0, 0, 0]);
        Draw(pdf, image);

        pdf.Optimize(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(262145, image.Dictionary.GetInt("Height"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptimizeMakesAPaletteOfAnImageWithAColourSpaceArray(bool indirect)
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfArray space = [PdfName.Get("CalRGB"), new PdfDictionary { ["WhitePoint"] = new PdfArray { new PdfReal(0.95), new PdfInteger(1), new PdfReal(1.09) } }];
        PdfStream image = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Image"),
            ["Width"] = new PdfInteger(200),
            ["Height"] = new PdfInteger(200),
            ["BitsPerComponent"] = new PdfInteger(8),
            ["ColorSpace"] = indirect ? pdf.Objects.Add(space) : space,
        });
        byte[] samples = new byte[200 * 200 * 3];
        Random random = new(3);
        for (int i = 0; i < samples.Length; i += 3)
        {
            (samples[i], samples[i + 1], samples[i + 2]) = random.Next(3) switch { 0 => ((byte)200, (byte)0, (byte)0), 1 => ((byte)0, (byte)200, (byte)0), _ => ((byte)0, (byte)0, (byte)200) };
        }

        image.SetDecodedBytes(samples);
        Draw(pdf, image);

        pdf.Optimize(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("Indexed", image.Dictionary.Get<PdfArray>("ColorSpace")!.GetName(0)!.Value);
    }

    [Fact]
    public void ARefusedFontCutPutsBackIndirectFilterEntries()
    {
        using PdfDocument pdf = PdfDocument.Create();
        byte[] otf = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "files", "fonts", "SourceSans3-Latin.otf"));
        Assert.True(Egami.Fonts.Typeface.FromMemory(otf).TryGetTable(new Egami.Fonts.FontTag("CFF "), out ReadOnlyMemory<byte> cff));
        PdfStream program = new(new PdfDictionary { ["Subtype"] = PdfName.Get("Type1C") });
        program.SetDecodedBytes(cff.Span);
        program.Dictionary["Filter"] = pdf.Objects.Add(new PdfArray { PdfName.Get("FlateDecode") });
        program.Dictionary["DecodeParms"] = pdf.Objects.Add(new PdfArray { new PdfDictionary { ["Predictor"] = new PdfInteger(1) } });
        PdfDictionary font = new()
        {
            ["Type"] = PdfName.Get("Font"),
            ["Subtype"] = PdfName.Get("Type1"),
            ["BaseFont"] = PdfName.Get("SourceSans3"),
            ["FirstChar"] = new PdfInteger(32),
            ["LastChar"] = new PdfInteger(126),
            ["Widths"] = new PdfArray([.. Enumerable.Range(32, 95).Select(_ => (PdfObject)new PdfInteger(500))]),
            ["Encoding"] = PdfName.Get("WinAnsiEncoding"),
            ["FontDescriptor"] = pdf.Objects.Add(new PdfDictionary
            {
                ["Type"] = PdfName.Get("FontDescriptor"),
                ["FontName"] = PdfName.Get("SourceSans3"),
                ["Flags"] = new PdfInteger(32),
                ["FontFile3"] = pdf.Objects.Add(program),
            }),
        };
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = pdf.Objects.Add(font) } };
        page.SetContent(PdfContent.Parse("BT /F1 24 Tf 72 700 Td (Quick brown fox) Tj ET"u8));

        Assert.Equal(0, FontSubsetter.Run(pdf).Fonts);
        Assert.IsType<PdfReference>(program.Dictionary["Filter"]);
        Assert.IsType<PdfReference>(program.Dictionary["DecodeParms"]);
    }

    [Fact]
    public void EveryNameOfADisorderedTreeIsFoundWithoutReadingItEachTime()
    {
        const int Count = 5000;
        // The first two names are out of order, so lookups cannot walk the tree.
        int[] order = [1, 0, .. Enumerable.Range(2, Count - 2)];
        StringBuilder names = new();
        foreach (int i in order)
        {
            names.Append(System.Globalization.CultureInfo.InvariantCulture, $"(n{i:D5}) [3 0 R /Fit] ");
        }

        using PdfDocument pdf = PdfDocument.Open(Document("/Names << /Dests << /Names [" + names + "] >> >>", (3, "<< >>")));
        Assert.True(pdf.NamedDestinations.TryGet("n00000", out _));
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 500; i++)
        {
            Assert.True(pdf.NamedDestinations.TryGet($"n{i:D5}", out _));
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20L * 1024 * 1024);
        Assert.Single(pdf.Warnings, w => w.Code == PdfWarningCode.MalformedTree);
        pdf.NamedDestinations.Remove("n00001");
        Assert.False(pdf.NamedDestinations.TryGet("n00001", out _));
    }

    private static void Draw(PdfDocument pdf, PdfStream image)
    {
        PdfPage page = pdf.Pages.AddBlank();
        page.Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["Im"] = pdf.Objects.Add(image) } };
        page.SetContent(PdfContent.Parse("q 100 0 0 100 10 10 cm /Im Do Q"u8));
    }
}
