// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

using ConsealDev.Conseal.Hooks;
using Microsoft.Extensions.Logging;

namespace ConsealDev.Conseal.Endpoints;

/// <summary>Calls the app's hooks for the routes.</summary>
internal static class HookCalls
{
    /// <summary>
    /// Runs a hook after its change is stored, or its refusal decided. A hook that fails is logged rather than failing
    /// the request: the outcome stands either way, and a device told otherwise would retry a step that is already done.
    /// </summary>
    public static async Task RunAsync(IConsealSyncHooks hooks, ILogger logger, Func<IConsealSyncHooks, Task> hook)
    {
        try
        {
            await hook(hooks).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "A Conseal Sync hook failed; the outcome it reports stands.");
        }
    }
}
