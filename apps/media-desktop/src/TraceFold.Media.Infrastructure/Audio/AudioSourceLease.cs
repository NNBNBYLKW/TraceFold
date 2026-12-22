using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.LibraryLifecycle;

namespace TraceFold.Media.Infrastructure.Audio;

/// <summary>Owned resources stay attached until each close is confirmed; no automatic retry loop.</summary>
internal sealed class PendingAudioResources(Stream? content, AdmittedAudioUse? use, IAsyncDisposable? lifecycleUse = null) : IAsyncDisposable
{
    private Stream? _content = content;
    private AdmittedAudioUse? _use = use;
    private IAsyncDisposable? _lifecycle = lifecycleUse;
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_content is not null) { await _content.DisposeAsync(); _content = null; }
            if (_use is not null) { _use.Dispose(); _use = null; }
            // The lifecycle grant pins the original parent stream. Release it
            // last so deferred parent close observes the original audio use joined.
            if (_lifecycle is not null) { await _lifecycle.DisposeAsync(); _lifecycle = null; }
        }
        catch (Exception error) { throw new AudioException(AudioErrorCode.ReleaseUnknown, error); }
    }
}

internal sealed class AudioSourceLease : IAudioSourceLease
{
    private readonly PendingAudioResources _resources;
    private readonly AdmittedAudioUse _use;
    private readonly FileStream _file;
    private readonly Action<AudioSourceLease> _released;
    private readonly SemaphoreSlim _close = new(1, 1);
    private readonly Stream _borrowed;
    private readonly ILibraryLifecycleReadUse? _lifecycle;
    private bool _closed;
    private bool _closing;

    internal AudioSourceLease(AudioSpaceBinding binding, AudioSourceVersion version, string? contentType,
        FileStream content, AdmittedAudioUse use, Action<AudioSourceLease> released, IAsyncDisposable? lifecycleUse = null)
    {
        Binding = binding; Version = version; ContentType = contentType;
        _file = content; _use = use; _released = released;
        _resources = new PendingAudioResources(content, use, lifecycleUse);
        _lifecycle = lifecycleUse as ILibraryLifecycleReadUse;
        _borrowed = new BorrowedAudioStream(this);
    }
    public AudioSpaceBinding Binding { get; }
    public AudioSourceVersion Version { get; }
    public string? ContentType { get; }
    public Stream Content { get { RequireContent(); return _borrowed; } }
    private FileStream RequireContent()
    {
        if (Volatile.Read(ref _closed)) throw new AudioException(AudioErrorCode.Closed);
        if (Volatile.Read(ref _closing)) throw new AudioException(AudioErrorCode.ReleaseUnknown);
        _lifecycle?.EnsureActive();
        _use.RequireLive();
        return _file;
    }
    public async ValueTask DisposeAsync()
    {
        await _close.WaitAsync();
        try
        {
            if (_closed) return;
            Volatile.Write(ref _closing, true);
            await _resources.DisposeAsync();
            Volatile.Write(ref _closed, true);
            _released(this);
        }
        finally { _close.Release(); }
    }

    private sealed class BorrowedAudioStream(AudioSourceLease owner) : Stream
    {
        public override bool CanRead => !Volatile.Read(ref owner._closed) && !Volatile.Read(ref owner._closing);
        public override bool CanSeek => !Volatile.Read(ref owner._closed) && !Volatile.Read(ref owner._closing);
        public override bool CanWrite => false;
        public override long Length => owner.RequireContent().Length;
        public override long Position { get => owner.RequireContent().Position; set => owner.RequireContent().Position = value; }
        public override void Flush() => owner.RequireContent().Flush();
        public override int Read(byte[] buffer, int offset, int count) => owner.RequireContent().Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => owner.RequireContent().Read(buffer);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            owner.RequireContent().ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            owner.RequireContent().ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => owner.RequireContent().Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException("audio.read_only_source");
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("audio.read_only_source");
        // The adapter borrows Content. Only IAudioSourceLease owns its closure.
        protected override void Dispose(bool disposing) { }
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
