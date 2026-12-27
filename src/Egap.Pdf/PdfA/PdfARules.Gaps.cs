using System.Security.Cryptography;

using Egami.Colors;

namespace Egap.Pdf.PdfA;

/// <summary>
/// Rules the corpus found Egap did not check: halftone names and transfer functions, presentation steps, ICC profiles that
/// cannot be read, and Separation spaces of one name that disagree.
/// </summary>
internal sealed partial class PdfARules
{
    /// <summary>The colourants a halftone may not give its own transfer function for (ISO 32000-1 10.6.5.6): the primaries.</summary>
    private static readonly HashSet<string> PrimaryColorants = ["Cyan", "Magenta", "Yellow", "Black", "Red", "Green", "Blue", "Gray", "Default"];

    private void Gaps()
    {
        PresentationSteps();
        Profiles();
        if (part > 1)
        {
            SeparationNames();
        }
    }

    /// <summary>
    /// A halftone (ISO 19005-2 6.2.5): no /HalftoneName, and a /TransferFunction only where ISO 32000-1 needs one, in a
    /// type 5 halftone's entry for a colourant that is not a primary. Both are removed; the device's own halftone is used.
    /// </summary>
    private void Halftone(PdfObject halftone, string? colorant, int depth)
    {
        PdfDictionary? dictionary = halftone switch
        {
            PdfStream stream => stream.Dictionary,
            PdfDictionary d => d,
            _ => null,
        };
        if (dictionary is null || depth > 2)
        {
            return;
        }

        if (dictionary.ContainsKey("HalftoneName"))
        {
            Issue("6.2.5", "a halftone names a device halftone (/HalftoneName); the name is removed", () => dictionary.Remove("HalftoneName"));
        }

        if (dictionary.ContainsKey("TransferFunction") && (colorant is null || PrimaryColorants.Contains(colorant)))
        {
            Issue("6.2.5", "a halftone sets a transfer function where PDF allows none; it is removed", () => dictionary.Remove("TransferFunction"));
        }

        if (dictionary.GetInt("HalftoneType") == 5)
        {
            foreach ((PdfName key, PdfObject value) in dictionary.Entries.ToList())
            {
                if (key.Value is not ("Type" or "HalftoneType" or "HalftoneName") && value.Resolve() is PdfObject inner)
                {
                    Halftone(inner, key.Value, depth + 1);
                }
            }
        }
    }

    /// <summary>Presentation steps (ISO 19005-2 6.10): a page's /PresSteps is removed; the page's content stays.</summary>
    private void PresentationSteps()
    {
        for (int i = 0; i < document.Pages.Count; i++)
        {
            PdfDictionary page = document.Pages[i].Dictionary;
            if (page.ContainsKey("PresSteps"))
            {
                Issue("6.10", "a page has presentation steps (/PresSteps); they are removed", () => page.Remove("PresSteps"), i + 1);
            }
        }
    }

    /// <summary>
    /// ICCBased spaces (ISO 19005-2 6.2.4.2) whose profile Egami cannot read, so that viewers draw their alternate: the profile
    /// is replaced by the standard one with as many components (sRGB, gray with the sRGB curve, or Coated FOGRA39).
    /// </summary>
    private void Profiles()
    {
        List<(PdfStream Stream, int Components)> broken = [];
        HashSet<PdfStream> seen = new(ReferenceEqualityComparer.Instance);
        Arrays(array =>
        {
            if (array is { Count: 2 } && array.GetName(0)?.Value == "ICCBased")
            {
                Check(array);
            }
        });

        void Check(PdfArray space)
        {
            if (space.Get(1).Resolve() is not PdfStream stream || !seen.Add(stream))
            {
                return;
            }

            int n = (int)(stream.Dictionary.GetInt("N") ?? 0);
            if (n is not (1 or 3 or 4))
            {
                return;
            }

            try
            {
                ColorProfile profile = ColorProfile.FromIcc(stream.GetDecodedBytes());
                if (profile.ChannelCount == n)
                {
                    return;
                }
            }
            catch (Exception e) when (e is Egami.EgamiException or ArgumentException or InvalidDataException or PdfException and not PdfLimitException)
            {
            }

            broken.Add((stream, n));
        }

        if (broken.Count > 0)
        {
            Issue("6.2.4.2", $"{broken.Count} ICC profiles cannot be read; each is replaced by the standard profile with as many components", () =>
            {
                foreach ((PdfStream stream, int n) in broken)
                {
                    ColorProfile standard = n switch
                    {
                        1 => ColorProfile.GraySrgb,
                        3 => ColorProfile.Srgb,
                        _ => ColorProfile.Fogra39,
                    };
                    stream.Dictionary.Remove("DecodeParms");
                    stream.Dictionary.Remove("Range");
                    stream.SetDecodedBytes(standard.ToIcc());
                }
            });
        }
    }

    /// <summary>
    /// Separation spaces of one colourant name (ISO 19005-2 6.2.4.4) must agree on their alternate space and tint transform;
    /// spaces that disagree would print the same ink two ways, which only the author can settle.
    /// </summary>
    private void SeparationNames()
    {
        Dictionary<string, (PdfObject Alternate, PdfObject Transform)> first = [];
        HashSet<string> disagreeing = [];
        digests.Clear();
        Arrays(array =>
        {
            if (array is { Count: 4 } && array.GetName(0)?.Value == "Separation" && array.GetName(1)?.Value is string name and not "None" && !disagreeing.Contains(name))
            {
                PdfObject alternate = array.Get(2), transform = array.Get(3);
                if (!first.TryGetValue(name, out (PdfObject Alternate, PdfObject Transform) known))
                {
                    first[name] = (alternate, transform);
                }
                else if (!Same(known.Alternate, alternate) || !Same(known.Transform, transform))
                {
                    disagreeing.Add(name);
                }
            }
        });

        if (disagreeing.Count > 0)
        {
            Issue("6.2.4.4", $"Separation spaces for {string.Join(", ", disagreeing.Take(5))} disagree on their alternate colour or tint transform");
        }
    }

    /// <summary>Whether two streams decode to the same data; each stream is decoded once for one run of the rules.</summary>
    private bool SameBytes(PdfStream p, PdfStream q) => Digest(p) is string first && first == Digest(q);

    /// <summary>A hash of a stream's decoded data, or null when it cannot be decoded.</summary>
    private string? Digest(PdfStream stream)
    {
        if (!digests.TryGetValue(stream, out string? digest))
        {
            try
            {
                digest = Convert.ToBase64String(SHA256.HashData(stream.GetDecodedBytes()));
            }
            catch (PdfException e) when (e is not PdfLimitException)
            {
                digest = null;
            }

            digests[stream] = digest;
        }

        return digest;
    }

    /// <summary>Calls <paramref name="visit"/> with every array in the file, indirect or inside other objects, each once.</summary>
    private void Arrays(Action<PdfArray> visit)
    {
        HashSet<PdfObject> seen = new(ReferenceEqualityComparer.Instance);
        foreach (PdfReference reference in document.Objects)
        {
            Visit(document.Objects[reference], 0);
        }

        void Visit(PdfObject? value, int depth)
        {
            if (value is null || depth > MaxDepth || !seen.Add(value))
            {
                return;
            }

            switch (value)
            {
                case PdfArray array:
                    visit(array);
                    foreach (PdfObject item in array)
                    {
                        if (item is not PdfReference)
                        {
                            Visit(item, depth + 1);
                        }
                    }

                    break;
                case PdfStream stream:
                    Visit(stream.Dictionary, depth + 1);
                    break;
                case PdfDictionary dictionary:
                    foreach ((PdfName _, PdfObject item) in dictionary.Entries)
                    {
                        if (item is not PdfReference)
                        {
                            Visit(item, depth + 1);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>The most items of arrays one document's spaces are compared over; spaces past it are taken to disagree.</summary>
    private const int MaxComparedItems = 1_000_000;

    private int compared;

    private readonly Dictionary<PdfStream, string?> digests = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Whether two parts of colour spaces are the same: one object, or equal names, numbers, strings, and arrays,
    /// dictionaries and streams of them, streams by their decoded data. Compared without recursion, each pair once, so
    /// objects that hold each other or are named many times end.
    /// </summary>
    private bool Same(PdfObject a, PdfObject b)
    {
        Stack<(PdfObject, PdfObject)>? pending = null;
        HashSet<(PdfObject, PdfObject)>? met = null;
        while (true)
        {
            if (!ReferenceEquals(a, b) && !(a is PdfReference ra && b is PdfReference rb && ra.Equals(rb)))
            {
                PdfObject x = a.Resolve() ?? a, y = b.Resolve() ?? b;
                if (!ReferenceEquals(x, y))
                {
                    if (x is PdfArray p && y is PdfArray q)
                    {
                        if (p.Count != q.Count)
                        {
                            return false;
                        }

                        // A pair met again is being compared already: any difference under it ends the whole comparison.
                        if ((met ??= []).Add((p, q)))
                        {
                            if (p.Count > MaxComparedItems - compared)
                            {
                                return false;
                            }

                            compared += p.Count;
                            pending ??= new();
                            for (int i = 0; i < p.Count; i++)
                            {
                                pending.Push((p[i], q[i]));
                            }
                        }
                    }
                    else if (x is PdfStream s && y is PdfStream t)
                    {
                        if ((met ??= []).Add((s, t)) && !(SameEntries(s.Dictionary, t.Dictionary, ofStream: true, pending ??= new()) && SameBytes(s, t)))
                        {
                            return false;
                        }
                    }
                    else if (x is PdfDictionary d && y is PdfDictionary e)
                    {
                        if ((met ??= []).Add((d, e)) && !SameEntries(d, e, ofStream: false, pending ??= new()))
                        {
                            return false;
                        }
                    }
                    else if (!SameValue(x, y))
                    {
                        return false;
                    }
                }
            }

            if (pending is null || !pending.TryPop(out (PdfObject, PdfObject) next))
            {
                return true;
            }

            (a, b) = next;
        }
    }

    /// <summary>
    /// Whether two dictionaries have the same keys, their values left on <paramref name="pending"/>; how a stream's data is
    /// stored does not count.
    /// </summary>
    private bool SameEntries(PdfDictionary d, PdfDictionary e, bool ofStream, Stack<(PdfObject, PdfObject)> pending)
    {
        if (d.Count > MaxComparedItems - compared)
        {
            return false;
        }

        compared += d.Count;
        int matched = 0;
        foreach ((PdfName key, PdfObject value) in d.Entries)
        {
            if (ofStream && StorageKey(key))
            {
                continue;
            }

            if (e.Get(key) is not PdfObject other)
            {
                return false;
            }

            matched++;
            pending.Push((value, other));
        }

        return matched == e.Entries.Count(entry => !(ofStream && StorageKey(entry.Key)));

        static bool StorageKey(PdfName key) => key.Value is "Length" or "Filter" or "DecodeParms" or "DL";
    }

    private static bool SameValue(PdfObject x, PdfObject y)
    {
        return (x, y) switch
        {
            (PdfName p, PdfName q) => p.Value == q.Value,
            (PdfInteger or PdfReal, PdfInteger or PdfReal) => global::Egap.Pdf.Objects.ObjectValues.Number(x) == global::Egap.Pdf.Objects.ObjectValues.Number(y),
            (PdfString p, PdfString q) => p.Bytes.SequenceEqual(q.Bytes),
            _ => x.GetType() == y.GetType() && x.ToString() == y.ToString(),
        };
    }
}
