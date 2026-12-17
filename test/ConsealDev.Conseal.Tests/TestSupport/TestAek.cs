using System.Security.Cryptography;
using System.Text;

namespace ConsealDev.Conseal.Tests.TestSupport;

/// <summary>
/// What a client derives from a raw AEK, as the contract defines it: the commitment, the rotation proof and the
/// rotation verifier. The server only stores the commitment and the verifier and checks the proof against the verifier.
/// </summary>
internal static class TestAek
{
    private static readonly byte[] ProofInfo = Encoding.UTF8.GetBytes("conseal-rotation-proof:v1");

    /// <summary>The AEK of every circle a test creates through <see cref="TestHost.AddDeviceAsync"/>.</summary>
    public static byte[] Initial { get; } = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    /// <summary>A new random AEK of 32 bytes.</summary>
    public static byte[] New() => RandomNumberGenerator.GetBytes(32);

    /// <summary>SHA-256 of the raw AEK, base64.</summary>
    public static string Commitment(byte[] aek) => Convert.ToBase64String(SHA256.HashData(aek));

    /// <summary>The rotation proof: HKDF-SHA-256 over the raw AEK, with no salt, 32 bytes, base64.</summary>
    public static string Proof(byte[] aek) => Convert.ToBase64String(ProofBytes(aek));

    /// <summary>The rotation verifier: SHA-256 of the rotation proof, base64.</summary>
    public static string Verifier(byte[] aek) => Convert.ToBase64String(SHA256.HashData(ProofBytes(aek)));

    private static byte[] ProofBytes(byte[] aek) => HKDF.DeriveKey(HashAlgorithmName.SHA256, aek, 32, salt: [], info: ProofInfo);
}
