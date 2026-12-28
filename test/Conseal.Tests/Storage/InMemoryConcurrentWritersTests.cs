using Conseal.Tests.TestSupport;

namespace Conseal.Tests.Storage;

public sealed class InMemoryConcurrentWritersTests : ConcurrentWritersTests
{
    private protected override Task<TestHost> StartHostAsync() => TestHost.StartAsync();
}
