// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Storage;

/// <summary>The outcome of a rotation, and the devices it revoked.</summary>
/// <param name="Outcome">What became of the rotation.</param>
/// <param name="RevokedDeviceIds">
/// The devices this rotation revoked; empty unless it was <see cref="CircleRotationOutcome.Rotated"/>.
/// </param>
public sealed record CircleRotationResult(CircleRotationOutcome Outcome, IReadOnlyList<string> RevokedDeviceIds)
{
    /// <summary>A rotation that wrote nothing, for <paramref name="outcome"/>.</summary>
    /// <param name="outcome">Why it wrote nothing.</param>
    public static CircleRotationResult Refused(CircleRotationOutcome outcome) => new(outcome, []);
}
