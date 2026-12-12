using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The notice outbox in the row stores (wave 10, W10-03): the commit hook writes a row in the same database transaction
// as a notice Audit Entry (reminder-sent or flag-notice-sent; a rolled back or conflicting commit leaves nothing, and any
// other Audit Entry opens none), seeding never touches it, engine dumps leave it out, the runner's changes are compare and
// set on the row version, and a sent or skipped row never changes again. The same cases run on SQLite and, when
// PRODUCT_TEST_SQLSERVER is set, on Azure SQL.
public abstract class NoticeOutboxStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 6, 5, 0, DateTimeKind.Utc);

    protected abstract StoreKind Kind { get; }

    [Fact]
    public void ACommittedNoticeAuditEntryOpensItsRowInTheSameTransaction()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string reminder = Id();
        string flag = Id();
        string other = Id();

        using (IStoreTransaction tx = store.Records.Begin())
        {
            tx.Create("audit-entry", reminder, null, Notice("reminder-sent", Now));
            tx.Create("audit-entry", flag, null, Notice("flag-notice-sent", Now.AddSeconds(1)));
            tx.Create("audit-entry", other, null, Notice("due-state-refreshed", Now));
            Assert.Null(store.Store.GetNoticeItem(reminder));
            tx.Commit();
        }

        NoticeOutboxItem item = store.Store.GetNoticeItem(reminder)!;
        Assert.Equal(NoticeOutboxStates.Pending, item.State);
        Assert.Equal(Now, item.EnqueuedOnUtc);
        Assert.Equal(0, item.Attempts);
        Assert.Equal(1, item.RowVersion);
        Assert.Null(item.ClaimId);
        Assert.Null(item.SkipReason);
        Assert.Equal(NoticeOutboxStates.Pending, store.Store.GetNoticeItem(flag)!.State);
        Assert.Null(store.Store.GetNoticeItem(other));
        Assert.Equal(new[] { reminder, flag }, store.Store.ClaimableNoticeItems(Now.AddMinutes(1), 1000).Where(i => i.AuditEntryId == reminder || i.AuditEntryId == flag).Select(i => i.AuditEntryId));
        Assert.DoesNotContain("NoticeOutbox", store.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void ARolledBackOrConflictingCommitLeavesNoNoticeRow()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string discarded = Id();
        using (IStoreTransaction tx = store.Records.Begin())
        {
            tx.Create("audit-entry", discarded, null, Notice("reminder-sent", Now));
        }

        Assert.Null(store.Store.GetNoticeItem(discarded));

        // The notice and a portfolio change commit together. Another transaction changes the portfolio first, so the
        // commit conflicts: neither the Audit Entry nor its notice row is written.
        string portfolio = store.Seed("portfolio", "{\"level\":\"team\"}", Id());
        string conflicted = Id();
        using (IStoreTransaction first = store.Records.Begin())
        {
            first.Create("audit-entry", conflicted, null, Notice("reminder-sent", Now));
            first.Update("portfolio", portfolio, CanonicalJson.Parse("{\"level\":\"department\"}"));
            using (IStoreTransaction second = store.Records.Begin())
            {
                second.Update("portfolio", portfolio, CanonicalJson.Parse("{\"level\":\"division\"}"));
                second.Commit();
            }

            Assert.Throws<StoreConflictException>(() => first.Commit());
        }

        Assert.Null(store.Records.Get("audit-entry", conflicted));
        Assert.Null(store.Store.GetNoticeItem(conflicted));
    }

    [Fact]
    public void ClaimsSentReportsAndReleasesAreCompareAndSetOnTheRowVersion()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string entry = Id();
        Commit(store, tx => tx.Create("audit-entry", entry, null, Notice("reminder-sent", Now)));
        var runnerA = new NoticeOutbox(store.Store);
        var runnerB = new NoticeOutbox(store.Store);
        NoticeOutboxItem candidate = runnerA.Get(entry)!;

        // Two runner calls race for one candidate: one wins.
        NoticeOutboxItem? won = runnerA.TryClaim(candidate, "claim-a", Now, TimeSpan.FromMinutes(5), 3);
        Assert.NotNull(won);
        Assert.Null(runnerB.TryClaim(candidate, "claim-b", Now, TimeSpan.FromMinutes(5), 3));
        Assert.DoesNotContain(store.Store.ClaimableNoticeItems(Now.AddMinutes(4), 1000), i => i.AuditEntryId == entry);

        // The lease runs out: the row is claimable again, and the new claim counts the lapsed one as an attempt.
        NoticeOutboxItem lapsed = store.Store.ClaimableNoticeItems(Now.AddMinutes(5), 1000).Single(i => i.AuditEntryId == entry);
        NoticeOutboxItem? again = runnerB.TryClaim(lapsed, "claim-b", Now.AddMinutes(5), TimeSpan.FromMinutes(5), 3);
        Assert.Equal(1, again!.Attempts);
        Assert.Equal(ApprovalOutboxResultKind.StaleClaim, runnerA.MarkSent(entry, "claim-a", "run-1:0", "https://flows.example/run/1", Now).Kind);
        Assert.Equal(ApprovalOutboxResultKind.StaleClaim, runnerA.Release(entry, "claim-a", Now, 3).Kind);

        // A release: pending again with one more attempt; the third attempt makes it failed, and a failed row is never
        // claimed again.
        NoticeOutboxResult released = runnerB.Release(entry, "claim-b", Now.AddMinutes(6), 3);
        Assert.Equal(ApprovalOutboxResultKind.Done, released.Kind);
        Assert.Equal(NoticeOutboxStates.Pending, released.Item!.State);
        Assert.Equal(2, released.Item.Attempts);
        Assert.Null(released.Item.ClaimId);
        Assert.Equal(ApprovalOutboxResultKind.StaleClaim, runnerB.Release(entry, "claim-b", Now.AddMinutes(6), 3).Kind);
        NoticeOutboxItem last = runnerA.TryClaim(runnerA.Get(entry)!, "claim-c", Now.AddMinutes(7), TimeSpan.FromMinutes(5), 3)!;
        Assert.Equal(NoticeOutboxStates.Failed, runnerA.Release(entry, last.ClaimId!, Now.AddMinutes(8), 3).Item!.State);
        Assert.DoesNotContain(store.Store.ClaimableNoticeItems(Now.AddYears(1), 1000), i => i.AuditEntryId == entry);
        Assert.Equal(ApprovalOutboxResultKind.NotFound, runnerA.Release(Id(), "claim-c", Now, 3).Kind);
        Assert.Equal(ApprovalOutboxResultKind.NotFound, runnerA.MarkSent(Id(), "claim-c", "run-1:0", "https://flows.example/run/1", Now).Kind);

        // A row with a stale version is never written.
        NoticeOutboxItem stored = store.Store.GetNoticeItem(entry)!;
        Assert.False(store.Store.TrySetNoticeItem(new NoticeOutboxItem(entry, stored.EnqueuedOnUtc, NoticeOutboxStates.Pending, null, null, 0, null, null, null, Now, stored.RowVersion)));
        Assert.Equal(NoticeOutboxStates.Failed, store.Store.GetNoticeItem(entry)!.State);

        // A lease that runs out on the last attempt makes the row failed at the next claim, not claimed.
        string lapsing = Id();
        Commit(store, tx => tx.Create("audit-entry", lapsing, null, Notice("flag-notice-sent", Now)));
        var outbox = new NoticeOutbox(store.Store);
        outbox.TryClaim(outbox.Get(lapsing)!, "claim-1", Now, TimeSpan.FromMinutes(1), 2);
        outbox.TryClaim(outbox.Get(lapsing)!, "claim-2", Now.AddMinutes(1), TimeSpan.FromMinutes(1), 2);
        Assert.Null(outbox.TryClaim(outbox.Get(lapsing)!, "claim-3", Now.AddMinutes(2), TimeSpan.FromMinutes(1), 2));
        Assert.Equal(NoticeOutboxStates.Failed, outbox.Get(lapsing)!.State);
        Assert.Equal(2, outbox.Get(lapsing)!.Attempts);
    }

    [Fact]
    public void ASentOrSkippedRowIsSettledAndNeverChangesAgain()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string sentEntry = Id();
        string skippedEntry = Id();
        Commit(store, tx =>
        {
            tx.Create("audit-entry", sentEntry, null, Notice("reminder-sent", Now));
            tx.Create("audit-entry", skippedEntry, null, Notice("reminder-sent", Now));
        });
        var outbox = new NoticeOutbox(store.Store);

        // Sent: the same report again is a no-op, another message for the same claim is a stale claim, and a release
        // after it is a stale claim too.
        NoticeOutboxItem claimed = outbox.TryClaim(outbox.Get(sentEntry)!, "claim-a", Now, TimeSpan.FromMinutes(5), 3)!;
        NoticeOutboxResult sent = outbox.MarkSent(sentEntry, claimed.ClaimId!, "run-7:0", "https://flows.example/run/7", Now.AddMinutes(1));
        Assert.Equal(ApprovalOutboxResultKind.Done, sent.Kind);
        Assert.Equal(NoticeOutboxStates.Sent, sent.Item!.State);
        Assert.Equal("run-7:0", sent.Item.MessageRef);
        Assert.Equal("https://flows.example/run/7", sent.Item.RunnerRunUrl);
        Assert.Equal(ApprovalOutboxResultKind.Repeated, outbox.MarkSent(sentEntry, claimed.ClaimId!, "run-7:0", "https://flows.example/run/7", Now.AddMinutes(2)).Kind);
        Assert.Equal(ApprovalOutboxResultKind.StaleClaim, outbox.MarkSent(sentEntry, claimed.ClaimId!, "run-8:0", "https://flows.example/run/7", Now.AddMinutes(2)).Kind);
        Assert.Equal(ApprovalOutboxResultKind.StaleClaim, outbox.Release(sentEntry, claimed.ClaimId!, Now.AddMinutes(2), 3).Kind);
        Assert.False(outbox.Skip(sentEntry, NoticeSkipReasons.NoRecipient, Now.AddMinutes(2)));
        Assert.Equal(NoticeOutboxStates.Sent, outbox.Get(sentEntry)!.State);

        // Skipped: with its reason, and no claim or message.
        Assert.True(outbox.Skip(skippedEntry, NoticeSkipReasons.NoRecipient, Now));
        NoticeOutboxItem skipped = outbox.Get(skippedEntry)!;
        Assert.Equal(NoticeOutboxStates.Skipped, skipped.State);
        Assert.Equal(NoticeSkipReasons.NoRecipient, skipped.SkipReason);
        Assert.Equal(2, skipped.RowVersion);
        Assert.False(outbox.Skip(skippedEntry, NoticeSkipReasons.NoSubject, Now.AddMinutes(1)));
        Assert.Equal(NoticeSkipReasons.NoRecipient, outbox.Get(skippedEntry)!.SkipReason);
        Assert.False(outbox.Skip(Id(), NoticeSkipReasons.NoSubject, Now));

        // A claim's skip is a compare and set on the row it read: a row another call leased meanwhile stays leased.
        string raced = Id();
        Commit(store, tx => tx.Create("audit-entry", raced, null, Notice("reminder-sent", Now)));
        NoticeOutboxItem read = outbox.Get(raced)!;
        Assert.NotNull(outbox.TryClaim(read, "claim-other", Now, TimeSpan.FromMinutes(5), 3));
        Assert.False(outbox.Skip(read, NoticeSkipReasons.DemoCap, Now));
        Assert.Equal(NoticeOutboxStates.Claimed, outbox.Get(raced)!.State);
        Assert.True(outbox.Skip(outbox.Get(raced)!, NoticeSkipReasons.DemoCap, Now));
        Assert.Equal(NoticeSkipReasons.DemoCap, outbox.Get(raced)!.SkipReason);
        Assert.False(outbox.Skip(outbox.Get(raced)!, NoticeSkipReasons.DemoCap, Now));

        // The store itself keeps a settled row: even a compare and set on its current version is refused.
        foreach (string id in new[] { sentEntry, skippedEntry })
        {
            NoticeOutboxItem settled = store.Store.GetNoticeItem(id)!;
            Assert.False(store.Store.TrySetNoticeItem(settled.Next(NoticeOutboxStates.Pending, Now, null, null, 0, null, null)));
            Assert.Equal(settled.State, store.Store.GetNoticeItem(id)!.State);
            Assert.Equal(settled.RowVersion, store.Store.GetNoticeItem(id)!.RowVersion);
            Assert.DoesNotContain(store.Store.ClaimableNoticeItems(Now.AddYears(1), 1000), i => i.AuditEntryId == id);
        }
    }

    [Fact]
    public void TheCountsComeFromEveryRowByState()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        IReadOnlyDictionary<string, int> before = store.Store.NoticeCounts();
        string[] ids = { Id(), Id(), Id(), Id() };
        Commit(store, tx =>
        {
            foreach (string id in ids)
            {
                tx.Create("audit-entry", id, null, Notice("reminder-sent", Now));
            }
        });
        var outbox = new NoticeOutbox(store.Store);
        NoticeOutboxItem claimed = outbox.TryClaim(outbox.Get(ids[0])!, "claim-a", Now, TimeSpan.FromMinutes(5), 3)!;
        outbox.MarkSent(ids[0], claimed.ClaimId!, "run-1:0", "https://flows.example/run/1", Now);
        outbox.Skip(ids[1], NoticeSkipReasons.NoRecipient, Now);
        outbox.TryClaim(outbox.Get(ids[2])!, "claim-c", Now, TimeSpan.FromMinutes(5), 3);

        IReadOnlyDictionary<string, int> after = store.Store.NoticeCounts();
        int Grew(string state) => (after.TryGetValue(state, out int n) ? n : 0) - (before.TryGetValue(state, out int m) ? m : 0);
        Assert.Equal(1, Grew(NoticeOutboxStates.Sent));
        Assert.Equal(1, Grew(NoticeOutboxStates.Skipped));
        Assert.Equal(1, Grew(NoticeOutboxStates.Claimed));
        Assert.Equal(1, Grew(NoticeOutboxStates.Pending));
        Assert.Equal(0, Grew(NoticeOutboxStates.Failed));
        Assert.All(after.Keys, k => Assert.Contains(k, NoticeOutboxStates.All));
    }

    [Fact]
    public void SeedingNeverTouchesTheNoticeOutbox()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string entry = store.Seed("audit-entry", CanonicalJson.Write(Notice("reminder-sent", Now), CanonicalProfile.Request), Id());
        Assert.Null(store.Store.GetNoticeItem(entry));
    }

    [Fact]
    public void NoticeRowsHoldOnlyIdsStatesTimesAndAClosedReason()
    {
        Assert.Equal(new[] { "pending", "claimed", "sent", "failed", "skipped" }, NoticeOutboxStates.All);
        Assert.Equal(new[] { "no-recipient", "no-subject", "no-persona", "before-presenter", "demo-cap" }, NoticeSkipReasons.All);
        Assert.True(NoticeOutboxStates.IsSettled(NoticeOutboxStates.Sent));
        Assert.True(NoticeOutboxStates.IsSettled(NoticeOutboxStates.Skipped));
        Assert.False(NoticeOutboxStates.IsSettled(NoticeOutboxStates.Failed));
        Assert.Throws<ArgumentException>(() => new NoticeOutboxItem(Id(), Now, "delivered", null, null, 0, null, null, null, Now, 1));
        Assert.Throws<ArgumentException>(() => new NoticeOutboxItem(Id(), Now, NoticeOutboxStates.Skipped, null, null, 0, null, null, "nobody home", Now, 1));
        Assert.Throws<ArgumentException>(() => new NoticeOutboxItem(string.Empty, Now, NoticeOutboxStates.Pending, null, null, 0, null, null, null, Now, 1));
        Assert.Throws<ArgumentException>(() => new NoticeOutbox(new FakeStore()).Skip(Id(), "nobody home", Now));

        // The hook reads only inserted notice Audit Entries, at their Occurred On.
        EntityInfo audit = EntityCatalog.Embedded.Get("audit-entry");
        string id = Id();
        IReadOnlyList<NoticeOutboxWrite> writes = NoticeOutboxHook.Plan(new[]
        {
            RowChange.Insert(audit, id, null, Notice("flag-notice-sent", Now)),
            RowChange.Insert(audit, Id(), null, Notice("composed-call", Now)),
            RowChange.Insert(EntityCatalog.Embedded.Get("portfolio"), Id(), null, Notice("reminder-sent", Now)),
        }, Now.AddDays(1));
        NoticeOutboxWrite write = Assert.Single(writes);
        Assert.Equal(id, write.AuditEntryId);
        Assert.Equal(Now, write.EnqueuedOnUtc);
    }

    private protected RowStoreUnderTest Create()
    {
        return Kind == StoreKind.Sqlite ? Stores.NewSqlite() : Stores.NewSqlServer();
    }

    protected static string Id()
    {
        return Guid.NewGuid().ToString("D");
    }

    // A notice Audit Entry as the due-state refresh writes it (EngineRuntime.DueStates, NoticeJson): IDs and keys only.
    protected static JsonTreeNode Notice(string operation, DateTime occurredOn)
    {
        return CanonicalJson.Parse("{\"entityName\":\"Review\",\"rowId\":\"" + Id() + "\",\"operation\":\"" + operation + "\",\"changedValuesJson\":{\"notice\":\"remind\",\"subjectKind\":\"review\","
            + "\"entity\":\"review\",\"rowId\":\"" + Id() + "\",\"escalated\":false,\"channelKey\":\"teams\",\"to\":{\"principalIds\":[],\"roleKeys\":[\"platform-admin\"],\"toDeputies\":false},"
            + "\"trigger\":\"timer\"},\"actor\":\"engine\",\"actorKind\":\"engine\",\"occurredOn\":\"" + CanonicalJson.FormatUtc(occurredOn) + "\",\"correlationId\":\"req-notice\"}");
    }

    private protected static void Commit(RowStoreUnderTest store, Action<IStoreTransaction> write)
    {
        using IStoreTransaction tx = store.Records.Begin();
        write(tx);
        tx.Commit();
    }

    // A store with no rows, for the argument checks.
    private sealed class FakeStore : INoticeOutboxStore
    {
        public NoticeOutboxItem? GetNoticeItem(string auditEntryId) => null;

        public IReadOnlyList<NoticeOutboxItem> ClaimableNoticeItems(DateTime nowUtc, int limit) => Array.Empty<NoticeOutboxItem>();

        public IReadOnlyList<NoticeOutboxItem> NoticeItems(int limit) => Array.Empty<NoticeOutboxItem>();

        public DateTime? EarliestNoticeLeaseEnd() => null;

        public IReadOnlyDictionary<string, int> NoticeCounts() => new Dictionary<string, int>();

        public bool TrySetNoticeItem(NoticeOutboxItem next) => false;
    }
}

public sealed class SqliteNoticeOutboxTests : NoticeOutboxStoreTests
{
    protected override StoreKind Kind => StoreKind.Sqlite;

    [Fact]
    public void TheNoticeOutboxSurvivesAReopenAndAFileOfVersionSixGetsTheTableOnFirstUse()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            string entry = Id();
            using (RowStoreUnderTest store = Stores.NewSqlite(file))
            using (TestCaller.Enter())
            {
                Commit(store, tx => tx.Create("audit-entry", entry, null, Notice("reminder-sent", new DateTime(2026, 12, 10, 6, 5, 0, DateTimeKind.Utc))));
            }

            SqliteConnection.ClearAllPools();
            using (RowStoreUnderTest reopened = Stores.NewSqlite(file))
            {
                Assert.Equal(NoticeOutboxStates.Pending, reopened.Store.GetNoticeItem(entry)!.State);
            }

            // A file of version 6 has no notice outbox: the store adds it on first use, empty, and records version 7.
            // The notices the file recorded before stay recorded only.
            SqliteConnection.ClearAllPools();
            using (var connection = new SqliteConnection("Data Source=" + file))
            {
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "DROP TABLE \"NoticeOutbox\"; DELETE FROM \"SchemaVersion\"; INSERT INTO \"SchemaVersion\" (\"Version\", \"AppliedOn\") VALUES (6, '2026-12-08T09:00:00.000Z');";
                command.ExecuteNonQuery();
            }

            SqliteConnection.ClearAllPools();
            using (RowStoreUnderTest upgraded = Stores.NewSqlite(file))
            {
                Assert.False(upgraded.Store.CanConnect());
                Assert.Null(upgraded.Store.GetNoticeItem(entry));
                Assert.Empty(upgraded.Store.NoticeCounts());
                Assert.True(upgraded.Store.CanConnect());
                Assert.NotNull(upgraded.Records.Get("audit-entry", entry));
            }

            SqliteConnection.ClearAllPools();
            using (var connection = new SqliteConnection("Data Source=" + file))
            {
                connection.Open();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "SELECT MAX(\"Version\") FROM \"SchemaVersion\"";
                Assert.Equal(7L, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }
}

// Skipped unless PRODUCT_TEST_SQLSERVER is set. In the one Azure SQL collection, so its cases never run beside another
// class's on the shared database.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class SqlServerNoticeOutboxTests : NoticeOutboxStoreTests
{
    protected override StoreKind Kind => StoreKind.SqlServer;
}
