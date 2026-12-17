using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ConsealDev.Conseal.Tests.TestSupport;
using FluentAssertions;

namespace ConsealDev.Conseal.Tests.Endpoints;

public sealed class CircleRoutesTests : IAsyncLifetime
{
    private const string User = "user-1";

    private TestHost _host = null!;
    private ApiClient _client = null!;
    private readonly Dictionary<long, byte[]> _aeks = new() { [0] = TestAek.Initial };
    private string _founder = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _host = await TestHost.StartAsync();
        _client = _host.Client(User);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task An_account_without_a_circle_answers_404_no_circle()
    {
        var reply = await _client.GetAsync("/circle");

        reply.Status.Should().Be(HttpStatusCode.NotFound);
        reply.Code.Should().Be("no_circle");
    }

    [Fact]
    public async Task Every_route_needs_a_signed_in_user()
    {
        var reply = await _host.Client(userId: null).GetAsync("/circle/devices");

        reply.Status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Creating_the_circle_stores_the_commitment_once_and_registers_the_first_device()
    {
        var founder = Items.NewId();
        var body = NewCircle(founder);

        var created = await _client.PostAsync("/circle", body);
        var again = await _client.PostAsync("/circle", NewCircle(Items.NewId()));
        var circle = await _client.GetAsync("/circle");
        var devices = await _host.Client(User, founder).GetAsync("/circle/devices");

        created.Status.Should().Be(HttpStatusCode.NoContent);
        again.Status.Should().Be(HttpStatusCode.Conflict);
        again.Code.Should().Be("circle_exists");
        circle.Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(body, "aekCommitment"));
        var device = devices.Body!["devices"]!.AsArray().Single()!;
        device["deviceId"]!.GetValue<string>().Should().Be(founder);
        JsonNode.DeepEquals(device["sealedMeta"], ToNode(Property(body, "sealedMeta"))).Should().BeTrue("the sealed name comes back as it was sent");
        device.AsObject().Select(field => field.Key).Should().BeEquivalentTo("deviceId", "sealedMeta", "registeredAt");
        device["registeredAt"]!.GetValue<DateTimeOffset>().Should().Be(_host.Time.Now);
        _host.Hooks.Calls.Should().Equal($"joined {User} {founder} Founding");
    }

    public static TheoryData<string, object> InvalidCircles => new()
    {
        { "an uppercase device id", new { rotationVerifier = Base64(32), deviceId = Items.NewId().ToUpperInvariant(), aekCommitment = Base64(32), wrappedAek = WrappedAek() } },
        { "a 31-byte commitment", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(31), wrappedAek = WrappedAek() } },
        { "a wrapped AEK without salt", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = new { wrappedKey = Base64(40) } } },
        { "a wrapped AEK over 8 KB", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = new { wrappedKey = Base64(7000), salt = Base64(16) } } },
        { "a sealed name without its iv", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = new { ciphertext = Base64(40) } } },
        { "a sealed name that isn't base64", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = new { ciphertext = "a name", iv = Base64(12) } } },
        { "a sealed name over 8 KB", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = new { ciphertext = Base64(7000), iv = Base64(12) } } },
        { "a name in plain text", new { rotationVerifier = Base64(32), deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = "Laptop" } },
        { "no verifier", new { deviceId = Items.NewId(), aekCommitment = Base64(32), wrappedAek = WrappedAek() } },
        { "a 31-byte verifier", new { deviceId = Items.NewId(), aekCommitment = Base64(32), rotationVerifier = Base64(31), wrappedAek = WrappedAek() } },
        { "a 33-byte verifier", new { deviceId = Items.NewId(), aekCommitment = Base64(32), rotationVerifier = Base64(33), wrappedAek = WrappedAek() } },
        { "a verifier that isn't base64", new { deviceId = Items.NewId(), aekCommitment = Base64(32), rotationVerifier = "not base64!", wrappedAek = WrappedAek() } },
        { "a null verifier", new { deviceId = Items.NewId(), aekCommitment = Base64(32), rotationVerifier = (string?)null, wrappedAek = WrappedAek() } },
        { "a verifier that isn't text", new { deviceId = Items.NewId(), aekCommitment = Base64(32), rotationVerifier = 7, wrappedAek = WrappedAek() } },
    };

    [Theory]
    [MemberData(nameof(InvalidCircles))]
    public async Task A_circle_with_a_malformed_field_answers_invalid_request(string _, object body)
    {
        var reply = await _client.PostAsync("/circle", body);

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Fact]
    public async Task A_new_circle_is_generation_0_with_no_history()
    {
        await CreateCircleAsync();

        var circle = await _client.GetAsync("/circle");
        var history = await _client.GetAsync("/circle/history");

        circle.Body!["generation"]!.GetValue<long>().Should().Be(0);
        history.Status.Should().Be(HttpStatusCode.OK);
        history.Body!["generation"]!.GetValue<long>().Should().Be(0);
        history.Body.AsObject().ContainsKey("sealedHistory").Should().BeFalse();
    }

    [Fact]
    public async Task A_rotation_replaces_the_commitment_and_the_callers_key_and_stores_the_history()
    {
        var oldCommitment = await CreateCircleAsync();
        var rotation = NewRotation(generation: 1);

        var rotated = await _client.PostAsync("/circle/rotation", rotation);
        var circle = await _client.GetAsync("/circle");
        var history = await _client.GetAsync("/circle/history");
        var wrapped = await _client.GetAsync($"/circle/devices/{_founder}/wrapped-aek");
        var device = (await _client.GetAsync("/circle/devices")).Body!["devices"]!.AsArray().Single()!;

        rotated.Status.Should().Be(HttpStatusCode.NoContent);
        circle.Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(rotation, "aekCommitment")).And.NotBe(oldCommitment);
        circle.Body["generation"]!.GetValue<long>().Should().Be(1);
        history.Body!["generation"]!.GetValue<long>().Should().Be(1);
        JsonNode.DeepEquals(history.Body["sealedHistory"], ToNode(Property(rotation, "sealedHistory"))).Should().BeTrue("the history comes back as it was sent, unknown fields included");
        JsonNode.DeepEquals(wrapped.Body!["wrappedAek"], ToNode(Property(rotation, "wrappedAek"))).Should().BeTrue();
        JsonNode.DeepEquals(device["sealedMeta"], ToNode(Property(rotation, "sealedMeta"))).Should().BeTrue();
    }

    [Fact]
    public async Task Each_rotation_names_the_next_generation_and_replaces_the_history()
    {
        await CreateCircleAsync();
        await _client.PostAsync("/circle/rotation", NewRotation(generation: 1));
        var second = NewRotation(generation: 2);

        var rotated = await _client.PostAsync("/circle/rotation", second);
        var history = await _client.GetAsync("/circle/history");

        rotated.Status.Should().Be(HttpStatusCode.NoContent);
        history.Body!["generation"]!.GetValue<long>().Should().Be(2);
        JsonNode.DeepEquals(history.Body["sealedHistory"], ToNode(Property(second, "sealedHistory"))).Should().BeTrue();
        (await _client.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(second, "aekCommitment"));
    }

    [Fact]
    public async Task A_rotation_that_repeats_a_generation_answers_409_stale_rotation()
    {
        await CreateCircleAsync();
        var first = NewRotation(generation: 1);
        await _client.PostAsync("/circle/rotation", first);

        var again = await _client.PostAsync("/circle/rotation", NewRotation(generation: 1, from: TestAek.Initial, to: TestAek.New()));

        again.Status.Should().Be(HttpStatusCode.Conflict);
        again.Code.Should().Be("stale_rotation");
        (await _client.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(first, "aekCommitment"));
        (await _client.GetAsync("/circle/history")).Body!["generation"]!.GetValue<long>().Should().Be(1);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(40)]
    public async Task A_rotation_that_skips_ahead_answers_409_stale_rotation_and_changes_nothing(long generation)
    {
        var commitment = await CreateCircleAsync();
        var other = await _host.AddDeviceAsync(User);

        var reply = await _client.PostAsync("/circle/rotation", NewRotation(generation, from: TestAek.Initial));

        reply.Status.Should().Be(HttpStatusCode.Conflict);
        reply.Code.Should().Be("stale_rotation");
        (await _client.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(commitment);
        (await _client.GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(0);
        (await _host.Client(User, other).GetAsync("/circle/devices")).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_rotation_revokes_every_other_device_and_keeps_the_caller()
    {
        var caller = await _host.AddDeviceAsync(User);
        var (second, third) = (await _host.AddDeviceAsync(User), await _host.AddDeviceAsync(User));
        var client = _host.Client(User, caller);

        var rotated = await client.PostAsync("/circle/rotation", NewRotation(generation: 1));

        rotated.Status.Should().Be(HttpStatusCode.NoContent);
        foreach (var revoked in new[] { second, third })
        {
            var asRevoked = _host.Client(User, revoked);
            foreach (var reply in new[] { await asRevoked.GetAsync("/circle/devices"), await asRevoked.GetAsync("/circle/history"), await asRevoked.GetAsync($"/sync/{TestHost.Notes}") })
            {
                reply.Status.Should().Be(HttpStatusCode.Forbidden);
                reply.Code.Should().Be("device_revoked");
            }
            (await client.GetAsync($"/circle/devices/{revoked}/wrapped-aek")).Code.Should().Be("device_revoked");
        }
        (await client.GetAsync("/circle/devices")).Body!["devices"]!.AsArray()
            .Select(device => device!["deviceId"]!.GetValue<string>()).Should().Equal(caller);
        (await client.GetAsync($"/sync/{TestHost.Notes}")).Status.Should().Be(HttpStatusCode.OK);
        _host.Hooks.Calls.Where(call => call.StartsWith("revoked", StringComparison.Ordinal))
            .Should().BeEquivalentTo([$"revoked {User} {second}", $"revoked {User} {third}"]);
    }

    [Fact]
    public async Task A_rotation_leaves_other_users_circles_alone()
    {
        var caller = await _host.AddDeviceAsync(User);
        var theirs = await _host.AddDeviceAsync("user-2");

        await _host.Client(User, caller).PostAsync("/circle/rotation", NewRotation(generation: 1));

        (await _host.Client("user-2", theirs).GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(0);
        (await _host.Client("user-2", theirs).GetAsync("/circle/devices")).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_rotation_deletes_the_join_requests_waiting()
    {
        await CreateCircleAsync();
        var (waiting, authorizedFor) = (Items.NewId(), Items.NewId());
        var pending = (await _client.PostAsync("/circle/joins", JoinRequest(waiting))).Body!["challengeId"]!.GetValue<string>();
        var authorized = await AuthorizedJoinAsync(authorizedFor);

        var rotated = await _client.PostAsync("/circle/rotation", NewRotation(generation: 1));
        var listed = await _client.GetAsync("/circle/joins");
        var saved = await _client.PutAsync($"/circle/devices/{authorizedFor}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId = authorized });

        rotated.Status.Should().Be(HttpStatusCode.NoContent);
        listed.Body!["joins"]!.AsArray().Should().BeEmpty();
        (await _client.GetAsync($"/circle/joins/{pending}")).Code.Should().Be("unknown_join");
        (await _client.GetAsync($"/circle/joins/{authorized}")).Code.Should().Be("unknown_join");
        saved.Status.Should().Be(HttpStatusCode.NotFound);
        saved.Code.Should().Be("unknown_join");
    }

    [Fact]
    public async Task A_device_that_joins_after_a_rotation_joins_the_new_circle()
    {
        await CreateCircleAsync();
        var rotation = NewRotation(generation: 1);
        await _client.PostAsync("/circle/rotation", rotation);
        var joiner = Items.NewId();

        var created = await _client.PostAsync("/circle/joins", JoinRequest(joiner));

        created.Status.Should().Be(HttpStatusCode.Created);
        created.Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(rotation, "aekCommitment"));
    }

    [Fact]
    public async Task A_rotation_keeps_the_callers_sealed_name_when_it_sends_none_and_replaces_it_when_it_sends_one()
    {
        await CreateCircleAsync();
        var founderName = (await _client.GetAsync("/circle/devices")).Body!["devices"]![0]!["sealedMeta"];
        var withoutName = NewRotationWithoutName(generation: 1);
        var withName = NewRotation(generation: 2);

        await _client.PostAsync("/circle/rotation", withoutName);
        var kept = (await _client.GetAsync("/circle/devices")).Body!["devices"]![0]!["sealedMeta"];
        await _client.PostAsync("/circle/rotation", withName);
        var replaced = (await _client.GetAsync("/circle/devices")).Body!["devices"]![0]!["sealedMeta"];

        JsonNode.DeepEquals(kept, founderName).Should().BeTrue();
        JsonNode.DeepEquals(replaced, ToNode(Property(withName, "sealedMeta"))).Should().BeTrue();
    }

    [Fact]
    public async Task A_sealed_history_of_up_to_64_KB_is_stored_and_a_larger_one_refused()
    {
        await CreateCircleAsync();
        // The test client escapes + and / in base64 as \u002B and \u002F, which makes the JSON longer than the base64.
        var large = NewRotation(generation: 1, history: new { ciphertext = Base64(40_000), iv = Base64(12) });
        var tooLarge = NewRotation(generation: 2, history: new { ciphertext = Base64(50_000), iv = Base64(12) });
        var pastTheBody = NewRotation(generation: 2, history: new { ciphertext = Base64(80_000), iv = Base64(12) });

        var stored = await _client.PostAsync("/circle/rotation", large);
        var refused = await _client.PostAsync("/circle/rotation", tooLarge);
        var tooBig = await _client.PostAsync("/circle/rotation", pastTheBody);

        stored.Status.Should().Be(HttpStatusCode.NoContent);
        JsonNode.DeepEquals((await _client.GetAsync("/circle/history")).Body!["sealedHistory"], ToNode(Property(large, "sealedHistory"))).Should().BeTrue();
        foreach (var reply in new[] { refused, tooBig })
        {
            reply.Status.Should().Be(HttpStatusCode.BadRequest);
            reply.Code.Should().Be("invalid_request");
        }
        (await _client.GetAsync("/circle/history")).Body!["generation"]!.GetValue<long>().Should().Be(1);
    }

    public static TheoryData<string, object> InvalidRotations => new()
    {
        { "no generation", new { rotationProof = Base64(32), rotationVerifier = Base64(32), aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "generation 0", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 0, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a negative generation", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = -1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a fractional generation", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1.5, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a generation in text", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = "1", aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a 31-byte commitment", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(31), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "no commitment", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "no wrapped AEK", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), sealedHistory = SealedHistory() } },
        { "a wrapped AEK without salt", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = new { wrappedKey = Base64(40) }, sealedHistory = SealedHistory() } },
        { "a sealed name without its iv", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = new { ciphertext = Base64(40) }, sealedHistory = SealedHistory() } },
        { "a sealed name over 8 KB", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedMeta = new { ciphertext = Base64(7000), iv = Base64(12) }, sealedHistory = SealedHistory() } },
        { "no history", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek() } },
        { "a null history", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = (object?)null } },
        { "a history without its iv", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = new { ciphertext = Base64(40) } } },
        { "a history that isn't base64", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = new { ciphertext = "the keys", iv = Base64(12) } } },
        { "a history in plain text", new { rotationProof = Base64(32), rotationVerifier = Base64(32), generation = 1, aekCommitment = Base64(32), wrappedAek = WrappedAek(), sealedHistory = "keys" } },
        { "no proof", new { generation = 1, aekCommitment = Base64(32), rotationVerifier = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a 31-byte proof", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(31), rotationVerifier = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a 33-byte proof", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(33), rotationVerifier = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a proof that isn't base64", new { generation = 1, aekCommitment = Base64(32), rotationProof = "not base64!", rotationVerifier = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a null proof", new { generation = 1, aekCommitment = Base64(32), rotationProof = (string?)null, rotationVerifier = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "no verifier", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(32), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a 31-byte verifier", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(32), rotationVerifier = Base64(31), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a 33-byte verifier", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(32), rotationVerifier = Base64(33), wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
        { "a verifier that isn't base64", new { generation = 1, aekCommitment = Base64(32), rotationProof = Base64(32), rotationVerifier = "not base64!", wrappedAek = WrappedAek(), sealedHistory = SealedHistory() } },
    };

    [Theory]
    [MemberData(nameof(InvalidRotations))]
    public async Task A_rotation_with_a_malformed_field_answers_invalid_request_and_changes_nothing(string _, object body)
    {
        var commitment = await CreateCircleAsync();
        var other = await _host.AddDeviceAsync(User);

        var reply = await _client.PostAsync("/circle/rotation", body);

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
        (await _client.GetAsync("/circle")).Body!["aekCommitment"]!.GetValue<string>().Should().Be(commitment);
        (await _host.Client(User, other).GetAsync("/circle/devices")).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_rotation_body_that_isnt_a_json_object_answers_invalid_request()
    {
        await CreateCircleAsync();

        var reply = await _client.PostRawAsync("/circle/rotation", "[1]");

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Fact]
    public async Task A_revoked_or_unknown_device_cant_rotate_or_read_the_history_and_changes_nothing()
    {
        var kept = await _host.AddDeviceAsync(User);
        var revoked = await _host.AddDeviceAsync(User);
        await _host.Client(User, kept).DeleteAsync($"/circle/devices/{revoked}");

        var fromRevoked = await _host.Client(User, revoked).PostAsync("/circle/rotation", NewRotation(generation: 1));
        var fromUnknown = await _host.Client(User, Items.NewId()).PostAsync("/circle/rotation", NewRotation(generation: 1));
        var historyOfRevoked = await _host.Client(User, revoked).GetAsync("/circle/history");
        var historyOfUnknown = await _host.Client(User, Items.NewId()).GetAsync("/circle/history");

        fromRevoked.Status.Should().Be(HttpStatusCode.Forbidden);
        fromRevoked.Code.Should().Be("device_revoked");
        historyOfRevoked.Code.Should().Be("device_revoked");
        fromUnknown.Status.Should().Be(HttpStatusCode.Forbidden);
        fromUnknown.Code.Should().Be("unknown_device");
        historyOfUnknown.Code.Should().Be("unknown_device");
        (await _host.Client(User, kept).GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(0);
    }

    [Fact]
    public async Task A_device_a_rotation_revoked_cant_rotate_after_it()
    {
        var first = await _host.AddDeviceAsync(User);
        var second = await _host.AddDeviceAsync(User);
        await _host.Client(User, first).PostAsync("/circle/rotation", NewRotation(generation: 1));

        var late = await _host.Client(User, second).PostAsync("/circle/rotation", NewRotation(generation: 2));

        late.Status.Should().Be(HttpStatusCode.Forbidden);
        late.Code.Should().Be("device_revoked");
        (await _host.Client(User, first).GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(1);
    }

    [Fact]
    public async Task The_rotation_and_history_routes_need_a_signed_in_user_and_a_named_device()
    {
        await CreateCircleAsync();

        var rotationWithoutUser = await _host.Client(userId: null).PostAsync("/circle/rotation", NewRotation(generation: 1));
        var historyWithoutUser = await _host.Client(userId: null).GetAsync("/circle/history");
        var rotationWithoutDevice = await _host.Client(User).PostAsync("/circle/rotation", NewRotation(generation: 1));
        var historyWithoutDevice = await _host.Client(User).GetAsync("/circle/history");

        rotationWithoutUser.Status.Should().Be(HttpStatusCode.Unauthorized);
        historyWithoutUser.Status.Should().Be(HttpStatusCode.Unauthorized);
        rotationWithoutDevice.Status.Should().Be(HttpStatusCode.BadRequest);
        historyWithoutDevice.Status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_a_rotation_changes_the_commitment()
    {
        var commitment = await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = await AuthorizedJoinAsync(joiner);

        var recreated = await _client.PostAsync("/circle", NewCircle(Items.NewId()));
        var saved = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId, aekCommitment = Base64(32) });
        var recovered = await _client.PutAsync($"/circle/devices/{Items.NewId()}/wrapped-aek", new { wrappedAek = WrappedAek(), aekCommitment = Base64(32), generation = 5 });
        var revoked = await _client.DeleteAsync($"/circle/devices/{joiner}");
        var denied = await _client.PostAsync($"/circle/joins/{(await _client.PostAsync("/circle/joins", JoinRequest(Items.NewId()))).Body!["challengeId"]}/deny");
        var unchanged = await _client.GetAsync("/circle");
        var rotation = NewRotation(generation: 1);
        await _client.PostAsync("/circle/rotation", rotation);
        var rotated = await _client.GetAsync("/circle");

        recreated.Status.Should().Be(HttpStatusCode.Conflict);
        foreach (var reply in new[] { saved, recovered, revoked, denied }) reply.Status.Should().Be(HttpStatusCode.NoContent);
        unchanged.Body!["aekCommitment"]!.GetValue<string>().Should().Be(commitment);
        unchanged.Body["generation"]!.GetValue<long>().Should().Be(0);
        rotated.Body!["aekCommitment"]!.GetValue<string>().Should().Be(Field(rotation, "aekCommitment"));
    }

    [Fact]
    public async Task A_failing_hook_doesnt_fail_a_rotation()
    {
        var caller = await _host.AddDeviceAsync(User);
        await _host.AddDeviceAsync(User);
        _host.Hooks.Throw = true;

        var reply = await _host.Client(User, caller).PostAsync("/circle/rotation", NewRotation(generation: 1));

        reply.Status.Should().Be(HttpStatusCode.NoContent);
        (await _host.Client(User, caller).GetAsync("/circle")).Body!["generation"]!.GetValue<long>().Should().Be(1);
    }

    [Fact]
    public async Task The_join_ceremony_brings_a_new_device_in()
    {
        var commitment = await CreateCircleAsync();
        var joiner = Items.NewId();
        var request = JoinRequest(joiner);
        var sealedAek = Sealed();
        var passphraseCheck = Sealed();

        // The new device isn't in the circle yet, so it names no device; _client is the founding device.
        var joining = _host.Client(User);

        var created = await joining.PostAsync("/circle/joins", request);
        var challengeId = created.Body!["challengeId"]!.GetValue<string>();
        var waiting = await _client.GetAsync("/circle/joins");
        var pending = await joining.GetAsync($"/circle/joins/{challengeId}");
        var authorized = await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek, passphraseCheck });
        var status = await joining.GetAsync($"/circle/joins/{challengeId}");
        var sealedMeta = SealedMeta();
        var saved = await joining.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), sealedMeta, challengeId });

        created.Status.Should().Be(HttpStatusCode.Created);
        challengeId.Should().MatchRegex("^[0-9a-f]{32}$");
        created.Body["aekCommitment"]!.GetValue<string>().Should().Be(commitment);
        created.Body["expiresAt"]!.GetValue<DateTimeOffset>().Should().Be(_host.Time.Now.AddMinutes(5));

        var listed = waiting.Body!["joins"]!.AsArray().Single()!;
        listed["challengeId"]!.GetValue<string>().Should().Be(challengeId);
        listed["receivedAt"]!.GetValue<DateTimeOffset>().Should().Be(_host.Time.Now);
        JsonNode.DeepEquals(listed["request"], ToNode(request)).Should().BeTrue("the request comes back as it was sent, unknown fields included");

        pending.Body!["status"]!.GetValue<string>().Should().Be("pending");
        pending.Body.AsObject().ContainsKey("sealedAek").Should().BeFalse();
        authorized.Status.Should().Be(HttpStatusCode.NoContent);
        status.Body!["status"]!.GetValue<string>().Should().Be("authorized");
        JsonNode.DeepEquals(status.Body["sealedAek"], ToNode(sealedAek)).Should().BeTrue();
        JsonNode.DeepEquals(status.Body["passphraseCheck"], ToNode(passphraseCheck)).Should().BeTrue();
        saved.Status.Should().Be(HttpStatusCode.NoContent);

        (await _client.GetAsync($"/circle/joins/{challengeId}")).Code.Should().Be("unknown_join");
        var devices = (await _client.GetAsync("/circle/devices")).Body!["devices"]!.AsArray();
        devices.Should().HaveCount(2);
        var joined = devices.Single(device => device!["deviceId"]!.GetValue<string>() == joiner)!;
        JsonNode.DeepEquals(joined["sealedMeta"], ToNode(sealedMeta)).Should().BeTrue();
        _host.Hooks.Calls.Should().EndWith($"joined {User} {joiner} Ceremony");
    }

    [Fact]
    public async Task A_save_without_a_sealed_name_keeps_the_one_stored()
    {
        var founder = Items.NewId();
        var body = NewCircle(founder);
        await _client.PostAsync("/circle", body);

        var saved = await _client.PutAsync($"/circle/devices/{founder}/wrapped-aek", new { wrappedAek = WrappedAek() });
        var device = (await _host.Client(User, founder).GetAsync("/circle/devices")).Body!["devices"]!.AsArray().Single()!;

        saved.Status.Should().Be(HttpStatusCode.NoContent);
        JsonNode.DeepEquals(device["sealedMeta"], ToNode(Property(body, "sealedMeta"))).Should().BeTrue();
    }

    [Fact]
    public async Task A_join_is_used_once()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = await AuthorizedJoinAsync(joiner);
        await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        var again = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        again.Status.Should().Be(HttpStatusCode.NotFound);
        again.Code.Should().Be("unknown_join");
    }

    [Fact]
    public async Task A_join_completes_only_for_the_device_that_asked()
    {
        await CreateCircleAsync();
        var challengeId = await AuthorizedJoinAsync(Items.NewId());

        var reply = await _client.PutAsync($"/circle/devices/{Items.NewId()}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("join_mismatch");
    }

    [Fact]
    public async Task A_join_completes_only_once_authorized()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(joiner))).Body!["challengeId"]!.GetValue<string>();

        var reply = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        reply.Status.Should().Be(HttpStatusCode.Conflict);
        reply.Code.Should().Be("join_not_authorized");
    }

    [Fact]
    public async Task A_join_is_decided_once()
    {
        await CreateCircleAsync();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(Items.NewId()))).Body!["challengeId"]!.GetValue<string>();

        var denied = await _client.PostAsync($"/circle/joins/{challengeId}/deny");
        var authorized = await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek = Sealed(), passphraseCheck = Sealed() });
        var status = await _client.GetAsync($"/circle/joins/{challengeId}");

        denied.Status.Should().Be(HttpStatusCode.NoContent);
        authorized.Status.Should().Be(HttpStatusCode.Conflict);
        authorized.Code.Should().Be("join_not_pending");
        status.Body!["status"]!.GetValue<string>().Should().Be("denied");
    }

    [Fact]
    public async Task A_join_nobody_decides_within_five_minutes_expires()
    {
        await CreateCircleAsync();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(Items.NewId()))).Body!["challengeId"]!.GetValue<string>();
        _host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        var listed = await _client.GetAsync("/circle/joins");
        var authorized = await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek = Sealed(), passphraseCheck = Sealed() });
        var status = await _client.GetAsync($"/circle/joins/{challengeId}");

        listed.Body!["joins"]!.AsArray().Should().BeEmpty();
        authorized.Status.Should().Be(HttpStatusCode.Gone);
        authorized.Code.Should().Be("join_expired");
        status.Body!["status"]!.GetValue<string>().Should().Be("expired");
    }

    [Fact]
    public async Task An_authorized_join_gives_the_new_device_five_more_minutes()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(joiner))).Body!["challengeId"]!.GetValue<string>();
        _host.Time.Advance(TimeSpan.FromMinutes(4));
        await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek = Sealed(), passphraseCheck = Sealed() });
        _host.Time.Advance(TimeSpan.FromMinutes(4));

        var inTime = await _client.GetAsync($"/circle/joins/{challengeId}");
        _host.Time.Advance(TimeSpan.FromMinutes(2));
        var late = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        inTime.Body!["status"]!.GetValue<string>().Should().Be("authorized");
        late.Status.Should().Be(HttpStatusCode.Gone);
        late.Code.Should().Be("join_expired");
    }

    [Fact]
    public async Task Authorizing_a_join_a_poll_found_expired_answers_410()
    {
        await CreateCircleAsync();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(Items.NewId()))).Body!["challengeId"]!.GetValue<string>();
        _host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        var status = await _client.GetAsync($"/circle/joins/{challengeId}");

        var authorized = await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek = Sealed(), passphraseCheck = Sealed() });

        status.Body!["status"]!.GetValue<string>().Should().Be("expired");
        authorized.Status.Should().Be(HttpStatusCode.Gone);
        authorized.Code.Should().Be("join_expired");
    }

    [Fact]
    public async Task Saving_with_a_join_a_poll_found_expired_answers_410()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = await AuthorizedJoinAsync(joiner);
        _host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        var status = await _client.GetAsync($"/circle/joins/{challengeId}");

        var saved = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        status.Body!["status"]!.GetValue<string>().Should().Be("expired");
        saved.Status.Should().Be(HttpStatusCode.Gone);
        saved.Code.Should().Be("join_expired");
    }

    [Fact]
    public async Task Saving_with_a_join_nobody_decided_in_time_answers_410()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(joiner))).Body!["challengeId"]!.GetValue<string>();
        _host.Time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));

        var saved = await _client.PutAsync($"/circle/devices/{joiner}/wrapped-aek", new { wrappedAek = WrappedAek(), challengeId });

        saved.Status.Should().Be(HttpStatusCode.Gone);
        saved.Code.Should().Be("join_expired");
    }

    [Fact]
    public async Task A_new_join_from_the_same_device_replaces_the_waiting_one()
    {
        await CreateCircleAsync();
        var joiner = Items.NewId();
        var first = (await _client.PostAsync("/circle/joins", JoinRequest(joiner))).Body!["challengeId"]!.GetValue<string>();

        var second = (await _client.PostAsync("/circle/joins", JoinRequest(joiner))).Body!["challengeId"]!.GetValue<string>();

        (await _client.GetAsync($"/circle/joins/{first}")).Code.Should().Be("unknown_join");
        (await _client.GetAsync("/circle/joins")).Body!["joins"]!.AsArray().Single()!["challengeId"]!.GetValue<string>().Should().Be(second);
    }

    [Fact]
    public async Task A_join_needs_a_circle_and_a_device_that_isnt_in_it()
    {
        var withoutCircle = await _client.PostAsync("/circle/joins", JoinRequest(Items.NewId()));
        var founder = Items.NewId();
        await _client.PostAsync("/circle", NewCircle(founder));
        var member = await _client.PostAsync("/circle/joins", JoinRequest(founder));

        withoutCircle.Status.Should().Be(HttpStatusCode.NotFound);
        withoutCircle.Code.Should().Be("no_circle");
        member.Status.Should().Be(HttpStatusCode.Conflict);
        member.Code.Should().Be("device_registered");
    }

    [Fact]
    public async Task A_join_request_carrying_a_private_key_is_refused()
    {
        await CreateCircleAsync();
        var request = new { deviceId = Items.NewId(), ephemeralPublicKey = new { kty = "EC", crv = "P-256", x = "AAAA", y = "AAAA", d = "AAAA" }, createdAt = "2026-10-14T12:00:00.000Z" };

        var reply = await _client.PostAsync("/circle/joins", request);

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Fact]
    public async Task A_device_that_saves_without_a_join_is_reported_as_a_recovery()
    {
        await CreateCircleAsync();
        var recovered = Items.NewId();

        var saved = await _client.PutAsync($"/circle/devices/{recovered}/wrapped-aek", new { wrappedAek = WrappedAek() });
        var fetched = await _client.GetAsync($"/circle/devices/{recovered}/wrapped-aek");

        saved.Status.Should().Be(HttpStatusCode.NoContent);
        fetched.Body!["wrappedAek"]!["wrappedKey"].Should().NotBeNull();
        _host.Hooks.Calls.Should().EndWith($"joined {User} {recovered} Recovery");
    }

    [Fact]
    public async Task Saving_a_wrapped_aek_needs_a_circle()
    {
        var reply = await _client.PutAsync($"/circle/devices/{Items.NewId()}/wrapped-aek", new { wrappedAek = WrappedAek() });

        reply.Status.Should().Be(HttpStatusCode.NotFound);
        reply.Code.Should().Be("no_circle");
    }

    [Fact]
    public async Task A_revoked_device_is_kept_out_and_its_attempts_are_reported()
    {
        await CreateCircleAsync();
        var device = Items.NewId();
        await _client.PutAsync($"/circle/devices/{device}/wrapped-aek", new { wrappedAek = WrappedAek() });

        var revoked = await _client.DeleteAsync($"/circle/devices/{device}");
        var fetched = await _client.GetAsync($"/circle/devices/{device}/wrapped-aek");
        var saved = await _client.PutAsync($"/circle/devices/{device}/wrapped-aek", new { wrappedAek = WrappedAek() });
        var joined = await _client.PostAsync("/circle/joins", JoinRequest(device));
        var again = await _client.DeleteAsync($"/circle/devices/{device}");

        revoked.Status.Should().Be(HttpStatusCode.NoContent);
        foreach (var reply in new[] { fetched, saved, joined })
        {
            reply.Status.Should().Be(HttpStatusCode.Forbidden);
            reply.Code.Should().Be("device_revoked");
        }
        again.Status.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetAsync("/circle/devices")).Body!["devices"]!.AsArray().Should().ContainSingle();
        _host.Hooks.Calls.Where(call => call.StartsWith("revoked", StringComparison.Ordinal)).Should().Equal($"revoked {User} {device}");
        _host.Hooks.Calls.Count(call => call == $"contact {User} {device}").Should().Be(3);
    }

    [Fact]
    public async Task The_last_device_cant_be_revoked()
    {
        var founder = Items.NewId();
        await _client.PostAsync("/circle", NewCircle(founder));

        var reply = await _host.Client(User, founder).DeleteAsync($"/circle/devices/{founder}");

        reply.Status.Should().Be(HttpStatusCode.Conflict);
        reply.Code.Should().Be("last_device");
    }

    [Fact]
    public async Task An_unknown_device_answers_404_unknown_device()
    {
        await CreateCircleAsync();

        var fetched = await _client.GetAsync($"/circle/devices/{Items.NewId()}/wrapped-aek");
        var revoked = await _client.DeleteAsync($"/circle/devices/{Items.NewId()}");

        fetched.Code.Should().Be("unknown_device");
        revoked.Code.Should().Be("unknown_device");
    }

    [Theory]
    [InlineData("/circle/devices/NOT-A-UUID/wrapped-aek")]
    [InlineData("/circle/joins/not-a-challenge")]
    public async Task A_malformed_id_in_the_path_answers_invalid_request(string path)
    {
        var reply = await _client.GetAsync(path);

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Fact]
    public async Task A_failing_hook_doesnt_fail_the_request()
    {
        _host.Hooks.Throw = true;

        var reply = await _client.PostAsync("/circle", NewCircle(Items.NewId()));

        reply.Status.Should().Be(HttpStatusCode.NoContent);
        (await _client.GetAsync("/circle")).Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Each_user_has_a_circle_of_their_own()
    {
        await CreateCircleAsync();
        var theirs = await _host.AddDeviceAsync("user-2");

        var reply = await _host.Client("user-2", theirs).GetAsync("/circle/devices");

        reply.Body!["devices"]!.AsArray().Select(device => device!["deviceId"]!.GetValue<string>()).Should().Equal(theirs);
    }

    /// <summary>Creates the circle, and has <see cref="_client"/> name its founding device from then on.</summary>
    private async Task<string> CreateCircleAsync()
    {
        var founder = Items.NewId();
        var body = NewCircle(founder);
        (await _client.PostAsync("/circle", body)).Status.Should().Be(HttpStatusCode.NoContent);
        _client.Headers.Add("Conseal-Device-Id", founder);
        _founder = founder;
        return Field(body, "aekCommitment");
    }

    private async Task<string> AuthorizedJoinAsync(string deviceId)
    {
        var challengeId = (await _client.PostAsync("/circle/joins", JoinRequest(deviceId))).Body!["challengeId"]!.GetValue<string>();
        (await _client.PostAsync($"/circle/joins/{challengeId}/authorize", new { sealedAek = Sealed(), passphraseCheck = Sealed() }))
            .Status.Should().Be(HttpStatusCode.NoContent);
        return challengeId;
    }

    private static object NewCircle(string deviceId) => new
    {
        deviceId,
        aekCommitment = TestAek.Commitment(TestAek.Initial),
        rotationVerifier = TestAek.Verifier(TestAek.Initial),
        wrappedAek = WrappedAek(),
        sealedMeta = SealedMeta(),
    };

    /// <summary>
    /// The rotation to <paramref name="generation"/>, proving the AEK it replaces: <paramref name="from"/>, by default
    /// the one of the generation before, and carrying the commitment and verifier of <paramref name="to"/>, by default
    /// the one of this generation.
    /// </summary>
    private object NewRotation(long generation, byte[]? from = null, byte[]? to = null, object? history = null)
    {
        var next = to ?? AekOf(generation);
        return new
        {
            generation,
            aekCommitment = TestAek.Commitment(next),
            rotationProof = TestAek.Proof(from ?? AekOf(generation - 1)),
            rotationVerifier = TestAek.Verifier(next),
            wrappedAek = WrappedAek(),
            sealedMeta = SealedMeta(),
            sealedHistory = history ?? SealedHistory(),
        };
    }

    private object NewRotationWithoutName(long generation)
    {
        var next = AekOf(generation);
        return new
        {
            generation,
            aekCommitment = TestAek.Commitment(next),
            rotationProof = TestAek.Proof(AekOf(generation - 1)),
            rotationVerifier = TestAek.Verifier(next),
            wrappedAek = WrappedAek(),
            sealedHistory = SealedHistory(),
        };
    }

    /// <summary>The AEK the circle holds at <paramref name="generation"/>: the initial one at 0, a new one for each rotation.</summary>
    private byte[] AekOf(long generation)
    {
        if (!_aeks.TryGetValue(generation, out var aek)) _aeks[generation] = aek = TestAek.New();
        return aek;
    }

    private static object SealedHistory() => new { ciphertext = Base64(200), iv = Base64(12), addedLater = "a field the server doesn't know" };

    private static object WrappedAek() => new { wrappedKey = Base64(40), salt = Base64(16) };

    private static object SealedMeta() => new { ciphertext = Base64(48), iv = Base64(12) };

    private static object JoinRequest(string deviceId) => new
    {
        deviceId,
        ephemeralPublicKey = Jwk(),
        createdAt = "2026-10-14T12:00:00.000Z",
        addedLater = "a field the server doesn't know",
    };

    private static object Sealed() => new { ciphertext = Base64(48), iv = Base64(12), ephemeralPublicKey = Jwk() };

    private static object Jwk() => new { kty = "EC", crv = "P-256", x = Base64(32), y = Base64(32), ext = true };

    private static string Base64(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));

    private static JsonNode ToNode(object value) => JsonSerializer.SerializeToNode(value, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static string Field(object value, string name) => (string)Property(value, name);

    private static object Property(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
}
