namespace TraceFold.Media.Application.Spaces;

/// <summary>Private Host comparison data only. Never serialize these physical observations onto the wire.</summary>
public sealed record InteropReadHostBinding(SpaceId SpaceId, WriterSessionReference Session,
    RootIdentity DataRootIdentity, string DescriptorSha256, RootIdentity DatabaseIdentity, string DatabasePath);

public interface IInteropReadHostUseFactory
{
    ValueTask<IInteropReadHostUse> AcquireAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Genuine same-Host read use. Retain through the actual search and its resource
/// close. Binding data alone is not authority. A failed close is not EndSession.
/// </summary>
public interface IInteropReadHostUse : IAsyncDisposable
{
    InteropReadHostBinding Binding { get; }
    void EnsureActive();
    bool CloseConfirmed { get; }
}

public static class InteropReadHostUseCode
{
    public const string Unavailable = "interop.host_use.unavailable";
    public const string LegacyUnavailable = "interop.host_use.legacy_unavailable";
    public const string IdentityChanged = "interop.host_use.identity_changed";
    public const string Closed = "interop.host_use.closed";
    public const string CloseUnknown = "interop.host_use.close_unknown";
}

public sealed class InteropReadHostUseException : InvalidOperationException, ISpacesFailureFacts
{
    public InteropReadHostUseException(string code, Exception primary, IEnumerable<Exception>? cleanup = null)
        : base(code, primary)
    {
        Code = code;
        FailureFacts = new(primary, cleanup ?? [], SpacesFailurePhase.Unknown, code);
    }
    public string Code { get; }
    public SpacesFailureFacts FailureFacts { get; }
}
