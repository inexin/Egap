using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace Egap.Pdf.Tests.Forms;

/// <summary>What reading form data and comments takes from one file, and long reply chains.</summary>
public sealed class FormDataLimitTests
{
    private static string Fdf(string fdf, string objects = "")
    {
        return $"%FDF-1.2\n1 0 obj\n<< /FDF << {fdf} >> >>\nendobj\n{objects}trailer\n<< /Root 1 0 R >>\n%%EOF\n";
    }

    private static PdfFormData Read(string text) => PdfFormData.Read(Encoding.Latin1.GetBytes(text));

    [Theory]
    [InlineData("fdf")]
    [InlineData("xfdf")]
    [InlineData("xml")]
    public void NestedNamesThatGrowTooLongAreSkipped(string format)
    {
        string parent = new('p', 8190);
        string data = format switch
        {
            "fdf" => Fdf($"/Fields [ << /T ({parent}) /Kids [ << /T (long) /V (1) >> ] >> << /T (short) /V (2) >> ]"),
            "xfdf" => $"<xfdf><fields><field name=\"{parent}\"><field name=\"long\"><value>1</value></field></field><field name=\"short\"><value>2</value></field></fields></xfdf>",
            _ => $"<fields><{parent}><long>1</long></{parent}><short>2</short></fields>",
        };
        PdfFormData read = Read(data);

        Assert.Equal(["short"], read.Fields.Select(f => f.Name));
        Assert.Contains(read.Warnings, w => w.Message.Contains("longer than", StringComparison.Ordinal));
    }

    [Fact]
    public void ValuesManyFieldsShareCountForEachAndAreOneString()
    {
        using MemoryStream compressed = new();
        using (ZLibStream zlib = new(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(Encoding.ASCII.GetBytes(new string('A', 4 << 20)));
        }

        string stream = $"5 0 obj\n<< /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n{Encoding.Latin1.GetString(compressed.ToArray())}\nendstream\nendobj\n";
        string fields = string.Concat(Enumerable.Range(0, 30).Select(i => $"<< /T (f{i}) /V 5 0 R >>"));
        PdfFormData read = Read(Fdf($"/Fields [ {fields} ]", stream));

        Assert.InRange(read.Fields.Count, 1, 29);
        Assert.All(read.Fields, f => Assert.Same(read.Fields[0].Value, f.Value));
        Assert.Contains(read.Warnings, w => w.Message.Contains("more text", StringComparison.Ordinal));
    }

    [Fact]
    public void CommentsThatShareObjectsShareOneBudget()
    {
        string shared = "5 0 obj\n[" + string.Concat(Enumerable.Repeat("[]", 20_000)) + "]\nendobj\n";
        string annots = string.Concat(Enumerable.Repeat("<< /Subtype /Text /Page 0 /Rect [0 0 9 9] /X 5 0 R >>", 150));
        PdfFormData read = Read(Fdf($"/Annots [ {annots} ]", shared));

        Assert.InRange(read.Comments.Count, 50, 120);
        Assert.Contains(read.Warnings, w => w.Message.Contains("comments were not read", StringComparison.Ordinal));
    }

    [Fact]
    public void ANameThatManyRepliesPointToIsOneString()
    {
        string shared = $"5 0 obj\n<< /NM ({new string('n', 100_000)}) >>\nendobj\n";
        string annots = string.Concat(Enumerable.Repeat("<< /Subtype /Text /Page 0 /Rect [0 0 9 9] /IRT 5 0 R >>", 200));
        byte[] file = Encoding.Latin1.GetBytes(Fdf($"/Annots [ {annots} ]", shared));

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfFormData read = PdfFormData.Read(file);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200, read.Comments.Count);
        Assert.True(allocated < 10_000_000, $"{allocated:N0} bytes were allocated.");
    }

    [Fact]
    public void ExportingRepliesToOneCommentLeftOutReadsItsNameOnce()
    {
        using PdfDocument pdf = PdfDocument.Create();
        PdfPage page = pdf.Pages.AddBlank();
        PdfDictionary target = new() { ["NM"] = PdfString.FromText(new string('n', 100_000)) };
        PdfReference reference = pdf.Objects.Add(target);
        for (int i = 0; i < 200; i++)
        {
            PdfTextAnnotation reply = page.Annotations.Add(new PdfTextAnnotation(new PdfRectangle(10, 10, 30, 30), "reply"));
            reply.Dictionary["IRT"] = reference;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        PdfFormData data = pdf.ExportComments();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(200, data.Comments.Count);
        Assert.True(allocated < 10_000_000, $"{allocated:N0} bytes were allocated.");
    }

    [Fact]
    public void XmlFormDataNestedTooDeeplyIsRefused()
    {
        string deep = string.Concat(Enumerable.Repeat("<b>", 1100)) + string.Concat(Enumerable.Repeat("</b>", 1100));
        PdfException e = Assert.Throws<PdfException>(() => Read($"<xfdf><fields><field name=\"a\"><value>{deep}</value></field></fields></xfdf>"));
        Assert.Contains("nested", e.Message, StringComparison.Ordinal);
    }

    private const string ChildVariable = "EGAP_TEST_REPLY_CHAIN";

    /// <summary>Run by <see cref="ALongReplyChainIsImported"/> in a process of its own, which a stack overflow ends.</summary>
    [Fact]
    public void ReplyChainOnASmallStack()
    {
        if (Environment.GetEnvironmentVariable(ChildVariable) is null)
        {
            return;
        }

        // Each comment replies to the next, so the first one asks for all the others.
        const int count = 5000;
        StringBuilder xfdf = new("<xfdf><annots>");
        for (int i = 0; i < count; i++)
        {
            string reply = i + 1 < count ? $" inreplyto=\"{i + 1}\"" : "";
            xfdf.Append(System.Globalization.CultureInfo.InvariantCulture, $"<text page=\"0\" rect=\"0,0,9,9\" name=\"{i}\"{reply}/>");
        }

        PdfFormData data = Read(xfdf.Append("</annots></xfdf>").ToString());
        PdfCommentImportResult? result = null;
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    using PdfDocument pdf = PdfDocument.Create();
                    pdf.Pages.AddBlank();
                    result = pdf.ImportComments(data);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal(count, result!.Added.Count);
        Assert.Equal((count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Added[0].Name);
    }

    [Fact]
    public async Task ALongReplyChainIsImported()
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { "exec", typeof(FormDataLimitTests).Assembly.Location, "-method", $"{typeof(FormDataLimitTests).FullName}.{nameof(ReplyChainOnASmallStack)}" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[ChildVariable] = "1";
        using Process child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await child.WaitForExitAsync(TestContext.Current.CancellationToken);
        string said = await output + await errors;

        Assert.True(child.ExitCode == 0, said.Length > 2000 ? said[..2000] : said);
        Assert.Contains("Total: 1", said, StringComparison.Ordinal);
    }
}
