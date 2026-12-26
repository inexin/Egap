using System.Buffers.Binary;

namespace Egap.Presentations.Ppt;

/// <summary>
/// A record of a PowerPoint 97-2003 stream ([MS-PPT] 2.3.1 RecordHeader): version (4 bits; 0xF for a container), instance
/// (12 bits), type (16 bits) and length (32 bits), then its body. A container's body is its child records.
/// </summary>
internal readonly struct PptRecord
{
    private const int MaxChildren = 1 << 20;

    public PptRecord(byte[] data, int start, int version, int instance, int type, int length)
    {
        Data = data;
        Start = start;
        Version = version;
        Instance = instance;
        Type = type;
        Length = length;
    }

    public byte[] Data { get; }

    /// <summary>Where the record's header starts.</summary>
    public int Start { get; }

    public int Version { get; }

    public int Instance { get; }

    public int Type { get; }

    public int Length { get; }

    public int Body => Start + 8;

    public int End => Body + Length;

    public bool IsContainer => Version == 0xF;

    public bool IsEmpty => Data is null;

    public ReadOnlySpan<byte> Bytes => Data.AsSpan(Body, Length);

    /// <summary>The record whose header starts at <paramref name="at"/>, or an empty one when it does not fit before <paramref name="end"/>.</summary>
    public static PptRecord At(byte[] data, int at, int end)
    {
        if (at < 0 || end > data.Length || at > end - 8)
        {
            return default;
        }

        int head = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at));
        int type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2));
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4));
        if (length > (uint)(end - at - 8))
        {
            return default;
        }

        return new PptRecord(data, at, head & 0xF, head >> 4, type, (int)length);
    }

    /// <summary>A container's child records in order; a child that runs past the container's end ends them. None for an atom.</summary>
    public IEnumerable<PptRecord> Children()
    {
        if (!IsContainer || Data is null)
        {
            yield break;
        }

        int at = Body;
        for (int i = 0; i < MaxChildren && at + 8 <= End; i++)
        {
            PptRecord child = At(Data, at, End);
            if (child.IsEmpty)
            {
                yield break;
            }

            yield return child;
            at = child.End;
        }
    }

    /// <summary>The first child of a type (and instance, when given), or an empty record.</summary>
    public PptRecord Child(int type, int instance = -1)
    {
        foreach (PptRecord child in Children())
        {
            if (child.Type == type && (instance < 0 || child.Instance == instance))
            {
                return child;
            }
        }

        return default;
    }

    /// <summary>The children of a type.</summary>
    public IEnumerable<PptRecord> All(int type) => Children().Where(c => c.Type == type);

    public int U8(int offset) => offset >= 0 && offset < Length ? Data[Body + offset] : 0;

    public int U16(int offset) => offset >= 0 && offset + 2 <= Length ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(Body + offset)) : 0;

    public int S16(int offset) => offset >= 0 && offset + 2 <= Length ? BinaryPrimitives.ReadInt16LittleEndian(Data.AsSpan(Body + offset)) : 0;

    public uint U32(int offset) => offset >= 0 && offset + 4 <= Length ? BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(Body + offset)) : 0;

    public int S32(int offset) => offset >= 0 && offset + 4 <= Length ? BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(Body + offset)) : 0;

    /// <summary>A CString or TextCharsAtom's text: UTF-16LE.</summary>
    public string Utf16() => Length < 2 ? "" : System.Text.Encoding.Unicode.GetString(Data, Body, Length & ~1);

    /// <summary>A TextBytesAtom's text: the low bytes of UTF-16 characters.</summary>
    public string Latin1() => System.Text.Encoding.Latin1.GetString(Data, Body, Length);
}

/// <summary>Record types of [MS-PPT] 2.13.24 RecordType this reader uses.</summary>
internal static class PptTypes
{
    public const int Document = 0x03E8;
    public const int DocumentAtom = 0x03E9;
    public const int Slide = 0x03EE;
    public const int SlideAtom = 0x03EF;
    public const int Notes = 0x03F0;
    public const int NotesAtom = 0x03F1;
    public const int Environment = 0x03F2;
    public const int SlidePersistAtom = 0x03F3;
    public const int MainMaster = 0x03F8;
    public const int SlideShowSlideInfoAtom = 0x03F9;
    public const int ExObjList = 0x0409;

    /// <summary>ExObjRefAtom ([MS-PPT] 2.7.7): the shape's external object's id, in its ClientData.</summary>
    public const int ExObjRefAtom = 0x0BC1;

    /// <summary>ExMediaAtom ([MS-PPT] 2.10.6): an external object's id and play flags.</summary>
    public const int ExMediaAtom = 0x1004;

    /// <summary>ExVideoContainer ([MS-PPT] 2.10.5): a movie's ExMediaAtom and its path.</summary>
    public const int ExVideo = 0x1005;

    /// <summary>ExWAVAudioEmbeddedContainer ([MS-PPT] 2.10.31): a sound of the SoundCollectionContainer.</summary>
    public const int ExWavAudioEmbedded = 0x100F;

    /// <summary>ExWAVAudioEmbeddedAtom ([MS-PPT] 2.10.32): the sound's id and duration.</summary>
    public const int ExWavAudioEmbeddedAtom = 0x1013;

    /// <summary>SoundCollectionContainer ([MS-PPT] 2.4.16.1): the embedded sounds.</summary>
    public const int SoundCollection = 0x07E4;

    /// <summary>SoundContainer ([MS-PPT] 2.4.16.3): name, extension and id CStrings, then the sound's data.</summary>
    public const int Sound = 0x07E6;

    /// <summary>SoundDataBlob ([MS-PPT] 2.11.29): the sound file.</summary>
    public const int SoundData = 0x07E7;
    public const int DrawingGroup = 0x040B;
    public const int Drawing = 0x040C;
    public const int RoundTripTheme12Atom = 0x040E;
    public const int RoundTripColorMapping12Atom = 0x040F;
    public const int RoundTripContentMasterInfo12Atom = 0x041E;
    public const int RoundTripContentMasterId12Atom = 0x0422;
    public const int RoundTripOArtTextStyles12Atom = 0x0423;
    public const int RoundTripCustomTableStyles12Atom = 0x0428;
    public const int List = 0x07D0;
    public const int FontCollection = 0x07D5;
    public const int ColorSchemeAtom = 0x07F0;
    public const int OEPlaceholderAtom = 0x0BC3;
    public const int OutlineTextRefAtom = 0x0F9E;
    public const int TextHeaderAtom = 0x0F9F;
    public const int TextCharsAtom = 0x0FA0;
    public const int StyleTextPropAtom = 0x0FA1;
    public const int MasterTextPropAtom = 0x0FA2;
    public const int TxMasterStyleAtom = 0x0FA3;
    public const int TextRulerAtom = 0x0FA6;
    public const int TextBytesAtom = 0x0FA8;
    public const int TextSpecialInfoAtom = 0x0FAA;
    public const int FontEntityAtom = 0x0FB7;
    public const int CString = 0x0FBA;

    public const int ProgTags = 0x1388;

    public const int ProgBinaryTag = 0x138A;

    public const int BinaryTagDataBlob = 0x138B;

    public const int StyleTextProp9Atom = 0x0FAC;

    public const int OutlineTextProps9 = 0x0FAE;

    public const int OutlineTextPropsHeaderExAtom = 0x0FAF;
    public const int ExHyperlinkAtom = 0x0FD3;
    public const int ExHyperlink = 0x0FD7;
    public const int SlideNumberMCAtom = 0x0FD8;
    public const int HeadersFooters = 0x0FD9;
    public const int HeadersFootersAtom = 0x0FDA;
    public const int TxInteractiveInfoAtom = 0x0FDF;
    public const int SlideListWithText = 0x0FF0;
    public const int InteractiveInfo = 0x0FF2;
    public const int InteractiveInfoAtom = 0x0FF3;
    public const int UserEditAtom = 0x0FF5;
    public const int CurrentUserAtom = 0x0FF6;
    public const int DateTimeMCAtom = 0x0FF7;
    public const int GenericDateMCAtom = 0x0FF8;
    public const int FooterMCAtom = 0x0FFA;
    public const int RtfDateTimeMCAtom = 0x1015;
    public const int CryptSession10Container = 0x2F14;
    public const int PersistDirectoryAtom = 0x1772;

    public const int OfficeArtDgContainer = 0xF002;
    public const int OfficeArtSpgrContainer = 0xF003;
    public const int OfficeArtSpContainer = 0xF004;
    public const int OfficeArtFsp = 0xF00A;
    public const int OfficeArtClientTextbox = 0xF00D;
    public const int OfficeArtClientAnchor = 0xF010;
    public const int OfficeArtClientData = 0xF011;
    public const int OfficeArtDggContainer = 0xF000;
}
