using Egap.Documents.Pdf;

namespace Egap.Documents.Tests;

/// <summary>
/// Allocation budget for writing a long fluent report as PDF. Layout and writing are the hot path of a report service, and every
/// megabyte allocated is a megabyte the garbage collector clears; a budget keeps what the speed work saved from creeping back.
/// It runs alone, as the bytes are read from the whole process's heap.
/// </summary>
[Collection(nameof(ReportAllocationTests))]
public sealed class ReportAllocationTests(ITestOutputHelper output)
{
    private const int Rows = 560;

    /// <summary>Bytes one <c>SaveAsPdf</c> of the 560-row invoice may allocate: 42.6 MB on main before the speed work, 35.4 MB after round 1, 28.6 MB after round 2, with a little room.</summary>
    private const long Budget = 30L << 20;

    [Fact]
    public void WritingTheLongInvoiceStaysInsideTheAllocationBudget()
    {
        using (MemoryStream warm = new())
        {
            ReportTests.Invoice(Rows).SaveAsPdf(warm);
        }

        long best = long.MaxValue;
        for (int i = 0; i < 3; i++)
        {
            Document report = ReportTests.Invoice(Rows);
            using MemoryStream saved = new();
            long before = GC.GetTotalAllocatedBytes(true);
            report.SaveAsPdf(saved);
            best = Math.Min(best, GC.GetTotalAllocatedBytes(true) - before);
        }

        output.WriteLine($"allocated {best:N0} bytes of {Budget:N0}");
        Assert.InRange(best, 0, Budget);
    }
}

/// <summary>Runs <see cref="ReportAllocationTests"/> after the other tests, with none beside them.</summary>
[CollectionDefinition(nameof(ReportAllocationTests), DisableParallelization = true)]
public sealed class ReportAllocationRunsAlone;
