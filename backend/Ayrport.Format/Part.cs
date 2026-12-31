namespace Ayrport.Format;

/// <summary>A part of the file as a stream of its own. It doesn't own the file.</summary>
internal sealed class Part(Stream file, long start, long length) : Stream
{
    private long _position;
    private bool _askedForMore;

    /// <summary>
    /// Hands out the last byte only when somebody asks for it alone. .NET's Deflate reader says neither that its data
    /// ended early nor that something is behind it. But it asks for bytes only as long as it needs them, so what it
    /// asked for says both.
    /// </summary>
    public bool LastByteAlone { get; init; }

    /// <summary>Whether the reader needed the last byte, and nothing after it.</summary>
    public bool EndsWithItsLastByte => _position == length && !_askedForMore;

    public override int Read(Span<byte> buffer)
    {
        var read = file.Read(Next(buffer));
        return Moved(read, buffer.Length);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await file.ReadAsync(buffer[..Next(buffer.Span).Length], cancellationToken);
        return Moved(read, buffer.Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private Span<byte> Next(Span<byte> buffer)
    {
        var left = Math.Max(0, length - _position);
        if (LastByteAlone && left > 1) left--;
        file.Position = start + _position;
        return buffer[..(int)Math.Min(buffer.Length, left)];
    }

    private int Moved(int read, int asked)
    {
        if (read == 0 && asked > 0)
        {
            if (_position < length)
                throw new EndOfStreamException("The file became shorter while it was read.");
            _askedForMore = true;
        }
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = offset + origin switch
    {
        SeekOrigin.Current => _position,
        SeekOrigin.End => length,
        _ => 0,
    };

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new IOException("A position before the beginning.");
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
