using System.Buffers.Binary;
using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>
/// The binary encodings of PostScript (PLRM 3.14): binary tokens, binary object sequences and encoded system names, which a
/// program can mix with its text unless it turned them off with <c>0 setobjectformat</c>.
/// </summary>
internal sealed partial class PostScriptInterpreter
{
    /// <summary>The system names (PLRM Appendix F): 0 to 225, then from 256 on.</summary>
    private const string LowSystemNames =
        "abs add aload anchorsearch and arc arcn arct arcto array ashow astore awidthshow begin bind bitshift ceiling "
        + "charpath clear cleartomark clip clippath closepath concat concatmatrix copy count counttomark "
        + "currentcmykcolor currentdash currentdict currentfile currentfont currentgray currentgstate currenthsbcolor "
        + "currentlinecap currentlinejoin currentlinewidth currentmatrix currentpoint currentrgbcolor currentshared "
        + "curveto cvi cvlit cvn cvr cvrs cvs cvx def defineusername dict div dtransform dup end eoclip eofill "
        + "eoviewclip eq exch exec exit file fill findfont flattenpath floor flush flushfile for forall ge get "
        + "getinterval grestore gsave gstate gt identmatrix idiv idtransform if ifelse image imagemask index ineofill "
        + "infill initviewclip inueofill inufill invertmatrix itransform known le length lineto load loop lt makefont "
        + "matrix maxlength mod moveto mul ne neg newpath not null or pathbbox pathforall pop print printobject put "
        + "putinterval rcurveto read readhexstring readline readstring rectclip rectfill rectstroke rectviewclip repeat "
        + "restore rlineto rmoveto roll rotate round save scale scalefont search selectfont setbbox setcachedevice "
        + "setcachedevice2 setcharwidth setcmykcolor setdash setfont setgray setgstate sethsbcolor setlinecap "
        + "setlinejoin setlinewidth setmatrix setrgbcolor setshared shareddict show showpage stop stopped store string "
        + "stringwidth stroke strokepath sub systemdict token transform translate truncate type uappend ucache ueofill "
        + "ufill undef upath userdict ustroke viewclip viewclippath where widthshow write writehexstring writeobject "
        + "writestring wtranslation xor xshow xyshow yshow FontDirectory SharedFontDirectory Courier Courier-Bold "
        + "Courier-BoldOblique Courier-Oblique Helvetica Helvetica-Bold Helvetica-BoldOblique Helvetica-Oblique Symbol "
        + "Times-Bold Times-BoldItalic Times-Italic Times-Roman execuserobject currentcolor currentcolorspace "
        + "currentglobal execform filter findresource globaldict makepattern setcolor setcolorspace setglobal "
        + "setpagedevice setpattern";

    private const string HighSystemNames =
        "= == ISOLatin1Encoding StandardEncoding [ ] atan banddevice bytesavailable cachestatus closefile colorimage "
        + "condition copypage cos countdictstack countexecstack cshow currentblackgeneration currentcacheparams "
        + "currentcolorscreen currentcolortransfer currentcontext currentflat currenthalftone currenthalftonephase "
        + "currentmiterlimit currentobjectformat currentpacking currentscreen currentstrokeadjust currenttransfer "
        + "currentundercolorremoval defaultmatrix definefont deletefile detach deviceinfo dictstack echo erasepage "
        + "errordict execstack executeonly exp false filenameforall fileposition fork framedevice grestoreall "
        + "handleerror initclip initgraphics initmatrix instroke inustroke join kshow ln lock log mark monitor noaccess "
        + "notify nulldevice packedarray quit rand rcheck readonly realtime renamefile renderbands resetfile "
        + "reversepath rootfont rrand run scheck setblackgeneration setcachelimit setcacheparams setcolorscreen "
        + "setcolortransfer setfileposition setflat sethalftone sethalftonephase setmiterlimit setobjectformat "
        + "setpacking setscreen setstrokeadjust settransfer setucacheparams setundercolorremoval sin sqrt srand stack "
        + "status statusdict true ucachestatus undefinefont usertime ustrokepath version vmreclaim vmstatus wait wcheck "
        + "xcheck yield defineuserobject undefineuserobject UserObjects cleardictstack A B C D E F G H I J K L M N O P "
        + "Q R S T U V W X Y Z a b c d e f g h i j k l m n o p q r s t u v w x y z setvmthreshold << >> "
        + "currentcolorrendering currentdevparams currentoverprint currentpagedevice currentsystemparams "
        + "currentuserparams defineresource findencoding gcheck glyphshow languagelevel product pstack resourceforall "
        + "resourcestatus revision serialnumber setcolorrendering setdevparams setoverprint setsystemparams "
        + "setuserparams startjob undefineresource GlobalFontDirectory ASCII85Decode ASCII85Encode ASCIIHexDecode "
        + "ASCIIHexEncode CCITTFaxDecode CCITTFaxEncode DCTDecode DCTEncode LZWDecode LZWEncode NullEncode "
        + "RunLengthDecode RunLengthEncode SubFileDecode CIEBasedA CIEBasedABC DeviceCMYK DeviceGray DeviceRGB Indexed "
        + "Pattern Separation CIEBasedDEF CIEBasedDEFG DeviceN";

    private static readonly string[] LowSystemNameTable = LowSystemNames.Split(' ');
    private static readonly string[] HighSystemNameTable = HighSystemNames.Split(' ');

    /// <summary>Whether the object scanned last is a binary object sequence, which runs at once where a file has it (3.14.2).</summary>
    private bool scannedSequence;

    private static string? SystemName(int index)
    {
        return index < 0 ? null
            : index < LowSystemNameTable.Length ? LowSystemNameTable[index]
            : index >= 256 && index - 256 < HighSystemNameTable.Length ? HighSystemNameTable[index - 256] : null;
    }

    private PsError SystemNameObject(int index, bool executable, out PsObject name)
    {
        string? text = SystemName(index);
        name = NameObject(text ?? "system" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), executable || text is null);
        return text is null ? PsError.Undefined : PsError.None;
    }

    /// <summary>
    /// Reads the binary token <paramref name="scanner"/> stands at. A token the data ends in takes the rest of it and is a
    /// <c>syntaxerror</c>; a filter's reader then comes back with more data.
    /// </summary>
    private PsError BinaryToken(PostScriptScanner scanner, out PsObject result)
    {
        result = default;
        ReadOnlySpan<byte> data = scanner.Data.Span;
        int type = data[scanner.TokenStart];
        ReadOnlySpan<byte> rest = data[scanner.Position..];
        if (type >= 150 || type is 147 or 148)
        {
            return PsError.SyntaxError;
        }

        // How many bytes follow the token type: a fixed count, or one that the first bytes give.
        long count = type switch
        {
            132 or 133 or 138 or 139 or 140 => 4,
            134 or 135 => 2,
            136 or 141 or 145 or 146 => 1,
            137 => rest.Length < 1 ? 1 : (rest[0] & 0x7F) switch { < 32 => 5, < 48 => 3, _ => -1 },
            142 => rest.Length < 1 ? 1 : 1 + rest[0],
            143 => rest.Length < 2 ? 2 : 2 + BinaryPrimitives.ReadUInt16BigEndian(rest),
            144 => rest.Length < 2 ? 2 : 2 + BinaryPrimitives.ReadUInt16LittleEndian(rest),
            149 => NumberArrayLength(rest),
            _ => SequenceLength(rest, type is 128 or 130),
        };
        if (count < 0)
        {
            return PsError.SyntaxError;
        }

        if (count > rest.Length)
        {
            scanner.Position = data.Length;
            return PsError.SyntaxError;
        }

        ReadOnlySpan<byte> body = rest[..(int)count];
        scanner.Position += (int)count;
        Charge(count / 16);
        switch (type)
        {
            case 132:
                result = PsObject.Integer(BinaryPrimitives.ReadInt32BigEndian(body));
                return PsError.None;
            case 133:
                result = PsObject.Integer(BinaryPrimitives.ReadInt32LittleEndian(body));
                return PsError.None;
            case 134:
                result = PsObject.Integer(BinaryPrimitives.ReadInt16BigEndian(body));
                return PsError.None;
            case 135:
                result = PsObject.Integer(BinaryPrimitives.ReadInt16LittleEndian(body));
                return PsError.None;
            case 136:
                result = PsObject.Integer((sbyte)body[0]);
                return PsError.None;
            case 137:
                return EncodedNumber(body[0], body[1..], out result);
            case 138 or 140:
                return EncodedNumber(48, body, out result);
            case 139:
                return EncodedNumber(128 + 48, body, out result);
            case 141:
                result = PsObject.Boolean(body[0] != 0);
                return body[0] <= 1 ? PsError.None : PsError.SyntaxError;
            case 142:
                result = MakeString(body[1..]);
                return PsError.None;
            case 143 or 144:
                result = MakeString(body[2..]);
                return PsError.None;
            case 145 or 146:
                return SystemNameObject(body[0], type == 146, out result);
            case 149:
                return NumberArray(body, out result);
            default:
                return ObjectSequenceToken(body, type is 128 or 130, out result);
        }
    }

    /// <summary>The bytes of a number in representation <paramref name="r"/> (PLRM table 3.26), or 0 when there is none such.</summary>
    private static int NumberSize(int r)
    {
        return (r & 0x7F) switch { < 32 => 4, < 48 => 2, 48 or 49 => 4, _ => 0 };
    }

    private static PsError EncodedNumber(int r, ReadOnlySpan<byte> bytes, out PsObject number)
    {
        number = default;
        bool big = r < 128;
        int kind = r & 0x7F;
        if (NumberSize(r) == 0)
        {
            return PsError.SyntaxError;
        }

        if (kind >= 48)
        {
            float real = big ? BinaryPrimitives.ReadSingleBigEndian(bytes) : BinaryPrimitives.ReadSingleLittleEndian(bytes);
            number = PsObject.Real(real);
            return float.IsFinite(real) ? PsError.None : PsError.UndefinedResult;
        }

        int value = kind < 32 ? (big ? BinaryPrimitives.ReadInt32BigEndian(bytes) : BinaryPrimitives.ReadInt32LittleEndian(bytes))
            : big ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes);
        int scale = kind & 31;
        number = scale == 0 ? PsObject.Integer(value) : PsObject.Real(value / (double)(1L << scale));
        return PsError.None;
    }

    private static long NumberArrayLength(ReadOnlySpan<byte> rest)
    {
        if (rest.Length < 3)
        {
            return 3;
        }

        int size = NumberSize(rest[0]);
        return size == 0 ? -1 : 3 + ((long)size * NumberArrayCount(rest));
    }

    private static int NumberArrayCount(ReadOnlySpan<byte> token)
    {
        return token[0] < 128 ? BinaryPrimitives.ReadUInt16BigEndian(token[1..]) : BinaryPrimitives.ReadUInt16LittleEndian(token[1..]);
    }

    private PsError NumberArray(ReadOnlySpan<byte> token, out PsObject result)
    {
        int size = NumberSize(token[0]);
        result = NewArray(NumberArrayCount(token));
        Span<PsObject> items = result.ArraySpan;
        for (int i = 0; i < items.Length; i++)
        {
            PsError error = EncodedNumber(token[0], token.Slice(3 + (i * size), size), out items[i]);
            if (error != PsError.None)
            {
                return error;
            }
        }

        return PsError.None;
    }

    private static int Read16(ReadOnlySpan<byte> from, bool big)
    {
        return big ? BinaryPrimitives.ReadUInt16BigEndian(from) : BinaryPrimitives.ReadUInt16LittleEndian(from);
    }

    private static int Read32(ReadOnlySpan<byte> from, bool big)
    {
        return big ? BinaryPrimitives.ReadInt32BigEndian(from) : BinaryPrimitives.ReadInt32LittleEndian(from);
    }

    /// <summary>The bytes after the token type of a binary object sequence, from its normal or extended header.</summary>
    private static long SequenceLength(ReadOnlySpan<byte> rest, bool big)
    {
        if (rest.Length < 3 || (rest[0] == 0 && rest.Length < 7))
        {
            return rest.Length < 1 || rest[0] != 0 ? 3 : 7;
        }

        bool extended = rest[0] == 0;
        long top = extended ? Read16(rest[1..], big) : rest[0];
        long size = extended ? Read32(rest[3..], big) : Read16(rest[1..], big);
        return size < (extended ? 8 : 4) + (top * 8) ? -1 : size - 1;
    }

    /// <summary>
    /// The array of a binary object sequence. All its objects go in one block of which each array is a part, so arrays that
    /// hold each other need no recursion and no more memory than the token.
    /// </summary>
    private PsError ObjectSequenceToken(ReadOnlySpan<byte> token, bool big, out PsObject result)
    {
        result = default;
        bool extended = token[0] == 0;
        int top = extended ? Read16(token[1..], big) : token[0];
        ReadOnlySpan<byte> body = token[(extended ? 7 : 3)..];

        // The objects end where the first string begins.
        long end = body.Length;
        int count = 0;
        for (; (count + 1) * 8L <= end; count++)
        {
            ReadOnlySpan<byte> o = body.Slice(count * 8, 8);
            int type = o[0] & 0x7F;
            int length = Read16(o[2..], big);
            if (type == 5 ? length > 0 : type is 3 or 6 && length is > 0 and < 0x8000)
            {
                long at = (uint)Read32(o[4..], big);
                if (at + length > body.Length)
                {
                    return PsError.SyntaxError;
                }

                end = Math.Min(end, at);
            }
        }

        if (count < top || count * 8L > end)
        {
            return PsError.SyntaxError;
        }

        Allocate((count * 24L) + 32);
        PsObject[] items = new PsObject[count];
        PsArray storage = new(items, GlobalAllocation, SaveLevel);
        for (int i = 0; i < count; i++)
        {
            PsError error = SequenceObject(body, i * 8, big, storage, out items[i]);
            if (error != PsError.None)
            {
                result = items[i];
                return error;
            }
        }

        result = PsObject.Array(storage, 0, top, executable: true);
        scannedSequence = true;
        return PsError.None;
    }

    /// <summary>One object of a binary object sequence (PLRM table 3.27).</summary>
    private PsError SequenceObject(ReadOnlySpan<byte> body, int at, bool big, PsArray storage, out PsObject result)
    {
        result = default;
        ReadOnlySpan<byte> o = body.Slice(at, 8);
        bool executable = (o[0] & 0x80) != 0;
        int type = o[0] & 0x7F;
        int length = Read16(o[2..], big);
        int value = Read32(o[4..], big);
        if (o[1] != 0 || (type is 0 or 1 or 4 or 10 && length != 0) || (type is 0 or 10 && value != 0))
        {
            // A field without a use must be 0.
            return PsError.SyntaxError;
        }

        switch (type)
        {
            case 0:
                result = PsObject.Null;
                return PsError.None;
            case 1:
                result = PsObject.Integer(value);
                return PsError.None;
            case 2:
                return length > 31 ? PsError.SyntaxError : EncodedNumber((length == 0 ? 48 : length) | (big ? 0 : 128), o[4..], out result);
            case 3 or 6:
                PsError error = PsError.None;
                if (length == 0xFFFF)
                {
                    error = SystemNameObject(value, executable, out result);
                }
                else if (length is 0 or >= 0x8000)
                {
                    return PsError.SyntaxError;
                }
                else
                {
                    result = NameObject(body.Slice(value, length), executable);
                }

                if (type == 6 && error == PsError.None)
                {
                    PsObject name = result;
                    if (!TryLookup(name, out result))
                    {
                        result = name.WithExecutable(true);
                        return PsError.Undefined;
                    }
                }

                return error;
            case 4:
                result = PsObject.Boolean(value != 0);
                return value is 0 or 1 ? PsError.None : PsError.SyntaxError;
            case 5:
                result = MakeString(length == 0 ? [] : body.Slice(value, length)).WithExecutable(executable);
                return PsError.None;
            case 9:
                long start = length == 0 ? 0 : (uint)value;
                if (start % 8 != 0 || (start / 8) + length > storage.Items.Length)
                {
                    return PsError.SyntaxError;
                }

                result = PsObject.Array(storage, (int)(start / 8), length, executable);
                return PsError.None;
            case 10:
                result = PsObject.Mark;
                return PsError.None;
            default:
                return PsError.SyntaxError;
        }
    }
}
