// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

using ConsealDev.Conseal.Configuration;
using ConsealDev.Conseal.Hooks;
using ConsealDev.Conseal.Storage;
using ConsealDev.Conseal.Wire;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ConsealDev.Conseal.Endpoints;

/// <summary>
/// Lets a sync request through only from a device of the user's circle, named in <c>Conseal-Device-Id</c>, so a
/// revoked device stays out of the sync routes as it does the circle routes. The header is the device's own word: it
/// keeps out a device that follows the contract, not one whose requests are edited to name another device.
/// </summary>
internal sealed class SyncDeviceFilter(
    IOptions<ConsealSyncOptions> options,
    IConsealCircleStore store,
    IConsealSyncHooks hooks,
    ILogger<SyncDeviceFilter> logger) : IEndpointFilter
{
    /// <summary>The header each sync request names its device in.</summary>
    public const string HeaderName = "Conseal-Device-Id";

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        // With no user, the route answers 401 itself.
        if (RequestUser.Find(http, options.Value) is not { } userId) return await next(context).ConfigureAwait(false);

        var named = http.Request.Headers[HeaderName];
        if (named.Count != 1 || !Ids.IsClientUuid(named[0]))
        {
            return ApiResults.Invalid($"Name this device in the {HeaderName} header, as a version 4 UUID in lowercase.");
        }

        var deviceId = named[0]!;
        var device = await store.GetDeviceAsync(userId, deviceId, http.RequestAborted).ConfigureAwait(false);
        if (device is null)
        {
            return ApiResults.Error(StatusCodes.Status403Forbidden, ErrorCodes.UnknownDevice, "The circle has no such device. Join or recover first.");
        }
        if (device.RevokedAt is not null)
        {
            await HookCalls.RunAsync(hooks, logger, h => h.OnRevokedDeviceContactAsync(userId, deviceId, http.RequestAborted)).ConfigureAwait(false);
            return ApiResults.Error(StatusCodes.Status403Forbidden, ErrorCodes.DeviceRevoked, "The device is revoked. Join or recover again.");
        }
        return await next(context).ConfigureAwait(false);
    }
}
