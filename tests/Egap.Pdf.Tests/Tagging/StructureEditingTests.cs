using System.Text;

namespace Egap.Pdf.Tests.Tagging;

/// <summary>Marked-content ids, a tree written in the catalog, and what imported pages bring of their structure.</summary>
public sealed class StructureEditingTests
{
    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output);
        return output.ToArray();
    }

    private static PdfPage Page(PdfDocument pdf, string content)
    {
        PdfPage page = pdf.Pages.AddBlank(new PdfRectangle(0, 0, 100, 100));
        page.SetContent(PdfContent.Parse(Encoding.ASCII.GetBytes(content)));
        return page;
    }

    private static int[] Ids(PdfStructureElement element)
    {
        return [.. element.Children.OfType<PdfMarkedContentReference>().Select(m => m.Mcid)];
    }

    [Fact]
    public void SavingALongParentTreeAllocatesInProportion()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        PdfStructureElement paragraph = pdf.Structure.Add(PdfStructureType.P);
        for (int mcid = 0; mcid < 4000; mcid++)
        {
            paragraph.AddMarkedContent(page, mcid);
        }

        using MemoryStream output = new();
        long before = GC.GetAllocatedBytesForCurrentThread();
        pdf.Save(output);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 40_000_000, $"{allocated:N0} bytes");
    }

    [Fact]
    public void ANewTagTakesAnIdAfterThoseNamedInPropertiesAndElements()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage named = Page(pdf, "/P /MC0 BDC EMC");
        named.Resources = new PdfDictionary { ["Properties"] = new PdfDictionary { ["MC0"] = new PdfDictionary { ["MCID"] = new PdfInteger(3) } } };
        PdfPage listed = Page(pdf, "");
        pdf.Structure.Add(PdfStructureType.P).AddMarkedContent(listed, 5);

        PdfStructureElement first = pdf.Structure.Add(PdfStructureType.P);
        PdfStructureElement second = pdf.Structure.Add(PdfStructureType.P);
        using (PdfCanvas canvas = new(named))
        {
            canvas.BeginTag(first);
            canvas.EndTag();
        }

        using (PdfCanvas canvas = new(listed))
        {
            canvas.BeginTag(second);
            canvas.EndTag();
        }

        Assert.Equal([4], Ids(first));
        Assert.Equal([6], Ids(second));
    }

    [Fact]
    public void ATreeWrittenInTheCatalogKeepsItsElements()
    {
        using PdfDocument pdf = PdfDocument.Create();
        Page(pdf, "");
        pdf.Catalog["StructTreeRoot"] = new PdfDictionary
        {
            ["Type"] = PdfName.Get("StructTreeRoot"),
            ["RoleMap"] = new PdfDictionary { ["Mine"] = PdfName.Get("P") },
            ["K"] = pdf.Objects.Add(new PdfDictionary { ["Type"] = PdfName.Get("StructElem"), ["S"] = PdfName.Get("Mine") }),
        };

        pdf.Structure.Add(PdfStructureType.H1);
        pdf.Structure.SetRole("Theirs", PdfStructureType.P);

        using PdfDocument saved = PdfDocument.Open(Save(pdf));
        Assert.Equal(["Mine", "H1"], saved.Structure.Children.Select(c => c.Type.Name));
        Assert.Equal(["Mine", "Theirs"], saved.Structure.RoleMap.Keys.Order());
        Assert.IsType<PdfReference>(saved.Catalog["StructTreeRoot"]);
    }

    [Theory]
    [InlineData("P")]
    [InlineData("Document")]
    public void AnImportedTopElementWithContentOfItsOwnComesWhole(string type)
    {
        using PdfDocument source = PdfDocument.Create();
        PdfPage page = Page(source, "/P <</MCID 0>> BDC EMC");
        PdfStructureElement top = source.Structure.Add(new PdfStructureType(type));
        top.Language = "nb";
        top.AddMarkedContent(page, 0);
        using PdfDocument target = PdfDocument.Create();
        Page(target, "");
        target.Structure.Add(new PdfStructureType(type));

        target.Pages.Import(source, [0]);

        PdfStructureElement copy = Assert.Single(target.Structure.Children.SelectMany(c => c.Elements.Append(c)), e => e.Language == "nb");
        Assert.Equal([0], Ids(copy));
    }

    [Fact]
    public void TheLanguageOfAMergedTopElementGoesToItsChildren()
    {
        using PdfDocument source = PdfDocument.Create();
        PdfPage page = Page(source, "/P <</MCID 0>> BDC EMC");
        PdfStructureElement top = source.Structure.Add(PdfStructureType.Document);
        top.Language = "nb";
        top.Add(PdfStructureType.P).AddMarkedContent(page, 0);
        using PdfDocument target = PdfDocument.Create();
        Page(target, "");
        target.Structure.Add(PdfStructureType.Document).Language = "en";

        target.Pages.Import(source, [0]);

        Assert.Equal("nb", Assert.Single(target.Structure.Root!.Elements).Language);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheCataloguesLanguageComesWithImportedPages(bool merged)
    {
        using PdfDocument source = PdfDocument.Create();
        PdfPage page = Page(source, "/P <</MCID 0>> BDC EMC");
        source.Catalog["Lang"] = PdfString.FromText("de-DE");
        source.Structure.Add(PdfStructureType.Document).Add(PdfStructureType.P).AddMarkedContent(page, 0);
        using PdfDocument target = PdfDocument.Create();
        target.Catalog["Lang"] = PdfString.FromText("en-US");
        Page(target, "");
        if (merged)
        {
            target.Structure.Add(PdfStructureType.Document);
        }

        target.Pages.Import(source, [0]);

        PdfStructureElement came = merged ? Assert.Single(target.Structure.Root!.Elements) : target.Structure.Root!;
        Assert.Equal("de-DE", came.Language);
    }

    /// <summary>A page with a header cell of id h1 and a data cell that names it, and a note on a second page.</summary>
    private static PdfDocument Table()
    {
        PdfDocument pdf = PdfDocument.Create();
        PdfPage page = Page(pdf, "/TH <</MCID 0>> BDC EMC /TD <</MCID 1>> BDC EMC");
        PdfPage other = Page(pdf, "/P <</MCID 0>> BDC EMC");
        PdfStructureElement document = pdf.Structure.Add(PdfStructureType.Document);
        PdfStructureElement header = document.Add(PdfStructureType.TH);
        header.Dictionary["ID"] = PdfString.FromText("h1");
        header.AddMarkedContent(page, 0);
        PdfStructureElement cell = document.Add(PdfStructureType.TD);
        cell.AddAttributes("Table", new PdfDictionary { ["Headers"] = new PdfArray { PdfString.FromText("h1") } });
        cell.AddMarkedContent(page, 1);
        PdfStructureElement note = document.Add(PdfStructureType.P);
        note.ActualText = "secret note";
        note.AddMarkedContent(other, 0);
        cell.Dictionary["Ref"] = new PdfArray { note.Reference!, header.Reference! };
        return pdf;
    }

    [Fact]
    public void ImportedCellsStillNameTheirHeaders()
    {
        using PdfDocument source = Table();
        using PdfDocument target = PdfDocument.Create();

        target.Pages.Import(source, [0]);
        target.Pages.Import(source, [0]);

        using PdfDocument saved = PdfDocument.Open(Save(target));
        List<PdfStructureElement> elements = [.. saved.Structure.Descendants()];
        string[] ids = [.. elements.Where(e => e.Type.Name == "TH").Select(e => e.Dictionary.GetText("ID")!)];
        Assert.Equal(["h1", "h1-2"], ids);
        Assert.Equal(ids, elements.Where(e => e.Type.Name == "TD").Select(e => ((PdfString)e.Attributes[0].Get<PdfArray>("Headers")![0]).ToText()));
        PdfDictionary tree = saved.Catalog.Get<PdfDictionary>("StructTreeRoot")!.Get<PdfDictionary>("IDTree")!;
        Assert.Equal(4, tree.Get<PdfArray>("Names")!.Count);
    }

    [Fact]
    public void ManyElementsOfOneIdAreRenamedWithoutTryingEachNumberAgain()
    {
        const int count = 3000;
        using PdfDocument source = PdfDocument.Create();
        PdfPage page = Page(source, "/P <</MCID 0>> BDC EMC");
        PdfStructureElement document = source.Structure.Add(PdfStructureType.Document);
        for (int i = 0; i < count; i++)
        {
            PdfStructureElement element = document.Add(PdfStructureType.P);
            element.Dictionary["ID"] = PdfString.FromText("a");
            element.AddMarkedContent(page, 0);
        }

        using PdfDocument target = PdfDocument.Create();
        long before = GC.GetAllocatedBytesForCurrentThread();
        target.Pages.Import(source, [0]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Trying every number from 2 for each element takes 4.5 million look-ups.
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes were allocated.");
        Assert.Equal(count, target.Structure.Descendants().Select(e => e.Dictionary.GetText("ID")).OfType<string>().Distinct().Count());
    }

    [Fact]
    public void ImportLeavesOutReferencesToElementsItDoesNotBring()
    {
        using PdfDocument source = Table();
        using PdfDocument target = PdfDocument.Create();

        target.Pages.Import(source, [0]);

        PdfStructureElement cell = target.Structure.Descendants().Single(e => e.Type.Name == "TD");
        PdfStructureElement header = target.Structure.Descendants().Single(e => e.Type.Name == "TH");
        Assert.Same(header.Dictionary, Assert.Single(cell.Dictionary.Get<PdfArray>("Ref")!).Resolve());
        using PdfDocument saved = PdfDocument.Open(Save(target));
        Assert.DoesNotContain(
            saved.Objects.Select(r => r.Resolve()).OfType<PdfDictionary>(),
            d => d.GetText("ActualText") == "secret note");
    }
}
