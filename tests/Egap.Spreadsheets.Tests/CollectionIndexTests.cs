namespace Egap.Spreadsheets.Tests;

/// <summary>
/// The merged cells, notes and defined names collections find their items through an index once they hold many; what they
/// answer is what going through them all would.
/// </summary>
public sealed class CollectionIndexTests
{
    [Theory]
    [InlineData(1, 60, 60)]
    [InlineData(2, 2000, 40)]
    [InlineData(3, 40, 4000)]
    [InlineData(4, 100_000, 16_384)]
    public void MergedRangesOverlapAndContainAsAScanSays(int seed, int rows, int columns)
    {
        Random random = new(seed);
        Worksheet sheet = Workbook.CreateEmpty().Worksheets.Add("Merges");
        List<RangeAddress> expected = [];

        RangeAddress Next()
        {
            // Mostly small ranges, now and then one that spans much of the area.
            int tall = random.Next(20) == 0 ? rows : Math.Min(rows, 4);
            int wide = random.Next(20) == 0 ? columns : Math.Min(columns, 4);
            int row = random.Next(rows), column = random.Next(columns);
            return new RangeAddress(row, column, Math.Min(rows - 1, row + random.Next(tall)), Math.Min(columns - 1, column + random.Next(1, wide)));
        }

        for (int i = 0; i < 3000; i++)
        {
            RangeAddress range = Next();
            bool free = range.First != range.Last && !expected.Exists(range.Intersects);
            if (free)
            {
                sheet.MergedCells.Add(range);
                expected.Add(range);
            }
            else if (range.First != range.Last)
            {
                Assert.Throws<ArgumentException>(() => sheet.MergedCells.Add(range));
            }

            CellAddress cell = new(random.Next(rows), random.Next(columns));
            int found = expected.FindIndex(r => r.Contains(cell));
            Assert.Equal(found < 0 ? null : expected[found], sheet.MergedCells.Find(cell));

            if (i % 500 == 499)
            {
                RangeAddress gone = expected[random.Next(expected.Count)];
                Assert.True(sheet.MergedCells.Remove(gone));
                expected.Remove(gone);
                Assert.Null(sheet.MergedCells.Find(gone.First));
            }
        }

        // Past the count the collection scans up to.
        Assert.True(expected.Count > 128);
        Assert.Equal(expected, sheet.MergedCells);
        sheet.MergedCells.Clear();
        Assert.Null(sheet.MergedCells.Find(expected[0].First));
    }

    [Fact]
    public void NotesAreFoundAfterTheyAreRemovedAndMoved()
    {
        Worksheet sheet = Workbook.CreateEmpty().Worksheets.Add("Notes");
        for (int i = 0; i < 300; i++)
        {
            sheet.Comments.Add(new CellAddress(i, 0), "note " + i);
        }

        Assert.Equal("note 50", sheet.Comments.Find(new CellAddress(50, 0))!.Text);
        Assert.Throws<ArgumentException>(() => sheet.Comments.Add(new CellAddress(50, 0), "again"));
        Assert.True(sheet.Comments.Remove(sheet.Comments.Find(new CellAddress(50, 0))!));
        Assert.Null(sheet.Comments.Find(new CellAddress(50, 0)));
        sheet.Comments.Add(new CellAddress(50, 0), "back");
        Assert.Equal("back", sheet.Comments.Find(new CellAddress(50, 0))!.Text);

        sheet.InsertRows(10, 5);
        Assert.Null(sheet.Comments.Find(new CellAddress(10, 0)));
        Assert.Equal("note 10", sheet.Comments.Find(new CellAddress(15, 0))!.Text);
        Assert.Equal("back", sheet.Comments.Find(new CellAddress(55, 0))!.Text);

        sheet.Comments.Clear();
        Assert.Null(sheet.Comments.Find(new CellAddress(55, 0)));
    }

    [Fact]
    public void NamesAreFoundByScopeAndNameAfterTheyAreRemoved()
    {
        Workbook book = Workbook.CreateEmpty();
        Worksheet first = book.Worksheets.Add("One");
        Worksheet second = book.Worksheets.Add("Two");
        for (int i = 0; i < 100; i++)
        {
            book.Names.Add("Name_" + i, "1");
            book.Names.Add("Name_" + i, "2", first);
        }

        Assert.Equal("1", book.Names["NAME_50"].Formula);
        Assert.True(book.Names.TryGet("name_50", first, out DefinedName? local));
        Assert.Equal("2", local.Formula);
        Assert.False(book.Names.TryGet("Name_50", second, out _));
        Assert.Throws<ArgumentException>(() => book.Names.Add("name_50", "3", first));

        Assert.True(book.Names.Remove(local));
        Assert.False(book.Names.TryGet("Name_50", first, out _));
        Assert.Equal("1", book.Names["Name_50"].Formula);
        book.Names.Add("Name_50", "4", first);
        Assert.True(book.Names.TryGet("Name_50", first, out local));

        book.Worksheets.Remove(first);
        Assert.False(book.Names.TryGet("Name_7", first, out _));
        Assert.Equal("1", book.Names["Name_7"].Formula);
    }
}
