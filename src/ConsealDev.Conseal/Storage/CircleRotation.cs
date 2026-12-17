// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Storage;

/// <summary>
/// What a rotation stores: the circle's new AEK, in the commitment, the rotation verifier and the rotating device's
/// wrapped AEK, and the history of the AEKs before it. The rotation's proof of the old AEK isn't here: the route checks
/// it against the stored verifier before it asks a store to write, and the generation the store requires keeps that
/// check valid, since only a rotation replaces the verifier.
/// </summary>
/// <param name="Generation">The generation the rotation makes, the stored one plus one.</param>
/// <param name="AekCommitment">The new AEK's commitment, base64.</param>
/// <param name="RotationVerifier">The new AEK's rotation verifier, base64.</param>
/// <param name="SealedHistory">The earlier AEKs sealed under the new one, as the JSON object the device sent.</param>
/// <param name="DeviceId">The rotating device, which stays in the circle.</param>
/// <param name="WrappedAek">The device's new wrapped AEK, as the JSON object it sent.</param>
/// <param name="SealedMeta">
/// The device's name and platform sealed under the new AEK, as the JSON object it sent; null keeps the one stored.
/// </param>
/// <param name="At">Now, by the server's clock: when the other devices are revoked.</param>
public sealed record CircleRotation(
    long Generation,
    string AekCommitment,
    string RotationVerifier,
    string SealedHistory,
    string DeviceId,
    string WrappedAek,
    string? SealedMeta,
    DateTimeOffset At);
