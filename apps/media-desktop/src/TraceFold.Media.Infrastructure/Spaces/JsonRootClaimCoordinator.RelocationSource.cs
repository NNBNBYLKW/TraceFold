using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

public sealed partial class JsonRootClaimCoordinator
{
    private sealed partial class CreatedManagedLease
    {
        private object? _relocationOwner;
        private bool _relocationSealed;
        private bool _relocationHandedOff;
        private bool _relocationDisposeRequested;

        public WriterSessionReference
            CaptureRelocationBeginReference()
        {
            lock (_sync)
            {
                if (_ended
                    || !_completed
                    || _operationFaulted
                    || _relocationOwner is not null
                    || !_own.File.CanRead
                    || _own.File.SafeFileHandle.IsClosed
                    || _own.File.SafeFileHandle.IsInvalid)
                {
                    throw new SpaceClaimException(
                        "migration.compatible_private_source_required");
                }

                return _own.Reference;
            }
        }

        public RootCreation ReserveRelocationSource(object owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            lock (_sync)
            {
                if (_ended || !_completed || _operationFaulted || _relocationOwner is not null || !_own.File.CanRead)
                    throw new SpaceClaimException("migration.compatible_private_source_required");
                _relocationOwner = owner;
                return _own; // Same private RootCreation/stream/guards, never a reopened DTO lease.
            }
        }

        public void SealRelocationSource(object owner)
        {
            lock (_sync)
            {
                RequireRelocationOwner(owner, handedOff: false);
                if (_relocationDisposeRequested) throw new SpaceClaimException("migration.source_close_requested_before_handoff");
                _relocationSealed = true;
            }
        }

        public RootCreation HandoffRelocationSource(object owner)
        {
            lock (_sync)
            {
                RequireRelocationOwner(owner, handedOff: false);
                if (!_relocationSealed || _activeOperations != 0 || _relocationDisposeRequested)
                    throw new SpaceClaimException("migration.source_uses_or_close_unconfirmed");
                _relocationHandedOff = true;
                _ended = true;
                return _own;
            }
        }

        public void RequireRelocationSourceDrained(object owner)
        {
            lock (_sync)
            {
                RequireRelocationOwner(owner, handedOff: false);
                if (!_relocationSealed || _activeOperations != 0 || _relocationDisposeRequested)
                    throw new SpaceClaimException("migration.source_uses_or_close_unconfirmed");
            }
        }

        public void RequireRelocationOwner(object owner, bool handedOff)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_relocationOwner, owner) || _relocationHandedOff != handedOff
                    || !_own.File.CanRead || _own.File.SafeFileHandle.IsClosed || _own.File.SafeFileHandle.IsInvalid
                    || _operationFaulted || handedOff && _activeOperations != 0
                    || !handedOff && _ended)
                    throw new SpaceClaimException("migration.exact_private_source_owner_required");
            }
        }

        public void ReturnUnbegunRelocationBorrow(object owner)
        {
            lock (_sync)
            {
                RequireRelocationOwner(owner, handedOff: false);
                if (_relocationDisposeRequested)
                    throw new SpaceClaimException("migration.source_release_barrier_retained");
                // Caller must have proven that no durable maintenance registration was
                // published. Return the borrow, never dispose or reopen the original stream.
                _relocationSealed = false;
                _relocationOwner = null;
            }
        }
    }
}
