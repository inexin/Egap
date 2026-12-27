namespace Egap.Spreadsheets.Tests;

public sealed class DefinedNameTests
{
    [Fact]
    public void NamesAreFoundByManyThreadsLookingThemUpFirst()
    {
        // Read names are indexed by the first lookup, which calculation makes from several threads at once.
        const int Names = 2_000;
        const int Threads = 4;
        for (int round = 0; round < 100; round++)
        {
            Workbook book = Workbook.Create();
            for (int i = 0; i < Names; i++)
            {
                book.Names.AddRead(new DefinedName("n" + i, "1", null));
            }

            using Barrier start = new(Threads);
            int missed = 0;
            Thread[] threads = [.. Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
            {
                start.SignalAndWait();
                try
                {
                    if (!book.Names.TryGet("n" + (Names - 1), null, out DefinedName? _))
                    {
                        Interlocked.Increment(ref missed);
                    }
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref missed);
                }
            }))];
            Array.ForEach(threads, thread => thread.Start());
            Array.ForEach(threads, thread => thread.Join());

            Assert.Equal(0, missed);
        }
    }
}
