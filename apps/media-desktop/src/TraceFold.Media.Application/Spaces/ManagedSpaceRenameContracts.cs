namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// Reviewable facts for renaming one closed, registered, ready managed space.
/// Names remain observations; the target is always the stable SpaceId.
/// </summary>
public sealed record ManagedSpaceRenamePreview(
    Guid OperationId,
    SpaceId CurrentSpaceId,
    SpaceId TargetSpaceId,
    string OldDisplayName,
    string NewDisplayName,
    string CanonicalRoot,
    RootIdentity RootIdentity,
    string OldDescriptorSha256,
    string NewDescriptorSha256,
    string OldInitializationJournalSha256,
    long BaseRegistryGeneration,
    string BaseRegistrySha256,
    bool CanApply,
    string ReasonCode)
{
    public ManagedSpaceRenameRequest ToRequest() =>
        new(
            OperationId,
            CurrentSpaceId,
            TargetSpaceId,
            NewDisplayName,
            CanonicalRoot,
            RootIdentity,
            OldDescriptorSha256,
            NewDescriptorSha256,
            OldInitializationJournalSha256,
            BaseRegistryGeneration,
            BaseRegistrySha256);
}

public sealed record ManagedSpaceRenameRequest(
    Guid OperationId,
    SpaceId CurrentSpaceId,
    SpaceId TargetSpaceId,
    string NewDisplayName,
    string ExpectedCanonicalRoot,
    RootIdentity ExpectedRootIdentity,
    string ExpectedOldDescriptorSha256,
    string ExpectedNewDescriptorSha256,
    string ExpectedOldInitializationJournalSha256,
    long ExpectedRegistryGeneration,
    string ExpectedRegistrySha256);

public sealed record ManagedSpaceRenameResult(
    bool Completed,
    bool RecoveryRequired,
    string Code,
    Guid OperationId,
    SpaceId TargetSpaceId,
    string NewDisplayName,
    string OldDescriptorSha256,
    string NewDescriptorSha256,
    long? RegistryGeneration);

public sealed record ManagedSpaceRenameRecoveryPreview(
    Guid OperationId,
    SpaceId CurrentSpaceId,
    SpaceId TargetSpaceId,
    string OldDisplayName,
    string NewDisplayName,
    string CanonicalRoot,
    RootIdentity RootIdentity,
    string OldDescriptorSha256,
    string NewDescriptorSha256,
    string IntentSha256,
    long BaseRegistryGeneration,
    string BaseRegistrySha256,
    string StateCode,
    bool CanRecover)
{
    public ManagedSpaceRenameRecoveryRequest ToRequest() =>
        new(
            OperationId,
            CurrentSpaceId,
            TargetSpaceId,
            CanonicalRoot,
            RootIdentity,
            OldDescriptorSha256,
            NewDescriptorSha256,
            IntentSha256,
            BaseRegistryGeneration,
            BaseRegistrySha256);
}

public sealed record ManagedSpaceRenameRecoveryRequest(
    Guid OperationId,
    SpaceId CurrentSpaceId,
    SpaceId TargetSpaceId,
    string ExpectedCanonicalRoot,
    RootIdentity ExpectedRootIdentity,
    string ExpectedOldDescriptorSha256,
    string ExpectedNewDescriptorSha256,
    string ExpectedIntentSha256,
    long ExpectedRegistryGeneration,
    string ExpectedRegistrySha256);

public sealed class ManagedSpaceRenameException : InvalidOperationException
{
    public ManagedSpaceRenameException(
        string code,
        Exception? innerException = null)
        : base(code, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

public interface IManagedSpaceRenamer
{
    ValueTask<ManagedSpaceRenamePreview> PreviewRenameAsync(
        SpaceId currentSpaceId,
        SpaceId targetSpaceId,
        string newDisplayName,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRenameResult> RenameAsync(
        ManagedSpaceRenameRequest request,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRenameRecoveryPreview?> PreviewRecoveryAsync(
        SpaceId currentSpaceId,
        SpaceId targetSpaceId,
        Guid operationId,
        CancellationToken cancellationToken);

    ValueTask<ManagedSpaceRenameResult> RecoverAsync(
        ManagedSpaceRenameRecoveryRequest request,
        CancellationToken cancellationToken);
}
