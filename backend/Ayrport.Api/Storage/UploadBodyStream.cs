using System.Security.Cryptography;

namespace Ayrport.Api.Storage;

/// <summary>
/// A request body on its way into the bucket: read once, forwards only, hashed and counted as it passes, so a package
/// never touches the disk. A body over the limit throws <see cref="UploadTooLargeException"/> while it is read, which
/// ends the upload before the bucket has an object.
/// </summary>
internal sealed class UploadBodyStream(Stream body, long maxBytes) : Stream
{
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private byte[] first = [];
    private int firstRead;

    /// <summary>The bytes read so far; the whole body once it ended.</summary>
    public long Bytes { get; private set; }

    public string Sha256() => Convert.ToHexStringLower(hash.GetCurrentHash());

    /// <summary>False when the body has no bytes. Call it before the upload starts: an empty object isn't a package.</summary>
    public async Task<bool> HasContentAsync(CancellationToken ct)
    {
        var buffer = new byte[4096];
        var count = await CountAsync(body.ReadAsync(buffer, ct), buffer);
        first = buffer[..count];
        return count > 0;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (firstRead < first.Length)
        {
            var count = Math.Min(buffer.Length, first.Length - firstRead);
            first.AsMemory(firstRead, count).CopyTo(buffer);
            firstRead += count;
            return count;
        }
        return await CountAsync(body.ReadAsync(buffer, cancellationToken), buffer);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private async ValueTask<int> CountAsync(ValueTask<int> read, Memory<byte> buffer)
    {
        var count = await read;
        Bytes += count;
        if (Bytes > maxBytes)
            throw new UploadTooLargeException();
        hash.AppendData(buffer.Span[..count]);
        return count;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) hash.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>The body has more bytes than the caller may store.</summary>
internal sealed class UploadTooLargeException : Exception;

/// <summary>
/// Room in <c>/tmp</c> for the ZIPs that a process joins from parts. A joined ZIP is checked before it becomes a
/// source object, so it needs the disk, and the chart's volume (<c>backend.scratchSizeLimit</c>, 600Mi) has room for
/// two of the largest. Others wait for a turn: joining takes seconds, since the parts are already in the bucket.
/// </summary>
public sealed class AssemblyScratch : IDisposable
{
    public const int Concurrent = 2;
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim turns = new(Concurrent, Concurrent);

    /// <summary>A turn to dispose of when the scratch file is gone, or null when none came free in time.</summary>
    public async Task<IDisposable?> EnterAsync(TimeSpan wait, CancellationToken ct) =>
        await turns.WaitAsync(wait, ct) ? new Turn(turns) : null;

    public void Dispose() => turns.Dispose();

    private sealed class Turn(SemaphoreSlim turns) : IDisposable
    {
        private SemaphoreSlim? held = turns;

        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
