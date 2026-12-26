using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

using Egap.Documents.Layout;

namespace Egap.Documents.Tests;

/// <summary>Cloning, the builder's cursor, find and replace, tracked changes, telling formats apart and protection.</summary>
public sealed class EditingBehaviorTests
{
    [Fact]
    public void CloneKeepsLayoutSettingsAndStructureRoles()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        Paragraph paragraph = body.AddParagraph("Note");
        Table table = body.AddTable(1, 1);
        document.TypographicLineMetrics = true;
        LayoutOptions options = new();
        document.DefaultLayoutOptions = options;
        document.StructureRoles = new(ReferenceEqualityComparer.Instance) { [paragraph] = "Note", [table] = "Aside" };

        Document copy = document.Clone();

        Assert.True(copy.TypographicLineMetrics);
        Assert.Same(options, copy.DefaultLayoutOptions);
        Assert.Equal(["Aside", "Note"], copy.StructureRoles!.Values.Order(StringComparer.Ordinal));
        Assert.All(copy.StructureRoles.Keys, node => Assert.Same(copy, node.Document));
    }

    [Fact]
    public void InsertParagraphCutsAHyperlinkAtTheCursor()
    {
        Document document = new();
        DocumentBuilder builder = new(document);
        Hyperlink link = builder.InsertHyperlink("one", "https://example.com/");
        Run second = link.AddRun("two");

        builder.MoveTo(second);
        builder.Write("a\nb");

        Paragraph[] paragraphs = [.. document.Descendants<Paragraph>()];
        Assert.Equal(["onea", "btwo"], paragraphs.Select(p => p.GetText().TrimEnd('\r')));
        Assert.Equal("onea", string.Concat(Assert.Single(paragraphs[0].Descendants<Hyperlink>()).Descendants<Run>().Select(r => r.Text)));
        Hyperlink tail = Assert.Single(paragraphs[1].Descendants<Hyperlink>());
        Assert.Equal("btwo", string.Concat(tail.Descendants<Run>().Select(r => r.Text)));
        Assert.Equal("https://example.com/", tail.Address);
    }

    [Fact]
    public void MoveToDocumentEndGoesPastATableThatEndsTheDocument()
    {
        Document document = new();
        Body body = document.AddSection().Body;
        body.AddParagraph("before");
        body.AddTable(1, 1);
        DocumentBuilder builder = new(document);
        builder.MoveToDocumentEnd();
        Assert.Equal(2, body.Blocks.Count);

        builder.Write("after");

        Assert.Equal("after", Assert.IsType<Paragraph>(body.Blocks[^1]).GetText().TrimEnd('\r'));
        Assert.Equal(3, body.Blocks.Count);
    }

    [Theory]
    [InlineData("C#", "C# and C#x", "! and C#x")]
    [InlineData(".NET", "x.NET or .NET.", "x.NET or !.")]
    [InlineData("cat", "cat concat cats cat", "! concat cats !")]
    public void WholeWordsNeedNoLetterOnEitherSide(string find, string text, string expected)
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph(text);

        FindReplace.Replace(document, find, "!", new FindOptions { WholeWord = true });

        Assert.Equal(expected, paragraph.GetText().TrimEnd('\r'));
    }

    [Fact]
    public void ARightToLeftExpressionReplacesInPlace()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph("a1a2a");
        Regex regex = new("a", RegexOptions.RightToLeft, TimeSpan.FromSeconds(10));

        Assert.Equal([0, 2, 4], FindReplace.Find(document, regex, null).Select(m => m.Start));
        Assert.Equal(3, FindReplace.Replace(document, regex, _ => "XY", null));

        Assert.Equal("XY1XY2XY", paragraph.GetText().TrimEnd('\r'));
    }

    [Fact]
    public void EveryTrackedChangeCanBeAcceptedWhileWalkingThem()
    {
        Document document = new();
        Paragraph paragraph = document.AddSection().Body.AddParagraph();
        for (int i = 0; i < 4; i++)
        {
            paragraph.AddRun("gone").Revision = new Revision(RevisionKind.Deletion, "Ann");
        }

        paragraph.AddRun("kept");

        foreach (TrackedChange change in document.Revisions)
        {
            change.Accept();
        }

        Assert.Equal("kept", paragraph.GetText().TrimEnd('\r'));
        Assert.Empty(document.Revisions);
    }

    [Theory]
    [InlineData("xl/workbook.xml", DocumentFormatKind.Xlsx)]
    [InlineData("ppt/presentation.xml", DocumentFormatKind.Pptx)]
    [InlineData("word/document.xml", DocumentFormatKind.Docx)]
    public void APackageWithDataDescriptorsIsKnownByItsDirectory(string part, DocumentFormatKind expected)
    {
        // A writer that cannot seek puts each entry's size after it, where a walk from the start cannot find the next one.
        MemoryStream package = new();
        using (ZipArchive archive = new(new ForwardOnly(package), ZipArchiveMode.Create))
        {
            foreach (string name in (string[])["[Content_Types].xml", part])
            {
                using Stream entry = archive.CreateEntry(name).Open();
                entry.Write("<a/>"u8);
            }
        }

        package.Position = 0;

        Assert.Equal(expected, Document.Identify(package));
    }

    [Theory]
    [InlineData("From: a@example.com\r\nTo: b@example.com\r\n")]
    [InlineData("")]
    public void AMailHeaderLongerThanWhatIsReadFirstIsStillMail(string first)
    {
        StringBuilder message = new(first);
        for (int i = 0; i < 100; i++)
        {
            message.Append("Received: from relay.example.com by mx.example.com; Mon, 1 Jun 2026 10:00:00 +0000\r\n");
        }

        message.Append("From: a@example.com\r\nSubject: s\r\n\r\nBody\r\n");

        Assert.Equal(DocumentFormatKind.Eml, Document.Identify(new MemoryStream(Encoding.ASCII.GetBytes(message.ToString()))));
    }

    [Fact]
    public void ALongRunOfOtherNamedLinesIsNotMail()
    {
        string text = string.Concat(Enumerable.Repeat("Note: a line of a list that goes on\n", 200));

        Assert.Equal(DocumentFormatKind.Markdown, Document.Identify(new MemoryStream(Encoding.ASCII.GetBytes(text))));
    }

    [Fact]
    public void AHashWithoutASaltIsStillChecked()
    {
        Document document = new();
        byte[] hash = DocumentProtection.ComputeHash("SHA-256", Encoding.Unicode.GetBytes("pw"), [], 0);
        document.Protection.Set(ProtectionKind.ReadOnly, true, "SHA-256", hash, null, 0, modern: true);

        MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        DocumentProtection read = DocxFormat.Load(docx).Protection;

        Assert.True(read.HasPassword);
        Assert.True(read.Verify("pw"));
        Assert.False(read.Verify("other"));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(99)]
    public void AHashThatCannotBeCheckedIsKept(int sid)
    {
        Document document = new();
        document.Protection.Set(ProtectionKind.ReadOnly, true, DocumentProtection.AlgorithmFromSid(sid), new byte[16], new byte[16], 0);

        MemoryStream docx = new();
        DocxFormat.Save(document, docx);
        docx.Position = 0;
        DocumentProtection read = DocxFormat.Load(docx).Protection;

        Assert.True(read.HasPassword);
        Assert.Throws<DocumentException>(() => read.Verify("anything"));
    }

    private sealed class ForwardOnly(Stream inner) : Stream
    {
        private long written;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => written;

        public override long Position
        {
            get => written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            written += count;
        }
    }
}
