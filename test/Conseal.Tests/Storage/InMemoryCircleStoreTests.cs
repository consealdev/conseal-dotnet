using Conseal.Storage;
using Conseal.Storage.InMemory;

namespace Conseal.Tests.Storage;

public sealed class InMemoryCircleStoreTests : CircleStoreContractTests
{
    protected override Task<IConsealCircleStore> CreateStoreAsync() => Task.FromResult<IConsealCircleStore>(new InMemoryCircleStore());
}
