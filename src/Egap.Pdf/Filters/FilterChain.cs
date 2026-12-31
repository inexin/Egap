namespace Egap.Pdf.Filters;

/// <summary>Runs a stream's <c>/Filter</c> chain with its <c>/DecodeParms</c> (ISO 32000-2, 7.4).</summary>
internal static class FilterChain
{
    /// <summary>The most filters one stream may chain; files use one to three.</summary>
    private const int MaxFilters = 32;

    /// <summary>The image codecs, which Phase 1 passes through undecoded.</summary>
    public static bool IsImageFilter(PdfName name)
    {
        return name.Value is "DCTDecode" or "DCT" or "JPXDecode" or "JBIG2Decode" or "CCITTFaxDecode" or "CCF";
    }

    /// <summary>The filter names in order, references followed; a missing or malformed <c>/Filter</c> gives none.</summary>
    public static List<PdfName> Filters(PdfDictionary dictionary)
    {
        return dictionary.Get("Filter") switch
        {
            PdfName name => [name],
            PdfArray array => [.. Enumerable.Range(0, array.Count).Select(array.Get).OfType<PdfName>()],
            _ => [],
        };
    }

    /// <summary>The parameters for the filter at <paramref name="index"/>, or null.</summary>
    private static PdfDictionary? Parameters(PdfDictionary dictionary, int index)
    {
        return dictionary.Get("DecodeParms") switch
        {
            PdfDictionary parameters when index == 0 => parameters,
            PdfArray array when index >= 0 && index < array.Count => array.Get<PdfDictionary>(index),
            _ => null,
        };
    }

    /// <summary>The parameters of the image codec, the first image filter; /DecodeParms is one dictionary or an array beside the filters.</summary>
    public static PdfDictionary? CodecParameters(PdfDictionary dictionary)
    {
        // One dictionary beside several filters is taken as the codec's, as some files write it.
        return dictionary.Get("DecodeParms") as PdfDictionary ?? Parameters(dictionary, Filters(dictionary).FindIndex(IsImageFilter));
    }

    /// <summary>
    /// Decodes <paramref name="data"/> through the filters up to the first image codec. Returns the decoded bytes and that
    /// codec's name, or null when every filter ran.
    /// </summary>
    public static (byte[] Data, PdfName? Remaining) Decode(PdfDictionary dictionary, byte[] data, DecodeContext context)
    {
        List<PdfName> filters = Filters(dictionary);
        if (filters.Count > MaxFilters)
        {
            throw new PdfException($"The stream has {filters.Count} filters; at most {MaxFilters} are applied.", null, context.ObjectNumber);
        }

        // Each filter's output is limited by itself; together the outputs may come to twice that.
        long decoded = 0;
        for (int i = 0; i < filters.Count; i++)
        {
            PdfName filter = filters[i];
            if (IsImageFilter(filter))
            {
                return (data, filter);
            }

            PdfDictionary? parameters = Parameters(dictionary, i);
            data = filter.Value switch
            {
                "FlateDecode" or "Fl" => Predictor.Apply(FlateFilter.Decode(data, context), parameters, context),
                "LZWDecode" or "LZW" => Predictor.Apply(LzwFilter.Decode(data, EarlyChange(parameters, context), context), parameters, context),
                "ASCIIHexDecode" or "AHx" => AsciiFilters.DecodeHex(data, context),
                "ASCII85Decode" or "A85" => AsciiFilters.Decode85(data, context),
                "RunLengthDecode" or "RL" => AsciiFilters.DecodeRunLength(data, context),
                "Crypt" => Crypt(parameters, data),
                _ => throw new PdfException($"The stream uses the unknown filter /{filter.Value}.", null, context.ObjectNumber),
            };

            decoded += data.Length;
            context.Produced = decoded;
            if (decoded / 2 > context.Options.MaxDecodedStreamBytes)
            {
                throw new PdfLimitException(nameof(PdfReadOptions.MaxDecodedStreamBytes), $"The stream's filters together decode to more than twice {context.Options.MaxDecodedStreamBytes} bytes.") { ObjectNumber = context.ObjectNumber };
            }
        }

        return (data, null);
    }

    private static int EarlyChange(PdfDictionary? parameters, DecodeContext context)
    {
        long value = parameters?.GetInt("EarlyChange") ?? 1;
        if (value is 0 or 1)
        {
            return (int)value;
        }

        context.Warn(PdfWarningCode.MalformedFilterParameters, $"LZW EarlyChange {value} is not 0 or 1; 1 was used.");
        return 1;
    }

    private static byte[] Crypt(PdfDictionary? parameters, byte[] data)
    {
        // An encrypted file's streams are decrypted as they load, each with the crypt filter it names, so by the time the
        // filters run there is nothing left for /Crypt to do (Identity changes nothing anyway).
        _ = parameters;
        return data;
    }
}
