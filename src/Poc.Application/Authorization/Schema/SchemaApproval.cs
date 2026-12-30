using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Poc.Application.Authorization.Schema;

/// <summary>
/// The code that approves one exact deployment. It is worked out again on every run, so nothing is stored, and it stops
/// matching when the engine's address, the deployed schema or the file changes. It shows that someone saw the list of
/// changes; it is not a secret and gives no permission.
/// </summary>
public static class SchemaApproval
{
    private const int CodeLength = 16;

    public static string CodeFor(string endpoint, string? liveText, ReadOnlySpan<byte> schema)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, Encoding.UTF8.GetBytes(endpoint));
        Append(hash, Encoding.UTF8.GetBytes(liveText ?? ""));
        Append(hash, schema);
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..CodeLength];
    }

    /// <summary>Each part follows its length, so text cannot move from one part to the next and leave the code unchanged.</summary>
    private static void Append(IncrementalHash hash, ReadOnlySpan<byte> part)
    {
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(length, part.Length);
        hash.AppendData(length);
        hash.AppendData(part);
    }
}
