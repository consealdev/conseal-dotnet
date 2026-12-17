using ConsealDev.Conseal.Tests.TestSupport;

namespace ConsealDev.Conseal.Tests.Endpoints;

public sealed class InMemoryRotationProofTests : RotationProofTests
{
    private protected override Task<TestHost> StartHostAsync() => TestHost.StartAsync();
}
