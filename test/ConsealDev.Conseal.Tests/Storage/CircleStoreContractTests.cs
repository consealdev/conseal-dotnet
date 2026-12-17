using ConsealDev.Conseal.Storage;
using ConsealDev.Conseal.Tests.TestSupport;
using FluentAssertions;

namespace ConsealDev.Conseal.Tests.Storage;

/// <summary>What every <see cref="IConsealCircleStore"/> does, run against each store.</summary>
public abstract class CircleStoreContractTests
{
    private const string User = "user-1";
    private const string Commitment = "c29tZSBjb21taXRtZW50IG9mIDMyIGJ5dGVzIGxvbmc=";
    private const string Verifier = "YSByb3RhdGlvbiB2ZXJpZmllciBvZiAzMiBieXRlcyE=";
    private const string WrappedAek = """{"wrappedKey":"AAAA","salt":"AAAA"}""";
    private const string SealedMeta = """{"ciphertext":"AAAA","iv":"AAAAAAAAAAAAAAAA"}""";
    private const string OtherSealedMeta = """{"ciphertext":"BBBB","iv":"BBBBBBBBBBBBBBBB"}""";
    private const string NewCommitment = "bmV3IGNvbW1pdG1lbnQgb2YgMzIgYnl0ZXMgbG9uZyE=";
    private const string NewVerifier = "dGhlIG5leHQgdmVyaWZpZXIgb2YgMzIgYnl0ZXMhISE=";
    private const string NewWrappedAek = """{"wrappedKey":"CCCC","salt":"CCCC"}""";
    private const string NewSealedMeta = """{"ciphertext":"DDDD","iv":"DDDDDDDDDDDDDDDD"}""";
    private const string SealedHistory = """{"ciphertext":"EEEE","iv":"EEEEEEEEEEEEEEEE","addedLater":true}""";

    private static readonly DateTimeOffset Now = TestTime.RealNow();

    [Fact]
    public async Task A_circle_is_created_once_with_its_founding_device()
    {
        var store = await CreateStoreAsync();
        var founder = Device(Items.NewId(), sealedMeta: SealedMeta);

        var created = await store.CreateCircleAsync(User, Commitment, Verifier, founder, default);
        var again = await store.CreateCircleAsync(User, "b3RoZXI=", Verifier, Device(Items.NewId()), default);

        created.Should().BeTrue();
        again.Should().BeFalse();
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(Commitment, 0, Verifier));
        (await store.ListDevicesAsync(User, default)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new CircleDevice(founder.DeviceId, WrappedAek, SealedMeta, Now, null));
    }

    [Fact]
    public async Task A_user_without_a_circle_has_no_commitment_and_no_devices()
    {
        var store = await CreateStoreAsync();

        (await store.GetCircleAsync(User, default)).Should().BeNull();
        (await store.ListDevicesAsync(User, default)).Should().BeEmpty();
        (await store.SaveDeviceAsync(User, Device(Items.NewId()), default)).Should().Be(DeviceSaveResult.NoCircle);
    }

    [Fact]
    public async Task Saving_adds_a_new_device_and_updates_a_known_one_keeping_its_sealed_name_when_it_sends_none()
    {
        var store = await CreateStoreAsync();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(Items.NewId()), default);
        var id = Items.NewId();

        var added = await store.SaveDeviceAsync(User, Device(id, sealedMeta: SealedMeta), default);
        var updated = await store.SaveDeviceAsync(User, Device(id, wrappedAek: """{"wrappedKey":"BBBB","salt":"BBBB"}""") with { At = Now.AddDays(1) }, default);
        var kept = await store.GetDeviceAsync(User, id, default);
        await store.SaveDeviceAsync(User, Device(id, sealedMeta: OtherSealedMeta), default);

        added.Should().Be(DeviceSaveResult.Added);
        updated.Should().Be(DeviceSaveResult.Updated);
        kept.Should().BeEquivalentTo(new CircleDevice(id, """{"wrappedKey":"BBBB","salt":"BBBB"}""", SealedMeta, Now, null));
        (await store.GetDeviceAsync(User, id, default))!.SealedMeta.Should().Be(OtherSealedMeta);
    }

    [Fact]
    public async Task Revoking_drops_the_wrapped_aek_and_keeps_the_device_out()
    {
        var store = await CreateStoreAsync();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(Items.NewId()), default);
        var id = Items.NewId();
        await store.SaveDeviceAsync(User, Device(id), default);

        var revoked = await store.RevokeDeviceAsync(User, id, Now.AddHours(1), default);
        var again = await store.RevokeDeviceAsync(User, id, Now.AddHours(2), default);
        var saved = await store.SaveDeviceAsync(User, Device(id), default);

        revoked.Should().Be(DeviceRevokeResult.Revoked);
        again.Should().Be(DeviceRevokeResult.AlreadyRevoked);
        saved.Should().Be(DeviceSaveResult.Revoked);
        var device = await store.GetDeviceAsync(User, id, default);
        device!.WrappedAek.Should().BeNull();
        device.RevokedAt.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public async Task The_last_device_and_unknown_devices_cant_be_revoked()
    {
        var store = await CreateStoreAsync();
        var founder = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(founder), default);

        (await store.RevokeDeviceAsync(User, founder, Now, default)).Should().Be(DeviceRevokeResult.LastDevice);
        (await store.RevokeDeviceAsync(User, Items.NewId(), Now, default)).Should().Be(DeviceRevokeResult.NotFound);
        (await store.RevokeDeviceAsync("user-2", founder, Now, default)).Should().Be(DeviceRevokeResult.NotFound);
    }

    [Fact]
    public async Task Two_revokes_at_once_leave_one_device_in_the_circle()
    {
        var store = await CreateStoreAsync();
        var first = Items.NewId();
        var second = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(first), default);
        await store.SaveDeviceAsync(User, Device(second), default);

        var results = await Task.WhenAll(
            Task.Run(() => store.RevokeDeviceAsync(User, first, Now, default)),
            Task.Run(() => store.RevokeDeviceAsync(User, second, Now, default)));

        results.Should().BeEquivalentTo([DeviceRevokeResult.Revoked, DeviceRevokeResult.LastDevice]);
        (await store.ListDevicesAsync(User, default)).Count(device => device.RevokedAt is null).Should().Be(1);
    }

    [Fact]
    public async Task A_new_circle_is_generation_0_with_no_history()
    {
        var store = await CreateStoreAsync();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(Items.NewId()), default);

        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(Commitment, 0, Verifier));
        (await store.GetHistoryAsync(User, default)).Should().Be(new CircleHistory(0, null));
        (await store.GetHistoryAsync("user-2", default)).Should().BeNull();
    }

    [Fact]
    public async Task A_rotation_replaces_the_commitment_the_generation_and_the_history_and_the_callers_wrapped_aek()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller, sealedMeta: SealedMeta), default);

        var result = await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);

        result.Should().BeEquivalentTo(new CircleRotationResult(CircleRotationOutcome.Rotated, []));
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(NewCommitment, 1, NewVerifier));
        (await store.GetHistoryAsync(User, default)).Should().Be(new CircleHistory(1, SealedHistory));
        (await store.GetDeviceAsync(User, caller, default)).Should().BeEquivalentTo(new CircleDevice(caller, NewWrappedAek, NewSealedMeta, Now, null));
    }

    [Fact]
    public async Task A_rotation_keeps_the_callers_sealed_name_when_it_sends_none()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller, sealedMeta: SealedMeta), default);

        await store.RotateCircleAsync(User, Rotation(caller, generation: 1, sealedMeta: null), default);

        (await store.GetDeviceAsync(User, caller, default))!.SealedMeta.Should().Be(SealedMeta);
        (await store.GetDeviceAsync(User, caller, default))!.WrappedAek.Should().Be(NewWrappedAek);
    }

    [Fact]
    public async Task A_rotation_revokes_every_other_device_the_way_a_revoke_does_and_keeps_the_caller()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        var (second, third, earlier) = (Items.NewId(), Items.NewId(), Items.NewId());
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);
        foreach (var id in new[] { second, third, earlier }) await store.SaveDeviceAsync(User, Device(id), default);
        await store.RevokeDeviceAsync(User, earlier, Now.AddHours(1), default);

        var result = await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);

        result.Outcome.Should().Be(CircleRotationOutcome.Rotated);
        result.RevokedDeviceIds.Should().BeEquivalentTo([second, third]);
        foreach (var id in new[] { second, third })
        {
            (await store.GetDeviceAsync(User, id, default)).Should().BeEquivalentTo(new CircleDevice(id, null, null, Now, Now.AddHours(2)));
            (await store.SaveDeviceAsync(User, Device(id), default)).Should().Be(DeviceSaveResult.Revoked);
        }
        (await store.GetDeviceAsync(User, earlier, default))!.RevokedAt.Should().Be(Now.AddHours(1));
        (await store.ListDevicesAsync(User, default)).Where(device => device.RevokedAt is null).Select(device => device.DeviceId).Should().Equal(caller);
    }

    [Fact]
    public async Task The_device_that_rotated_can_be_the_only_one_and_then_revoke_nobody()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);
        await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);
        var other = Items.NewId();
        await store.SaveDeviceAsync(User, Device(other), default);

        var again = await store.RotateCircleAsync(User, Rotation(caller, generation: 2), default);

        again.RevokedDeviceIds.Should().Equal(other);
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(NewCommitment, 2, NewVerifier));
        (await store.RevokeDeviceAsync(User, caller, Now, default)).Should().Be(DeviceRevokeResult.LastDevice);
    }

    [Fact]
    public async Task A_rotation_deletes_every_join_request_of_the_circle_and_no_one_elses()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);
        var pending = Join();
        var authorized = Join() with { State = JoinState.Authorized, SealedAek = "{}", PassphraseCheck = "{}" };
        var theirs = Join();
        await store.AddJoinAsync(User, pending, default);
        await store.AddJoinAsync(User, authorized, default);
        await store.AddJoinAsync("user-2", theirs, default);

        await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);

        (await store.ListJoinsAsync(User, default)).Should().BeEmpty();
        (await store.GetJoinAsync(User, authorized.ChallengeId, default)).Should().BeNull();
        (await store.GetJoinAsync("user-2", theirs.ChallengeId, default)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_rotation_deletes_the_join_requests_however_many_there_are()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);
        await store.SaveDeviceAsync(User, Device(Items.NewId()), default);
        for (var i = 0; i < 120; i++) await store.AddJoinAsync(User, Join(), default);

        var result = await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);

        result.Outcome.Should().Be(CircleRotationOutcome.Rotated);
        (await store.ListJoinsAsync(User, default)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(2L)]
    [InlineData(7L)]
    public async Task A_rotation_that_isnt_the_next_generation_changes_nothing(long generation)
    {
        var store = await CreateStoreAsync();
        var (caller, other) = (Items.NewId(), Items.NewId());
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller, sealedMeta: SealedMeta), default);
        await store.SaveDeviceAsync(User, Device(other), default);
        var join = Join();
        await store.AddJoinAsync(User, join, default);

        var result = await store.RotateCircleAsync(User, Rotation(caller, generation), default);

        result.Should().BeEquivalentTo(CircleRotationResult.Refused(CircleRotationOutcome.StaleGeneration));
        await AssertUntouchedAsync(store, caller, other, join);
    }

    [Fact]
    public async Task The_same_rotation_twice_lands_once()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);
        await store.RotateCircleAsync(User, Rotation(caller, generation: 1), default);

        var again = await store.RotateCircleAsync(User, Rotation(caller, generation: 1) with { AekCommitment = Commitment, RotationVerifier = Verifier }, default);

        again.Outcome.Should().Be(CircleRotationOutcome.StaleGeneration);
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(NewCommitment, 1, NewVerifier));
    }

    [Fact]
    public async Task A_rotation_from_a_device_that_isnt_in_the_circle_changes_nothing()
    {
        var store = await CreateStoreAsync();
        var (caller, other, revoked) = (Items.NewId(), Items.NewId(), Items.NewId());
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller, sealedMeta: SealedMeta), default);
        await store.SaveDeviceAsync(User, Device(other), default);
        await store.SaveDeviceAsync(User, Device(revoked), default);
        await store.RevokeDeviceAsync(User, revoked, Now.AddHours(1), default);
        var join = Join();
        await store.AddJoinAsync(User, join, default);

        var unknown = await store.RotateCircleAsync(User, Rotation(Items.NewId(), generation: 1), default);
        var revokedCaller = await store.RotateCircleAsync(User, Rotation(revoked, generation: 1), default);

        unknown.Should().BeEquivalentTo(CircleRotationResult.Refused(CircleRotationOutcome.NotInCircle));
        revokedCaller.Should().BeEquivalentTo(CircleRotationResult.Refused(CircleRotationOutcome.NotInCircle));
        await AssertUntouchedAsync(store, caller, other, join);
        (await store.GetDeviceAsync(User, revoked, default))!.RevokedAt.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public async Task A_user_without_a_circle_cant_rotate()
    {
        var store = await CreateStoreAsync();

        var result = await store.RotateCircleAsync(User, Rotation(Items.NewId(), generation: 1), default);

        result.Should().BeEquivalentTo(CircleRotationResult.Refused(CircleRotationOutcome.NoCircle));
        (await store.GetCircleAsync(User, default)).Should().BeNull();
    }

    [Fact]
    public async Task Two_rotations_at_once_let_one_land_and_tell_the_other_it_came_second()
    {
        var store = await CreateStoreAsync();
        var (first, second) = (Items.NewId(), Items.NewId());
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(first), default);
        await store.SaveDeviceAsync(User, Device(second), default);

        var results = await Task.WhenAll(
            Task.Run(() => store.RotateCircleAsync(User, Rotation(first, generation: 1) with { AekCommitment = Commitment, RotationVerifier = Verifier }, default)),
            Task.Run(() => store.RotateCircleAsync(User, Rotation(second, generation: 1), default)));

        results.Select(result => result.Outcome).Should().BeEquivalentTo([CircleRotationOutcome.Rotated, CircleRotationOutcome.StaleGeneration]);
        var winner = results.Single(result => result.Outcome == CircleRotationOutcome.Rotated);
        var (kept, revoked) = winner.RevokedDeviceIds.Single() == second ? (first, second) : (second, first);
        // The commitment and the verifier are the winner's, both of them: a store replaces them in one step.
        var (commitment, verifier) = kept == first ? (Commitment, Verifier) : (NewCommitment, NewVerifier);
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(commitment, 1, verifier));
        (await store.GetDeviceAsync(User, kept, default))!.RevokedAt.Should().BeNull();
        (await store.GetDeviceAsync(User, revoked, default))!.RevokedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Devices_added_while_the_circle_rotates_leave_its_count_of_devices_right()
    {
        var store = await CreateStoreAsync();
        var caller = Items.NewId();
        await store.CreateCircleAsync(User, Commitment, Verifier, Device(caller), default);

        var rotating = Task.Run(() => store.RotateCircleAsync(User, Rotation(caller, generation: 1), default));
        var adding = Enumerable.Range(0, 8).Select(_ => Task.Run(() => store.SaveDeviceAsync(User, Device(Items.NewId()), default))).ToList();
        await Task.WhenAll(adding.Cast<Task>().Append(rotating));

        // The circle counts its devices to keep the last one in. Revoking all the others must leave exactly the caller.
        var others = (await store.ListDevicesAsync(User, default)).Where(device => device.RevokedAt is null && device.DeviceId != caller);
        foreach (var device in others)
        {
            (await store.RevokeDeviceAsync(User, device.DeviceId, Now, default)).Should().Be(DeviceRevokeResult.Revoked);
        }
        (await store.RevokeDeviceAsync(User, caller, Now, default)).Should().Be(DeviceRevokeResult.LastDevice);
    }

    [Fact]
    public async Task A_join_is_replaced_only_from_the_state_it_is_in()
    {
        var store = await CreateStoreAsync();
        var join = Join();
        await store.AddJoinAsync(User, join, default);

        var authorized = await store.ReplaceJoinAsync(User, join with { State = JoinState.Authorized, SealedAek = "{}" }, JoinState.Pending, default);
        var denied = await store.ReplaceJoinAsync(User, join with { State = JoinState.Denied }, JoinState.Pending, default);

        authorized.Should().BeTrue();
        denied.Should().BeFalse();
        (await store.GetJoinAsync(User, join.ChallengeId, default)).Should().BeEquivalentTo(join with { State = JoinState.Authorized, SealedAek = "{}" });
    }

    [Fact]
    public async Task Joins_are_listed_oldest_first_and_deleted_on_request()
    {
        var store = await CreateStoreAsync();
        var later = Join() with { ReceivedAt = Now.AddMinutes(1) };
        var earlier = Join();
        await store.AddJoinAsync(User, later, default);
        await store.AddJoinAsync(User, earlier, default);

        var listed = await store.ListJoinsAsync(User, default);
        await store.DeleteJoinAsync(User, later.ChallengeId, default);
        await store.DeleteJoinAsync(User, "0123456789abcdef0123456789abcdef", default);

        listed.Select(join => join.ChallengeId).Should().Equal(earlier.ChallengeId, later.ChallengeId);
        (await store.GetJoinAsync(User, later.ChallengeId, default)).Should().BeNull();
        (await store.ListJoinsAsync(User, default)).Should().ContainSingle();
    }

    [Fact]
    public async Task Replacing_a_join_that_isnt_there_writes_nothing()
    {
        var store = await CreateStoreAsync();
        var join = Join();

        var replaced = await store.ReplaceJoinAsync(User, join with { State = JoinState.Denied }, JoinState.Pending, default);

        replaced.Should().BeFalse();
        (await store.GetJoinAsync(User, join.ChallengeId, default)).Should().BeNull();
    }

    protected abstract Task<IConsealCircleStore> CreateStoreAsync();

    /// <summary>The circle as it was before a refused rotation: its key, its devices and its join.</summary>
    private static async Task AssertUntouchedAsync(IConsealCircleStore store, string caller, string other, JoinChallenge join)
    {
        (await store.GetCircleAsync(User, default)).Should().Be(new StoredCircle(Commitment, 0, Verifier));
        (await store.GetHistoryAsync(User, default)).Should().Be(new CircleHistory(0, null));
        (await store.GetDeviceAsync(User, caller, default)).Should().BeEquivalentTo(new CircleDevice(caller, WrappedAek, SealedMeta, Now, null));
        (await store.GetDeviceAsync(User, other, default)).Should().BeEquivalentTo(new CircleDevice(other, WrappedAek, null, Now, null));
        (await store.GetJoinAsync(User, join.ChallengeId, default)).Should().BeEquivalentTo(join);
    }

    private static CircleRotation Rotation(string deviceId, long generation, string? sealedMeta = NewSealedMeta) =>
        new(generation, NewCommitment, NewVerifier, SealedHistory, deviceId, NewWrappedAek, sealedMeta, Now.AddHours(2));

    private static DeviceSave Device(string id, string? sealedMeta = null, string wrappedAek = WrappedAek) =>
        new(id, wrappedAek, sealedMeta, Now);

    private static JoinChallenge Join() => new(
        Guid.NewGuid().ToString("N"),
        Items.NewId(),
        """{"deviceId":"x"}""",
        JoinState.Pending,
        Now,
        Now.AddMinutes(5),
        SealedAek: null,
        PassphraseCheck: null);
}
