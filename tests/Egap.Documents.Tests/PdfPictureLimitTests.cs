using System.Diagnostics;

using Egap.Documents.Layout;
using Egap.Documents.Pdf;
using Egap.Documents.Tests.Pdf;
using Egap.Pdf;

using Xunit;

namespace Egap.Documents.Tests;

/// <summary>A tagged export places a PDF picture whatever forms its page draws.</summary>
public class PdfPictureLimitTests
{
    private const string ChildVariable = "EGAP_TEST_FORMS_CHILD";

    private static readonly LayoutOptions Isolated = new() { Fonts = FontSettings.Portable };

    [Fact]
    public void APictureWithAFormThatCannotBeDecodedStillExports()
    {
        using PdfDocument source = RawPdf.Page("q /X1 Do Q", 200, 200);
        PdfStream form = Form("q Q"u8);
        form.Dictionary["Filter"] = PdfName.Get("Unknown");
        Draws(source, source.Objects.Add(form));

        Export(source);
    }

    [Fact]
    public void FormsNestedFarDownAreUntagged()
    {
        if (Environment.GetEnvironmentVariable(ChildVariable) != "1")
        {
            RunsInAChild(nameof(FormsNestedFarDownAreUntagged));
            return;
        }

        using PdfDocument source = RawPdf.Page("q /X1 Do Q", 200, 200);
        PdfReference next = source.Objects.Add(Form("q Q"u8));
        for (int i = 0; i < 20_000; i++)
        {
            PdfStream form = Form("/X1 Do"u8);
            form.Dictionary["Resources"] = new PdfDictionary { ["XObject"] = new PdfDictionary { ["X1"] = next } };
            next = source.Objects.Add(form);
        }

        Draws(source, next);
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    Export(source);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static PdfStream Form(ReadOnlySpan<byte> content)
    {
        PdfStream form = new();
        form.SetDecodedBytes(content, compress: false);
        form.Dictionary["Type"] = PdfName.Get("XObject");
        form.Dictionary["Subtype"] = PdfName.Get("Form");
        form.Dictionary["BBox"] = new PdfArray([new PdfInteger(0), new PdfInteger(0), new PdfInteger(100), new PdfInteger(100)]);
        return form;
    }

    private static void Draws(PdfDocument source, PdfReference form)
    {
        source.Pages[0].Resources = new PdfDictionary { ["XObject"] = new PdfDictionary { ["X1"] = form } };
    }

    private static void Export(PdfDocument source)
    {
        using MemoryStream picture = new();
        source.Save(picture);
        Document document = new();
        document.AddSection().Body.AddParagraph().AddPicture(new ImageData(picture.ToArray(), "application/pdf"), 72, 72);
        using PdfDocument exported = document.ToPdf(new PdfExportOptions { Tagged = true, Layout = Isolated });
        Assert.Single(exported.Pages);
    }

    private static void RunsInAChild(string test)
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { "exec", typeof(PdfPictureLimitTests).Assembly.Location, "-method", $"{typeof(PdfPictureLimitTests).FullName}.{test}" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment[ChildVariable] = "1";
        using Process child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!child.WaitForExit(120_000))
        {
            child.Kill(entireProcessTree: true);
            Assert.Fail("The child process did not finish.");
        }

        string said = output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult();
        Assert.True(child.ExitCode == 0, said.Length > 2000 ? said[..2000] : said);
        Assert.Contains("Total: 1", said, StringComparison.Ordinal);
    }
}
