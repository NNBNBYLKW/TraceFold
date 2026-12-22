using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Interop;

namespace TraceFold.Cli;

internal sealed class CliApplication
{
    private static readonly TimeSpan DefaultOutputTimeout =
        TimeSpan.FromSeconds(2);
    private readonly IReadOnlyIpcClient _client;
    private readonly TimeSpan _outputTimeout;

    internal CliApplication(
        IReadOnlyIpcClient client,
        TimeSpan? outputTimeout = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _outputTimeout = outputTimeout ?? DefaultOutputTimeout;
        if (_outputTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(outputTimeout));
    }

    public async Task<int> RunAsync(
        string[] arguments,
        Stream standardInput,
        Stream standardOutput,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(standardInput);
        ArgumentNullException.ThrowIfNull(standardOutput);

        Guid requestId = Guid.Empty;
        string? token = null;
        bool outputStarted = false;
        try
        {
            ParsedRequest parsed = CliArguments.Parse(
                arguments,
                out string requestJson);
            requestId = parsed.RequestId;
            token = await InteropToken.ReadFromStandardInputAsync(
                standardInput,
                cancellationToken);
            if (ContainsSecret(
                    arguments,
                    requestJson,
                    parsed.Query,
                    token))
                throw new InteropException(InteropErrorCode.Unauthorized);

            InteropRequest request = parsed.WithToken(token);
            InteropWireCodec.ValidateRequest(request);
            InteropResponse response = await _client.SendAsync(
                request,
                cancellationToken);
            byte[] encoded = ResponseSafety.EncodeForOutput(
                response,
                request,
                token);
            outputStarted = true;
            bool outputCompleted = await TryWriteResponseAsync(
                standardOutput,
                encoded,
                cancellationToken);
            if (!outputCompleted) return 2;
            return response.Error is null ? 0 : 1;
        }
        catch (Exception error)
            when (!outputStarted && IsExpectedFailure(error))
        {
            string code = ErrorCode(error, cancellationToken);
            byte[] encoded = InteropWireCodec.EncodeResponse(
                InteropResponse.Failure(requestId, code));
            outputStarted = true;
            await TryWriteResponseAsync(
                standardOutput,
                encoded,
                CancellationToken.None);
            return 2;
        }
        finally
        {
            token = null;
        }
    }

    private static bool ContainsSecret(
        IEnumerable<string> arguments,
        string requestJson,
        string? query,
        string token) =>
        arguments.Any(argument =>
            argument.Contains(token, StringComparison.Ordinal))
        || requestJson.Contains(token, StringComparison.Ordinal)
        || query?.Contains(token, StringComparison.Ordinal) == true;

    private async Task<bool> TryWriteResponseAsync(
        Stream standardOutput,
        byte[] encoded,
        CancellationToken cancellationToken)
    {
        using var outputDeadline =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        outputDeadline.CancelAfter(_outputTimeout);
        try
        {
            await standardOutput.WriteAsync(
                encoded,
                outputDeadline.Token);
            await standardOutput.FlushAsync(outputDeadline.Token);
            return true;
        }
        catch (OperationCanceledException)
            when (outputDeadline.IsCancellationRequested)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encoded);
        }
    }

    private static bool IsExpectedFailure(Exception error) =>
        error is CliUsageException
            or InteropException
            or OperationCanceledException
            or UnauthorizedAccessException
            or IOException
            or TimeoutException
            or System.Text.Json.JsonException;

    private static string ErrorCode(
        Exception error,
        CancellationToken cancellationToken) => error switch
        {
            CliUsageException usage
                when InteropWireCodec.IsErrorCode(usage.Code) => usage.Code,
            InteropException interop
                when InteropWireCodec.IsErrorCode(interop.Code) => interop.Code,
            OperationCanceledException
                when cancellationToken.IsCancellationRequested =>
                InteropErrorCode.Cancelled,
            OperationCanceledException => InteropErrorCode.TimedOut,
            UnauthorizedAccessException or IOException =>
                InteropErrorCode.Unavailable,
            TimeoutException => InteropErrorCode.TimedOut,
            _ => InteropErrorCode.InvalidRequest,
        };
}
