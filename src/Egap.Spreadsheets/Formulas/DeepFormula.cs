using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Egap.Spreadsheets.Formulas;

/// <summary>
/// Room for walking a formula's tree. A chain such as <c>1+1+1</c> is as deep as it is long, and the thread's stack may not
/// hold a walk down a long one, so it goes on a thread with more.
/// </summary>
internal static class DeepFormula
{
    private const int LargeStack = 1 << 24;

    /// <summary>Whether the thread's stack has room to go on down a tree.</summary>
    public static bool HasStack => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>Runs the rest of a walk on a thread of its own with a large stack, and waits for it.</summary>
    public static void Continue(Action walk)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    walk();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            LargeStack);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
