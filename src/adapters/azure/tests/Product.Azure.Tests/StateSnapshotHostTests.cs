using System;
using System.Linq;
using System.Threading.Tasks;
using Product.Azure.Host;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend.InProcess;
using Xunit;

namespace Product.Azure.Tests;

// Wave 8 (W8-01-3 and W8-01-5): the host's daily check takes the day's State Snapshot right after the due-state refresh,
// as the engine, on the timer and on the local server's command alike, once a day; and the host requires the schema of
// migration 0012, which creates its table.
public sealed class StateSnapshotHostTests
{
    [Fact]
    public async Task TheTimerRunTakesTheDaysSnapshotOnceAsTheEngine()
    {
        var settings = new HostSettings();
        settings.Settings[ProductDueStateRefreshOptions.SectionName + ":HourUtc"] = "2";
        await using ProductTestHost host = ProductTestHost.Start(settings);
        DueStateRefreshRunner runner = host.Get<DueStateRefreshRunner>();
        IRecordStore records = host.Get<IRecordStore>();

        RuntimeOutcome? run = runner.RunIfDue(new DateTime(2026, 11, 24, 2, 5, 0, DateTimeKind.Utc));
        Assert.True(run!.Succeeded, run.ToString() + host.Logs);
        StoredRow snapshot = Assert.Single(records.Query(RowQuery.For("state-snapshot")));
        Assert.Equal("timer", snapshot.Text("trigger"));
        Assert.Equal("engine", snapshot.Text("performedByActorKind"));
        Assert.Equal(EngineKeys.EnginePrincipalId, snapshot.Text("performedByPrincipal"));
        Assert.Equal(EngineRuntime.StateSnapshotKey(snapshot.Text("snapshotDay")!), snapshot.Key);
        Assert.Contains(records.Query(RowQuery.For("audit-entry")), a => a.Text("operation") == EngineRuntime.StateSnapshotTakenOperation && a.Text("rowId") == snapshot.Id);

        // The command on the same UTC day runs the refresh again and adds no snapshot; a dry run takes none either.
        RuntimeOutcome command = DueStateRefreshRunner.RunOnce(host.Get<EngineRuntime>(), DueStateRefreshRequest.CommandTrigger, dryRun: false, DueStateRefreshRequest.DefaultMaxItems, null, host.Get<InProcessBackend>());
        Assert.True(command.Succeeded, command.ToString() + host.Logs);
        runner.Run(DueStateRefreshRequest.TimerTrigger, dryRun: true);
        Assert.Single(records.Query(RowQuery.For("state-snapshot")));
    }

    [Fact]
    public void TheHostRequiresSchemaVersion15()
    {
        // Wave 9 (W9-04-11): 0013 follows; wave 10 (W10-06): 0014 holds one open fix request per item; wave 10 (W10-03):
        // 0015 creates the notice outbox, so the host requires schema version 15. 0012 still creates the snapshot table.
        Assert.Equal(15, Product.Azure.Stores.SqlServer.SqlServerMigrations.RequiredVersion);
        Assert.Equal("0015-notice-outbox.sql", Product.Azure.Stores.SqlServer.SqlServerMigrations.All.Last().Name);
        Assert.Contains(Product.Azure.Stores.SqlServer.SqlServerMigrations.All, m => m.Name == "0012-state-snapshot.sql");
    }
}
