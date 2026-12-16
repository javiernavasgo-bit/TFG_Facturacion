using System.Security.Cryptography;

namespace TFG.Application.Integrity;

public sealed record IntegrityFingerprint(string Contract, short Version, string Sha256);

public static class IntegrityCanonicalizer
{
    public const short CurrentVersion = 1;

    public static byte[] Serialize(IntegrityProjection projection, short version = CurrentVersion)
    {
        ArgumentNullException.ThrowIfNull(projection);
        if (version != CurrentVersion)
            throw new NotSupportedException("Solo está implementado el contrato RF-09 v1.");
        return CanonicalJson.Encode(CanonicalJson.Object(
            ("contract", CanonicalJson.Of(projection.Contract)),
            ("data", projection.Data),
            ("version", CanonicalJson.Of(version))));
    }

    public static IntegrityFingerprint Compute(IntegrityProjection projection, short version = CurrentVersion)
    {
        ArgumentNullException.ThrowIfNull(projection);
        return new(projection.Contract, version, Sha256Hex(Serialize(projection, version)));
    }

    public static string Sha256Hex(ReadOnlySpan<byte> bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
