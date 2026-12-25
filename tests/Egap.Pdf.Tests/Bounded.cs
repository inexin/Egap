using System.Runtime.ExceptionServices;

namespace Egap.Pdf.Tests;

/// <summary>Runs work that must end on a thread of its own, so a test of it fails instead of hanging the run.</summary>
internal static class Bounded
{
    public static void Ends(Action work, int seconds = 60)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                work();
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(seconds)), $"The work did not end within {seconds} seconds.");
        failure?.Throw();
    }
}
