using System.Text;

namespace Egap.Pdf.PostScript;

/// <summary>
/// A file: the program, a string being executed, the standard output that <c>print</c> and <c>=</c> write to, or a filter
/// (PLRM 3.8.4). Files read only bytes in memory; there is no disk access. A decoding filter decodes from its source as it is
/// read, into a buffer that <see cref="Data"/> views.
/// </summary>
internal sealed class PsFile : PsComposite
{
    /// <summary>The bytes of already read data a filter's buffer keeps, so a decoder reading ahead can give some back.</summary>
    internal const int Unreadable = 4096;

    /// <summary>The bytes a filter decodes at a time when a reader does not say how many it needs.</summary>
    private const int Chunk = 512;
    private const int MaxChunk = 64 << 10;

    private PostScriptScanner? scanner;
    private byte[] buffer = [];
    private long dropped;
    private int chunk = Chunk;

    /// <summary>A file reading <paramref name="data"/>.</summary>
    public PsFile(ReadOnlyMemory<byte> data, bool isProgram)
        : base(global: true, saveLevel: 0)
    {
        Data = data;
        IsProgram = isProgram;
        CanRead = true;
    }

    /// <summary>A file writing to <paramref name="output"/>.</summary>
    public PsFile(StringBuilder output)
        : base(global: true, saveLevel: 0)
    {
        Output = output;
        CanWrite = true;
    }

    /// <summary>A decoding filter.</summary>
    public PsFile(PsDecoder decoder, bool global, int saveLevel)
        : base(global, saveLevel)
    {
        Decoder = decoder;
        Depth = decoder.Depth;
        CanRead = true;
    }

    /// <summary>An encoding filter.</summary>
    public PsFile(PsSink sink, bool global, int saveLevel)
        : base(global, saveLevel)
    {
        Sink = sink;
        Depth = sink.Depth;
        CanWrite = true;
    }

    /// <summary>A reusable stream (PLRM 3.13.3, ReusableStreamDecode): all its data, which may be read again from any position.</summary>
    public PsFile(ReadOnlyMemory<byte> data, bool global, int saveLevel)
        : base(global, saveLevel)
    {
        Data = data;
        CanRead = true;
        IsReusable = true;
    }

    /// <summary>The bytes in memory: all of them, or for a filter those decoded and not yet dropped.</summary>
    public ReadOnlyMemory<byte> Data { get; private set; }

    /// <summary>The string whose bytes the file reads, when it reads one: a restore must not drop it while the file is in use.</summary>
    public PsObject Source { get; init; }

    /// <summary>Where in <see cref="Data"/> the next byte is read from.</summary>
    public int Position { get; set; }

    /// <summary>The number of bytes read since the file began.</summary>
    public long Offset => dropped + Position;

    /// <summary>Whether this is the job's program, which <c>exit</c> may not leave.</summary>
    public bool IsProgram { get; }

    /// <summary>Whether this is a reusable stream, which is not closed at its end.</summary>
    public bool IsReusable { get; }

    public bool CanRead { get; }

    public bool CanWrite { get; }

    public bool Closed { get; private set; }

    /// <summary>For a filter: how many filters there are from it to the data, itself included.</summary>
    public int Depth { get; }

    /// <summary>Whether an encoding filter is writing or flushing: a data target procedure may not write to it then.</summary>
    public bool Writing { get; set; }

    public StringBuilder? Output { get; }

    /// <summary>What a decoding filter reads its bytes from, or null for a file that holds them.</summary>
    public PsDecoder? Decoder { get; }

    /// <summary>What an encoding filter writes to, or null.</summary>
    public PsSink? Sink { get; }

    /// <summary>The file that <c>closefile</c> closes with this one (CloseSource, CloseTarget), or null.</summary>
    public PsFile? ClosesWith { get; init; }

    /// <summary>The error that ended a filter's data before its end-of-data, or none.</summary>
    public PsError Error => Decoder?.Error ?? PsError.None;

    /// <summary>Whether a filter has no more to decode than its buffer holds; true for a file that holds its bytes.</summary>
    public bool Complete => Decoder is null || Decoder.Ended;

    public int Available => Closed ? 0 : Data.Length - Position;

    /// <summary>The bytes in memory still to be read.</summary>
    public ReadOnlySpan<byte> Buffered => Data.Span[Position..];

    /// <summary>For the file <c>eexec</c> decrypts: the file the ciphertext is read from.</summary>
    public PsFile? EexecSource { get; init; }

    /// <summary>For the file <c>eexec</c> decrypts: where in the source each decrypted byte's ciphertext ends.</summary>
    public int[]? EexecMap { get; init; }

    /// <summary>For the file <c>eexec</c> decrypts: the dictionary stack depth below the <c>systemdict</c> it began.</summary>
    public int EexecDictionaries { get; init; }

    /// <summary>Whether the end of an <c>eexec</c> section was dealt with.</summary>
    public bool EexecFinished { get; set; }

    /// <summary>The scanner reading tokens from this file, sharing its position.</summary>
    public PostScriptScanner Scanner(int maxString)
    {
        scanner ??= new PostScriptScanner(Data) { MaxStringLength = maxString };
        scanner.Data = Data;
        scanner.Position = Position;
        return scanner;
    }

    /// <summary>The next byte, or -1 at the end (or at an <see cref="Error"/>).</summary>
    public int ReadByte()
    {
        if (Closed || (Position >= Data.Length && !Fill()))
        {
            return -1;
        }

        return Data.Span[Position++];
    }

    /// <summary>Closes an input file, and the file that closes with it.</summary>
    public void Close()
    {
        for (PsFile? file = this; file is not null && !file.Closed; file = file.ClosesWith)
        {
            file.Closed = true;
        }
    }

    /// <summary>Closes only this file.</summary>
    public void CloseThis()
    {
        Closed = true;
    }

    /// <summary>
    /// Decodes more of a filter's data into memory: up to <paramref name="wanted"/> bytes when given, so a source without an
    /// end-of-data is not read further than its reader asked, else a chunk. False at the end of the data or at an error.
    /// </summary>
    public bool Fill(long wanted = 0)
    {
        // A decoder may run a program (a procedure as its source) that reads this very file: it sees no more data.
        if (Closed || Decoder is not { Ended: false, Running: false } decoder)
        {
            return false;
        }

        if (wanted <= 0)
        {
            wanted = chunk;
            chunk = Math.Min(chunk * 2, MaxChunk);
        }

        // Procedures that read filters from inside filters nest further than one chain of filters does.
        PostScriptInterpreter interpreter = decoder.Interpreter;
        if (interpreter.FilterNesting >= PostScriptInterpreter.MaxFilterNesting)
        {
            decoder.Fail(PsError.LimitCheck);
            return false;
        }

        int take = (int)Math.Min(wanted, MaxChunk);
        if (Data.Length + (long)take > buffer.Length)
        {
            // Bytes already read are dropped, but for the last few; the buffer grows only for what a reader has not taken.
            int drop = Math.Max(0, Position - Unreadable);
            int kept = Data.Length - drop;
            long size = (long)kept + take;
            byte[] old = buffer;
            if (size > buffer.Length)
            {
                size = Math.Max(size, Math.Min(buffer.Length * 2L, Array.MaxLength));
                decoder.Interpreter.Allocate(size - buffer.Length, Global);
                buffer = new byte[size];
            }

            old.AsSpan(drop, kept).CopyTo(buffer);
            dropped += drop;
            Position -= drop;
            Data = buffer.AsMemory(0, kept);
        }

        interpreter.FilterNesting++;
        int read = decoder.Decode(buffer.AsSpan(Data.Length, take));
        interpreter.FilterNesting--;
        decoder.Interpreter.Charge(1 + (read / 16));
        Data = buffer.AsMemory(0, Data.Length + read);
        return read > 0;
    }

    /// <summary>Decodes until <paramref name="count"/> bytes are in memory to be read, or the data ends.</summary>
    public void Ensure(long count)
    {
        while (Available < count && Fill(count - Available))
        {
        }
    }

    /// <summary>Decodes the rest of a filter's data into memory.</summary>
    public void FillAll()
    {
        while (Fill())
        {
        }
    }

    /// <summary>
    /// After a read: a filter whose last byte was read is closed at once, its end-of-data marker taken from the source
    /// (PLRM 3.13.2), rather than at the next attempt to read.
    /// </summary>
    public void CheckEnd(int extra = 0)
    {
        if (Decoder is not null && !Closed && Position >= Data.Length && Decoder.AtEnd(extra) && Decoder.Error == PsError.None)
        {
            Close();
        }
    }

    /// <summary>Gives back the last <paramref name="count"/> bytes read.</summary>
    public void Unread(int count)
    {
        Position = Math.Max(0, Position - count);
    }
}
