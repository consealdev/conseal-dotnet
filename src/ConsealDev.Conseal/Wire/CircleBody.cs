// SPDX-License-Identifier: AGPL-3.0-or-later OR LicenseRef-Commercial

using System.Text;
using System.Text.Json;

namespace ConsealDev.Conseal.Wire;

/// <summary>
/// Checks the objects devices send to the circle routes: their shape and size, never their content. Each check keeps
/// the object's JSON as it arrived, to store and hand back unchanged.
/// </summary>
internal static class CircleBody
{
    /// <summary>The largest body a circle route reads; the rotation's is <see cref="MaxRotationBodyBytes"/>.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>The largest rotation body: the key history at its limit, and room for the rest of the request.</summary>
    public const int MaxRotationBodyBytes = MaxHistoryBytes + 32 * 1024;

    private const int MaxHistoryBytes = 64 * 1024;
    private const int MaxObjectBytes = 8 * 1024;
    private const int Sha256Bytes = 32;

    /// <summary>The body as a JSON object; null when it is anything else.</summary>
    public static JsonDocument? ParseObject(byte[] body)
    {
        try
        {
            var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A wrapped AEK: an object with base64 <c>wrappedKey</c> and <c>salt</c>.</summary>
    public static bool TryGetWrappedAek(JsonElement body, string name, out string raw) =>
        TryGetObject(body, name, IsWrappedAek, out raw);

    /// <summary>A payload sealed to an ECDH key: base64 <c>ciphertext</c> and <c>iv</c>, and the sender's public key.</summary>
    public static bool TryGetSealed(JsonElement body, string name, out string raw) =>
        TryGetObject(body, name, IsSealed, out raw);

    /// <summary>The AEK commitment: base64 of a 32-byte SHA-256.</summary>
    public static bool TryGetCommitment(JsonElement body, out string commitment) =>
        TryGetBase64Of32(body, "aekCommitment", out commitment, out _);

    /// <summary>The rotation verifier a circle is created with or a rotation replaces it with: base64 of a 32-byte SHA-256.</summary>
    public static bool TryGetRotationVerifier(JsonElement body, out string verifier) =>
        TryGetBase64Of32(body, "rotationVerifier", out verifier, out _);

    /// <summary>A rotation's <c>rotationProof</c>: base64 of 32 bytes. The server hashes it and compares, never opens it.</summary>
    public static bool TryGetRotationProof(JsonElement body, out byte[] proof) =>
        TryGetBase64Of32(body, "rotationProof", out _, out proof);

    /// <summary>
    /// A rotation's <c>sealedHistory</c>: an object with base64 <c>ciphertext</c> and <c>iv</c>, of up to 64 KB. The
    /// server can't open it, so it checks no more than that.
    /// </summary>
    public static bool TryGetSealedHistory(JsonElement body, out string raw) =>
        TryGetObject(body, "sealedHistory", IsCiphertextWithIv, MaxHistoryBytes, out raw);

    /// <summary>
    /// A rotation's <c>generation</c>: an integer of 1 or more. Whether it is the next one is for the store to decide.
    /// </summary>
    public static bool TryGetGeneration(JsonElement body, out long generation)
    {
        generation = 0;
        return body.TryGetProperty("generation", out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out generation)
            && generation >= 1;
    }

    /// <summary>
    /// An optional <c>sealedMeta</c>: absent, null, or the device's name and platform sealed under the AEK, an object
    /// with base64 <c>ciphertext</c> and <c>iv</c>. The server can't open it, so it checks no more than that.
    /// </summary>
    public static bool TryGetOptionalSealedMeta(JsonElement body, out string? raw)
    {
        raw = null;
        if (!body.TryGetProperty("sealedMeta", out var value) || value.ValueKind == JsonValueKind.Null) return true;
        if (!TryGetObject(body, "sealedMeta", IsCiphertextWithIv, out var sealedMeta)) return false;
        raw = sealedMeta;
        return true;
    }

    /// <summary>An optional <c>challengeId</c>: absent, null, or a join request's id.</summary>
    public static bool TryGetOptionalChallengeId(JsonElement body, out string? challengeId)
    {
        challengeId = null;
        if (!body.TryGetProperty("challengeId", out var value) || value.ValueKind == JsonValueKind.Null) return true;
        challengeId = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return Ids.IsChallengeId(challengeId);
    }

    /// <summary>A device id in a body.</summary>
    public static bool TryGetDeviceId(JsonElement body, out string deviceId)
    {
        deviceId = string.Empty;
        if (!body.TryGetProperty("deviceId", out var value) || value.ValueKind != JsonValueKind.String) return false;
        deviceId = value.GetString()!;
        return Ids.IsClientUuid(deviceId);
    }

    /// <summary>
    /// A join request, the whole body: the device's id, its throwaway public key and its own clock's time. It carries no
    /// name: the device seals its own with the save that finishes the join.
    /// </summary>
    public static bool IsJoinRequest(JsonElement body, out string deviceId, out string raw)
    {
        raw = body.GetRawText();
        return TryGetDeviceId(body, out deviceId)
            && body.TryGetProperty("ephemeralPublicKey", out var key) && IsPublicJwk(key)
            && body.TryGetProperty("createdAt", out var createdAt) && createdAt.ValueKind == JsonValueKind.String
            && Encoding.UTF8.GetByteCount(raw) <= MaxObjectBytes;
    }

    private static bool TryGetBase64Of32(JsonElement body, string name, out string text, out byte[] bytes)
    {
        text = string.Empty;
        bytes = [];
        if (!body.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return false;
        text = value.GetString()!;
        return Base64Bytes.TryDecode(text, out bytes) && bytes.Length == Sha256Bytes;
    }

    private static bool TryGetObject(JsonElement body, string name, Func<JsonElement, bool> isValid, out string raw) =>
        TryGetObject(body, name, isValid, MaxObjectBytes, out raw);

    private static bool TryGetObject(JsonElement body, string name, Func<JsonElement, bool> isValid, int maxBytes, out string raw)
    {
        raw = string.Empty;
        if (!body.TryGetProperty(name, out var value) || !isValid(value)) return false;
        raw = value.GetRawText();
        return Encoding.UTF8.GetByteCount(raw) <= maxBytes;
    }

    private static bool IsWrappedAek(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && IsBase64Property(value, "wrappedKey")
        && IsBase64Property(value, "salt");

    private static bool IsCiphertextWithIv(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && IsBase64Property(value, "ciphertext")
        && IsBase64Property(value, "iv");

    private static bool IsSealed(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && IsBase64Property(value, "ciphertext")
        && IsBase64Property(value, "iv")
        && value.TryGetProperty("ephemeralPublicKey", out var key) && IsPublicJwk(key);

    /// <summary>An EC P-256 public key as a JWK. One that carries the private part <c>d</c> is refused.</summary>
    private static bool IsPublicJwk(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && IsStringProperty(value, "kty", "EC")
        && IsStringProperty(value, "crv", "P-256")
        && IsNonEmptyStringProperty(value, "x")
        && IsNonEmptyStringProperty(value, "y")
        && !value.TryGetProperty("d", out _);

    private static bool IsBase64Property(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
        && Base64Bytes.TryDecode(property.GetString()!, out _);

    private static bool IsStringProperty(JsonElement value, string name, string expected) =>
        value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
        && property.GetString() == expected;

    private static bool IsNonEmptyStringProperty(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
        && property.GetString()!.Length > 0;
}
