using Conseal.Tests.TestSupport;

namespace Conseal.Tests.Endpoints;

public sealed class InMemoryRotationProofTests : RotationProofTests
{
    private protected override Task<TestHost> StartHostAsync() => TestHost.StartAsync();
}
