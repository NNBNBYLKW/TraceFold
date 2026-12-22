using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    // Reuses the original private parent's stream/guards and existing capture.
    // A lifetime pin is not an asset/path mutex or a new namespace admission.
    internal AdmittedAudioUse RetainLifecycleUse(AppDataPaths paths, IRootClaimLease? managed,
        ILegacyWriterSession? legacy, string? library, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (managed is CreatedManagedLease actual && legacy is null && actual.BelongsTo(this))
            return actual.RetainLifecycleUse(paths, library, token);
        if (legacy is LegacySession old && managed is null && old.BelongsTo(this))
            return old.RetainLifecycleUse(paths, library, token);
        throw new SpaceClaimException("library.lifecycle.genuine_parent_required");
    }

    private sealed partial class CreatedManagedLease
    {
        private readonly HashSet<Guid> _lifecyclePins = [];
        private TaskCompletionSource _lifecycleDrained = CompletedLifecycleDrain();
        private Task? _lifecycleCloseTask;
        private bool _lifecycleClosing;
        public AdmittedAudioUse RetainLifecycleUse(AppDataPaths paths, string? library, CancellationToken token)
        {
            lock (_sync)
            {
                if (_lifecycleClosing || _relocationSealed) throw new SpaceClaimException("library.lifecycle.host_closing");
                RequireAudioOwner();
                if (_activeOperations == int.MaxValue) throw new SpaceClaimException("library.lifecycle.use_capacity");
                Guid id = Guid.NewGuid();
                void Verify()
                {
                    lock (_sync)
                        if (!_lifecyclePins.Contains(id) || _ended || _operationFaulted || !_own.File.CanRead)
                            throw new SpaceClaimException("library.lifecycle.parent_not_live");
                }
                var use = _coordinator.CaptureAudioUse(paths, Context.DataRoot, Context, null, library,
                    locked => _coordinator.RequireRootCreation(locked, _own), Verify,
                    () => { lock (_sync) { if (_lifecyclePins.Remove(id)) _activeOperations--;
                        if (_lifecyclePins.Count == 0) _lifecycleDrained.TrySetResult(); } }, token,
                    failure => { lock (_sync) if (_lifecyclePins.Contains(id)) _lifecycleDrained.TrySetException(
                        new SpaceClaimException("library.lifecycle.close_unknown", failure)); });
                if (_lifecyclePins.Count == 0) _lifecycleDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _lifecyclePins.Add(id); _activeOperations = checked(_activeOperations + 1);
                return use;
            }
        }
        private bool DeferLifecycleDispose()
        {
            _lifecycleClosing = true;
            if (_lifecyclePins.Count == 0)
            {
                if (_lifecycleCloseTask?.IsFaulted == true) _lifecycleCloseTask = null;
                return false;
            }
            _lifecycleCloseTask ??= CloseAfterLifecycleDrain();
            return true;
        }
        private async Task CloseAfterLifecycleDrain()
        { await _lifecycleDrained.Task.ConfigureAwait(false); Dispose(); }
    }

    private sealed partial class LegacySession
    {
        private readonly HashSet<Guid> _lifecyclePins = [];
        private TaskCompletionSource _lifecycleDrained = CompletedLifecycleDrain();
        private Task? _lifecycleCloseTask;
        public AdmittedAudioUse RetainLifecycleUse(AppDataPaths paths, string? library, CancellationToken token)
        {
            lock (_sync)
            {
                RequireActive();
                if (_uses == int.MaxValue) throw new SpaceClaimException("library.lifecycle.use_capacity");
                Guid id = Guid.NewGuid();
                LibraryRootRole? role = library is null ? null : RequireLibraryRole();
                void Verify()
                {
                    lock (_sync)
                        if (!_lifecyclePins.Contains(id) || _ended || _operationFaulted || !file.CanRead
                            || role is not null && (_libraryRole is not { } current || current.Epoch != role.Epoch
                                || current.Root.Identity != role.Root.Identity))
                            throw new SpaceClaimException("library.lifecycle.parent_or_role_not_live");
                }
                var use = coordinator.CaptureAudioUse(paths, _union[0].Anchor, null, role, library,
                    locked => RequireLegacyRecord(locked, this), Verify,
                    () => { lock (_sync) { if (_lifecyclePins.Remove(id)) _uses--;
                        if (_lifecyclePins.Count == 0) _lifecycleDrained.TrySetResult(); } }, token,
                    failure => { lock (_sync) if (_lifecyclePins.Contains(id)) _lifecycleDrained.TrySetException(
                        new SpaceClaimException("library.lifecycle.close_unknown", failure)); });
                if (_lifecyclePins.Count == 0) _lifecycleDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _lifecyclePins.Add(id); _uses = checked(_uses + 1);
                return use;
            }
        }
        private bool DeferLifecycleDispose()
        {
            _closing = true;
            if (_lifecyclePins.Count == 0)
            {
                if (_lifecycleCloseTask?.IsFaulted == true) _lifecycleCloseTask = null;
                return false;
            }
            _lifecycleCloseTask ??= CloseAfterLifecycleDrain();
            return true;
        }
        private async Task CloseAfterLifecycleDrain()
        { await _lifecycleDrained.Task.ConfigureAwait(false); Dispose(); }
    }
    private static TaskCompletionSource CompletedLifecycleDrain()
    { var task = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); task.SetResult(); return task; }
}
