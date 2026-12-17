// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Storage;

/// <summary>The AEKs a circle held before its current one, sealed under it, as the last rotation stored them.</summary>
/// <param name="Generation">The circle's generation, the one the history belongs to.</param>
/// <param name="SealedHistory">
/// The history, as the JSON object the rotating device sent; null while the generation is 0.
/// </param>
public sealed record CircleHistory(long Generation, string? SealedHistory);
