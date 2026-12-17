using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ConsealDev.Conseal.Storage;
using ConsealDev.Conseal.Tests.TestSupport;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace ConsealDev.Conseal.Tests.Endpoints;

/// <summary>
/// Only a device that holds the AEK rotates it. A device saved with no join request is a member on the user's sign-in
/// alone, so the circle checks the rotation's proof against the verifier it keeps. Run against each store.
/// </summary>
public abstract class RotationProofTests
{
    private const string User = "user-1";

    private protected abstract Task<TestHost> StartHostAsync();

    [Fact]
    public async Task A_member_saved_without_a_join_request_cant_rotate_the_circle_and_nothing_changes()
    {
        await using var host = await StartHostAsync();
        var (founder, founderId) = await CreateCircleAsync(host);
        var other = await host.AddDeviceAsync(User);
        var intruder = Items.NewId();
        (await founder.PutAsync($"/circle/devices/{intruder}/wrapped-aek", new { wrappedAek = WrappedAek() })).Status.Should().Be(HttpStatusCode.NoContent);
        var before = await SnapshotAsync(host, founder, founderId, intruder);

        var reply = await host.Client(User, intruder).PostAsync("/circle/rotation", Rotation(1, MadeUpProof(), TestAek.New()));

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("invalid_rotation_proof");
        (await SnapshotAsync(host, founder, founderId, intruder)).Should().Be(before);
        (await founder.GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(0);
        (await founder.GetAsync("/circle/devices")).Body!["devices"]!.AsArray().Should().HaveCount(3);
        (await host.Client(User, other).GetAsync("/circle/devices")).Status.Should().Be(HttpStatusCode.OK);
        (await host.Client(User, intruder).GetAsync("/circle/devices")).Status.Should().Be(HttpStatusCode.OK);
        host.Hooks.Calls.Should().NotContain(call => call.StartsWith("revoked", StringComparison.Ordinal));

        // The refused attempt spent nothing: a device that holds the AEK still rotates.
        var rotated = await founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(TestAek.Initial), TestAek.New()));
        rotated.Status.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_rotation_with_the_current_proof_lands_and_replaces_the_verifier()
    {
        await using var host = await StartHostAsync();
        var (founder, _) = await CreateCircleAsync(host);
        var (aek0, aek1, aek2) = (TestAek.Initial, TestAek.New(), TestAek.New());

        var first = await founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(aek0), aek1));
        var verifierAfterFirst = await StoredVerifierAsync(host);
        var withOldProof = await founder.PostAsync("/circle/rotation", Rotation(2, TestAek.Proof(aek0), aek2));
        var circleAfterRefusal = await founder.GetAsync("/circle");
        var verifierAfterRefusal = await StoredVerifierAsync(host);
        var withNewProof = await founder.PostAsync("/circle/rotation", Rotation(2, TestAek.Proof(aek1), aek2));

        first.Status.Should().Be(HttpStatusCode.NoContent);
        verifierAfterFirst.Should().Be(TestAek.Verifier(aek1)).And.NotBe(TestAek.Verifier(aek0));
        withOldProof.Status.Should().Be(HttpStatusCode.Forbidden);
        withOldProof.Code.Should().Be("invalid_rotation_proof");
        circleAfterRefusal.Body!["generation"]!.GetValue<long>().Should().Be(1);
        circleAfterRefusal.Body["aekCommitment"]!.GetValue<string>().Should().Be(TestAek.Commitment(aek1));
        verifierAfterRefusal.Should().Be(TestAek.Verifier(aek1));
        withNewProof.Status.Should().Be(HttpStatusCode.NoContent);
        (await founder.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(TestAek.Commitment(aek2));
        (await StoredVerifierAsync(host)).Should().Be(TestAek.Verifier(aek2));
    }

    [Fact]
    public async Task A_stale_rotation_is_told_it_came_second_whatever_its_proof()
    {
        await using var host = await StartHostAsync();
        var (founder, _) = await CreateCircleAsync(host);
        var (aek0, aek1) = (TestAek.Initial, TestAek.New());
        var skipped = await founder.PostAsync("/circle/rotation", Rotation(2, MadeUpProof(), TestAek.New()));
        var landed = await founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(aek0), aek1));

        // A caller whose answer was lost sends the rotation again, and its proof is the spent one by then.
        var again = await founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(aek0), aek1));
        var anotherProof = await founder.PostAsync("/circle/rotation", Rotation(1, MadeUpProof(), TestAek.New()));

        landed.Status.Should().Be(HttpStatusCode.NoContent);
        foreach (var reply in new[] { skipped, again, anotherProof })
        {
            reply.Status.Should().Be(HttpStatusCode.Conflict);
            reply.Code.Should().Be("stale_rotation");
        }
        (await founder.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(TestAek.Commitment(aek1));
        (await StoredVerifierAsync(host)).Should().Be(TestAek.Verifier(aek1));
    }

    [Fact]
    public async Task A_revoked_or_unknown_caller_is_refused_before_the_generation_and_the_proof()
    {
        await using var host = await StartHostAsync();
        var (founder, _) = await CreateCircleAsync(host);
        var revoked = await host.AddDeviceAsync(User);
        (await founder.DeleteAsync($"/circle/devices/{revoked}")).Status.Should().Be(HttpStatusCode.NoContent);

        var fromRevoked = await host.Client(User, revoked).PostAsync("/circle/rotation", Rotation(1, MadeUpProof(), TestAek.New()));
        var revokedAhead = await host.Client(User, revoked).PostAsync("/circle/rotation", Rotation(9, MadeUpProof(), TestAek.New()));
        var fromUnknown = await host.Client(User, Items.NewId()).PostAsync("/circle/rotation", Rotation(9, MadeUpProof(), TestAek.New()));

        foreach (var reply in new[] { fromRevoked, revokedAhead })
        {
            reply.Status.Should().Be(HttpStatusCode.Forbidden);
            reply.Code.Should().Be("device_revoked");
        }
        fromUnknown.Status.Should().Be(HttpStatusCode.Forbidden);
        fromUnknown.Code.Should().Be("unknown_device");
        (await founder.GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(0);
        (await StoredVerifierAsync(host)).Should().Be(TestAek.Verifier(TestAek.Initial));
    }

    [Fact]
    public async Task Two_rotations_with_the_proof_at_once_let_one_land_and_keep_its_verifier()
    {
        await using var host = await StartHostAsync();
        var (founder, _) = await CreateCircleAsync(host);
        var other = await host.AddDeviceAsync(User);
        var (aekByFounder, aekByOther) = (TestAek.New(), TestAek.New());

        var replies = await Task.WhenAll(
            Task.Run(() => founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(TestAek.Initial), aekByFounder))),
            Task.Run(() => host.Client(User, other).PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(TestAek.Initial), aekByOther))));

        replies.Count(reply => reply.Status == HttpStatusCode.NoContent).Should().Be(1);
        var loser = replies.Single(reply => reply.Status != HttpStatusCode.NoContent);
        (loser.Status, loser.Code).Should().BeOneOf(
            (HttpStatusCode.Conflict, "stale_rotation"),
            (HttpStatusCode.Forbidden, "device_revoked"));
        var winner = replies[0].Status == HttpStatusCode.NoContent ? aekByFounder : aekByOther;
        (await founder.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(TestAek.Commitment(winner));
        (await StoredVerifierAsync(host)).Should().Be(TestAek.Verifier(winner));
    }

    [Fact]
    public async Task No_route_gives_the_verifier_or_a_proof_back()
    {
        await using var host = await StartHostAsync();
        var (founder, founderId) = await CreateCircleAsync(host);
        var (aek0, aek1) = (TestAek.Initial, TestAek.New());
        var secrets = new[] { TestAek.Verifier(aek0), TestAek.Verifier(aek1), TestAek.Proof(aek0), TestAek.Proof(aek1) };

        var replies = new List<Reply>();
        async Task ReadEverythingAsync()
        {
            replies.Add(await founder.GetAsync("/circle"));
            replies.Add(await founder.GetAsync("/circle/history"));
            replies.Add(await founder.GetAsync("/circle/devices"));
            replies.Add(await founder.GetAsync($"/circle/devices/{founderId}/wrapped-aek"));
            replies.Add(await founder.GetAsync("/circle/joins"));
            replies.Add(await host.Client(User).PostAsync("/circle/joins", new { deviceId = Items.NewId(), ephemeralPublicKey = Jwk(), createdAt = "2026-10-14T12:00:00.000Z" }));
            replies.Add(await host.Client(User).PostAsync("/circle", NewCircle(Items.NewId(), aek0)));
        }

        await ReadEverythingAsync();
        (await founder.PostAsync("/circle/rotation", Rotation(1, TestAek.Proof(aek0), aek1))).Status.Should().Be(HttpStatusCode.NoContent);
        await ReadEverythingAsync();
        replies.Add(await founder.PostAsync("/circle/rotation", Rotation(2, TestAek.Proof(aek0), TestAek.New())));

        foreach (var reply in replies)
        {
            var names = Texts(reply.Body).ToList();
            names.Should().NotContain(secrets);
            names.Should().NotContain(name => name.Contains("rotationVerifier", StringComparison.OrdinalIgnoreCase)
                || name.Contains("rotationProof", StringComparison.OrdinalIgnoreCase));
        }
        replies[0].Body!.AsObject().Select(field => field.Key).Should().BeEquivalentTo("aekCommitment", "generation");
    }

    [Fact]
    public async Task A_circle_needs_a_rotation_verifier_of_32_bytes_and_isnt_created_without_one()
    {
        await using var host = await StartHostAsync();
        var client = host.Client(User);
        var device = Items.NewId();
        var bodies = new object[]
        {
            new { deviceId = device, aekCommitment = TestAek.Commitment(TestAek.Initial), wrappedAek = WrappedAek() },
            new { deviceId = device, aekCommitment = TestAek.Commitment(TestAek.Initial), rotationVerifier = Items.RandomBase64(31), wrappedAek = WrappedAek() },
            new { deviceId = device, aekCommitment = TestAek.Commitment(TestAek.Initial), rotationVerifier = Items.RandomBase64(33), wrappedAek = WrappedAek() },
        };

        foreach (var body in bodies)
        {
            var reply = await client.PostAsync("/circle", body);

            reply.Status.Should().Be(HttpStatusCode.BadRequest);
            reply.Code.Should().Be("invalid_request");
        }
        var missing = await client.GetAsync("/circle");
        var created = await client.PostAsync("/circle", NewCircle(device, TestAek.Initial));

        missing.Status.Should().Be(HttpStatusCode.NotFound);
        missing.Code.Should().Be("no_circle");
        created.Status.Should().Be(HttpStatusCode.NoContent);
    }

    /// <summary>The circle and every device as the routes show them, with the verifier the store holds.</summary>
    private static async Task<string> SnapshotAsync(TestHost host, ApiClient member, string founderId, string intruder)
    {
        var parts = new List<string>
        {
            (await member.GetAsync("/circle")).Body!.ToJsonString(),
            (await member.GetAsync("/circle/history")).Body!.ToJsonString(),
            (await member.GetAsync("/circle/devices")).Body!.ToJsonString(),
            (await member.GetAsync($"/circle/devices/{founderId}/wrapped-aek")).Body!.ToJsonString(),
            (await member.GetAsync($"/circle/devices/{intruder}/wrapped-aek")).Body!.ToJsonString(),
            await StoredVerifierAsync(host),
        };
        return string.Join('\n', parts);
    }

    private static async Task<string> StoredVerifierAsync(TestHost host)
    {
        var circle = await host.Services.GetRequiredService<IConsealCircleStore>().GetCircleAsync(User, CancellationToken.None);
        return circle!.RotationVerifier;
    }

    /// <summary>Creates the circle with <see cref="TestAek.Initial"/>; the client names the founding device from then on.</summary>
    private static async Task<(ApiClient Founder, string FounderId)> CreateCircleAsync(TestHost host)
    {
        var founderId = Items.NewId();
        (await host.Client(User).PostAsync("/circle", NewCircle(founderId, TestAek.Initial))).Status.Should().Be(HttpStatusCode.NoContent);
        return (host.Client(User, founderId), founderId);
    }

    private static object NewCircle(string deviceId, byte[] aek) => new
    {
        deviceId,
        aekCommitment = TestAek.Commitment(aek),
        rotationVerifier = TestAek.Verifier(aek),
        wrappedAek = WrappedAek(),
        sealedMeta = SealedMeta(),
    };

    /// <summary>The rotation to <paramref name="generation"/> carrying <paramref name="proof"/> and the new AEK's commitment and verifier.</summary>
    private static object Rotation(long generation, string proof, byte[] newAek) => new
    {
        generation,
        aekCommitment = TestAek.Commitment(newAek),
        rotationProof = proof,
        rotationVerifier = TestAek.Verifier(newAek),
        wrappedAek = WrappedAek(),
        sealedMeta = SealedMeta(),
        sealedHistory = new { ciphertext = Items.RandomBase64(200), iv = Items.RandomBase64(12) },
    };

    /// <summary>A proof of the right shape that no AEK made.</summary>
    private static string MadeUpProof() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static object WrappedAek() => new { wrappedKey = Items.RandomBase64(40), salt = Items.RandomBase64(16) };

    private static object SealedMeta() => new { ciphertext = Items.RandomBase64(48), iv = Items.RandomBase64(12) };

    private static object Jwk() => new { kty = "EC", crv = "P-256", x = Items.RandomBase64(32), y = Items.RandomBase64(32) };

    /// <summary>Every property name and string value in a JSON body.</summary>
    private static IEnumerable<string> Texts(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(field => Texts(field.Value).Prepend(field.Key)),
        JsonArray array => array.SelectMany(Texts),
        JsonValue value when value.TryGetValue<string>(out var text) => [text],
        _ => [],
    };
}
