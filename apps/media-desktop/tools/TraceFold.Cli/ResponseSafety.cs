using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Interop;

namespace TraceFold.Cli;

internal static class ResponseSafety
{
    public static byte[] EncodeForOutput(
        InteropResponse response,
        InteropRequest request,
        string token)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(token);
        if (!InteropToken.IsValid(token))
            throw new InteropException(InteropErrorCode.Unauthorized);

        InteropWireCodec.ValidateResponse(response);
        bool expectedPayloadPresent = request.Method switch
        {
            InteropProtocol.ContextGet => response.Context is not null,
            InteropProtocol.SearchQuery => response.Search is not null,
            InteropProtocol.SoftwareImportsRecent =>
                response.SoftwareImports is not null,
            InteropProtocol.ProcessingJobGet =>
                response.ProcessingJob is not null,
            _ => false,
        };
        if (response.Error is null && !expectedPayloadPresent)
        {
            throw new InteropException(InteropErrorCode.InvalidRequest);
        }
        if ((response.Error is null
                && response.RequestId != request.RequestId)
            || (response.RequestId != Guid.Empty
                && response.RequestId != request.RequestId))
        {
            throw new InteropException(InteropErrorCode.InvalidRequest);
        }
        if (response.Context is { } context)
        {
            if (context.InstanceId != request.InstanceId)
                throw new InteropException(InteropErrorCode.WrongInstance);
            if (context.SpaceId != request.SpaceId)
                throw new InteropException(InteropErrorCode.WrongSpace);
            if (context.SessionId != request.SessionId)
                throw new InteropException(InteropErrorCode.Revoked);
        }
        if (request.Method == InteropProtocol.ProcessingJobGet
            && response.ProcessingJob?.Job is { } job
            && job.JobId != request.JobId)
        {
            throw new InteropException(
                InteropErrorCode.InvalidRequest);
        }

        byte[] encoded = InteropWireCodec.EncodeResponse(response);
        Span<byte> tokenBytes = stackalloc byte[InteropToken.EncodedLength];
        try
        {
            Encoding.ASCII.GetBytes(token, tokenBytes);
            if (encoded.AsSpan().IndexOf(tokenBytes) >= 0)
                throw new InteropException(InteropErrorCode.Unauthorized);
            return encoded;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(encoded);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tokenBytes);
        }
    }
}
