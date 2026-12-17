// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

using System.Security.Cryptography;
using ConsealDev.Conseal.Wire;

namespace ConsealDev.Conseal.Endpoints;

/// <summary>
/// The check that a rotation comes from a device that holds the circle's AEK. The circle keeps the SHA-256 of a rotation
/// proof the AEK derives, and a rotation sends the proof itself, which nobody makes without the AEK.
/// </summary>
internal static class RotationProof
{
    /// <summary>
    /// Whether the SHA-256 of <paramref name="proof"/> is the stored verifier. The comparison takes the same time
    /// wherever the two differ, so a caller learns nothing of the verifier from how long it takes.
    /// </summary>
    /// <param name="proof">The proof the rotation sent, 32 bytes.</param>
    /// <param name="storedVerifier">The circle's verifier, base64.</param>
    public static bool Opens(byte[] proof, string storedVerifier) =>
        Base64Bytes.TryDecode(storedVerifier, out var verifier)
        && CryptographicOperations.FixedTimeEquals(SHA256.HashData(proof), verifier);
}
