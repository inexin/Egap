using Egap.Pdf.Tests.Parsing;

namespace Egap.Pdf.Tests.Attachments;

/// <summary>Portfolios (ISO 32000-2, 12.3.5): a collection read from a fixture written from the spec, and made from code.</summary>
public sealed class PortfolioTests
{
    private static readonly PdfReadOptions Strict = new() { Strict = true };

    private static byte[] Save(PdfDocument pdf)
    {
        using MemoryStream output = new();
        pdf.Save(output, new PdfSaveOptions { Mode = PdfSaveMode.Rewrite });
        return output.ToArray();
    }

    /// <summary>
    /// A portfolio with a custom navigator, a schema of four fields, a two-key sort, the initial file, folders (root 0, A 1
    /// with child B 2, and C 3 whose /Next loops back to A), and two files: a.txt at the top and &lt;2&gt;b.txt in B.
    /// </summary>
    private static byte[] Fixture()
    {
        FileBuilder file = new FileBuilder()
            .Object(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(<2>b.txt) 21 0 R (a.txt) 20 0 R] >> >>"
                + " /Collection << /Type /Collection /View /C /Navigator << /Layout /FilmStrip >> /D (a.txt)"
                + " /Schema << /Type /CollectionSchema /author << /Subtype /S /N (Author) /O 2 /E true >> /when << /Subtype /D /N (Date) /O 1 >>"
                + " /size << /Subtype /Size /N (Size) /V false >> /name << /Subtype /F /N (Name) /O 0 >> >>"
                + " /Sort << /S [/when /author] /A [false true] >> /Folders 30 0 R >> >>")
            .Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>")
            .Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>")
            .Object(20, "<< /Type /Filespec /F (a.txt) /UF (a.txt) /EF << /F 22 0 R >> /CI << /author (Ada) /when (D:20260102120000Z) >> >>")
            .Object(21, "<< /Type /Filespec /F (b.txt) /UF (b.txt) /EF << /F 23 0 R >> /CI << /author << /Type /CollectionSubitem /D (Lin) /P (by ) >> >> >>")
            .Stream(22, "/Type /EmbeddedFile /Params << /Size 5 >>", "hello"u8.ToArray())
            .Stream(23, "/Type /EmbeddedFile /Params << /Size 3 >>", "bye"u8.ToArray())
            .Object(30, "<< /Type /Folder /ID 0 /Name () /Child 31 0 R >>")
            .Object(31, "<< /Type /Folder /ID 1 /Name (A) /Parent 30 0 R /Child 32 0 R /Next 33 0 R >>")
            .Object(32, "<< /Type /Folder /ID 2 /Name (B) /Parent 31 0 R /Desc (Second level) >>")
            .Object(33, "<< /Type /Folder /ID 3 /Name (C) /Parent 30 0 R /Next 31 0 R >>");
        return file.StartXref(file.XrefTable("/Size 34 /Root 1 0 R")).ToArray();
    }

    [Fact]
    public void ReadsACollectionWrittenFromTheSpec()
    {
        using PdfDocument pdf = PdfDocument.Open(Fixture());
        PdfPortfolio portfolio = pdf.Portfolio;

        Assert.True(portfolio.IsPortfolio);
        Assert.Equal(PdfPortfolioView.Custom, portfolio.View);
        Assert.Equal("a.txt", portfolio.InitialFile);
        Assert.Equal(["name", "when", "author", "size"], portfolio.Fields.Select(f => f.Key));
        PdfPortfolioField author = portfolio.Fields[2];
        Assert.Equal(("Author", PdfPortfolioFieldType.Text, 2, true, true), (author.Label, author.Type, author.Order, author.Visible, author.Editable));
        Assert.False(portfolio.Fields[3].Visible);
        Assert.Equal([new PdfPortfolioSortKey("when", false), new PdfPortfolioSortKey("author", true)], portfolio.Sort);

        Assert.Equal(["", "A", "B", "C"], portfolio.AllFolders().Select(f => f.Name));
        PdfPortfolioFolder b = portfolio.AllFolders()[2];
        Assert.Equal(("A/B", 2, "Second level"), (b.Path, b.Id, b.Description));
        Assert.True(pdf.Attachments.TryGet("<2>b.txt", out PdfAttachment bFile));
        Assert.True(pdf.Attachments.TryGet("a.txt", out PdfAttachment aFile));
        Assert.Equal(b, portfolio.FolderOf(bFile));
        Assert.Equal(portfolio.RootFolder, portfolio.FolderOf(aFile));
        Assert.Equal([bFile], portfolio.FilesIn(b));
        Assert.Equal("b.txt", bFile.FileName);

        Assert.Equal("Ada", portfolio.GetValue(aFile, "author"));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero), portfolio.GetValue(aFile, "when"));
        Assert.Equal("Lin", portfolio.GetValue(bFile, "author"));
        Assert.Equal(5.0, portfolio.GetValue(aFile, "size"));
        Assert.Equal("a.txt", portfolio.GetValue(aFile, "name"));
        Assert.Null(portfolio.GetValue(bFile, "when"));
    }

    [Fact]
    public void ACustomViewAndItsNavigatorAreKept()
    {
        using PdfDocument pdf = PdfDocument.Open(Fixture());
        Assert.Throws<ArgumentException>(() => pdf.Portfolio.View = PdfPortfolioView.Custom);
        pdf.Portfolio.SetValue(pdf.Attachments[0], "author", "Grace");

        using PdfDocument reopened = PdfDocument.Open(Save(pdf), Strict);
        Assert.Equal(PdfPortfolioView.Custom, reopened.Portfolio.View);
        Assert.NotNull(reopened.Portfolio.Dictionary!.Get<PdfDictionary>("Navigator"));
    }

    [Fact]
    public void CreatesAPortfolioWithFoldersFieldsAndValues()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        Assert.Throws<InvalidOperationException>(() => pdf.Portfolio.AddField("x", "X", PdfPortfolioFieldType.Text));

        pdf.Portfolio.Create(PdfPortfolioView.Tile);
        PdfPortfolio portfolio = pdf.Portfolio;
        portfolio.AddField("name", "Name", PdfPortfolioFieldType.FileName, order: 0);
        portfolio.AddField("client", "Client", PdfPortfolioFieldType.Text, order: 1, editable: true);
        portfolio.AddField("due", "Due", PdfPortfolioFieldType.Date, order: 2);
        portfolio.AddField("amount", "Amount", PdfPortfolioFieldType.Number, order: 3, visible: false);
        portfolio.Sort = [new("due", Ascending: false)];
        PdfPortfolioFolder reports = portfolio.AddFolder("Reports");
        PdfPortfolioFolder year = portfolio.AddFolder("2026", reports);
        PdfPortfolioFolder other = portfolio.AddFolder("Other");
        PdfAttachment cover = portfolio.AddFile("cover.txt", "cover"u8, mimeType: "text/plain");
        PdfAttachment q1 = portfolio.AddFile("q1.txt", "first"u8, year, description: "First quarter");
        PdfAttachment q1Other = portfolio.AddFile("q1.txt", "elsewhere"u8, other);
        portfolio.SetValue(q1, "client", "Acme");
        portfolio.SetValue(q1, "due", new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero));
        portfolio.SetValue(q1, "amount", 1250.5);
        portfolio.SetValue(cover, "amount", 3);
        portfolio.InitialFile = cover.Name;
        Assert.Throws<ArgumentException>(() => portfolio.InitialFile = "missing.txt");

        using PdfDocument reopened = PdfDocument.Open(Save(pdf), Strict);
        PdfPortfolio back = reopened.Portfolio;
        Assert.Equal(PdfPortfolioView.Tile, back.View);
        Assert.Equal("UseAttachments", reopened.Catalog.GetName("PageMode")?.Value);
        Assert.True(string.CompareOrdinal(reopened.Version, "1.7") >= 0);
        Assert.Equal(["name", "client", "due", "amount"], back.Fields.Select(f => f.Key));
        Assert.True(back.Fields[1].Editable);
        Assert.False(back.Fields[3].Visible);
        Assert.Equal([new PdfPortfolioSortKey("due", false)], back.Sort);
        Assert.Equal("cover.txt", back.InitialFile);
        Assert.Equal(["", "Reports/2026", "Other"], back.AllFolders().Where(f => f.Children.Count == 0 || f.Parent is null).Select(f => f.Path));
        Assert.Equal([1, 2, 3], back.AllFolders().Skip(1).Select(f => f.Id).Order());
        Assert.True(back.AllFolders().All(f => f.CreationDate is not null || f.Parent is null));

        Assert.True(reopened.Attachments.TryGet($"<{year.Id}>q1.txt", out PdfAttachment q1Back));
        Assert.True(reopened.Attachments.TryGet($"<{other.Id}>q1.txt", out PdfAttachment otherBack));
        Assert.Equal("q1.txt", q1Back.FileName);
        Assert.Equal("Reports/2026", back.FolderOf(q1Back)!.Path);
        Assert.Equal("Other", back.FolderOf(otherBack)!.Path);
        Assert.Equal("Acme", back.GetValue(q1Back, "client"));
        Assert.Equal(new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero), back.GetValue(q1Back, "due"));
        Assert.Equal(1250.5, back.GetValue(q1Back, "amount"));
        Assert.True(reopened.Attachments.TryGet("cover.txt", out PdfAttachment coverBack));
        Assert.Equal(3.0, back.GetValue(coverBack, "amount"));
        Assert.Equal("q1.txt", back.GetValue(q1Back, "name"));
        Assert.Equal("elsewhere"u8.ToArray(), otherBack.GetBytes());
        _ = q1Other;
    }

    [Fact]
    public void RemoveTurnsThePortfolioBackIntoAttachments()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Portfolio.Create();
        pdf.Portfolio.AddField("client", "Client", PdfPortfolioFieldType.Text);
        PdfPortfolioFolder a = pdf.Portfolio.AddFolder("A");
        PdfPortfolioFolder b = pdf.Portfolio.AddFolder("B");
        PdfAttachment one = pdf.Portfolio.AddFile("one.txt", "1"u8, a);
        pdf.Portfolio.AddFile("same.txt", "2"u8);
        pdf.Portfolio.AddFile("same.txt", "3"u8, b);
        pdf.Portfolio.SetValue(one, "client", "Acme");

        Assert.True(pdf.Portfolio.Remove());

        Assert.False(pdf.Portfolio.IsPortfolio);
        Assert.False(pdf.Portfolio.Remove());
        Assert.Equal([$"<{b.Id}>same.txt", "one.txt", "same.txt"], pdf.Attachments.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.All(pdf.Attachments, f => Assert.Null(f.FileSpecification.Get("CI")));
        using PdfDocument reopened = PdfDocument.Open(Save(pdf), Strict);
        Assert.True(reopened.Attachments.TryGet("one.txt", out PdfAttachment back));
        Assert.Equal("1"u8.ToArray(), back.GetBytes());
    }

    [Fact]
    public void FieldsAndSortCanBeChangedAndRemoved()
    {
        using PdfDocument pdf = PdfDocument.Create();
        pdf.Pages.AddBlank();
        pdf.Portfolio.Create(PdfPortfolioView.Hidden);
        PdfPortfolioField field = pdf.Portfolio.AddField("k", "K", PdfPortfolioFieldType.Text);
        field.Label = "Key";
        field.Order = 4;
        field.Visible = false;
        Assert.Equal(("Key", 4, false), (pdf.Portfolio.Fields[0].Label, pdf.Portfolio.Fields[0].Order, pdf.Portfolio.Fields[0].Visible));
        pdf.Portfolio.Sort = [new("k"), new("other", false)];
        Assert.Equal(2, pdf.Portfolio.Sort.Count);
        pdf.Portfolio.Sort = [];
        Assert.Empty(pdf.Portfolio.Sort);
        Assert.True(pdf.Portfolio.RemoveField("k"));
        Assert.Empty(pdf.Portfolio.Fields);
        Assert.Equal(PdfPortfolioView.Hidden, pdf.Portfolio.View);
        pdf.Portfolio.View = PdfPortfolioView.Details;
        Assert.Equal("D", pdf.Portfolio.Dictionary!.GetName("View")!.Value);
    }
}
