using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Egap.Pdf.Objects;

namespace Egap.Pdf.Tests.PdfA;

/// <summary>PDF/A conversion of forms, attachments and colour spaces that files write in less usual ways.</summary>
public sealed class PdfAFormAndFileTests
{
    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }

    /// <summary>A form that asks viewers to draw it, with text the standard 14 fonts cannot show and, maybe, a stored appearance.</summary>
    private static PdfDocument UndrawableForm(bool stored)
    {
        PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfTextField field = pdf.Form.AddTextField("name", 0, new PdfRectangle(72, 700, 300, 720), new PdfTextFieldOptions { Value = "plain" });
        field.Value = "\u4E2D\u6587";
        if (stored)
        {
            PdfStream drawn = new(new PdfDictionary
            {
                ["Type"] = PdfName.Get("XObject"),
                ["Subtype"] = PdfName.Get("Form"),
                ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(228), new PdfInteger(20) },
            });
            drawn.SetDecodedBytes("0 0 10 10 re f"u8);
            field.Widgets[0].Dictionary["AP"] = new PdfDictionary { ["N"] = pdf.Objects.Add(drawn) };
        }

        pdf.Form.NeedAppearances = true;
        return pdf;
    }

    /// <summary>The breaking file with <paramref name="properties"/> as its XMP metadata.</summary>
    private static PdfDocument WithXmp(string properties)
    {
        PdfDocument pdf = PdfDocument.Open(PdfAConvertTests.Breaking());
        string xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
            + "<rdf:Description rdf:about='' xmlns:dc='http://purl.org/dc/elements/1.1/' xmlns:ex='http://example.com/ns/'"
            + " xmlns:pdfaExtension='http://www.aiim.org/pdfa/ns/extension/' xmlns:pdfaSchema='http://www.aiim.org/pdfa/ns/schema#'"
            + " xmlns:pdfaProperty='http://www.aiim.org/pdfa/ns/property#'>" + properties + "</rdf:Description></rdf:RDF></x:xmpmeta>";
        PdfStream metadata = new(new PdfDictionary { ["Type"] = PdfName.Get("Metadata"), ["Subtype"] = PdfName.Get("XML") });
        metadata.SetDecodedBytes(Encoding.UTF8.GetBytes(xmp), compress: false);
        pdf.Catalog["Metadata"] = pdf.Objects.Add(metadata);
        return pdf;
    }

    [Theory]
    [InlineData(PdfAConformance.PdfA1b, 1)]
    [InlineData(PdfAConformance.PdfA2b, 2)]
    public void TheAuthorIsOneCreatorForPdfA1(PdfAConformance conformance, int creators)
    {
        using PdfDocument pdf = WithXmp("<dc:creator><rdf:Seq><rdf:li>Ada</rdf:li><rdf:li>Bo</rdf:li></rdf:Seq></dc:creator>");
        pdf.Trailer.Get<PdfDictionary>("Info")!["Author"] = PdfString.FromText("Ada; Bo");

        PdfAReport report = PdfAConverter.Convert(pdf, conformance);

        Assert.True(report.Succeeded, report.ToString());
        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        XNamespace rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        XElement creator = saved.Metadata.GetXmp()!.Descendants(XName.Get("creator", "http://purl.org/dc/elements/1.1/")).Single();
        Assert.Equal(creators, creator.Descendants(rdf + "li").Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnExtensionSchemaMayMixElementsAndAttributes(bool attributeSchema)
    {
        const string uri = "http://example.com/ns/";
        const string details = "<pdfaProperty:valueType>Text</pdfaProperty:valueType><pdfaProperty:category>external</pdfaProperty:category><pdfaProperty:description>A code</pdfaProperty:description>";
        string schema = attributeSchema
            ? $"<rdf:li><rdf:Description pdfaSchema:schema='S' pdfaSchema:namespaceURI='{uri}' pdfaSchema:prefix='ex'><pdfaSchema:property><rdf:Seq>"
                + $"<rdf:li rdf:parseType='Resource'><pdfaProperty:name>Code</pdfaProperty:name>{details}</rdf:li></rdf:Seq></pdfaSchema:property></rdf:Description></rdf:li>"
            : $"<rdf:li rdf:parseType='Resource'><pdfaSchema:schema>S</pdfaSchema:schema><pdfaSchema:namespaceURI>{uri}</pdfaSchema:namespaceURI><pdfaSchema:prefix>ex</pdfaSchema:prefix>"
                + $"<pdfaSchema:property><rdf:Seq><rdf:li><rdf:Description pdfaProperty:name='Code'>{details}</rdf:Description></rdf:li></rdf:Seq></pdfaSchema:property></rdf:li>";
        using PdfDocument pdf = WithXmp($"<pdfaExtension:schemas><rdf:Bag>{schema}</rdf:Bag></pdfaExtension:schemas><ex:Code>42</ex:Code>");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.DoesNotContain(report.Fixes, i => i.Clause == "6.6.2.3");
        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        Assert.Contains("42", saved.Metadata.GetXmp()!.Descendants(XName.Get("Code", uri)).Single().Value, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAttachedPdfAOfALevelEgapDoesNotWriteCounts()
    {
        using PdfDocument inner = WithXmp("<pdfaid:part xmlns:pdfaid='http://www.aiim.org/pdfa/ns/id/'>1</pdfaid:part>"
            + "<pdfaid:conformance xmlns:pdfaid='http://www.aiim.org/pdfa/ns/id/'>A</pdfaid:conformance>");
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Attachments.Add("old.pdf", Save(inner), PdfAttachmentRelationship.Data, "application/pdf");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoOutputIntentKeepsAReferenceToAProfileOutsideTheFile(bool alsoPdfA)
    {
        using PdfDocument pdf = PdfDocument.Open(PdfAConvertTests.Breaking());
        if (alsoPdfA)
        {
            Assert.True(PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b).Succeeded);
        }

        PdfArray intents = pdf.Catalog.Get<PdfArray>("OutputIntents") ?? [];
        intents.Add(new PdfDictionary
        {
            ["Type"] = PdfName.Get("OutputIntent"),
            ["S"] = PdfName.Get("GTS_PDFX"),
            ["OutputConditionIdentifier"] = PdfString.FromText("FOGRA39"),
            ["DestOutputProfileRef"] = new PdfDictionary { ["ProfileName"] = PdfString.FromText("FOGRA39") },
        });
        pdf.Catalog["OutputIntents"] = intents;

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.All(pdf.Catalog.Get<PdfArray>("OutputIntents")!, i => Assert.False(((PdfDictionary)i.Resolve()).ContainsKey("DestOutputProfileRef")));
    }

    [Theory]
    [InlineData("/Cs0")]
    [InlineData("[/I /Cs0 1 <000000FFFFFF>]")]
    public void AFormGetsTheColourSpaceItsInlineImageNames(string space)
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray { new PdfInteger(0), new PdfInteger(0), new PdfInteger(10), new PdfInteger(10) },
        });
        form.SetDecodedBytes(Encoding.ASCII.GetBytes($"q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS {space} ID \0\0\0 EI Q"));
        PdfStream content = new(new PdfDictionary());
        content.SetDecodedBytes("/Fm0 Do"u8);
        PdfDictionary page = pdf.Pages[0].Dictionary;
        page["Contents"] = pdf.Objects.Add(content);
        page["Resources"] = new PdfDictionary
        {
            ["ColorSpace"] = new PdfDictionary { ["Cs0"] = PdfName.Get("DeviceRGB") },
            ["XObject"] = new PdfDictionary { ["Fm0"] = pdf.Objects.Add(form) },
        };

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.NotNull(form.Dictionary.Get<PdfDictionary>("Resources")?.Get<PdfDictionary>("ColorSpace")?.Get("Cs0"));
    }

    /// <summary>
    /// A PDF/A-2b file with a form to be drawn, whose embedded font has widths for <c>a</c> and for a private-use
    /// character but a glyph for <c>a</c> alone.
    /// </summary>
    private static PdfDocument FormInAFontOfOneGlyph(string value)
    {
        byte[] converted;
        using (PdfDocument shown = PdfDocument.Open(PdfAConvertTests.Breaking("BT /F1 12 Tf 72 700 Td (a) Tj ET")))
        {
            Assert.True(PdfAConverter.Convert(shown, PdfAConformance.PdfA2b).Succeeded);
            converted = Save(shown);
        }

        PdfDocument pdf = PdfDocument.Open(converted);
        PdfReference font = (PdfReference)pdf.Pages[0].Dictionary.Get<PdfDictionary>("Resources")!.Get<PdfDictionary>("Font")!["F1"]!;
        PdfDictionary dictionary = (PdfDictionary)font.Resolve();
        dictionary["FirstChar"] = new PdfInteger(97);
        dictionary["LastChar"] = new PdfInteger(98);
        dictionary["Widths"] = new PdfArray { new PdfInteger(556), new PdfInteger(556) };
        dictionary["Encoding"] = new PdfDictionary
        {
            ["BaseEncoding"] = PdfName.Get("WinAnsiEncoding"),
            ["Differences"] = new PdfArray { new PdfInteger(98), PdfName.Get("uniE000") },
        };
        dictionary.Remove("ToUnicode");
        PdfTextField field = pdf.Form.AddTextField("name", 0, new PdfRectangle(72, 600, 300, 620), new PdfTextFieldOptions());
        pdf.Catalog.Get<PdfDictionary>("AcroForm")!["DR"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        field.Dictionary["DA"] = PdfString.FromText("/F1 12 Tf 0 g");
        field.Dictionary["V"] = PdfString.FromText(value);
        foreach (PdfWidgetAnnotation widget in field.Widgets)
        {
            widget.Dictionary.Remove("AP");
        }

        pdf.Form.NeedAppearances = true;
        return pdf;
    }

    [Fact]
    public void WhatADrawnFieldWouldBreakIsSeenBeforeAnythingChanges()
    {
        using PdfDocument pdf = FormInAFontOfOneGlyph("a\uE000");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA3b);

        Assert.False(report.Succeeded, report.ToString());
        Assert.Empty(report.Fixes);
        Assert.True(pdf.Form.NeedAppearances);
        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        Assert.True(PdfAConverter.Check(saved, PdfAConformance.PdfA2b).Issues.All(i => i.Clause != "6.6.4"));
    }

    [Fact]
    public void AFieldDrawnInAFontThatHasItsLettersConverts()
    {
        using PdfDocument pdf = FormInAFontOfOneGlyph("a");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA3b);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream drawn = pdf.Form.GetTerminalFields().Single().Widgets[0].GetAppearance()!;
        Assert.Contains("(a)", Encoding.Latin1.GetString(drawn.GetDecodedBytes()), StringComparison.Ordinal);
    }

    [Fact]
    public void AFieldWithAValueAndNoAppearanceIsDrawnWithItsText()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        PdfTextField field = pdf.Form.AddTextField("name", 0, new PdfRectangle(72, 700, 300, 720), new PdfTextFieldOptions { Value = "shown" });
        field.Widgets[0].Dictionary.Remove("AP");

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        PdfStream drawn = saved.Form.GetTerminalFields().Single().Widgets[0].GetAppearance()!;
        Assert.Contains("(shown)", Encoding.Latin1.GetString(drawn.GetDecodedBytes()), StringComparison.Ordinal);
    }

    [Fact]
    public void AStoredAppearanceIsKeptForTextThatCannotBeDrawn()
    {
        using PdfDocument pdf = UndrawableForm(stored: true);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.True(report.Succeeded, report.ToString());
        PdfStream kept = pdf.Form.GetTerminalFields().Single().Widgets[0].GetAppearance()!;
        Assert.Equal("0 0 10 10 re f", Encoding.ASCII.GetString(kept.GetDecodedBytes()));
    }

    [Fact]
    public void TextThatCannotBeDrawnAndHasNoAppearanceIsAnUnmetRule()
    {
        using PdfDocument pdf = UndrawableForm(stored: false);

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA2b);

        Assert.False(report.Succeeded);
        Assert.Contains(report.Unmet, i => !i.Fixable && i.Description.Contains("cannot be drawn", StringComparison.Ordinal));
        Assert.Empty(report.Fixes);
        Assert.True(pdf.Form.NeedAppearances);
    }

    [Fact]
    public void AnAssociatedFilesArrayThatIsAnObjectOfItsOwnGainsTheMissingFile()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Attachments.Add("a.txt", "a"u8, PdfAttachmentRelationship.Data, "text/plain");
        pdf.Attachments.Add("b.txt", "b"u8, PdfAttachmentRelationship.Data, "text/plain");
        PdfArray listed = pdf.Catalog.Get<PdfArray>("AF")!;
        pdf.Catalog["AF"] = pdf.Objects.Add(new PdfArray([listed[0]]));

        PdfAReport report = PdfAConverter.Convert(pdf, PdfAConformance.PdfA3b);

        Assert.True(report.Succeeded, report.ToString());
        Assert.Equal(2, pdf.Catalog.Get<PdfArray>("AF")!.Count);
    }

    [Fact]
    public void SeparationSpacesThatShareTintStreamsDecodeEachOnce()
    {
        byte[] input;
        using (PdfDocument made = PdfDocument.Create())
        {
            made.Pages.AddBlank();
            PdfReference first = Tint(made), second = Tint(made);
            PdfArray spaces = [];
            for (int i = 0; i < 100; i++)
            {
                spaces.Add(new PdfArray { PdfName.Get("Separation"), PdfName.Get("Gold"), PdfName.Get("DeviceRGB"), i == 0 ? first : second });
            }

            made.Catalog["Spaces"] = made.Objects.Add(spaces);
            input = Save(made);
        }

        using PdfDocument pdf = PdfDocument.Open(input);
        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfAReport report = PdfAConverter.Check(pdf, PdfAConformance.PdfA2b);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.DoesNotContain(report.Issues, i => i.Clause == "6.2.4.4");
        Assert.True(allocated < 100_000_000, allocated.ToString(CultureInfo.InvariantCulture));

        static PdfReference Tint(PdfDocument document)
        {
            PdfStream function = new(new PdfDictionary { ["FunctionType"] = new PdfInteger(4) });
            function.SetDecodedBytes(new byte[2_000_000]);
            return document.Objects.Add(function);
        }
    }
}
