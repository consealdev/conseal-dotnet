using Amazon.DynamoDBv2.Model;
using ConsealDev.Conseal.Storage;
using ConsealDev.Conseal.Storage.Dynamo;
using ConsealDev.Conseal.Tests.TestSupport;
using FluentAssertions;

namespace ConsealDev.Conseal.Tests.Storage;

public sealed class DynamoCircleStoreTests : CircleStoreContractTests, IAsyncDisposable
{
    private readonly DynamoTables _tables = new();

    public ValueTask DisposeAsync() => _tables.DisposeAsync();

    [Fact]
    public async Task A_circle_item_without_a_generation_is_generation_0_and_rotates_to_1()
    {
        var store = await CreateStoreAsync();
        var (userId, deviceId, other) = ("user-1", Items.NewId(), Items.NewId());
        await PutAsync(Item(userId, "circle", ("commitment", "b2xk"), ("rotationVerifier", "b2xkdmVyaWZpZXI="), ("activeDevices", 2)));
        await PutAsync(Item(userId, $"device#{deviceId}", ("deviceId", deviceId), ("wrappedAek", """{"wrappedKey":"AAAA","salt":"AAAA"}"""), ("registeredAt", "2026-10-14T12:00:00.0000000Z")));
        await PutAsync(Item(userId, $"device#{other}", ("deviceId", other), ("wrappedAek", """{"wrappedKey":"AAAA","salt":"AAAA"}"""), ("registeredAt", "2026-10-14T12:00:00.0000000Z")));

        var before = await store.GetCircleAsync(userId, default);
        var history = await store.GetHistoryAsync(userId, default);
        var rotated = await store.RotateCircleAsync(userId, new CircleRotation(1, "bmV3", "bmV3dmVyaWZpZXI=", """{"ciphertext":"AAAA","iv":"AAAA"}""", deviceId, """{"wrappedKey":"BBBB","salt":"BBBB"}""", null, DateTimeOffset.UtcNow), default);

        before.Should().Be(new StoredCircle("b2xk", 0, "b2xkdmVyaWZpZXI="));
        history.Should().Be(new CircleHistory(0, null));
        rotated.Should().BeEquivalentTo(new CircleRotationResult(CircleRotationOutcome.Rotated, [other]));
        (await store.GetCircleAsync(userId, default)).Should().Be(new StoredCircle("bmV3", 1, "bmV3dmVyaWZpZXI="));
        (await store.RotateCircleAsync(userId, new CircleRotation(1, "bmV3", "bmV3dmVyaWZpZXI=", "{}", deviceId, "{}", null, DateTimeOffset.UtcNow), default))
            .Outcome.Should().Be(CircleRotationOutcome.StaleGeneration);
    }

    protected override async Task<IConsealCircleStore> CreateStoreAsync()
    {
        await _tables.CreateAsync();
        return new DynamoCircleStore(_tables.Client, _tables.StoreOptions);
    }

    private Task PutAsync(Dictionary<string, AttributeValue> item) =>
        _tables.Client.PutItemAsync(new PutItemRequest { TableName = ConsealSyncDynamoTables.CircleTableName(_tables.Prefix), Item = item });

    private static Dictionary<string, AttributeValue> Item(string userId, string sortKey, params (string Name, object Value)[] attributes)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["pk"] = new() { S = userId },
            ["sk"] = new() { S = sortKey },
        };
        foreach (var (name, value) in attributes)
        {
            item[name] = value is int number ? new AttributeValue { N = number.ToString() } : new AttributeValue { S = (string)value };
        }
        return item;
    }
}
