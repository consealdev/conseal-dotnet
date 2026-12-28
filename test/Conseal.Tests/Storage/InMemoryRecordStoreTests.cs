using Conseal.Storage;
using Conseal.Storage.InMemory;

namespace Conseal.Tests.Storage;

public sealed class InMemoryRecordStoreTests : RecordStoreContractTests
{
    private protected override Task<IConsealSyncRecordStore> CreateStoreAsync() =>
        Task.FromResult<IConsealSyncRecordStore>(new InMemoryRecordStore(Time));
}
