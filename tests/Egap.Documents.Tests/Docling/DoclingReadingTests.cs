using Egap.Documents.Pdf;

namespace Egap.Documents.Tests.Docling;

/// <summary>What a flow document keeps of DoclingDocument JSON: list nesting, line breaks and code.</summary>
public sealed class DoclingReadingTests
{
    private static string Json(string body, string texts, string groups = "", string tables = "") =>
        $$$$$"""{"schema_name":"DoclingDocument","body":{"children":[{{{{{body}}}}}]},"texts":[{{{{{texts}}}}}],"tables":[{{{{{tables}}}}}],"groups":[{{{{{groups}}}}}],"pictures":[],"pages":{"1":{"page_no":1,"size":{"width":612,"height":792}}}}""";

    private static string Ref(string path) => $$"""{"$ref":"{{path}}"}""";

    private static string Item(int index, string text, string label, string extra = "") =>
        $$"""{"self_ref":"#/texts/{{index}}","label":"{{label}}","text":"{{text}}"{{extra}}}""";

    private static string Group(int index, params string[] children) =>
        $$"""{"self_ref":"#/groups/{{index}}","label":"list","children":[{{string.Join(",", children.Select(Ref))}}]}""";

    [Fact]
    public void BulletsUnderOrAfterNumberedItemsStayBullets()
    {
        static string Marked(int index, string text, string marker, string extra = "") => Item(index, text, "list_item", $$""","marker":"{{marker}}"{{extra}}""");

        string texts = Marked(0, "step", "1.", $$""","children":[{{Ref("#/groups/1")}}]""") + "," + Marked(1, "a", "-") + "," + Marked(2, "b", "-") + ","
            + Marked(3, "c", "-") + "," + Marked(4, "next", "2.");
        string groups = Group(0, "#/texts/0", "#/texts/3", "#/texts/4") + "," + Group(1, "#/texts/1", "#/texts/2");

        Document document = DoclingJson.ToDocument(Json(Ref("#/groups/0"), texts, groups));

        Paragraph[] items = [.. document.Sections[0].Body.Paragraphs];
        Assert.Equal([NumberStyle.Decimal, NumberStyle.Bullet, NumberStyle.Bullet, NumberStyle.Bullet, NumberStyle.Decimal],
            items.Select(p => p.ListLabel!.List.Definition.Levels[p.ListLabel.Level].NumberStyle));
        Assert.Equal("2.", items[4].ListLabel!.Text);
    }

    [Fact]
    public void ListGroupsInsideItemsNestTheList()
    {
        string texts = Item(0, "outer", "list_item", $$""","children":[{{Ref("#/groups/1")}}]""") + "," + Item(1, "inner", "list_item") + "," + Item(2, "after", "list_item");
        string groups = Group(0, "#/texts/0", "#/texts/2") + "," + Group(1, "#/texts/1");

        Document document = DoclingJson.ToDocument(Json(Ref("#/groups/0"), texts, groups));

        Assert.Equal([("outer", 0), ("inner", 1), ("after", 0)],
            document.Sections[0].Body.Paragraphs.Select(p => (p.GetText(), p.GetEffectiveFormat().ListLevel)));
    }

    [Fact]
    public void LineBreaksInTextCellsAndFurnitureBecomeBreaks()
    {
        string texts = Item(0, "def f():\\r\\n    return 1", "code") + "," + Item(1, "one\\ntwo", "text") + "," + Item(2, "head\\ner", "page_header");
        string table = """{"self_ref":"#/tables/0","data":{"num_rows":1,"num_cols":1,"table_cells":[{"start_row_offset_idx":0,"end_row_offset_idx":1,"start_col_offset_idx":0,"end_col_offset_idx":1,"text":"a\nb"}]}}""";
        string body = string.Join(",", Ref("#/texts/0"), Ref("#/texts/1"), Ref("#/texts/2"), Ref("#/tables/0"));

        Document document = DoclingJson.ToDocument(Json(body, texts, tables: table));

        List<Paragraph> paragraphs = [.. document.Sections[0].Body.Paragraphs];
        Assert.Equal(1, paragraphs[0].Inlines.OfType<Break>().Count(b => b.Kind == BreakKind.Line));
        Assert.All(paragraphs[0].Inlines.OfType<Run>(), r => Assert.Equal("Courier New", r.Format.FontAscii));
        Assert.Equal(["one", "two"], paragraphs[1].Inlines.OfType<Run>().Select(r => r.Text));
        Assert.Null(paragraphs[1].Inlines.OfType<Run>().First().Format.FontAscii);
        Assert.All(document.Sections[0].Descendants<Run>(), r => Assert.DoesNotContain('\n', r.Text));
        Assert.Equal(4, document.Sections[0].Descendants<Break>().Count());
    }

    /// <summary>References to the end of a large array are found without walking it from the start each time.</summary>
    [Fact]
    [Trait("Category", "Timing")]
    public void ManyReferencesIntoLargeArraysReadInLinearTime() => ChildProcess.Run(typeof(DoclingReadingTests), nameof(ManyReferencesIntoLargeArraysReadInLinearTime), () =>
    {
        const int Count = 200_000;
        string body = string.Join(",", Enumerable.Range(0, Count).Select(i => Ref("#/texts/" + i)));
        string texts = string.Join(",", Enumerable.Range(0, Count).Select(i => Item(i, "t", "text")));

        Assert.Equal(Count, DoclingJson.Read(Json(body, texts))[0].Elements.Count);
    });
}
