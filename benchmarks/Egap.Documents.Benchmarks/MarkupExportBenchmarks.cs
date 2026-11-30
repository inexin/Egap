using BenchmarkDotNet.Attributes;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;

namespace Egap.Documents.Benchmarks;

/// <summary>
/// Exporting a redline to PDF: about 30 pages of paragraphs by two authors, with an insertion, a deletion and a formatting
/// change in every paragraph, in <see cref="RevisionView.Markup"/> with the changes in the text (<see cref="RevisionBalloons.Inline"/>)
/// or with deletions and formatting changes in balloons in the margin pane (<see cref="RevisionBalloons.Revisions"/>). Each
/// run exports a fresh copy, so the paragraphs are built again rather than taken from the layout cache.
/// </summary>
[MemoryDiagnoser]
public class MarkupExportBenchmarks
{
    private PdfExportOptions options = null!;
    private Document source = null!;
    private Document copy = null!;

    /// <summary>Where the changes print.</summary>
    [Params(RevisionBalloons.Inline, RevisionBalloons.Revisions)]
    public RevisionBalloons Balloons { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        options = new PdfExportOptions { Layout = new LayoutOptions { Fonts = FontSettings.Portable }, RevisionView = RevisionView.Markup, RevisionBalloons = Balloons };
        source = new Document();
        Body body = source.AddSection().Body;
        Random random = new(7);
        string[] words = ["contract", "party", "shall", "the", "agreement", "notice", "within", "days", "of", "payment", "term", "and"];
        string Words(int count) => string.Join(' ', Enumerable.Range(0, count).Select(_ => words[random.Next(words.Length)])) + " ";
        for (int i = 0; i < 300; i++)
        {
            string author = i % 2 == 0 ? "Ann" : "Ben";
            Paragraph paragraph = body.AddParagraph(Words(20));
            paragraph.AddRun(Words(4)).Revision = new Revision(RevisionKind.Insertion, author);
            paragraph.AddRun(Words(15));
            paragraph.AddRun(Words(6)).Revision = new Revision(RevisionKind.Deletion, author);
            Run bold = paragraph.AddRun(Words(5));
            bold.Format.Bold = true;
            bold.FormatRevision = new FormatRevision(author, null, new RunFormat());
            paragraph.AddRun(Words(25));
        }
    }

    [IterationSetup]
    public void Copy() => copy = source.Clone();

    [Benchmark]
    public long Export()
    {
        using MemoryStream stream = new();
        copy.SaveAsPdf(stream, options);
        return stream.Length;
    }
}
