namespace Egap.Documents;

/// <summary>
/// A load with an asynchronous resource resolver (HTML, EPUB and e-mail): the file is read with a resolver that answers from
/// what was already fetched and notes each address it did not have; those addresses are fetched, several at once, and the
/// file is read again. A round of fetching can bring in addresses of its own (a style sheet's <c>@import</c>), so this
/// repeats while new addresses turn up, at most <see cref="MaxRounds"/> times; what is still missing then is left out, as
/// a resolver that returns null leaves it out.
/// </summary>
internal static class ResourceRounds
{
    /// <summary>The most fetches running at once, as many as a browser opens to one host.</summary>
    internal const int MaxParallelFetches = 6;

    /// <summary>The most rounds of fetching before the last read.</summary>
    internal const int MaxRounds = 3;

    /// <summary>
    /// Refuses a synchronous load whose options have only an asynchronous resolver, which it cannot call without blocking:
    /// the message names the asynchronous method to use instead.
    /// </summary>
    /// <exception cref="ArgumentException">Only the asynchronous resolver is set.</exception>
    public static void ThrowIfOnlyAsync(bool hasResolver, bool hasAsyncResolver, string asyncMethod)
    {
        if (!hasResolver && hasAsyncResolver)
        {
            throw new ArgumentException(
                $"The options set only ResourceResolverAsync, which a synchronous load does not call: use {asyncMethod}, or set ResourceResolver too.");
        }
    }

    /// <summary>
    /// Reads with <paramref name="read"/>, handing it a resolver that answers from what <paramref name="resolver"/> fetched,
    /// until a read asks for nothing new or <see cref="MaxRounds"/> rounds of fetching are done; the last read's result.
    /// </summary>
    public static async Task<T> ReadAsync<T>(
        Func<Uri, CancellationToken, ValueTask<byte[]?>> resolver, Func<Func<Uri, byte[]?>, T> read, CancellationToken cancellationToken)
    {
        Dictionary<Uri, byte[]?> fetched = [];
        for (int round = 0; ; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<Uri> missing = [];
            HashSet<Uri> asked = [];
            T result = read(uri =>
            {
                if (fetched.TryGetValue(uri, out byte[]? bytes))
                {
                    return bytes;
                }

                if (asked.Add(uri))
                {
                    missing.Add(uri);
                }

                return null;
            });

            if (missing.Count == 0 || round == MaxRounds)
            {
                return result;
            }

            byte[]?[] results = new byte[]?[missing.Count];
            await Parallel.ForEachAsync(
                Enumerable.Range(0, missing.Count),
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelFetches, CancellationToken = cancellationToken },
                async (i, token) => results[i] = await resolver(missing[i], token).ConfigureAwait(false)).ConfigureAwait(false);
            for (int i = 0; i < missing.Count; i++)
            {
                fetched[missing[i]] = results[i];
            }
        }
    }
}
