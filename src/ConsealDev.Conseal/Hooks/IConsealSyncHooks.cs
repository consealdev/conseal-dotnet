// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Hooks;

/// <summary>
/// Implement this in the app to hear about changes to a user's circle, such as to email the user when a device joins
/// or a revoked one tries to reach the server. Register it with <c>WithHooks&lt;T&gt;()</c>.
/// </summary>
/// <remarks>
/// Each hook runs after its change is stored, or its refusal decided. One that throws is logged and doesn't fail the
/// request, so a broken notification can't leave a device halfway through the ceremony.
/// </remarks>
public interface IConsealSyncHooks
{
    /// <summary>Called when a device joins the user's circle.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="deviceId">The new device.</param>
    /// <param name="kind">How it joined.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    Task OnDeviceJoinedAsync(string userId, string deviceId, DeviceJoinKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// Called when a device is revoked: once for a device a user revokes, and once for each device a rotation of the
    /// circle's key revokes, which is every device but the one that rotated it.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="deviceId">The revoked device.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    Task OnDeviceRevokedAsync(string userId, string deviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Called when a request names a revoked device: it asked for its wrapped AEK, saved one, asked to join again, or
    /// named itself in <c>Conseal-Device-Id</c> to sync or to manage the circle. The server refuses it; the device still
    /// holds the AEK it had, so the user should know. A revoked device that keeps syncing calls it on every request, so
    /// tell the user once, not each time.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="deviceId">The revoked device.</param>
    /// <param name="cancellationToken">Cancelled when the request is aborted.</param>
    Task OnRevokedDeviceContactAsync(string userId, string deviceId, CancellationToken cancellationToken);
}
