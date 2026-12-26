using System.Diagnostics;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Redaction;

/// <summary>Redacting a widget of a field in an unusual tree: parents that lead back to themselves, and very deep kids.</summary>
public sealed class FieldRemovalTests
{
    private const string Widget = "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /T (a) /Rect [10 10 50 50] >>";

    private const string ChildVariable = "EGAP_TEST_DEEP_FIELDS";

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("5 0 R")]
    [InlineData("8 0 R")]
    public void AParentChainThatLoopsEnds(string above)
    {
        // The group above the redacted widget's field is its own parent, or the parent of its own parent.
        using PdfDocument pdf = Form(
            $"<< /T (g) /Parent {above} /Kids [6 0 R 7 0 R] >>",
            Widget,
            "<< /T (b) /FT /Tx /Parent 5 0 R >>",
            "<< /T (up) /Parent 5 0 R /Kids [5 0 R] >>");

        Bounded.Ends(() => Redact(pdf), seconds: 30);

        Assert.Empty(pdf.Pages[0].Annotations);
    }

    /// <summary>Run by <see cref="ADeepTreeOfKidsIsFollowedOnASmallStack"/> in a process of its own, which a stack overflow ends.</summary>
    [Fact]
    public void DeepKidsOnASmallStack()
    {
        if (Environment.GetEnvironmentVariable(ChildVariable) is null)
        {
            return;
        }

        const int depth = 9000;
        List<string> objects =
        [
            "<< /T (g) /V (value) /Kids [6 0 R 7 0 R] >>",
            Widget,
            .. Enumerable.Range(7, depth).Select(n => $"<< /T (x) /Parent {(n == 7 ? 5 : n - 1)} 0 R {(n < 6 + depth ? $"/Kids [{n + 1} 0 R]" : "")} >>"),
        ];
        using PdfDocument pdf = Form([.. objects]);
        Exception? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    Redact(pdf);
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

        // The deepest field has no value of its own, so it still shows the group's.
        Assert.NotNull(pdf.Objects.Get(5) is PdfDictionary group ? group["V"] : null);
    }

    [Fact]
    public async Task ADeepTreeOfKidsIsFollowedOnASmallStack()
    {
        ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            ArgumentList = { "exec", typeof(FieldRemovalTests).Assembly.Location, "-method", $"{typeof(FieldRemovalTests).FullName}.{nameof(DeepKidsOnASmallStack)}" },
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

    /// <summary>A form of the group (object 5), its widget field (6) on the page, and the objects after them.</summary>
    private static PdfDocument Form(params string[] fields)
    {
        return Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R /Annots [6 0 R] >>",
            "null",
            .. fields,
        ]);
    }

    private static void Redact(PdfDocument pdf)
    {
        pdf.Pages[0].Annotations.Add(new PdfRedactAnnotation(new PdfRectangle(0, 0, 100, 100)));
        pdf.ApplyRedactions();
    }
}
