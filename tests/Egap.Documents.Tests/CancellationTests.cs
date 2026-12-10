using System.Buffers;
using System.Diagnostics;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Pdf;

namespace Egap.Documents.Tests;

/// <summary>Cancellation tokens on loading, layout and PDF export, and the asynchronous loads.</summary>
public sealed class CancellationTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("egap-cancel-").FullName;

    public void Dispose()
    {
        Directory.Delete(folder, recursive: true);
    }

    private static CancellationToken Cancelled => new(canceled: true);

    private static Document Paragraphs(int count)
    {
        Document document = new();
        Body body = document.AddSection().Body;
        for (int i = 0; i < count; i++)
        {
            body.AddParagraph($"Paragraph {i} with enough words in it to wrap onto a second line of the page it is laid out on.");
        }

        return document;
    }

    private string Saved(Document document, string name)
    {
        string path = Path.Combine(folder, name);
        document.Save(path);
        return path;
    }

    [Fact]
    public void PreCancelledLoadsThrowBeforeTheFileIsRead()
    {
        // The file does not exist: a load that did any work would throw FileNotFoundException instead.
        string missing = Path.Combine(folder, "missing.docx");
        Assert.Throws<OperationCanceledException>(() => Document.Load(missing, null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => DocxFormat.Load(missing, null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => RtfFormat.Load(missing, null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => OdtFormat.Load(missing, null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => Document.Load(new MemoryStream([1, 2, 3]), null, Cancelled));
    }

    [Fact]
    public async Task PreCancelledAsyncLoadsThrowBeforeTheFileIsRead()
    {
        string missing = Path.Combine(folder, "missing.docx");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Document.LoadAsync(missing, null, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DocxFormat.LoadAsync(missing, null, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Document.LoadAsync(new MemoryStream([1, 2, 3]), null, Cancelled));
    }

    [Fact]
    public void PreCancelledLayoutAndExportDoNothing()
    {
        Document document = Paragraphs(3);
        string path = Path.Combine(folder, "out.pdf");

        Assert.Throws<OperationCanceledException>(() => document.Layout(null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => document.ToPdf(null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => document.SaveAsPdf(path, null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => document.SaveAsPdf(new MemoryStream(), null, Cancelled));
        Assert.Throws<OperationCanceledException>(() => document.Layout().ToPdf(null, Cancelled));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task PreCancelledAsyncSaveWritesNothing()
    {
        Document document = Paragraphs(3);
        string path = Path.Combine(folder, "out.pdf");
        MemoryStream output = new();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SaveAsPdfAsync(path, null, Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => document.SaveAsPdfAsync(output, null, Cancelled));

        Assert.False(File.Exists(path));
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData("a.docx")]
    [InlineData("a.rtf")]
    [InlineData("a.odt")]
    public void LoadWithTokenReadsWhatLoadReads(string name)
    {
        string path = Saved(Paragraphs(5), name);
        using CancellationTokenSource source = new();

        Document plain = Document.Load(path);
        Document withToken = Document.Load(path, null, source.Token);

        Assert.Equal(plain.GetText(), withToken.GetText());
        Assert.Equal(path, withToken.FileName);
    }

    [Fact]
    public void FormatLoadsWithTokenReadWhatTheyRead()
    {
        using CancellationTokenSource source = new();
        string docx = Saved(Paragraphs(4), "b.docx");
        string rtf = Saved(Paragraphs(4), "b.rtf");
        string odt = Saved(Paragraphs(4), "b.odt");

        Assert.Equal(DocxFormat.Load(docx).GetText(), DocxFormat.Load(docx, null, source.Token).GetText());
        Assert.Equal(RtfFormat.Load(rtf).GetText(), RtfFormat.Load(rtf, null, source.Token).GetText());
        Assert.Equal(OdtFormat.Load(odt).GetText(), OdtFormat.Load(odt, null, source.Token).GetText());
        using FileStream stream = File.OpenRead(docx);
        Assert.Equal(DocxFormat.Load(docx).GetText(), DocxFormat.Load(stream, out IReadOnlyList<ConversionWarning> warnings, null, source.Token).GetText());
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task AsyncLoadsReadWhatLoadReads()
    {
        string docx = Saved(Paragraphs(4), "c.docx");
        string pdf = Saved(Paragraphs(4), "c.pdf");

        Document fromPath = await Document.LoadAsync(docx);
        Document fromStream = await Document.LoadAsync(new MemoryStream(File.ReadAllBytes(docx)));
        Document docxAsync = await DocxFormat.LoadAsync(docx);
        Document docxStream = await DocxFormat.LoadAsync(new MemoryStream(File.ReadAllBytes(docx)));
        Document pdfAsync = await Document.LoadAsync(pdf, null, TestContext.Current.CancellationToken);

        string text = Document.Load(docx).GetText();
        Assert.Equal(text, fromPath.GetText());
        Assert.Equal(text, fromStream.GetText());
        Assert.Equal(text, docxAsync.GetText());
        Assert.Equal(text, docxStream.GetText());
        Assert.Equal(docx, fromPath.FileName);
        Assert.Equal(docx, docxAsync.FileName);
        Assert.Equal(Document.Load(pdf).GetText(), pdfAsync.GetText());
    }

    [Fact]
    public void CancellingFromThePasswordCallbackStopsTheRead()
    {
        string path = Path.Combine(folder, "locked.docx");
        DocxFormat.Save(Paragraphs(20), path, new DocxSaveOptions { Password = "secret" });
        using CancellationTokenSource source = new();
        DocxLoadOptions options = new()
        {
            PasswordCallback = _ =>
            {
                source.Cancel();
                return "secret";
            },
        };

        Assert.Throws<OperationCanceledException>(() => DocxFormat.Load(path, options, source.Token));
        Assert.Throws<OperationCanceledException>(() => Document.Load(path, new DocumentLoadOptions { PasswordCallback = options.PasswordCallback }, source.Token));
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void CancelledLayoutStopsPartWay()
    {
        // Far more paragraphs than are laid out in the time before the token is cancelled.
        Document document = Paragraphs(50_000);
        using CancellationTokenSource source = new();
        Stopwatch clock = Stopwatch.StartNew();
        TimeSpan cancelledAt = TimeSpan.Zero;
        source.Token.Register(() => cancelledAt = clock.Elapsed);
        source.CancelAfter(TimeSpan.FromMilliseconds(30));

        Assert.Throws<OperationCanceledException>(() => document.Layout(null, source.Token));

        // Each paragraph checks the token, so the layout stops right after it is cancelled.
        Assert.True(clock.Elapsed - cancelledAt < TimeSpan.FromSeconds(2), $"Stopped {(clock.Elapsed - cancelledAt).TotalMilliseconds} ms after the token was cancelled.");
        Assert.Contains(document.Descendants<Paragraph>(), p => p.LayoutContent is null);
    }

    [Fact]
    public void CancelledExportStopsBeforeTheNextPicture()
    {
        const int Pages = 12;
        Document document = new();
        Body body = document.AddSection().Body;
        Watched[] images = new Watched[Pages];
        for (int i = 0; i < Pages; i++)
        {
            images[i] = new Watched([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, (byte)i]);
            Paragraph paragraph = body.AddParagraph($"Page {i}");
            paragraph.Format.PageBreakBefore = i > 0;
            paragraph.AddPicture(new ImageData(images[i].Memory, "image/png"), 72, 72);
        }

        DocumentLayout layout = document.Layout();
        Assert.Equal(Pages, layout.Pages.Count);
        using CancellationTokenSource source = new();
        foreach (Watched image in images)
        {
            image.Touched = false;
        }

        // The fourth page's picture cancels the export as it is decoded.
        images[3].OnTouch = source.Cancel;

        Assert.Throws<OperationCanceledException>(() => layout.ToPdf(null, source.Token));

        Assert.All(images[..4], image => Assert.True(image.Touched));
        Assert.All(images[4..], image => Assert.False(image.Touched));
    }

    [Fact]
    public void DefaultTokenExportsAsBefore()
    {
        Document document = Paragraphs(80);

        using PdfDocument plain = document.ToPdf();
        using PdfDocument withToken = document.ToPdf(null, CancellationToken.None);
        using MemoryStream saved = new();
        document.SaveAsPdf(saved, null, CancellationToken.None);
        using PdfDocument reopened = PdfDocument.Open(saved.ToArray());

        Assert.Equal(plain.Pages.Count, withToken.Pages.Count);
        Assert.Equal(plain.Pages.Count, reopened.Pages.Count);
        Assert.Equal(document.Layout().Pages.Count, document.Layout(null, CancellationToken.None).Pages.Count);
    }

    [Fact]
    public async Task SaveAsPdfAsyncWritesTheFile()
    {
        Document document = Paragraphs(30);
        string path = Path.Combine(folder, "async.pdf");
        MemoryStream output = new();

        await document.SaveAsPdfAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        await document.SaveAsPdfAsync(output, cancellationToken: TestContext.Current.CancellationToken);

        using PdfDocument fromFile = PdfDocument.Open(path);
        using PdfDocument fromStream = PdfDocument.Open(output.ToArray());
        Assert.Equal(document.Layout().Pages.Count, fromFile.Pages.Count);
        Assert.Equal(fromFile.Pages.Count, fromStream.Pages.Count);
    }

    /// <summary>Picture bytes that note when they are read.</summary>
    private sealed class Watched(byte[] bytes) : MemoryManager<byte>
    {
        public bool Touched { get; set; }

        public Action? OnTouch { get; set; }

        public override Span<byte> GetSpan()
        {
            Touched = true;
            OnTouch?.Invoke();
            return bytes;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}
