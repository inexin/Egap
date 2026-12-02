using System.Buffers.Binary;
using System.Text;

using Egap.Documents.Email.Msg;
using Egap.Documents.Office;

namespace Egap.Documents.Email.Tests;

/// <summary>
/// A test-only MSG writer ([MS-OXMSG]) on <see cref="CompoundFileWriter"/>: properties (fixed values in the property stream,
/// strings and binaries in streams of their own), recipients, attachments, embedded messages and named properties, so the
/// tests can build the cases Outlook rarely writes.
/// </summary>
internal sealed class TestMsg
{
    public static readonly Guid Appointment = new("00062002-0000-0000-C000-000000000046");

    private readonly List<(ushort Id, ushort Type, object Value)> properties = [];
    private readonly List<TestMsg> recipients = [];
    private readonly List<TestMsg> attachments = [];
    private readonly List<(Guid Set, uint Id)> names = [];
    private TestMsg? embedded;
    private TestMsg? root;

    /// <summary>Strings are written as PT_STRING8 in this code page instead of PT_UNICODE when set.</summary>
    public Encoding? Ansi { get; set; }

    public TestMsg Set(ushort id, object value)
    {
        ushort type = value switch
        {
            string when Ansi is not null => 0x001E,
            string => 0x001F,
            byte[] => 0x0102,
            int => 0x0003,
            bool => 0x000B,
            DateTime => 0x0040,
            _ => throw new ArgumentException("No such property type here.", nameof(value)),
        };
        properties.RemoveAll(p => p.Id == id);
        properties.Add((id, type, value));
        return this;
    }

    /// <summary>A named property of a property set, numbered from 0x8000 in the file's name map.</summary>
    public TestMsg SetNamed(Guid set, uint id, object value)
    {
        TestMsg top = root ?? this;
        int index = top.names.IndexOf((set, id));
        if (index < 0)
        {
            top.names.Add((set, id));
            index = top.names.Count - 1;
        }

        return Set((ushort)(0x8000 + index), value);
    }

    public TestMsg Recipient(int type, string name, string address)
    {
        TestMsg recipient = new() { Ansi = Ansi };
        recipient.Set(0x0C15, type).Set(0x3001, name).Set(0x3003, address).Set(0x3002, "SMTP");
        recipients.Add(recipient);
        return this;
    }

    public TestMsg Attach(string name, string type, byte[] data, string? contentId = null, Action<TestMsg>? more = null)
    {
        TestMsg attachment = new() { Ansi = Ansi };
        attachment.Set(0x3705, 1).Set(0x3707, name).Set(0x370E, type).Set(0x3701, data);
        more?.Invoke(attachment);
        if (contentId is not null)
        {
            attachment.Set(0x3712, contentId);
        }

        attachments.Add(attachment);
        return this;
    }

    /// <summary>Attaches <paramref name="message"/> as an embedded message (method 5).</summary>
    public TestMsg AttachMessage(string name, TestMsg message)
    {
        TestMsg attachment = new() { Ansi = Ansi, embedded = message };
        attachment.Set(0x3705, 5).Set(0x3001, name);
        message.root = root ?? this;
        attachments.Add(attachment);
        return this;
    }

    public byte[] Build()
    {
        List<(string Path, byte[] Data)> streams = [];
        Write(streams, "", 32);
        if (names.Count > 0)
        {
            List<Guid> guids = [];
            byte[] entries = new byte[names.Count * 8];
            for (int i = 0; i < names.Count; i++)
            {
                int guidIndex = guids.IndexOf(names[i].Set);
                if (guidIndex < 0)
                {
                    guids.Add(names[i].Set);
                    guidIndex = guids.Count - 1;
                }

                BinaryPrimitives.WriteUInt32LittleEndian(entries.AsSpan(i * 8), names[i].Id);
                BinaryPrimitives.WriteUInt32LittleEndian(entries.AsSpan(i * 8 + 4), (uint)((i << 16) | ((guidIndex + 3) << 1)));
            }

            streams.Add(("__nameid_version1.0/__substg1.0_00020102", [.. guids.SelectMany(g => g.ToByteArray())]));
            streams.Add(("__nameid_version1.0/__substg1.0_00030102", entries));
            streams.Add(("__nameid_version1.0/__substg1.0_00040102", []));
        }

        using MemoryStream output = new();
        CompoundFileWriter.Write(output, streams);
        return output.ToArray();
    }

    private void Write(List<(string Path, byte[] Data)> streams, string storage, int headerSize)
    {
        string prefix = storage.Length == 0 ? "" : storage + "/";
        byte[] header = new byte[headerSize];
        if (headerSize >= 24)
        {
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), recipients.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), attachments.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), recipients.Count);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), attachments.Count);
        }

        List<byte> table = [.. header];
        foreach ((ushort id, ushort type, object value) in properties)
        {
            byte[] entry = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(entry, ((uint)id << 16) | type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(4), 6);
            byte[]? data = value switch
            {
                string text when type == 0x001E => [.. Ansi!.GetBytes(text), 0],
                string text => [.. Encoding.Unicode.GetBytes(text), 0, 0],
                byte[] bytes => bytes,
                _ => null,
            };

            if (data is null)
            {
                ulong fixedValue = value switch
                {
                    int number => (uint)number,
                    bool flag => flag ? 1UL : 0,
                    DateTime time => (ulong)time.ToFileTimeUtc(),
                    _ => 0,
                };
                BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(8), fixedValue);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(8), (uint)data.Length);
                streams.Add(($"{prefix}__substg1.0_{id:X4}{type:X4}", data));
            }

            table.AddRange(entry);
        }

        streams.Add((prefix + "__properties_version1.0", [.. table]));
        for (int i = 0; i < recipients.Count; i++)
        {
            recipients[i].Write(streams, $"{prefix}__recip_version1.0_#{i:X8}", 8);
        }

        for (int i = 0; i < attachments.Count; i++)
        {
            string attachment = $"{prefix}__attach_version1.0_#{i:X8}";
            attachments[i].Write(streams, attachment, 8);
            attachments[i].embedded?.Write(streams, attachment + "/__substg1.0_3701000D", 24);
        }
    }

    /// <summary>
    /// Compressed RTF ([MS-OXRTFCP]) of literals only: a control byte of zeros before each eight bytes, then the reference to
    /// the write position that ends the data, and the CRC over it all.
    /// </summary>
    public static byte[] CompressRtf(byte[] rtf)
    {
        List<byte> body = [];
        int i = 0;
        while (i < rtf.Length)
        {
            int run = Math.Min(8, rtf.Length - i);
            if (run == 8)
            {
                body.Add(0);
                body.AddRange(rtf.AsSpan(i, 8).ToArray());
                i += 8;
                continue;
            }

            body.Add((byte)(1 << run));
            body.AddRange(rtf.AsSpan(i, run).ToArray());
            i += run;
            break;
        }

        if (rtf.Length % 8 == 0)
        {
            body.Add(1);
        }

        int write = (CompressedRtf.Prefix.Length + rtf.Length) & 0xFFF;
        body.Add((byte)(write >> 4));
        body.Add((byte)(write << 4));
        byte[] result = new byte[16 + body.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(result, (uint)(body.Count + 12));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)rtf.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0x75465A4C);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), CompressedRtf.Crc(body.ToArray()));
        body.CopyTo(result, 16);
        return result;
    }
}
