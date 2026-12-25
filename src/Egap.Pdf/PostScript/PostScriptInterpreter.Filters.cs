using System.IO.Compression;

using Egami.Compression;
using Egami.Formats.Ccitt;
using Egami.Formats.Jpeg;

namespace Egap.Pdf.PostScript;

/// <summary>
/// Filters (PLRM 3.8.4, 3.13): <c>filter</c>, which makes a file that decodes a data source as it is read or encodes what is
/// written to a data target, and the operators that position a reusable stream.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The most filters read or written through one another (PLRM Appendix B leaves it to the interpreter).</summary>
    private const int MaxFilterDepth = 64;

    /// <summary>The same while decoding or writing, where procedures can put one chain inside another.</summary>
    internal const int MaxFilterNesting = 128;

    /// <summary>How many filters are decoding or being written now, one inside another.</summary>
    internal int FilterNesting { get; set; }

    /// <summary>The filters made with CloseSource or CloseTarget, which <c>restore</c> closes.</summary>
    private readonly List<PsFile> closingFilters = [];

    private void InstallFilterOperators()
    {
        Define("filter", static ip => ip.FilterOperator());
        Define("fileposition", static ip => ip.FilePosition());
        Define("setfileposition", static ip => ip.SetFilePosition());
        Define("resetfile", static ip => ip.ResetFile());
    }

    private PsError FilterOperator()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Name)
        {
            return PsError.TypeCheck;
        }

        string name = Peek().AsName.ToString();
        if (!Filters.Names.TryGetValue(name, out bool decodes))
        {
            return PsError.Undefined;
        }

        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        // The operands some filters take above the dictionary.
        int at = 1, recordSize = 0;
        PsObject eod = PsObject.Null, eodCount = PsObject.Null;
        if (name == "RunLengthEncode")
        {
            if (Peek(1).Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            recordSize = Peek(1).IntegerValue;
            at = 2;
        }
        else if (name == "SubFileDecode" && Peek(1).Type != PsType.Dictionary)
        {
            if (operandCount < 4)
            {
                return PsError.StackUnderflow;
            }

            (eod, eodCount, at) = (Peek(1), Peek(2), 3);
        }

        if (operandCount <= at)
        {
            return PsError.StackUnderflow;
        }

        PsDictionary? parameters = null;
        if (Peek(at).Type == PsType.Dictionary)
        {
            parameters = Peek(at).AsDictionary;
            if (parameters.Access == PsAccess.None)
            {
                return PsError.InvalidAccess;
            }

            if (operandCount <= ++at)
            {
                return PsError.StackUnderflow;
            }
        }
        else if (name == "DCTEncode")
        {
            return PsError.TypeCheck;
        }

        if (recordSize < 0)
        {
            return PsError.RangeCheck;
        }

        PsObject end = Peek(at);
        bool close = false;
        PsError error = parameters is null ? PsError.None : Optional(parameters, decodes ? "CloseSource" : "CloseTarget", ref close);
        if (error != PsError.None)
        {
            return error;
        }

        // The filter is in global VM when all it keeps is (PLRM 8.2).
        bool global = !IsLocal(end) && !IsLocal(eod) && !(name is "DCTDecode" or "DCTEncode" && parameters is { Global: false });
        PsFile? file;
        Allocate(1024, global);
        if (decodes)
        {
            error = DataSource(end, out PsFile source);
            if (error != PsError.None)
            {
                return error;
            }

            if (name == "ReusableStreamDecode")
            {
                error = ReusableStream(source, parameters, close && end.Type == PsType.File, global, out file);
            }
            else
            {
                error = MakeDecoder(name, source, parameters, eodCount, eod, out PsDecoder? decoder);
                file = decoder is null ? null : new PsFile(decoder, global, SaveLevel) { Source = end, ClosesWith = close && end.Type == PsType.File ? source : null };
            }
        }
        else
        {
            error = MakeEncoder(name, end, parameters, recordSize, out PsEncoder? encoder);
            file = encoder is null ? null : new PsFile(encoder, global, SaveLevel) { Source = end, ClosesWith = close && end.Type == PsType.File ? end.AsFile : null };
        }

        if (error != PsError.None || quit)
        {
            return error;
        }

        if (file!.Depth > MaxFilterDepth)
        {
            return PsError.LimitCheck;
        }

        if (file.ClosesWith is not null)
        {
            closingFilters.Add(file);
        }

        // The operands may have moved when a procedure gave data to a reusable stream, but there are as many.
        Pop(at + 1);
        Push(PsObject.File(file, access: decodes ? PsAccess.ReadOnly : PsAccess.Unlimited));
        return PsError.None;
    }

    /// <summary>Closes the filters made since a save with CloseSource or CloseTarget, and so their files (PLRM 3.13.2).</summary>
    private void CloseNewFilters(int level)
    {
        for (int i = closingFilters.Count - 1; i >= 0; i--)
        {
            if (!closingFilters[i].Global && closingFilters[i].SaveLevel >= level)
            {
                closingFilters[i].Close();
                closingFilters.RemoveAt(i);
            }
        }
    }

    /// <summary>A data source (PLRM 3.13.1) as a file: a file, a string's bytes or the strings a procedure gives.</summary>
    private PsError DataSource(in PsObject o, out PsFile source)
    {
        source = null!;
        switch (o.Type)
        {
            case PsType.File:
                return CheckReadFile(o, out source);
            case PsType.String:
                if (o.Access >= PsAccess.ExecuteOnly)
                {
                    return PsError.InvalidAccess;
                }

                source = new PsFile(o.AsString.Bytes.AsMemory(o.Start, o.Length), isProgram: false) { Source = o };
                return PsError.None;
            default:
                if (!IsProcedure(o))
                {
                    return PsError.TypeCheck;
                }

                source = new PsFile(new ProcedureDecoder(this, o), global: false, SaveLevel);
                return PsError.None;
        }
    }

    // ----- parameters -----

    private PsObject? Lookup(PsDictionary d, string key)
    {
        return d.Entries.TryGetValue(NameObject(key), out PsObject value) ? value : null;
    }

    private PsError Optional(PsDictionary d, string key, ref bool value)
    {
        if (Lookup(d, key) is not { } o)
        {
            return PsError.None;
        }

        value = o.BooleanValue;
        return o.Type == PsType.Boolean ? PsError.None : PsError.TypeCheck;
    }

    private PsError Optional(PsDictionary d, string key, ref int value, int min, int max)
    {
        if (Lookup(d, key) is not { } o)
        {
            return PsError.None;
        }

        // A whole real does too, as a program may compute a width.
        if (o.Type == PsType.Real && o.RealValue == Math.Floor(o.RealValue) && Math.Abs(o.RealValue) <= int.MaxValue)
        {
            value = (int)o.RealValue;
        }
        else if (o.Type == PsType.Integer)
        {
            value = o.IntegerValue;
        }
        else
        {
            return PsError.TypeCheck;
        }

        return value >= min && value <= max ? PsError.None : PsError.RangeCheck;
    }

    private PsError FaxParameters(PsDictionary? d, out CcittFaxParameters fax)
    {
        int k = 0, columns = 1728, rows = 0, damaged = 0;
        bool endOfLine = false, align = false, endOfBlock = true, blackIs1 = false, uncompressed = false;
        PsError error = PsError.None;
        if (d is not null)
        {
            error = First(Optional(d, "K", ref k, int.MinValue, int.MaxValue), Optional(d, "Columns", ref columns, 1, int.MaxValue - 64),
                Optional(d, "Rows", ref rows, 0, int.MaxValue), Optional(d, "DamagedRowsBeforeError", ref damaged, 0, int.MaxValue),
                Optional(d, "EndOfLine", ref endOfLine), Optional(d, "EncodedByteAlign", ref align), Optional(d, "EndOfBlock", ref endOfBlock),
                Optional(d, "BlackIs1", ref blackIs1), Optional(d, "Uncompressed", ref uncompressed));
        }

        fax = new CcittFaxParameters
        {
            K = k,
            Columns = columns,
            Rows = rows,
            DamagedRowsBeforeError = damaged,
            EndOfLine = endOfLine,
            EncodedByteAlign = align,
            EndOfBlock = endOfBlock,
            BlackIs1 = blackIs1,
        };
        return error;
    }

    private static PsError First(params ReadOnlySpan<PsError> errors)
    {
        foreach (PsError error in errors)
        {
            if (error != PsError.None)
            {
                return error;
            }
        }

        return PsError.None;
    }

    /// <summary>The predictor of LZW and Flate filters (PLRM table 3.20); 1 when there is none.</summary>
    private PsError PredictorParameters(PsDictionary? d, out int predictor, out int colors, out int bits, out int rowLength)
    {
        (predictor, colors, bits, rowLength) = (1, 1, 8, 0);
        if (d is null)
        {
            return PsError.None;
        }

        int columns = 1;
        PsError error = First(Optional(d, "Predictor", ref predictor, 1, 15));
        if (error != PsError.None || predictor == 1)
        {
            return error;
        }

        if (predictor is > 2 and < 10)
        {
            return PsError.RangeCheck;
        }

        error = First(Optional(d, "Columns", ref columns, 1, int.MaxValue), Optional(d, "Colors", ref colors, 1, 1 << 16), Optional(d, "BitsPerComponent", ref bits, 1, 16));
        if (error != PsError.None)
        {
            return error;
        }

        if (bits is not (1 or 2 or 4 or 8 or 16) || (bits == 16 && predictor == 2))
        {
            return PsError.RangeCheck;
        }

        // A row, the one above it and, encoding, two coded ones.
        Int128 length = (((Int128)columns * colors * bits) + 7) / 8;
        if (length > Array.MaxLength - 1)
        {
            return PsError.LimitCheck;
        }

        Charge((long)length / 16);
        Allocate((long)length * 4);
        rowLength = (int)length;
        return PsError.None;
    }

    // ----- decoding filters -----

    private PsError MakeDecoder(string name, PsFile source, PsDictionary? d, in PsObject eodCount, in PsObject eod, out PsDecoder? decoder)
    {
        decoder = null;
        PsError error;
        switch (name)
        {
            case "ASCIIHexDecode":
                decoder = new HexDecoder(this, source);
                return PsError.None;
            case "ASCII85Decode":
                decoder = new Ascii85Decoder(this, source);
                return PsError.None;
            case "RunLengthDecode":
                decoder = new RunLengthDecoder(this, source);
                return PsError.None;
            case "LZWDecode":
            case "FlateDecode":
                {
                    int early = 1, unit = 8;
                    bool lowBitFirst = false;
                    bool lzw = name == "LZWDecode";
                    if (lzw && d is not null)
                    {
                        error = First(Optional(d, "EarlyChange", ref early, 0, 1), Optional(d, "UnitLength", ref unit, 3, 8), Optional(d, "LowBitFirst", ref lowBitFirst));
                        if (error != PsError.None)
                        {
                            return error;
                        }
                    }

                    error = PredictorParameters(d, out int predictor, out int colors, out int bits, out int rowLength);
                    if (error != PsError.None)
                    {
                        return error;
                    }

                    Allocate(32 << 10);
                    decoder = lzw ? new LzwDecoder(this, source, early, unit, lowBitFirst) : new FlateDecoder(this, source);
                    if (predictor > 1)
                    {
                        decoder = new PredictorDecoder(decoder, predictor >= 10, colors, bits, rowLength);
                    }

                    return PsError.None;
                }

            case "CCITTFaxDecode":
                error = FaxParameters(d, out CcittFaxParameters fax);
                if (error == PsError.None)
                {
                    decoder = new CcittDecoder(this, source, fax);
                }

                return error;
            case "DCTDecode":
                {
                    int transform = -1;
                    error = d is null ? PsError.None : Optional(d, "ColorTransform", ref transform, 0, 2);
                    if (error == PsError.None)
                    {
                        decoder = new DctDecoder(this, source, transform < 0 ? null : transform);
                    }

                    return error;
                }

            default:
                {
                    // SubFileDecode, its parameters as operands or in the dictionary.
                    PsObject count = eodCount, text = eod;
                    if (text.Type == PsType.Null)
                    {
                        if (d is null || Lookup(d, "EODCount") is not { } c || Lookup(d, "EODString") is not { } s)
                        {
                            return PsError.RangeCheck;
                        }

                        (count, text) = (c, s);
                    }

                    if (count.Type != PsType.Integer || text.Type != PsType.String)
                    {
                        return PsError.TypeCheck;
                    }

                    if (count.IntegerValue < 0)
                    {
                        return PsError.RangeCheck;
                    }

                    if (text.Access >= PsAccess.ExecuteOnly)
                    {
                        return PsError.InvalidAccess;
                    }

                    Allocate(text.Length);
                    decoder = new SubFileDecoder(this, source, count.IntegerValue, text.StringSpan.ToArray());
                    return PsError.None;
                }
        }
    }

    /// <summary>
    /// ReusableStreamDecode (PLRM 3.13.3): all the source's data, through the filters its Filter entry names, read now into a
    /// file that can be positioned.
    /// </summary>
    private PsError ReusableStream(PsFile source, PsDictionary? d, bool close, bool global, out PsFile? file)
    {
        const int MaxFilters = 64;
        file = null;
        PsFile chain = source;
        if (d is not null)
        {
            bool async = false;
            int intent = 0;
            PsError error = First(Optional(d, "AsyncRead", ref async), Optional(d, "Intent", ref intent, int.MinValue, int.MaxValue));
            if (error != PsError.None)
            {
                return error;
            }

            PsObject filter = Lookup(d, "Filter") ?? PsObject.Null, parameters = Lookup(d, "DecodeParms") ?? PsObject.Null;
            bool many = filter.Type is PsType.Array or PsType.PackedArray;
            if (filter.Type is not (PsType.Null or PsType.Name) && !many)
            {
                return PsError.TypeCheck;
            }

            PsObject[] names = many ? filter.ArraySpan.Length > MaxFilters ? [] : [.. filter.ArraySpan] : filter.Type == PsType.Name ? [filter] : [];
            if (many && filter.Length > MaxFilters)
            {
                return PsError.LimitCheck;
            }

            for (int i = 0; i < names.Length; i++)
            {
                PsObject own = !many ? parameters
                    : parameters.Type is PsType.Array or PsType.PackedArray ? i < parameters.Length ? parameters.ArraySpan[i] : PsObject.Null
                    : parameters;
                if (names[i].Type != PsType.Name || own.Type is not (PsType.Null or PsType.Dictionary))
                {
                    return PsError.TypeCheck;
                }

                string name = names[i].AsName.ToString();
                if (!Filters.Names.TryGetValue(name, out bool decodes) || !decodes || name == "ReusableStreamDecode")
                {
                    return Filters.Names.ContainsKey(name) ? PsError.RangeCheck : PsError.Undefined;
                }

                error = MakeDecoder(name, chain, own.Type == PsType.Dictionary ? own.AsDictionary : null, PsObject.Null, PsObject.Null, out PsDecoder? decoder);
                if (error != PsError.None)
                {
                    return error;
                }

                chain = new PsFile(decoder!, global, SaveLevel);
                if (chain.Depth > MaxFilterDepth)
                {
                    return PsError.LimitCheck;
                }
            }
        }

        // A string or a file already in memory is used as it is; a program's bytes don't change.
        ReadOnlyMemory<byte> data;
        if (chain.Decoder is null && chain.Source.Type != PsType.String)
        {
            data = chain.Data[Math.Min(chain.Position, chain.Data.Length)..];
            chain.Position = chain.Data.Length;
        }
        else
        {
            chain.FillAll();
            if (chain.Error != PsError.None)
            {
                return chain.Error;
            }

            Allocate(chain.Available, global);
            Charge(chain.Available / 16);
            data = chain.Buffered.ToArray();
            chain.Position = chain.Data.Length;
            if (chain.Decoder is not null)
            {
                chain.Close();
            }
        }

        file = new PsFile(data, global, SaveLevel) { ClosesWith = close ? source : null };
        return PsError.None;
    }

    // ----- encoding filters -----

    private PsError MakeEncoder(string name, in PsObject target, PsDictionary? d, int recordSize, out PsEncoder? encoder)
    {
        encoder = null;
        PsSink sink;
        switch (target.Type)
        {
            case PsType.File:
                PsError access = CheckWriteFile(target);
                if (access != PsError.None)
                {
                    return access;
                }

                sink = new FileSink(this, target.AsFile);
                break;
            case PsType.String:
                if (target.Access != PsAccess.Unlimited)
                {
                    return PsError.InvalidAccess;
                }

                sink = new StringSink(this, target);
                break;
            default:
                if (!IsProcedure(target))
                {
                    return PsError.TypeCheck;
                }

                sink = new ProcedureSink(this, target);
                break;
        }

        PsError error;
        switch (name)
        {
            case "ASCIIHexEncode":
                encoder = new HexEncoder(this, sink);
                return PsError.None;
            case "ASCII85Encode":
                encoder = new Ascii85Encoder(this, sink);
                return PsError.None;
            case "RunLengthEncode":
                encoder = new RunLengthEncoder(this, sink, recordSize);
                return PsError.None;
            case "NullEncode":
                encoder = new NullEncoder(this, sink);
                return PsError.None;
            case "LZWEncode":
            case "FlateEncode":
                {
                    int early = 1, effort = -1, unit = 8;
                    bool lowBitFirst = false;
                    if (d is not null)
                    {
                        // Only the default units and bit order are written (table 3.17).
                        error = name == "LZWEncode"
                            ? First(Optional(d, "EarlyChange", ref early, 0, 1), Optional(d, "UnitLength", ref unit, 8, 8), Optional(d, "LowBitFirst", ref lowBitFirst))
                            : Optional(d, "Effort", ref effort, -1, 9);
                        if (error == PsError.None && lowBitFirst)
                        {
                            error = PsError.RangeCheck;
                        }

                        if (error != PsError.None)
                        {
                            return error;
                        }
                    }

                    error = PredictorParameters(d, out int predictor, out int colors, out int bits, out int rowLength);
                    if (error != PsError.None)
                    {
                        return error;
                    }

                    Allocate(256 << 10);
                    encoder = name == "LZWEncode" ? new LzwEncoder(this, sink, early) : new FlateEncoder(this, sink, effort < 0 ? DeflateCompressor.DefaultLevel : effort);
                    if (predictor > 1)
                    {
                        encoder = new PredictorEncoder(this, encoder, predictor, colors, bits, rowLength);
                    }

                    return PsError.None;
                }

            case "CCITTFaxEncode":
                error = FaxParameters(d, out CcittFaxParameters fax);
                if (error != PsError.None)
                {
                    return error;
                }

                if (fax.K > 0 || fax.EncodedByteAlign)
                {
                    // Mixed and byte-aligned rows are read but not written.
                    return PsError.LimitCheck;
                }

                encoder = new CcittEncoder(this, sink, fax);
                return PsError.None;
            default:
                return MakeDctEncoder(sink, d!, out encoder);
        }
    }

    private PsError MakeDctEncoder(PsSink sink, PsDictionary d, out PsEncoder? encoder)
    {
        encoder = null;
        int width = 0, height = 0, colors = 0, transform = -1;
        if (Lookup(d, "Columns") is null || Lookup(d, "Rows") is null || Lookup(d, "Colors") is null)
        {
            return PsError.RangeCheck;
        }

        PsError error = First(Optional(d, "Columns", ref width, 1, 65535), Optional(d, "Rows", ref height, 1, 65535), Optional(d, "Colors", ref colors, 1, 4),
            Optional(d, "ColorTransform", ref transform, 0, 2));
        if (error != PsError.None)
        {
            return error;
        }

        double factor = 1;
        if (Lookup(d, "QFactor") is { } q)
        {
            if (!q.IsNumber)
            {
                return PsError.TypeCheck;
            }

            factor = q.NumberValue;
            if (factor is not (>= 0 and <= 1_000_000))
            {
                return PsError.RangeCheck;
            }
        }

        Span<int> horizontal = [1, 1, 1, 1], vertical = [1, 1, 1, 1];
        error = First(Factors(d, "HSamples", colors, horizontal), Factors(d, "VSamples", colors, vertical));
        if (error != PsError.None)
        {
            return error;
        }

        // Two colours, RGB kept as RGB and other samplings than these are read but not written.
        ChromaSubsampling? sampling = (horizontal[0], vertical[0]) switch
        {
            (1, 1) => ChromaSubsampling.Subsample444,
            (2, 1) => ChromaSubsampling.Subsample422,
            (2, 2) => ChromaSubsampling.Subsample420,
            _ => null,
        };
        if (colors == 2 || (colors == 3 && transform == 0) || sampling is null || horizontal[1] != 1 || vertical[1] != 1 || horizontal[2] != 1 || vertical[2] != 1)
        {
            return PsError.LimitCheck;
        }

        // The factor scales the standard's example tables, which JPEG qualities do too: 50 is a factor of 1.
        double quality = factor >= 1 ? 50 / factor : 100 - (50 * factor);
        encoder = new DctEncoder(this, sink, width, height, colors, new JpegWriterOptions
        {
            Quality = (int)Math.Clamp(Math.Round(quality), 1, 100),
            Subsampling = sampling.Value,
            ColorType = colors == 4 ? transform is 1 or 2 ? JpegColorType.Ycck : JpegColorType.Cmyk : JpegColorType.Auto,
        });
        return PsError.None;
    }

    /// <summary>Sampling factors: an array of integers or the bytes of a string, 1 to 4, one for each colour.</summary>
    private PsError Factors(PsDictionary d, string key, int colors, Span<int> factors)
    {
        if (Lookup(d, key) is not { } o)
        {
            return PsError.None;
        }

        bool text = o.Type == PsType.String;
        if (!text && o.Type is not (PsType.Array or PsType.PackedArray))
        {
            return PsError.TypeCheck;
        }

        if (o.Length < colors)
        {
            return PsError.RangeCheck;
        }

        for (int i = 0; i < colors; i++)
        {
            if (!text && o.ArraySpan[i].Type != PsType.Integer)
            {
                return PsError.TypeCheck;
            }

            factors[i] = text ? o.StringSpan[i] : o.ArraySpan[i].IntegerValue;
            if (factors[i] is < 1 or > 4)
            {
                return PsError.RangeCheck;
            }
        }

        return PsError.None;
    }

    // ----- positions -----

    /// <summary>A file operand that can be positioned: one whose bytes are in memory, a reusable stream among them.</summary>
    private static PsError PositionableFile(in PsObject o, out PsFile file)
    {
        file = null!;
        if (o.Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        file = o.AsFile;
        return !file.CanRead || file.Decoder is not null || file.Closed ? PsError.IOError : PsError.None;
    }

    private PsError FilePosition()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        PsError error = PositionableFile(Peek(), out PsFile file);
        return error != PsError.None ? error : ReplaceOne(PsObject.Integer(file.Position));
    }

    private PsError SetFilePosition()
    {
        if (operandCount < 2)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.Integer)
        {
            return PsError.TypeCheck;
        }

        PsError error = PositionableFile(Peek(1), out PsFile file);
        if (error != PsError.None)
        {
            return error;
        }

        int position = Peek().IntegerValue;
        if (position < 0)
        {
            return PsError.RangeCheck;
        }

        if (position > file.Data.Length)
        {
            return PsError.IOError;
        }

        file.Position = position;
        Pop(2);
        return PsError.None;
    }

    /// <summary><c>resetfile</c>: a reusable stream goes back to its start; another file drops what it holds back, which is nothing.</summary>
    private PsError ResetFile()
    {
        if (operandCount < 1)
        {
            return PsError.StackUnderflow;
        }

        if (Peek().Type != PsType.File)
        {
            return PsError.TypeCheck;
        }

        PsFile file = Peek().AsFile;
        if (file.IsReusable && !file.Closed)
        {
            file.Position = 0;
        }

        Pop(1);
        return PsError.None;
    }

    // In a class of its own, so the resource categories can use it however the fields are ordered.
    private static class Filters
    {
        /// <summary>The filters, by name; true for those that decode.</summary>
        public static readonly Dictionary<string, bool> Names = new(StringComparer.Ordinal)
        {
            ["ASCIIHexDecode"] = true,
            ["ASCIIHexEncode"] = false,
            ["ASCII85Decode"] = true,
            ["ASCII85Encode"] = false,
            ["LZWDecode"] = true,
            ["LZWEncode"] = false,
            ["FlateDecode"] = true,
            ["FlateEncode"] = false,
            ["RunLengthDecode"] = true,
            ["RunLengthEncode"] = false,
            ["CCITTFaxDecode"] = true,
            ["CCITTFaxEncode"] = false,
            ["DCTDecode"] = true,
            ["DCTEncode"] = false,
            ["NullEncode"] = false,
            ["SubFileDecode"] = true,
            ["ReusableStreamDecode"] = true,
        };
    }
}
