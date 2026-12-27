using Egap.Pdf.Objects;

namespace Egap.Pdf.Security;

/// <summary>
/// Makes the encrypted form of an object for writing (7.6.2): a copy whose strings and stream data are encrypted for its
/// object number and generation. The same things decryption leaves alone are left alone here: signature contents, metadata
/// streams when metadata is not encrypted, streams typed as cross-reference streams, and the encryption dictionary (which the
/// writer never passes in).
/// </summary>
internal static class ObjectEncryption
{
    /// <summary>
    /// The encrypted copy of <paramref name="value"/>. With <paramref name="anew"/> the handler is a new one, not the file's
    /// own: streams lose the crypt filter they named and take the new encryption's.
    /// </summary>
    public static PdfObject EncryptedCopy(PdfObject value, int number, int generation, StandardSecurityHandler handler, bool deterministic, bool anew = false)
    {
        switch (value)
        {
            case PdfString text:
                return Encrypted(text, number, generation, handler, deterministic);
            case PdfArray array:
                PdfArray arrayCopy = array.Clone();
                EncryptStrings(arrayCopy, number, generation, handler, deterministic);
                return arrayCopy;
            case PdfDictionary dictionary:
                PdfDictionary dictionaryCopy = dictionary.Clone();
                EncryptStrings(dictionaryCopy, number, generation, handler, deterministic);
                return dictionaryCopy;
            case PdfStream { Dictionary: var header } when header.GetName("Type")?.Value == "XRef":
                // Readers leave any stream typed /XRef unencrypted, strings included, so it is written as it is (7.6.2).
                return value;
            case PdfStream stream:
                PdfStream streamCopy = stream.Clone();
                if (anew && stream.Filters is [{ Value: "Crypt" }, ..])
                {
                    RemoveFirst(streamCopy.Dictionary, "Filter");
                    RemoveFirst(streamCopy.Dictionary, "DecodeParms");
                }

                EncryptStrings(streamCopy.Dictionary, number, generation, handler, deterministic);
                if (!(streamCopy.Dictionary.GetName("Type")?.Value == "Metadata" && !handler.EncryptMetadata))
                {
                    streamCopy.ReplaceData(new BytesData(handler.EncryptStream(stream.GetEncodedBytes(), number, generation, ObjectDecryption.CryptFilter(streamCopy, handler, stream), deterministic)));
                }

                return streamCopy;
            default:
                return value;
        }
    }

    private static void EncryptStrings(PdfObject root, int number, int generation, StandardSecurityHandler handler, bool deterministic)
    {
        Stack<PdfObject> pending = new([root]);
        while (pending.TryPop(out PdfObject? value))
        {
            if (value is PdfArray array)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is PdfString text)
                    {
                        array.ReplaceParsed(i, Encrypted(text, number, generation, handler, deterministic));
                    }
                    else
                    {
                        pending.Push(array[i]);
                    }
                }
            }
            else if (value is PdfDictionary dictionary)
            {
                bool signature = dictionary.GetName("Type")?.Value is "Sig" or "DocTimeStamp" || dictionary.ContainsKey("ByteRange");
                foreach ((PdfName key, PdfObject item) in dictionary.Entries.ToArray())
                {
                    if (item is PdfString text)
                    {
                        if (!(signature && key.Value == "Contents"))
                        {
                            dictionary.ReplaceParsed(key, Encrypted(text, number, generation, handler, deterministic));
                        }
                    }
                    else
                    {
                        pending.Push(item);
                    }
                }
            }
        }
    }

    private static PdfString Encrypted(PdfString text, int number, int generation, StandardSecurityHandler handler, bool deterministic)
    {
        return PdfString.FromParsed(handler.EncryptString(text.Bytes, number, generation, deterministic), text.IsHex);
    }

    /// <summary>
    /// Takes the first filter, or its parameters, off a stream's <paramref name="key"/> entry: what belongs to the others
    /// stays. A single value is the first one's.
    /// </summary>
    private static void RemoveFirst(PdfDictionary dictionary, string key)
    {
        PdfArray rest = [];
        if (dictionary.Get(key) is PdfArray array)
        {
            for (int i = 1; i < array.Count; i++)
            {
                rest.Add(array[i] switch { PdfArray inner => inner.Clone(), PdfDictionary parameters => parameters.Clone(), PdfObject item => item });
            }
        }

        if (rest.Count > 0)
        {
            dictionary[key] = rest;
        }
        else
        {
            dictionary.Remove(key);
        }
    }
}
