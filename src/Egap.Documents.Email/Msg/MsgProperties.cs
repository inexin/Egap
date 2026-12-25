using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Html;
using Egap.Documents.Office;

namespace Egap.Documents.Email.Msg;

/// <summary>
/// The properties of one object in an MSG file ([MS-OXMSG] 2.4): the message, a recipient, an attachment or an embedded
/// message. Fixed-size values sit in the storage's <c>__properties_version1.0</c> stream, 16 bytes each after a header whose size
/// depends on the object; strings and binary values have a stream of their own, <c>__substg1.0_</c> and the property's id
/// and type in hexadecimal.
/// </summary>
internal sealed class MsgProperties
{
    /// <summary>PT_LONG, PT_SHORT, PT_BOOLEAN and PT_SYSTIME, the fixed types read here.</summary>
    private const ushort Long = 0x0003;
    private const ushort Short = 0x0002;
    private const ushort Boolean = 0x000B;
    private const ushort SystemTime = 0x0040;
    private const ushort Unicode = 0x001F;
    private const ushort String8 = 0x001E;
    private const ushort BinaryType = 0x0102;
    private const ushort ObjectType = 0x000D;

    private readonly Func<CompoundFileEntry, byte[]> read;
    private readonly Dictionary<ushort, (ushort Type, ulong Value)> fixedValues = [];
    private readonly Dictionary<string, CompoundFileEntry> children = new(StringComparer.OrdinalIgnoreCase);

    private MsgProperties(CompoundFile file, string storage, Func<CompoundFileEntry, byte[]> read)
    {
        this.read = read;
        Storage = storage;
        string prefix = storage.Length == 0 ? "" : storage + "/";
        foreach (CompoundFileEntry entry in file.Entries)
        {
            if (entry.Path.Length > prefix.Length && entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && entry.Path.IndexOf('/', prefix.Length) < 0)
            {
                children.TryAdd(entry.Name, entry);
            }
        }
    }

    /// <summary>The storage's path in the compound file, empty for the root.</summary>
    public string Storage { get; }

    /// <summary>The code page 8-bit strings (PT_STRING8) are in.</summary>
    public Encoding Ansi { get; set; } = Encoding.Latin1;

    /// <summary>The entries right under the storage, by name.</summary>
    public IReadOnlyDictionary<string, CompoundFileEntry> Children => children;

    /// <summary>
    /// Reads a storage's properties; <paramref name="headerSize"/> is 32 for a top-level message, 24 for an embedded one and 8
    /// for a recipient or attachment ([MS-OXMSG] 2.4.1). Every stream is read with <paramref name="read"/>.
    /// </summary>
    public static MsgProperties Read(CompoundFile file, string storage, int headerSize, Func<CompoundFileEntry, byte[]> read)
    {
        MsgProperties properties = new(file, storage, read);
        if (properties.children.TryGetValue("__properties_version1.0", out CompoundFileEntry? stream) && stream.Type == CompoundFileEntryType.Stream)
        {
            byte[] bytes = read(stream);
            for (int at = headerSize; at + 16 <= bytes.Length; at += 16)
            {
                uint tag = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
                ushort type = (ushort)tag;
                if (type is Long or Short or Boolean or SystemTime)
                {
                    properties.fixedValues.TryAdd((ushort)(tag >> 16), (type, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at + 8))));
                }
            }
        }

        return properties;
    }

    /// <summary>A PT_LONG, PT_SHORT or PT_BOOLEAN property as a number, or null.</summary>
    public int? Int(ushort id) => fixedValues.TryGetValue(id, out (ushort Type, ulong Value) value) && value.Type is Long or Short or Boolean
        ? value.Type == Short ? (short)value.Value : value.Type == Boolean ? (ushort)value.Value != 0 ? 1 : 0 : (int)(uint)value.Value
        : null;

    /// <summary>A PT_BOOLEAN property, or null.</summary>
    public bool? Bool(ushort id) => Int(id) is int value ? value != 0 : null;

    /// <summary>A PT_SYSTIME property (a FILETIME, in UTC), or null for none or one out of range.</summary>
    public DateTimeOffset? Time(ushort id)
    {
        if (!fixedValues.TryGetValue(id, out (ushort Type, ulong Value) value) || value.Type != SystemTime)
        {
            return null;
        }

        // FILETIME 0 and the "never" value Outlook writes (4501-01-01) mean no time.
        long ticks = (long)Math.Min(value.Value, long.MaxValue);
        if (ticks <= 0 || ticks > DateTime.MaxValue.Ticks - DateTime.FromFileTimeUtc(0).Ticks)
        {
            return null;
        }

        DateTime utc = DateTime.FromFileTimeUtc(ticks);
        return utc.Year >= 4500 ? null : new DateTimeOffset(utc);
    }

    /// <summary>A string property (PT_UNICODE, else PT_STRING8 in <see cref="Ansi"/>) without its terminating NULs, or null.</summary>
    public string? String(ushort id)
    {
        if (Stream(id, Unicode) is { } unicode)
        {
            return Trim(Encoding.Unicode.GetString(read(unicode)));
        }

        return Stream(id, String8) is { } ansi ? Trim(Ansi.GetString(read(ansi))) : null;

        static string Trim(string text)
        {
            int end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }
    }

    /// <summary>A PT_BINARY property, or null.</summary>
    public byte[]? Binary(ushort id) => Stream(id, BinaryType) is { } entry ? read(entry) : null;

    /// <summary>The size of a PT_BINARY property's stream, or null.</summary>
    public long? BinarySize(ushort id) => Stream(id, BinaryType)?.Size;

    /// <summary>A PT_OBJECT property's storage (an embedded message or OLE object), or null.</summary>
    public CompoundFileEntry? Object(ushort id) =>
        children.TryGetValue(Name(id, ObjectType), out CompoundFileEntry? entry) && entry.Type == CompoundFileEntryType.Storage ? entry : null;

    private CompoundFileEntry? Stream(ushort id, ushort type) =>
        children.TryGetValue(Name(id, type), out CompoundFileEntry? entry) && entry.Type == CompoundFileEntryType.Stream ? entry : null;

    private static string Name(ushort id, ushort type) => $"__substg1.0_{id:X4}{type:X4}";

    /// <summary>The storages right under this one whose names start with <paramref name="prefix"/>, in the order of their numbers.</summary>
    public List<CompoundFileEntry> Storages(string prefix) =>
        [.. children.Values.Where(e => e.Type == CompoundFileEntryType.Storage && e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The encoding of a code page property's value, or null.</summary>
    public Encoding? CodePage(ushort id) => Int(id) is int codePage ? MimeInput.CodePage(Windows(codePage)) : null;

    /// <summary>ISO-8859-1 and US-ASCII as windows-1252, their superset, as mail readers take them.</summary>
    public static int Windows(int codePage) => codePage is 28591 or 20127 ? 1252 : codePage;
}
