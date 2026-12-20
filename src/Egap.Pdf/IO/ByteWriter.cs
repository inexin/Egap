using System.Buffers;
using System.Globalization;

namespace Egap.Pdf.IO;

/// <summary>
/// A growable byte buffer with helpers for writing PDF syntax. A pooled writer takes its buffer from the shared array pool and
/// hands the buffer it outgrows back, so a page's content stream does not leave a trail of discarded buffers; <see cref="Release"/>
/// gives the last one back once the bytes were copied out.
/// </summary>
internal sealed class ByteWriter(int capacity = 256, bool pooled = false)
{
    private byte[] buffer = pooled ? [] : new byte[Math.Max(capacity, 16)];
    private int count;

    public int Length => count;

    public ReadOnlySpan<byte> WrittenSpan => buffer.AsSpan(0, count);

    public void Write(byte b)
    {
        Reserve(1)[0] = b;
        count++;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(Reserve(bytes.Length));
        count += bytes.Length;
    }

    /// <summary>Writes ASCII text.</summary>
    public void WriteAscii(string text)
    {
        Span<byte> span = Reserve(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            span[i] = (byte)text[i];
        }

        count += text.Length;
    }

    public void WriteInteger(long value)
    {
        Span<byte> span = Reserve(20);
        value.TryFormat(span, out int written, default, CultureInfo.InvariantCulture);
        count += written;
    }

    public byte[] ToArray()
    {
        return buffer.AsSpan(0, count).ToArray();
    }

    /// <summary>Gives a pooled buffer back and empties the writer; whatever is written after it starts a new buffer.</summary>
    public void Release()
    {
        if (pooled && buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            buffer = [];
        }

        count = 0;
    }

    /// <summary>Room for <paramref name="size"/> more bytes after the written ones.</summary>
    private Span<byte> Reserve(int size)
    {
        if (buffer.Length - count < size)
        {
            Grow(size);
        }

        return buffer.AsSpan(count);
    }

    private void Grow(int size)
    {
        // A pooled buffer doubles, as the pool's power-of-two sizes round any other request up to the next one. Any other grows as
        // ArrayBufferWriter does: by the larger of what is asked and what it holds, with a little to spare, so a big write
        // followed by a small one does not double the buffer again.
        int length = pooled
            ? Math.Max(checked(count + size), Math.Max(buffer.Length * 2, Math.Max(capacity, 16)))
            : Math.Max(checked(buffer.Length + Math.Max(size, buffer.Length) + 256), Math.Max(capacity, 16));
        byte[] larger;
        if (pooled)
        {
            larger = ArrayPool<byte>.Shared.Rent(length);
            buffer.AsSpan(0, count).CopyTo(larger);
            if (buffer.Length > 0)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        else
        {
            larger = new byte[length];
            buffer.AsSpan(0, count).CopyTo(larger);
        }

        buffer = larger;
    }
}
