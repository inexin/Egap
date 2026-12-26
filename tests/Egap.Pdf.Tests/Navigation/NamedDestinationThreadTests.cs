using System.Globalization;
using System.Text;

using static Egap.Pdf.Tests.Redaction.RedactionRemovalTests;

namespace Egap.Pdf.Tests.Navigation;

/// <summary>That named destinations can be looked up from several threads at once.</summary>
public sealed class NamedDestinationThreadTests
{
    [Fact]
    public void ManyThreadsFindEveryName()
    {
        const int Leaves = 2_000;
        StringBuilder kids = new();
        List<string> leaves = [];
        for (int i = 0; i < Leaves; i++)
        {
            string name = i.ToString("D5", CultureInfo.InvariantCulture);
            kids.Append(CultureInfo.InvariantCulture, $"{5 + i} 0 R ");
            leaves.Add($"<< /Limits [({name}) ({name})] /Names [({name}) [3 0 R /Fit]] >>");
        }

        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /Names << /Dests 4 0 R >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            $"<< /Kids [{kids}] >>",
            .. leaves,
        ];
        for (int round = 0; round < 5; round++)
        {
            using PdfDocument pdf = Build(objects);
            int missed = 0;

            Parallel.For(0, Leaves * 4, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                if (!pdf.NamedDestinations.TryGet((i % Leaves).ToString("D5", CultureInfo.InvariantCulture), out _))
                {
                    Interlocked.Increment(ref missed);
                }
            });

            Assert.Equal(0, missed);
        }
    }
}
