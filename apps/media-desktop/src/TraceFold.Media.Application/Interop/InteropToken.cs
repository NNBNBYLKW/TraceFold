using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Interop;

/// <summary>Explicit operations only; no token generation or IO at construction/discovery.</summary>
public static class InteropToken
{
    public const int EncodedLength = 43;

    public static string Create()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        try { return Encode(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static bool IsValid(string? token)
    {
        if (token is not { Length: EncodedLength }) return false;
        foreach (char c in token)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'))
                return false;
        Span<byte> bytes = stackalloc byte[32];
        try
        {
            return Convert.TryFromBase64String(token.Replace('-', '+').Replace('_', '/') + "=", bytes,
                out int written) && written == 32 && Encode(bytes) == token;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static bool Matches(string? expected, string? supplied)
    {
        if (!IsValid(expected) || !IsValid(supplied)) return false;
        Span<byte> left = stackalloc byte[EncodedLength];
        Span<byte> right = stackalloc byte[EncodedLength];
        try
        {
            Encoding.ASCII.GetBytes(expected!, left);
            Encoding.ASCII.GetBytes(supplied!, right);
            return CryptographicOperations.FixedTimeEquals(left, right);
        }
        finally { CryptographicOperations.ZeroMemory(left); CryptographicOperations.ZeroMemory(right); }
    }

    /// <summary>43 ASCII bytes, optionally LF or CRLF, then EOF. Never argv/env/path.</summary>
    public static async Task<string> ReadFromStandardInputAsync(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        byte[] bytes = new byte[EncodedLength + 3];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(InteropProtocol.RequestTimeout);
        try
        {
            int count = 0;
            while (count < bytes.Length)
            {
                int read = await input.ReadAsync(bytes.AsMemory(count), timeout.Token);
                if (read == 0) break;
                count += read;
            }
            bool ending = count == EncodedLength
                || (count == EncodedLength + 1 && bytes[EncodedLength] == 10)
                || (count == EncodedLength + 2 && bytes[EncodedLength] == 13 && bytes[EncodedLength + 1] == 10);
            if (!ending) throw new InteropException(InteropErrorCode.Unauthorized);
            string token = Encoding.ASCII.GetString(bytes, 0, EncodedLength);
            if (!IsValid(token)) throw new InteropException(InteropErrorCode.Unauthorized);
            return token;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static string Encode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
