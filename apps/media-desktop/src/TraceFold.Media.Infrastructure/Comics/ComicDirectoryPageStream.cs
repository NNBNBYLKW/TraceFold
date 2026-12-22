namespace TraceFold.Media.Infrastructure.Comics;

/// <summary>One validated encoded directory page; disposing releases the only buffer reference and permit.</summary>
internal sealed class ComicDirectoryPageStream(byte[] bytes, SemaphoreSlim slots) : Stream
{
    private byte[]? _bytes = bytes;
    private int _position;
    private byte[] Buffer => _bytes ?? throw new ObjectDisposedException(nameof(ComicDirectoryPageStream));
    public override bool CanRead => _bytes is not null;
    public override bool CanSeek => CanRead;
    public override bool CanWrite => false;
    public override long Length => Buffer.Length;
    public override long Position { get { _ = Buffer; return _position; } set => Seek(value, SeekOrigin.Begin); }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    { byte[] source = Buffer; int count = Math.Min(buffer.Length, source.Length - _position);
        source.AsSpan(_position, count).CopyTo(buffer); _position += count; return count; }
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); return ValueTask.FromResult(Read(buffer.Span)); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        long next = checked((origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => _position,
            SeekOrigin.End => Buffer.Length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) }) + offset);
        if (next < 0 || next > Buffer.Length) throw new IOException("comics.page_seek_out_of_range");
        return _position = (int)next;
    }
    public override void Flush() { _ = Buffer; }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    { if (disposing && Interlocked.Exchange(ref _bytes, null) is not null) slots.Release(); base.Dispose(disposing); }
    public override ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}
