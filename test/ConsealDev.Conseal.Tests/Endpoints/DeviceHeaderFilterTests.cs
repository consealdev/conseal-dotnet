using System.Net;
using ConsealDev.Conseal.Tests.TestSupport;
using FluentAssertions;

namespace ConsealDev.Conseal.Tests.Endpoints;

public sealed class DeviceHeaderFilterTests : IAsyncLifetime
{
    private const string User = "user-1";
    private const string Notes = TestHost.Notes;

    private TestHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await TestHost.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    /// <summary>The sync routes, and the circle routes only a member calls.</summary>
    public static TheoryData<string, string> DeviceRoutes => new()
    {
        { "GET", "/sync" },
        { "GET", $"/sync/{Notes}" },
        { "POST", $"/sync/{Notes}" },
        { "POST", BlobPath },
        { "GET", BlobPath },
        { "DELETE", BlobPath },
        { "GET", "/circle/devices" },
        { "POST", "/circle/rotation" },
        { "GET", "/circle/history" },
        { "DELETE", "/circle/devices/6f1d2c3b-4a5e-4f60-8b7c-9d0e1f2a3b4c" },
        { "GET", "/circle/joins" },
        { "POST", $"/circle/joins/{ChallengeId}/authorize" },
        { "POST", $"/circle/joins/{ChallengeId}/deny" },
    };

    /// <summary>The circle routes a device calls before it is a member, or that name it in their path or body.</summary>
    public static TheoryData<string, string> OpenCircleRoutes => new()
    {
        { "GET", "/circle" },
        { "POST", "/circle" },
        { "GET", "/circle/devices/6f1d2c3b-4a5e-4f60-8b7c-9d0e1f2a3b4c/wrapped-aek" },
        { "PUT", "/circle/devices/6f1d2c3b-4a5e-4f60-8b7c-9d0e1f2a3b4c/wrapped-aek" },
        { "POST", "/circle/joins" },
        { "GET", $"/circle/joins/{ChallengeId}" },
    };

    private const string ChallengeId = "4c8e1a2b3d5f47a69b0c1d2e3f4a5b6c";

    private static string BlobPath => $"/sync/{Notes}/3b2f6c1e-8d4a-4f0b-9c7e-5a1d2e3f4b6c/blobs/6f1d2c3b-4a5e-4f60-8b7c-9d0e1f2a3b4c";

    [Theory]
    [MemberData(nameof(DeviceRoutes))]
    public async Task Every_device_route_refuses_a_request_that_names_no_device(string method, string path)
    {
        await _host.AddDeviceAsync(User);

        var reply = await SendAsync(_host.Client(User), method, path);

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
        reply.Message.Should().Contain("Conseal-Device-Id");
    }

    [Theory]
    [InlineData("not-a-uuid")]
    [InlineData("6F1D2C3B-4A5E-4F60-8B7C-9D0E1F2A3B4C")]
    [InlineData("6f1d2c3b-4a5e-1f60-8b7c-9d0e1f2a3b4c")]
    public async Task A_device_id_that_isnt_a_lowercase_version_4_uuid_answers_400(string deviceId)
    {
        await _host.AddDeviceAsync(User);

        var reply = await _host.Client(User, deviceId).GetAsync("/sync");

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Fact]
    public async Task A_request_that_names_two_devices_answers_400()
    {
        var (first, second) = (await _host.AddDeviceAsync(User), await _host.AddDeviceAsync(User));
        var client = _host.Client(User, first);
        client.Headers.Add("Conseal-Device-Id", second);

        var reply = await client.GetAsync("/sync");

        reply.Status.Should().Be(HttpStatusCode.BadRequest);
        reply.Code.Should().Be("invalid_request");
    }

    [Theory]
    [MemberData(nameof(OpenCircleRoutes))]
    public async Task The_other_circle_routes_need_no_device_header(string method, string path)
    {
        await _host.AddDeviceAsync(User);

        var reply = await SendAsync(_host.Client(User), method, path);

        (reply.Message ?? string.Empty).Should().NotContain("Conseal-Device-Id");
    }

    [Theory]
    [MemberData(nameof(DeviceRoutes))]
    public async Task Every_device_route_refuses_a_device_the_circle_doesnt_have(string method, string path)
    {
        await _host.AddDeviceAsync(User);

        var reply = await SendAsync(_host.Client(User, Items.NewId()), method, path);

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("unknown_device");
    }

    [Fact]
    public async Task A_user_with_no_circle_has_no_device_to_sync_from()
    {
        var reply = await _host.Client(User, Items.NewId()).GetAsync($"/sync/{Notes}");

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("unknown_device");
    }

    [Fact]
    public async Task A_device_of_another_users_circle_is_refused()
    {
        await _host.AddDeviceAsync(User);
        var theirs = await _host.AddDeviceAsync("user-2");

        var reply = await _host.Client(User, theirs).GetAsync($"/sync/{Notes}");

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("unknown_device");
    }

    [Theory]
    [MemberData(nameof(DeviceRoutes))]
    public async Task Every_device_route_refuses_a_revoked_device(string method, string path)
    {
        var revoked = await RevokedDeviceAsync();

        var reply = await SendAsync(_host.Client(User, revoked), method, path);

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("device_revoked");
    }

    [Fact]
    public async Task A_revoked_device_that_syncs_is_reported_to_the_app()
    {
        var revoked = await RevokedDeviceAsync();

        await _host.Client(User, revoked).GetAsync($"/sync/{Notes}");

        _host.Hooks.Calls.Should().EndWith($"contact {User} {revoked}");
    }

    [Fact]
    public async Task A_hook_that_fails_leaves_the_revoked_device_refused()
    {
        var revoked = await RevokedDeviceAsync();
        _host.Hooks.Throw = true;

        var reply = await _host.Client(User, revoked).GetAsync($"/sync/{Notes}");

        reply.Status.Should().Be(HttpStatusCode.Forbidden);
        reply.Code.Should().Be("device_revoked");
    }

    [Fact]
    public async Task A_device_still_in_the_circle_syncs_after_another_is_revoked()
    {
        var kept = await _host.AddDeviceAsync(User);
        await RevokedDeviceAsync();

        var reply = await _host.Client(User, kept).GetAsync($"/sync/{Notes}");

        reply.Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_revoked_device_cant_revoke_the_devices_still_in_the_circle()
    {
        var kept = await _host.AddDeviceAsync(User);
        var revoked = await RevokedDeviceAsync();

        var reply = await _host.Client(User, revoked).DeleteAsync($"/circle/devices/{kept}");

        reply.Code.Should().Be("device_revoked");
        var devices = await _host.Client(User, kept).GetAsync("/circle/devices");
        devices.Body!["devices"]!.AsArray().Select(device => device!["deviceId"]!.GetValue<string>()).Should().Contain(kept);
    }

    /// <summary>A device of <see cref="User"/>'s circle, revoked through the circle route by another device it keeps.</summary>
    private async Task<string> RevokedDeviceAsync()
    {
        var kept = await _host.AddDeviceAsync(User);
        var revoked = await _host.AddDeviceAsync(User);
        (await _host.Client(User, kept).DeleteAsync($"/circle/devices/{revoked}")).Status.Should().Be(HttpStatusCode.NoContent);
        return revoked;
    }

    private static Task<Reply> SendAsync(ApiClient client, string method, string path) => method switch
    {
        "GET" => client.GetAsync(path),
        "DELETE" => client.DeleteAsync(path),
        "PUT" => client.PutAsync(path, new { }),
        _ when path.StartsWith("/circle", StringComparison.Ordinal) => client.PostAsync(path, new { }),
        _ => client.PostAsync(path, path.Contains("/blobs/") ? new { size = 100 } : Items.Push(Items.Write(Items.NewId(), null))),
    };
}
