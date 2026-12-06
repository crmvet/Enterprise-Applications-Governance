using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// The daily State Snapshot (O28; wave 8, W8-01-3): only the engine records it, as its own nested write with an Audit
// Entry; a second run on the same UTC day writes nothing; two runs racing on one day leave one row, and the loser reads
// it as already taken.
public sealed class StateSnapshotTests
{
    private static JsonTreeNode Figures(string day, int registered = 1)
    {
        return CanonicalJson.Parse("{\"snapshotDay\":\"" + day + "\",\"takenOn\":\"" + day + "T09:00:00Z\",\"trigger\":\"timer\",\"figuresVersion\":1,"
            + "\"registeredApplications\":" + registered + ",\"ownerCoverage\":{\"covered\":1,\"all\":" + registered + "},\"documentsCurrent\":{\"current\":0,\"all\":2},"
            + "\"shareRegistered\":null,\"reviewsOpen\":0,\"reviewsOverdue\":0,\"approvalsOpen\":0,\"approvalsOverdue\":0,\"aiDraftsWaiting\":0,"
            + "\"byTierStage\":[{\"tier\":\"tier-2\",\"stage\":\"production\",\"count\":" + registered + "}],\"byPortfolio\":[]}");
    }

    [Fact]
    public void TheEngineRecordsTheDaysSnapshotOnceAndARerunWritesNothing()
    {
        Harness h = Harness.Create();

        RuntimeOutcome first = Harness.Ok(h.Runtime.RecordStateSnapshot(CallerIdentity.Engine(), Figures("2026-11-22")));
        Assert.True(RuntimeJsonTestHelpers.Flag(first.Payload!, "taken"));
        StoredRow row = Assert.Single(h.Store.Rows("state-snapshot"));
        Assert.Equal("state-snapshot:2026-11-22", row.Key);
        Assert.Equal("state-snapshot:2026-11-22", row.Text("key"));
        Assert.Equal("2026-11-22", row.Text("snapshotDay"));
        Assert.Equal(1, row.Number("configurationVersion"));
        Assert.Equal(1, row.Number("registeredApplications"));
        Assert.Equal("engine", row.Text("performedByActorKind"));
        Assert.Equal(EngineKeys.EnginePrincipalId, row.Text("performedByPrincipal"));
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.StateSnapshotTakenOperation);
        Assert.Equal(row.Id, audit.Text("rowId"));
        Assert.Equal("engine", audit.Text("actorKind"));

        // A rerun on the same UTC day finds the day's row and writes nothing, even with other figures.
        int audits = h.Store.Rows("audit-entry").Count;
        RuntimeOutcome again = Harness.Ok(h.Runtime.RecordStateSnapshot(CallerIdentity.Engine(), Figures("2026-11-22", registered: 5)));
        Assert.False(RuntimeJsonTestHelpers.Flag(again.Payload!, "taken"));
        Assert.Equal(row.Id, RuntimeJsonTestHelpers.Text(again.Payload!, "rowId"));
        Assert.Equal(1, Assert.Single(h.Store.Rows("state-snapshot")).Number("registeredApplications"));
        Assert.Equal(audits, h.Store.Rows("audit-entry").Count);

        // The next day has its own row.
        h.Clock.Advance(TimeSpan.FromDays(1));
        Harness.Ok(h.Runtime.RecordStateSnapshot(CallerIdentity.Engine(), Figures("2026-11-23")));
        Assert.Equal(new[] { "2026-11-22", "2026-11-23" }, h.Store.Rows("state-snapshot").Select(r => r.Text("snapshotDay")).OrderBy(d => d, StringComparer.Ordinal));
    }

    // A person, an AI client and a pipeline never record a snapshot: a figure anyone could write would make the trend a
    // claim, not a record (snapshot.engine-only). Nothing is written.
    [Fact]
    public void OnlyTheEngineRecordsASnapshot()
    {
        Harness h = Harness.Create();
        foreach (CallerIdentity caller in new[] { Harness.PersonTwo, Harness.AiClientOf1, Harness.BuildPipeline })
        {
            RuntimeOutcome refused = h.Runtime.RecordStateSnapshot(caller, Figures("2026-11-22"));
            Assert.False(refused.Succeeded);
        }

        Assert.Contains(h.Runtime.RecordStateSnapshot(Harness.PersonTwo, Figures("2026-11-22")).Reasons, r => r.Code == ReasonCodes.SnapshotEngineOnly && r.Severity == ReasonSeverity.Error);
        Assert.Empty(h.Store.Rows("state-snapshot"));
    }

    // Two daily checks racing on one day (critique fix 1): both find no row, and the other one commits first. This run's
    // commit meets the unique Snapshot Day, the call's one retry finds the other's row, and the run reads as already
    // taken, never as a failure. One row stays.
    [Fact]
    public void ARacingSecondWriteReadsAsAlreadyTaken()
    {
        Harness h = Harness.Create();
        var racing = new RacingStore(h.Store, () => h.Store.Seed("state-snapshot", CanonicalJson.Write(Figures("2026-11-22", registered: 7), CanonicalProfile.Request)));
        var runtime = new EngineRuntime(racing, h.Store, Harness.Catalog, clock: h.Clock);

        RuntimeOutcome outcome = Harness.Ok(runtime.RecordStateSnapshot(CallerIdentity.Engine(), Figures("2026-11-22")));

        Assert.True(racing.Raced);
        Assert.False(RuntimeJsonTestHelpers.Flag(outcome.Payload!, "taken"));
        StoredRow row = Assert.Single(h.Store.Rows("state-snapshot"));
        Assert.Equal(7, row.Number("registeredApplications"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.StateSnapshotTakenOperation);
    }

    // A store whose first commit finds that another run committed first: it seeds the other run's row, then commits, so the
    // in-memory store refuses the second row with the same Snapshot Day.
    private sealed class RacingStore : IRecordStore
    {
        private readonly InMemoryStore _inner;
        private readonly Action _other;

        public RacingStore(InMemoryStore inner, Action other)
        {
            _inner = inner;
            _other = other;
        }

        public bool Raced { get; private set; }

        public string StoreId => _inner.StoreId;

        public StoredRow? Get(string entity, string id) => _inner.Get(entity, id);

        public StoredRow? GetByKey(string entity, string key) => _inner.GetByKey(entity, key);

        public IReadOnlyList<StoredRow> Query(RowQuery query) => _inner.Query(query);

        public IStoreTransaction Begin() => new Transaction(this, _inner.Begin());

        private sealed class Transaction : IStoreTransaction
        {
            private readonly RacingStore _store;
            private readonly IStoreTransaction _inner;

            public Transaction(RacingStore store, IStoreTransaction inner)
            {
                _store = store;
                _inner = inner;
            }

            public StoredRow? Get(string entity, string id) => _inner.Get(entity, id);

            public StoredRow? GetByKey(string entity, string key) => _inner.GetByKey(entity, key);

            public IReadOnlyList<StoredRow> Query(RowQuery query) => _inner.Query(query);

            public string NewId(string entity) => _inner.NewId(entity);

            public long NextRecordNumber(string entity, string prefix) => _inner.NextRecordNumber(entity, prefix);

            public void Create(string entity, string id, string? key, JsonTreeNode columns) => _inner.Create(entity, id, key, columns);

            public void Update(string entity, string id, JsonTreeNode columns) => _inner.Update(entity, id, columns);

            public void Delete(string entity, string id) => _inner.Delete(entity, id);

            public void Commit()
            {
                if (!_store.Raced)
                {
                    _store.Raced = true;
                    _store._other();
                }

                _inner.Commit();
            }

            public void Dispose() => _inner.Dispose();
        }
    }
}
