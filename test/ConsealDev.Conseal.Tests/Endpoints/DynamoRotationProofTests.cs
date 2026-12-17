using ConsealDev.Conseal.Tests.TestSupport;

namespace ConsealDev.Conseal.Tests.Endpoints;

public sealed class DynamoRotationProofTests : RotationProofTests, IAsyncDisposable
{
    private readonly DynamoTables _tables = new();

    public ValueTask DisposeAsync() => _tables.DisposeAsync();

    private protected override async Task<TestHost> StartHostAsync()
    {
        await _tables.CreateAsync();
        return await TestHost.StartAsync(stores: _tables.Register);
    }
}
