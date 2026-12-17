// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

namespace ConsealDev.Conseal.Storage;

/// <summary>A user's circle as the server holds it, without its devices and join requests.</summary>
/// <param name="Commitment">
/// The AEK commitment, base64: the one the circle was created with, or the latest rotation's.
/// </param>
/// <param name="Generation">How many times the circle's AEK was rotated; 0 until the first rotation.</param>
public sealed record StoredCircle(string Commitment, long Generation);
