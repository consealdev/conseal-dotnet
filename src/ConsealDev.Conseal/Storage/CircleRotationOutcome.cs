// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Storage;

/// <summary>What became of a rotation.</summary>
public enum CircleRotationOutcome
{
    /// <summary>The circle has its new AEK, and the rotating device is its only device.</summary>
    Rotated,

    /// <summary>
    /// The rotation isn't the stored generation plus one, as when another device rotated first, so nothing was written.
    /// Checked before <see cref="NotInCircle"/>: a device that rotation revoked is told it came second.
    /// </summary>
    StaleGeneration,

    /// <summary>The rotating device isn't in the circle, or was revoked, so nothing was written.</summary>
    NotInCircle,

    /// <summary>The user has no circle to rotate.</summary>
    NoCircle,
}
