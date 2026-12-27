using Egap.Pdf.Tests.Redaction;

namespace Egap.Pdf.Tests.Content;

/// <summary>What content walking keeps to when a page repeats its streams, forms or clips.</summary>
public sealed class ContentLimitTests
{
    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";

    [Fact]
    public void ContentStreamsKeepToTheLimitTogether()
    {
        string names = string.Join(' ', Enumerable.Repeat("4 0 R", 40));
        using PdfDocument built = RedactionRemovalTests.Build(
            Catalog,
            Pages,
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents [{names}] >>",
            RedactionRemovalTests.Stream("q Q" + new string(' ', 100_000)));
        using MemoryStream saved = new();
        built.Save(saved, new PdfSaveOptions { Compression = PdfCompression.None });

        using PdfDocument over = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 1_000_000 });
        PdfLimitException e = Assert.Throws<PdfLimitException>(() => over.Pages[0].GetContent());
        Assert.Equal(nameof(PdfReadOptions.MaxDecodedStreamBytes), e.Limit);

        using PdfDocument within = PdfDocument.Open(saved.ToArray(), new PdfReadOptions { MaxDecodedStreamBytes = 5_000_000 });
        Assert.Equal(80, within.Pages[0].GetContent().Count);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void FormsDrawnOverAndOverAreCounted()
    {
        // The last form draws no text: what the text reader keeps stays small however often it is walked.
        using PdfDocument pdf = Forms(levels: 9, times: 10, leaf: "0 0 m 1 1 l n");
        Bounded.Ends(() =>
        {
            PdfLimitException e = Assert.Throws<PdfLimitException>(() => pdf.Pages[0].GetText());
            Assert.Equal("MaxRepeatedOperations", e.Limit);
        });
    }

    [Fact]
    public void FormsDrawnAFewTimesEachAreAllWalked()
    {
        using PdfDocument pdf = Forms(levels: 3, times: 10);

        Assert.Equal(1000, pdf.Pages[0].GetText().Glyphs.Count);
    }

    [Fact]
    public void ManyClipsDoNotEachCopyTheList()
    {
        PdfContent content = PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("q 0 0 9 9 re W n ", 8000))));
        ClipRecorder walker = new();

        long before = GC.GetAllocatedBytesForCurrentThread();
        walker.Walk(content, null, PdfMatrix.Identity);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(8000, walker.Last!.Count);
        Assert.InRange(allocated, 0, 60_000_000);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task InlineImageDataFullOfOpenStringsIsReadQuickly()
    {
        byte[] content = System.Text.Encoding.ASCII.GetBytes("BI /W 1 /H 1 /BPC 8 /CS /G /F /Fl ID " + string.Concat(Enumerable.Repeat("xEI(", 60_000)));

        PdfContent read = await Task.Run(() => PdfContent.Parse(content), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        Assert.Single(read);
    }

    [Fact]
    public void ClipsKeepTheirOrderAndWhatWasSaved()
    {
        string clips = string.Concat(Enumerable.Range(1, 40).Select(i => $"0 0 {i} {i} re W n "));
        PdfContent content = PdfContent.Parse(System.Text.Encoding.ASCII.GetBytes(clips + "q 0 0 100 100 re W n Q 0 0 200 200 re W n"));
        ClipRecorder walker = new();

        walker.Walk(content, null, PdfMatrix.Identity);

        Assert.Equal(
            Enumerable.Range(1, 40).Append(200).Select(i => (double)i),
            walker.Last!.Select(c => c.Path.GetBounds(c.Matrix)!.Value.Right));
    }

    /// <summary>Forms that each draw the next one <paramref name="times"/> times; the last shows an x.</summary>
    private static PdfDocument Forms(int levels, int times, string leaf = "BT /F 1 Tf (x) Tj ET")
    {
        const string font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
        List<string> objects =
        [
            Catalog,
            Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R /Resources << /XObject << /N 6 0 R >> >> >>",
            RedactionRemovalTests.Stream("/N Do"),
            font,
        ];
        for (int level = 0; level < levels; level++)
        {
            objects.Add(RedactionRemovalTests.Stream(
                string.Concat(Enumerable.Repeat("/N Do ", times)),
                $"/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /XObject << /N {7 + level} 0 R >> >>"));
        }

        objects.Add(RedactionRemovalTests.Stream(leaf, "/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Font << /F 5 0 R >> >>"));
        return RedactionRemovalTests.Build([.. objects]);
    }

    private sealed class ClipRecorder : PdfContentWalker
    {
        public IReadOnlyList<PdfClipPath>? Last { get; private set; }

        protected override void OnPaintPath(PdfPath path, PdfPathPaint paint)
        {
            Last = State.Clips;
        }
    }
}
