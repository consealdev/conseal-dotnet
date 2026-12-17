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
/// Lets a request through only from a device of the user's circle, named in <c>Conseal-Device-Id</c>, so a revoked
/// device stays out of the sync routes and the circle routes a member uses. The header is the device's own word: it
/// keeps out a device that follows the contract, not one whose requests are edited to name another device.
/// </summary>
internal sealed class DeviceHeaderFilter(
    IOptions<ConsealSyncOptions> options,
    IConsealCircleStore store,
    IConsealSyncHooks hooks,
    ILogger<DeviceHeaderFilter> logger) : IEndpointFilter
{
    /// <summary>The header a request names its device in.</summary>
    public const string HeaderName = "Conseal-Device-Id";

    private const string DeviceItemKey = "ConsealDev.Conseal.CallingDevice";

    /// <summary>
    /// The device a request named, once this filter has let it through; null on a route without the filter. A route that
    /// acts for the calling device, such as a rotation, reads it here instead of parsing the header again.
    /// </summary>
    /// <param name="context">The request.</param>
    public static string? CallingDevice(HttpContext context) => context.Items[DeviceItemKey] as string;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        // With no user, the route answers 401 itself.
        if (RequestUser.Find(http, options.Value) is not { } userId) return await next(context).ConfigureAwait(false);

        var named = http.Request.Headers[HeaderName];
        if (named.Count != 1 || named[0] is not { } deviceId || !Ids.IsClientUuid(deviceId))
        {
            return ApiResults.Invalid($"Name this device in the {HeaderName} header, as a version 4 UUID in lowercase.");
        }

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
        http.Items[DeviceItemKey] = deviceId;
        return await next(context).ConfigureAwait(false);
    }
}
