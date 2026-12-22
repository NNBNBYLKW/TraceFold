using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Application.Migration;

/// <summary>
/// A trusted Host owner reports an observer failure after genuine Ready and
/// adoption. This observation transfers no Host/lease ownership or access.
/// The owner must retain its Host/session keeper; consumers match ReadyLease
/// by reference to the exact writer they issued, without reopening its paths.
/// </summary>
public sealed class ManagedSpaceMigrationHostReadyException : InvalidOperationException
{
    public const string ErrorCode = "space.migration.host_ready_observer_failed";

    public ManagedSpaceMigrationHostReadyException(IRootClaimLease actualReadyLease,
        Exception primaryFailure, IReadOnlyList<Exception>? cleanupFailures = null)
        : base(ErrorCode, primaryFailure ?? throw new ArgumentNullException(nameof(primaryFailure)))
    {
        ReadyLease = actualReadyLease ?? throw new ArgumentNullException(nameof(actualReadyLease));
        CleanupFailures = Array.AsReadOnly(cleanupFailures?.ToArray() ?? Array.Empty<Exception>());
    }

    public string Code => ErrorCode;
    public IRootClaimLease ReadyLease { get; }
    public Exception PrimaryFailure => InnerException!;
    public IReadOnlyList<Exception> CleanupFailures { get; }
}
