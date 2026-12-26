using System.Xml.Linq;

namespace Egap.Spreadsheets.Tests;

/// <summary>What a saved workbook says about its tabs, frozen panes and default row height after changes.</summary>
public sealed class XlsxViewSaveTests
{
    private static readonly XNamespace Ns = XlsxSeed.Main;

    private static Workbook ThreeSheets(int active)
    {
        Workbook book = Workbook.Create();
        book.Worksheets.Add("Two");
        book.Worksheets.Add("Three");
        (_, MemoryStream package) = XlsxSeed.RoundTrip(book);
        Dictionary<string, byte[]> parts = XlsxSeed.Parts(package);
        XDocument workbook = XlsxSeed.Xml(parts, "xl/workbook.xml");
        workbook.Root!.Element(Ns + "bookViews")?.Remove();
        workbook.Root.Element(Ns + "sheets")!.AddBeforeSelf(new XElement(Ns + "bookViews",
            new XElement(Ns + "workbookView", active == 0 ? null : new XAttribute("activeTab", active))));
        parts["xl/workbook.xml"] = WorkbookPackages.Bytes(workbook.ToString(SaveOptions.DisableFormatting));
        Workbook loaded = Workbook.Load(Zip(parts));
        loaded.Worksheets[active].View.Selected = true;
        return Workbook.Load(XlsxSeed.RoundTrip(loaded).Package);
    }

    private static MemoryStream Zip(Dictionary<string, byte[]> parts)
    {
        MemoryStream made = new();
        using (System.IO.Compression.ZipArchive zip = new(made, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in parts)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        made.Position = 0;
        return made;
    }

    /// <summary>The name of the tab the saved file opens on, and those of the sheets it marks selected.</summary>
    private static (string Active, string Selected) Tabs(Workbook book)
    {
        Dictionary<string, byte[]> parts = XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package);
        XElement workbook = XlsxSeed.Xml(parts, "xl/workbook.xml").Root!;
        int active = (int?)workbook.Element(Ns + "bookViews")?.Element(Ns + "workbookView")?.Attribute("activeTab") ?? 0;
        string[] names = [.. workbook.Element(Ns + "sheets")!.Elements().Select(s => (string)s.Attribute("name")!)];
        string[] selected = [.. book.Worksheets.Select(s => s.Name).Where(name => Selected(parts, workbook, name))];
        return (names[active], string.Join(",", selected));
    }

    private static bool Selected(Dictionary<string, byte[]> parts, XElement workbook, string name)
    {
        XNamespace r = WorkbookPackages.Rel.TrimEnd('/');
        string id = (string)workbook.Element(Ns + "sheets")!.Elements().Single(s => (string?)s.Attribute("name") == name).Attribute(r + "id")!;
        XElement relationship = XlsxSeed.Xml(parts, "xl/_rels/workbook.xml.rels").Root!.Elements().Single(e => (string?)e.Attribute("Id") == id);
        string target = ((string)relationship.Attribute("Target")!).TrimStart('/');
        XElement sheet = XlsxSeed.Xml(parts, target.StartsWith("xl/", StringComparison.Ordinal) ? target : "xl/" + target).Root!;
        return (string?)sheet.Element(Ns + "sheetViews")?.Element(Ns + "sheetView")?.Attribute("tabSelected") == "1";
    }

    [Fact]
    public void ASheetInsertedBeforeTheOpenOneLeavesItOpen()
    {
        Workbook book = ThreeSheets(0);
        string open = book.Worksheets[0].Name;

        book.Worksheets.Insert(0, "Cover");

        Assert.Equal((open, open), Tabs(book));
    }

    [Fact]
    public void RemovingAnEarlierSheetLeavesTheSameOneOpen()
    {
        Workbook book = ThreeSheets(2);

        book.Worksheets.Remove(book.Worksheets[0]);

        Assert.Equal(("Three", "Three"), Tabs(book));
    }

    [Fact]
    public void RemovingTheOpenSheetOpensAndSelectsAnother()
    {
        Workbook book = ThreeSheets(1);

        book.Worksheets.Remove(book.Worksheets[1]);

        Assert.Equal(("Three", "Three"), Tabs(book));
    }

    [Fact]
    public void NewFrozenPanesStartAtTheTopOfTheSheet()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(before: "<sheetViews><sheetView topLeftCell=\"A50\" workbookViewId=\"0\"/></sheetViews>"));

        book.Worksheets[0].View.FrozenRows = 1;

        XElement view = XlsxSeed.Xml(XlsxSeed.Parts(XlsxSeed.RoundTrip(book).Package), "xl/worksheets/sheet1.xml").Descendants(Ns + "sheetView").Single();
        Assert.Null(view.Attribute("topLeftCell"));
        Assert.Equal("A2", (string?)view.Element(Ns + "pane")!.Attribute("topLeftCell"));
    }

    [Fact]
    public void ADefaultRowHeightSetOnALoadedSheetStays()
    {
        Workbook book = Workbook.Load(WorkbookPackages.XlsxFile(before: "<sheetFormatPr defaultRowHeight=\"15\"/>"));

        book.Worksheets[0].DefaultRowHeight = 30;

        Workbook saved = XlsxSeed.RoundTrip(book).Book;
        Assert.Equal(30, saved.Worksheets[0].DefaultRowHeight);
        XElement format = XlsxSeed.Xml(XlsxSeed.Parts(XlsxSeed.RoundTrip(saved).Package), "xl/worksheets/sheet1.xml").Descendants(Ns + "sheetFormatPr").Single();
        Assert.Equal("1", (string?)format.Attribute("customHeight"));
    }
}
