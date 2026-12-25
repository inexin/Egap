using System.Text.Json;

using Egap.Documents.Pdf;

namespace Egap.Documents.Tests.Docling;

/// <summary>DoclingDocument JSON that is broken, odd or far larger than what it holds.</summary>
public sealed class DoclingLimitTests
{
    private static string Json(string body, string texts = "", string tables = "", string groups = "", string pictures = "") =>
        $$$$$"""{"schema_name":"DoclingDocument","body":{"children":[{{{{{body}}}}}]},"texts":[{{{{{texts}}}}}],"tables":[{{{{{tables}}}}}],"groups":[{{{{{groups}}}}}],"pictures":[{{{{{pictures}}}}}],"pages":{"1":{"page_no":1,"size":{"width":612,"height":792}}}}""";

    private static string Ref(string path) => $$"""{"$ref":"{{path}}"}""";

    private static string Item(int index, string text, string label = "text", string extra = "") =>
        $$"""{"self_ref":"#/texts/{{index}}","label":"{{label}}","text":"{{text}}"{{extra}}}""";

    private static string Grid(int rows, int columns, string cells) =>
        $$$$$"""{"self_ref":"#/tables/0","data":{"num_rows":{{{{{rows}}}}},"num_cols":{{{{{columns}}}}},"table_cells":[{{{{{cells}}}}}]}}""";

    private static string Cell(int row, int rows, int column, int columns) =>
        $$"""{"start_row_offset_idx":{{row}},"end_row_offset_idx":{{rows}},"start_col_offset_idx":{{column}},"end_col_offset_idx":{{columns}},"text":"c"}""";

    [Theory]
    [InlineData("""{"body":{"children":[]},"pages":{"1":{}}}""")]
    [InlineData("""{"body":{"children":[]},"pages":{"1":{"page_no":"one","size":{}}}}""")]
    [InlineData("""{"body":{"children":[{"$ref":5}]}}""")]
    [InlineData("""{"body":{"children":[{"$ref":"#/tables/0"}]},"tables":[{"self_ref":"#/tables/0"}]}""")]
    public void BrokenValuesGiveTheDocumentedExceptions(string json)
    {
        Assert.Throws<JsonException>(() => DoclingJson.Read(json));
        string file = Path.Combine(Path.GetTempPath(), $"egap-docling-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{"schema_name":"DoclingDocument",""" + json[1..]);
        try
        {
            Assert.Throws<DocumentException>(() => Document.Load(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ItemsThatListEachOtherAreReadOnce() => ChildProcess.Run(typeof(DoclingLimitTests), nameof(ItemsThatListEachOtherAreReadOnce), () =>
    {
        string groups = $$"""{"self_ref":"#/groups/0","children":[{{Ref("#/groups/0")}},{{Ref("#/texts/0")}},{{Ref("#/texts/00")}},{{Ref("#/groups/00")}}]}""";
        Document document = DoclingJson.ToDocument(Json(Ref("#/groups/0") + "," + Ref("#/groups/0"), Item(0, "once"), groups: groups));
        Assert.Equal("once", document.GetText().Trim());
    });

    [Fact]
    public void ItemsNestedTooDeepAreRefused()
    {
        string groups = string.Join(",", Enumerable.Range(0, 1000).Select(i => $$"""{"self_ref":"#/groups/{{i}}","children":[{{Ref("#/groups/" + (i + 1))}}]}"""));
        Assert.Throws<DocumentLimitException>(() => DoclingJson.Read(Json(Ref("#/groups/0"), groups: groups)));
    }

    [Fact]
    public void ItemsWithoutProvenanceAreRead()
    {
        string picture = """{"self_ref":"#/pictures/0","image":{"uri":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg=="}}""";
        Document document = DoclingJson.ToDocument(Json(Ref("#/texts/0") + "," + Ref("#/pictures/0"), Item(0, "kept", extra: ",\"prov\":[]"), pictures: picture));
        Assert.Contains("kept", document.GetText(), StringComparison.Ordinal);
        Picture read = Assert.Single(document.Descendants().OfType<Picture>());
        Assert.True(read.Width > 0 && read.Height > 0);
    }

    [Fact]
    public void SizesAndPositionsOutOfRangeAreBounded()
    {
        string json = """{"body":{"children":[{"$ref":"#/pictures/0"}]},"pictures":[{"self_ref":"#/pictures/0","image":{"uri":"data:image/png;base64,iVBORw0KGgo="},"prov":[{"page_no":1,"bbox":{"l":-1e999,"t":1e999,"r":1e300,"b":-5}}]}],"pages":{"1":{"page_no":1,"size":{"width":-5,"height":1e999}}}}""";
        PdfPageLayout page = Assert.Single(DoclingJson.Read(json));
        Assert.Equal((612f, 792f), (page.Width, page.Height));
        DoclingJson.ToDocument(json);
    }

    [Fact]
    public void NumberedItemsKeepTheirNumbers()
    {
        (string Marker, string Text)[] items = [("3.", "three"), ("4.", "four"), ("(a)", "a"), ("(b)", "b"), ("(c)", "c")];
        string texts = string.Join(",", items.Select((x, i) => Item(i, x.Marker + " " + x.Text, "list_item", $",\"marker\":\"{x.Marker}\"")));
        Document document = DoclingJson.ToDocument(Json(string.Join(",", items.Select((_, i) => Ref("#/texts/" + i))), texts));
        Assert.Equal(items.Select(x => x.Marker), document.Descendants().OfType<Paragraph>().Select(p => p.ListLabel?.Text));
    }

    [Fact]
    public void SpansEndWhereTheTableDoes()
    {
        string json = Json(Ref("#/tables/0"), tables: Grid(2, 2, Cell(0, 2_000_000, 0, 1) + "," + Cell(-3, 1, 1, 2_000_000)));
        PdfPageLayout page = Assert.Single(DoclingJson.Read(json));
        Assert.Equal([(0, 0, 2, 1), (0, 1, 1, 1)], page.Tables.Single().Cells.Select(c => (c.Row, c.Column, c.RowSpan, c.ColumnSpan)));
    }

    [Theory]
    [InlineData(100_000, 100_000)]
    [InlineData(1_000_000, 0)]
    public void TablesFarLargerThanTheirCellsAreRefused(int rows, int columns) =>
        Assert.Throws<DocumentLimitException>(() => DoclingJson.Read(Json(Ref("#/tables/0"), tables: Grid(rows, columns, Cell(0, 1, 0, 1)))));

    [Fact]
    public void ManyCellsSpanningEverythingAreRefused()
    {
        string cells = string.Join(",", Enumerable.Repeat(Cell(0, 400, 0, 400), 100));
        Assert.Throws<DocumentLimitException>(() => DoclingJson.Read(Json(Ref("#/tables/0"), tables: Grid(400, 400, cells))));
    }
}
