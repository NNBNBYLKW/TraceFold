namespace TraceFold.Media.Application.Spaces;

/// <summary>
/// A software publication resource owner may implement this only when it can
/// attest that its actual IO has joined, all owned children/handles have closed,
/// and its cleanup has completed. An attempted/repeated Dispose, a disposed flag
/// or an empty counter is not this acknowledgement. This grants no write access.
/// </summary>
public interface ISoftwarePublicationCloseAcknowledgement
{
    bool SoftwarePublicationCloseConfirmed { get; }
}
