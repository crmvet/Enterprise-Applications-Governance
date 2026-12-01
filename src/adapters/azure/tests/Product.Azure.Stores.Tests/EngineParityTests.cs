using System;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The same engine calls on the in-memory store and on a row store give the same answers and leave the same rows: every
// outcome, reason, row ID, write and payload, and the canonical dump of every committed row. The calls are the engine
// scenario (EngineScenario.cs), which covers the engine's store paths.
// In the Azure SQL collection for its Azure SQL case, whose seeded version must stay the one in force while it runs.
[Collection(SqlServerCollection.Name)]
public sealed class EngineParityTests
{
    [Fact]
    public void TheSameCallsGiveTheSameAnswersAndRowsInMemoryAndInSqlite()
    {
        using IStoreUnderTest memory = Stores.Create(StoreKind.InMemory);
        using IStoreUnderTest sqlite = Stores.Create(StoreKind.Sqlite);
        EngineScenario expected = EngineScenario.Run(memory, 1);
        EngineScenario actual = EngineScenario.Run(sqlite, 1);

        Assert.Equal(expected.Steps.Count, actual.Steps.Count);
        for (int i = 0; i < expected.Steps.Count; i++)
        {
            Assert.Equal(expected.Steps[i], actual.Steps[i]);
        }

        Assert.Equal(expected.Dump, actual.Dump);
        string dumpTo = Environment.GetEnvironmentVariable("PRODUCT_DUMP_STEPS") ?? string.Empty;
        if (dumpTo.Length > 0)
        {
            System.IO.File.WriteAllLines(dumpTo, actual.Steps);
        }
    }

    [Fact]
    public void TheBootstrapOfVersionOneWritesTheSameRowsInMemoryAndInSqlite()
    {
        using IStoreUnderTest memory = Stores.Create(StoreKind.InMemory);
        using IStoreUnderTest sqlite = Stores.Create(StoreKind.Sqlite);
        EngineScenario expected = EngineScenario.Bootstrap(memory);
        EngineScenario actual = EngineScenario.Bootstrap(sqlite);
        Assert.Equal(expected.Steps, actual.Steps);
        Assert.Equal(expected.Dump, actual.Dump);
        Assert.StartsWith("bootstrap: allowed", actual.Steps[1]);
    }

    // On the shared Azure SQL database row IDs are random and other runs leave rows, so this compares the outcome words
    // and reason codes with the in-memory run, not the IDs or the dump.
    [Fact]
    [Trait("Store", "SqlServer")]
    public void TheSameCallsGiveTheSameOutcomesOnAzureSql()
    {
        using IStoreUnderTest memory = Stores.Create(StoreKind.InMemory);
        EngineScenario expected = EngineScenario.Run(memory, 1);
        using IStoreUnderTest sql = Stores.Create(StoreKind.SqlServer);
        int version = 1000 + (Math.Abs(Guid.NewGuid().GetHashCode()) % 1_000_000) * 4;
        EngineScenario actual = EngineScenario.Run(sql, version);
        Assert.Equal(expected.Outcomes, actual.Outcomes);
    }
}
