namespace Egap.Pdf.PostScript;

/// <summary>
/// Finds a byte string in another in time that grows with the sum of their lengths, whatever the bytes are: the two-way
/// algorithm of Crochemore and Perrin ("Two-way string-matching", Journal of the ACM 38, 1991) for long words.
/// </summary>
internal static class PsSearch
{
    // Up to here the vectorized search is faster, and its worst case is small.
    private const int ShortWord = 64;

    public static int IndexOf(ReadOnlySpan<byte> text, ReadOnlySpan<byte> word) =>
        word.Length <= ShortWord ? text.IndexOf(word) : TwoWay(text, word);

    private static int TwoWay(ReadOnlySpan<byte> text, ReadOnlySpan<byte> word)
    {
        int n = text.Length, m = word.Length;
        if (m > n)
        {
            return -1;
        }

        // The critical position: after the longer of the two maximal suffixes' starts.
        int i = MaximalSuffix(word, reverse: false, out int p);
        int j = MaximalSuffix(word, reverse: true, out int q);
        (int ell, int period) = i > j ? (i, p) : (j, q);
        bool periodic = word[..(ell + 1)].SequenceEqual(word.Slice(period, ell + 1));
        if (!periodic)
        {
            period = Math.Max(ell + 1, m - ell - 1) + 1;
        }

        // Of a periodic word, how much of its start is known to match after a shift by the period.
        int memory = -1;
        for (int at = 0; at <= n - m;)
        {
            int k = Math.Max(ell, memory) + 1;
            while (k < m && word[k] == text[at + k])
            {
                k++;
            }

            if (k < m)
            {
                at += k - ell;
                memory = -1;
                continue;
            }

            k = ell;
            while (k > memory && word[k] == text[at + k])
            {
                k--;
            }

            if (k <= memory)
            {
                return at;
            }

            at += period;
            if (periodic)
            {
                memory = m - period - 1;
            }
        }

        return -1;
    }

    // Where the maximal suffix starts, less one, under the byte order or its reverse, and that suffix's period.
    private static int MaximalSuffix(ReadOnlySpan<byte> word, bool reverse, out int period)
    {
        int start = -1, j = 0, k = 1;
        period = 1;
        while (j + k < word.Length)
        {
            byte a = word[j + k], b = word[start + k];
            if (a == b)
            {
                if (k != period)
                {
                    k++;
                }
                else
                {
                    j += period;
                    k = 1;
                }
            }
            else if (reverse ? a > b : a < b)
            {
                j += k;
                k = 1;
                period = j - start;
            }
            else
            {
                start = j;
                j = start + 1;
                k = period = 1;
            }
        }

        return start;
    }
}
