using Egap.Pdf;

namespace Egap.Documents.Tests.Pdf;

/// <summary>A one-page document from content stream text with a structure tree written by hand.</summary>
internal sealed class TaggedRawPdf
{
    private readonly PdfReference page;
    private readonly List<PdfObject> roots = [];

    public TaggedRawPdf(string content)
    {
        Document = RawPdf.Page(content);
        page = Document.Pages[0].Reference!;
    }

    public PdfDocument Document { get; }

    /// <summary>An element of <paramref name="type"/> on the page, holding marked-content ids (integers), other elements or references.</summary>
    public PdfReference Element(string type, params object[] kids)
    {
        PdfDictionary element = new()
        {
            ["Type"] = PdfName.Get("StructElem"),
            ["S"] = PdfName.Get(type),
            ["Pg"] = page,
            ["K"] = new PdfArray(kids.Select(k => k is int mcid ? new PdfInteger(mcid) : (PdfObject)k)),
        };
        return Document.Objects.Add(element);
    }

    /// <summary>A reference to marked content <paramref name="mcid"/> of a form.</summary>
    public PdfDictionary InForm(PdfReference form, int mcid)
    {
        return new() { ["Type"] = PdfName.Get("MCR"), ["Pg"] = page, ["Stm"] = form, ["MCID"] = new PdfInteger(mcid) };
    }

    /// <summary>A form XObject named <paramref name="name"/> on the page, with Helvetica as <c>/F1</c>.</summary>
    public PdfReference Form(string name, string content, bool ownTags = true)
    {
        PdfStream form = new(new PdfDictionary
        {
            ["Type"] = PdfName.Get("XObject"),
            ["Subtype"] = PdfName.Get("Form"),
            ["BBox"] = new PdfArray([new PdfInteger(0), new PdfInteger(0), new PdfInteger(612), new PdfInteger(792)]),
        });
        if (ownTags)
        {
            form.Dictionary["StructParents"] = new PdfInteger(1);
        }

        form.SetEncodedBytes(System.Text.Encoding.Latin1.GetBytes(content));
        PdfReference font = Document.Objects.Add(RawPdf.Font("Helvetica"));
        form.Dictionary["Resources"] = new PdfDictionary { ["Font"] = new PdfDictionary { ["F1"] = font } };
        PdfReference reference = Document.Objects.Add(form);
        Document.Pages[0].Resources!["XObject"] = new PdfDictionary { [PdfName.Get(name)] = reference };
        return reference;
    }

    public PdfDocument Tree(params PdfReference[] elements)
    {
        roots.AddRange(elements.Cast<PdfObject>());
        Document.Catalog["StructTreeRoot"] = Document.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("StructTreeRoot"), ["K"] = new PdfArray(roots) });
        return Document;
    }
}
