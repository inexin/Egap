using System.Buffers.Binary;

namespace Egap.Pdf.PostScript;

/// <summary>The TrueType tables a PostScript font needs read or made: glyphs given in a GlyphDirectory, and vertical metrics.</summary>
internal sealed class PsTrueType
{
    private const uint Glyf = 0x676C7966, Loca = 0x6C6F6361, Gdir = 0x67646972, Head = 0x68656164, Maxp = 0x6D617870,
        Hhea = 0x68686561, Hmtx = 0x686D7478, Vhea = 0x76686561, Vmtx = 0x766D7478;

    private readonly byte[] data;
    private readonly List<(uint Tag, int Offset, int Length)> tables = [];

    public PsTrueType(byte[] data)
    {
        this.data = data;
        if (data.Length < 12)
        {
            return;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        for (int i = 0; i < count && 12 + ((i + 1) * 16) <= data.Length; i++)
        {
            ReadOnlySpan<byte> record = data.AsSpan(12 + (i * 16), 16);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]), length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if (offset <= data.Length)
            {
                // A table cut short keeps what there is of it.
                tables.Add((BinaryPrimitives.ReadUInt32BigEndian(record), (int)offset, (int)Math.Min(length, data.Length - offset)));
            }
        }
    }

    /// <summary>The glyphs maxp counts.</summary>
    public int GlyphCount => Table(Maxp) is { Length: >= 6 } maxp ? BinaryPrimitives.ReadUInt16BigEndian(maxp[4..]) : 0;

    /// <summary>Whether the tables have no glyphs of their own, so they come from the font's GlyphDirectory (PLRM 5.9.4).</summary>
    public bool IsIncremental => Table(Glyf).IsEmpty;

    /// <summary>What <see cref="WithGlyphs"/> makes, at most, so it can be counted first.</summary>
    public long SizeWithGlyphs(long glyphBytes) => data.Length + glyphBytes + (GlyphCount * 16L) + 1024;

    /// <summary>
    /// The font with the glyph descriptions given: glyf and loca made from them, and with a <paramref name="metricsCount"/>
    /// of 2 or 4 the metrics in front of each description in hmtx and vmtx (supplement 3010 and 3011, 5.1.3).
    /// </summary>
    public byte[] WithGlyphs(Func<int, ReadOnlyMemory<byte>> glyph, int metricsCount)
    {
        int count = GlyphCount, prefix = metricsCount is 2 or 4 ? metricsCount * 2 : 0;
        ReadOnlyMemory<byte>[] glyphs = new ReadOnlyMemory<byte>[count];
        long size = 0;
        for (int i = 0; i < count; i++)
        {
            glyphs[i] = glyph(i);
            size += (Math.Max(0, glyphs[i].Length - prefix) + 3L) & ~3L;
        }

        byte[] glyf = new byte[Math.Max(4, size)];
        byte[] loca = new byte[(count + 1) * 4];
        byte[]? hmtx = prefix == 0 ? null : LongMetrics(Hhea, Hmtx, count), vmtx = prefix < 8 ? null : LongMetrics(Vhea, Vmtx, count);
        int at = 0;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(i * 4), at);
            ReadOnlySpan<byte> given = glyphs[i].Span;
            if (given.Length < prefix)
            {
                continue;
            }

            if (hmtx is not null && prefix > 0)
            {
                // The horizontal metrics are the last four bytes of the two kinds.
                given.Slice(prefix - 4, 4).CopyTo(hmtx.AsSpan(i * 4));
            }

            if (vmtx is not null)
            {
                given[..4].CopyTo(vmtx.AsSpan(i * 4));
            }

            given[prefix..].CopyTo(glyf.AsSpan(at));
            at += (given.Length - prefix + 3) & ~3;
        }

        BinaryPrimitives.WriteInt32BigEndian(loca.AsSpan(count * 4), at);
        Dictionary<uint, byte[]> made = new() { [Glyf] = glyf, [Loca] = loca };
        foreach ((uint tag, int offset, int length) in tables)
        {
            if (tag is not (Glyf or Loca or Gdir))
            {
                made[tag] = data.AsSpan(offset, length).ToArray();
            }
        }

        if (made.TryGetValue(Head, out byte[]? head) && head.Length >= 54)
        {
            head[50] = 0;
            head[51] = 1;
        }

        if (hmtx is not null)
        {
            SetMetrics(made, Hhea, Hmtx, hmtx, count);
        }

        if (vmtx is not null)
        {
            SetMetrics(made, Vhea, Vmtx, vmtx, count);
        }

        return Write(made);
    }

    /// <summary>A glyph's vertical advance and top side bearing from vmtx, or false when the font has none.</summary>
    public bool TryVertical(int glyph, out int advance, out int topSideBearing)
    {
        advance = topSideBearing = 0;
        ReadOnlySpan<byte> vmtx = Table(Vmtx);
        int longMetrics = LongMetricsCount(Vhea);
        if (longMetrics == 0 || glyph < 0 || glyph >= GlyphCount || vmtx.Length < longMetrics * 4)
        {
            return false;
        }

        int last = Math.Min(glyph, longMetrics - 1);
        advance = BinaryPrimitives.ReadUInt16BigEndian(vmtx[(last * 4)..]);
        int bearing = glyph < longMetrics ? (glyph * 4) + 2 : (longMetrics * 4) + ((glyph - longMetrics) * 2);
        if (bearing + 2 <= vmtx.Length)
        {
            topSideBearing = BinaryPrimitives.ReadInt16BigEndian(vmtx[bearing..]);
        }

        return true;
    }

    private ReadOnlySpan<byte> Table(uint tag)
    {
        foreach ((uint t, int offset, int length) in tables)
        {
            if (t == tag)
            {
                return data.AsSpan(offset, length);
            }
        }

        return [];
    }

    /// <summary>The metrics in hmtx or vmtx that hold an advance: the last field of hhea and vhea.</summary>
    private int LongMetricsCount(uint header) => Table(header) is { Length: >= 36 } h ? BinaryPrimitives.ReadUInt16BigEndian(h[34..]) : 0;

    /// <summary>The metrics of every glyph, an advance and a side bearing each, as the font's own tables have them.</summary>
    private byte[] LongMetrics(uint header, uint table, int count)
    {
        byte[] metrics = new byte[count * 4];
        ReadOnlySpan<byte> own = Table(table);
        int longMetrics = Math.Min(LongMetricsCount(header), own.Length / 4);
        own[..Math.Min(own.Length, Math.Min(longMetrics, count) * 4)].CopyTo(metrics);
        for (int i = longMetrics; i < count && longMetrics > 0; i++)
        {
            own.Slice((longMetrics - 1) * 4, 2).CopyTo(metrics.AsSpan(i * 4));
            int bearing = (longMetrics * 4) + ((i - longMetrics) * 2);
            if (bearing + 2 <= own.Length)
            {
                own.Slice(bearing, 2).CopyTo(metrics.AsSpan((i * 4) + 2));
            }
        }

        return metrics;
    }

    private static void SetMetrics(Dictionary<uint, byte[]> tables, uint header, uint table, byte[] metrics, int count)
    {
        if (!tables.TryGetValue(header, out byte[]? h) || h.Length < 36)
        {
            h = new byte[36];
            h[1] = 1;
            tables[header] = h;
        }

        BinaryPrimitives.WriteUInt16BigEndian(h.AsSpan(34), (ushort)count);
        tables[table] = metrics;
    }

    private static byte[] Write(Dictionary<uint, byte[]> tables)
    {
        uint[] tags = [.. tables.Keys.Order()];
        int at = 12 + (tags.Length * 16);
        long size = at;
        foreach (byte[] table in tables.Values)
        {
            size += (table.Length + 3L) & ~3L;
        }

        byte[] font = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(font, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(4), (ushort)tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            byte[] table = tables[tags[i]];
            Span<byte> record = font.AsSpan(12 + (i * 16), 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tags[i]);
            BinaryPrimitives.WriteInt32BigEndian(record[8..], at);
            BinaryPrimitives.WriteInt32BigEndian(record[12..], table.Length);
            table.CopyTo(font, at);
            at += (table.Length + 3) & ~3;
        }

        return font;
    }
}
