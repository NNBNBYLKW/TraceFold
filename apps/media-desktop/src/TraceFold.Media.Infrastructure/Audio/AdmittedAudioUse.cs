using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Infrastructure.Audio;

/// <summary>Internal private-owner use, minted by Spaces; the binding DTO is not its authority.</summary>
internal sealed class AdmittedAudioUse(WriterSessionReference session, RootIdentitySnapshot dataRoot,
    string databasePath, RootIdentitySnapshot? library, List<IRootIdentityHandle> guards,
    Action verifyOwner, Action releaseOwner, Action<Exception>? closeUncertain = null) : IDisposable
{
    private readonly object _sync = new();
    private bool _released;
    internal string DatabasePath { get; } = databasePath;
    internal WriterSessionReference Session => session;
    internal RootIdentitySnapshot DataRoot => dataRoot;
    internal void ReportCloseUncertain(Exception failure) => closeUncertain?.Invoke(failure);
    internal RootIdentitySnapshot? Library { get; } = library;
    internal AudioSpaceBinding Binding => new(session, dataRoot.Identity, DatabasePath,
        Library?.CanonicalPath ?? throw new AudioException(AudioErrorCode.ContextMismatch));

    internal void RequireLive()
    {
        lock (_sync)
        {
            if (_released) throw new AudioException(AudioErrorCode.Closed);
            try { verifyOwner(); }
            catch (Exception error) when (error is SpaceClaimException or ObjectDisposedException)
            { throw new AudioException(AudioErrorCode.ContextMismatch, error); }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_released) return;
            var failures = new List<Exception>();
            for (int i = guards.Count - 1; i >= 0; i--)
            {
                try { guards[i].Dispose(); guards.RemoveAt(i); }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count != 0)
                throw new AudioException(AudioErrorCode.ReleaseUnknown, new AggregateException(failures));
            // Do not discard the use/counter if closure is unknown. Disposal can be retried.
            try { releaseOwner(); }
            catch (Exception error) { throw new AudioException(AudioErrorCode.ReleaseUnknown, error); }
            _released = true;
        }
    }
}
