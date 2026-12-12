using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The work signals in the row stores (demo idle cost, 2026-12-11): the store raises the approval signal after a commit
// that opens an approval outbox row, the notice signal after one that opens a notice outbox row, both after an activation,
// and the signal of an outbox whose row a release or a retry puts back to pending. Each raise comes after the commit, so
// a poll that sees the raise also sees the row; a commit with no new row raises nothing; a raise that throws never fails
// the commit. The earliest lease end of each outbox is the work signal's wake time. The same cases run on SQLite and,
// when PRODUCT_TEST_SQLSERVER is set, on Azure SQL.
public abstract class WorkSignalStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);

    protected abstract StoreKind Kind { get; }

    [Fact]
    public void ACommitThatOpensAnOutboxRowRaisesItsSignalAfterTheCommit()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        var signal = new WatchingSignal();
        store.Store.UseWorkSignal(signal);
        string record = Id();

        // At the raise, the row is committed: a poll that reads the raise reads the row too.
        signal.OnRaise = kind => Assert.NotNull(store.Store.GetOutboxItem(record));
        Commit(store, tx => tx.Create("approval-record", record, null, Pending(Id(), Now)));
        Assert.Equal(new[] { WorkSignalKind.Approval }, signal.Raised);

        string entry = Id();
        signal.OnRaise = kind => Assert.NotNull(store.Store.GetNoticeItem(entry));
        Commit(store, tx => tx.Create("audit-entry", entry, null, Notice("reminder-sent", Now)));
        Assert.Equal(new[] { WorkSignalKind.Approval, WorkSignalKind.Notice }, signal.Raised);
    }

    [Fact]
    public void ACommitWithNoNewOutboxRowRaisesNothing()
    {
        using RowStoreUnderTest store = Create();
        var signal = new WatchingSignal();
        string record = Id();
        using (TestCaller.Enter())
        {
            Commit(store, tx => tx.Create("approval-record", record, null, Pending(Id(), Now)));
            store.Store.UseWorkSignal(signal);

            // A portfolio change, and an Audit Entry that is no notice.
            string portfolio = store.Seed("portfolio", "{\"level\":\"team\"}", Id());
            Commit(store, tx => tx.Update("portfolio", portfolio, CanonicalJson.Parse("{\"level\":\"department\"}")));
            Commit(store, tx => tx.Create("audit-entry", Id(), null, Notice("record-updated", Now)));
        }

        // A final outcome settles the row: no card to send, so no raise.
        using (TestCaller.Enter(ActorKindMeaning.ApprovalRunner))
        {
            Commit(store, tx => tx.Update("approval-record", record, CanonicalJson.Parse("{\"outcome\":\"approval-approved\",\"outcomeMeaning\":\"approved\"}")));
        }

        Assert.Empty(signal.Raised);
    }

    [Fact]
    public void AReleaseOrARetryBackToPendingRaisesTheSignalAndAClaimDoesNot()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string record = Id();
        string entry = Id();
        Commit(store, tx => tx.Create("approval-record", record, null, Pending(Id(), Now)));
        Commit(store, tx => tx.Create("audit-entry", entry, null, Notice("flag-notice-sent", Now)));
        var signal = new WatchingSignal();
        store.Store.UseWorkSignal(signal);

        var approvals = new ApprovalOutbox(store.Store);
        ApprovalOutboxItem claimed = approvals.TryClaim(approvals.Get(record)!, "claim-1", Now, TimeSpan.FromMinutes(15), 3)!;
        var notices = new NoticeOutbox(store.Store);
        NoticeOutboxItem leased = notices.TryClaim(notices.Get(entry)!, "claim-2", Now, TimeSpan.FromMinutes(15), 3)!;
        Assert.Empty(signal.Raised);

        Assert.Equal(ApprovalOutboxResultKind.Done, approvals.Release(record, claimed.ClaimId!, Now, 3).Kind);
        Assert.Equal(new[] { WorkSignalKind.Approval }, signal.Raised);
        Assert.Equal(ApprovalOutboxResultKind.Done, notices.Release(entry, leased.ClaimId!, Now, 3).Kind);
        Assert.Equal(new[] { WorkSignalKind.Approval, WorkSignalKind.Notice }, signal.Raised);

        // An admin's retry of a sent card puts it back to pending too.
        ApprovalOutboxItem again = approvals.TryClaim(approvals.Get(record)!, "claim-3", Now, TimeSpan.FromMinutes(15), 3)!;
        Assert.Equal(ApprovalOutboxResultKind.Done, approvals.MarkSent(record, again.ClaimId!, "card-1", "https://flows.example/run/1", Now).Kind);
        Assert.Equal(2, signal.Raised.Count);
        Assert.Equal(ApprovalOutboxResultKind.Done, approvals.Retry(record, Now.AddDays(2), Now.AddDays(1)).Kind);
        Assert.Equal(new[] { WorkSignalKind.Approval, WorkSignalKind.Notice, WorkSignalKind.Approval }, signal.Raised);
    }

    [Fact]
    public void ARaiseThatThrowsNeverFailsTheCommit()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        store.Store.UseWorkSignal(new WatchingSignal { OnRaise = _ => throw new InvalidOperationException("The signal's storage is down.") });
        string record = Id();
        Commit(store, tx => tx.Create("approval-record", record, null, Pending(Id(), Now)));
        Assert.Equal(ApprovalOutboxStates.Pending, store.Store.GetOutboxItem(record)!.State);
    }

    [Fact]
    public void TheEarliestLeaseEndIsTheSmallestClaimedUntilOfAClaimedRow()
    {
        using RowStoreUnderTest store = Create();
        using IDisposable caller = TestCaller.Enter();
        string first = Id();
        string second = Id();
        string entry = Id();
        Commit(store, tx =>
        {
            tx.Create("approval-record", first, null, Pending(Id(), Now));
            tx.Create("approval-record", second, null, Pending(Id(), Now));
            tx.Create("audit-entry", entry, null, Notice("reminder-sent", Now));
        });

        // Leases far ahead of every other test's rows on a shared database, so the order is this test's own.
        DateTime soon = Now.AddYears(50);
        var approvals = new ApprovalOutbox(store.Store);
        ApprovalOutboxItem late = approvals.TryClaim(approvals.Get(second)!, "claim-late", soon, TimeSpan.FromMinutes(30), 3)!;
        ApprovalOutboxItem early = approvals.TryClaim(approvals.Get(first)!, "claim-early", soon, TimeSpan.FromMinutes(10), 3)!;
        DateTime? earliest = store.Store.EarliestOutboxLeaseEnd();
        Assert.NotNull(earliest);
        Assert.True(earliest!.Value <= early.ClaimedUntilUtc!.Value);
        if (Kind == StoreKind.Sqlite)
        {
            Assert.Equal(early.ClaimedUntilUtc, earliest);
            Assert.Null(store.Store.EarliestNoticeLeaseEnd());
        }

        // A sent row's lease no longer counts: its card is out.
        Assert.Equal(ApprovalOutboxResultKind.Done, approvals.MarkSent(first, early.ClaimId!, "card-1", "https://flows.example/run/1", soon).Kind);
        if (Kind == StoreKind.Sqlite)
        {
            Assert.Equal(late.ClaimedUntilUtc, store.Store.EarliestOutboxLeaseEnd());
        }

        var notices = new NoticeOutbox(store.Store);
        NoticeOutboxItem leased = notices.TryClaim(notices.Get(entry)!, "claim-notice", soon, TimeSpan.FromMinutes(5), 3)!;
        DateTime? notice = store.Store.EarliestNoticeLeaseEnd();
        Assert.NotNull(notice);
        Assert.True(notice!.Value <= leased.ClaimedUntilUtc!.Value);
        if (Kind == StoreKind.Sqlite)
        {
            Assert.Equal(leased.ClaimedUntilUtc, notice);
            Assert.Equal(ApprovalOutboxResultKind.Done, notices.MarkSent(entry, leased.ClaimId!, "run-1:" + entry, "https://flows.example/run/1", soon).Kind);
            Assert.Null(store.Store.EarliestNoticeLeaseEnd());
        }
    }

    private protected RowStoreUnderTest Create()
    {
        return Kind == StoreKind.Sqlite ? Stores.NewSqlite() : Stores.NewSqlServer();
    }

    private static void Commit(RowStoreUnderTest store, Action<IStoreTransaction> write)
    {
        using IStoreTransaction tx = store.Records.Begin();
        write(tx);
        tx.Commit();
    }

    private static string Id()
    {
        return Guid.NewGuid().ToString("D");
    }

    private static JsonTreeNode Pending(string decision, DateTime requestedOn)
    {
        return CanonicalJson.Parse("{\"decision\":\"" + decision + "\",\"approvalRule\":\"fixture-rule\",\"requiredRole\":\"platform-admin\",\"outcome\":\"approval-pending\","
            + "\"outcomeMeaning\":\"pending\",\"requestedOn\":\"" + CanonicalJson.FormatUtc(requestedOn) + "\",\"countsTowardRequirement\":false}");
    }

    // An Audit Entry as the due-state refresh writes one: IDs and keys only.
    private static JsonTreeNode Notice(string operation, DateTime occurredOn)
    {
        return CanonicalJson.Parse("{\"entityName\":\"Review\",\"rowId\":\"" + Id() + "\",\"operation\":\"" + operation + "\",\"changedValuesJson\":{\"notice\":\"remind\",\"subjectKind\":\"review\","
            + "\"entity\":\"review\",\"rowId\":\"" + Id() + "\",\"escalated\":false,\"channelKey\":\"teams\",\"to\":{\"principalIds\":[],\"roleKeys\":[\"platform-admin\"],\"toDeputies\":false},"
            + "\"trigger\":\"timer\"},\"actor\":\"engine\",\"actorKind\":\"engine\",\"occurredOn\":\"" + CanonicalJson.FormatUtc(occurredOn) + "\",\"correlationId\":\"req-notice\"}");
    }

    // Records each raise, and runs a check at the moment of the raise.
    private sealed class WatchingSignal : IWorkSignal
    {
        public List<WorkSignalKind> Raised { get; } = new();

        public Action<WorkSignalKind>? OnRaise { get; set; }

        public bool Enabled => true;

        public void Raise(WorkSignalKind kind)
        {
            OnRaise?.Invoke(kind);
            Raised.Add(kind);
        }

        public Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
        {
            return Task.FromResult(WorkSignalState.Absent);
        }

        public Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
        {
            return Task.FromResult(false);
        }
    }
}

public sealed class SqliteWorkSignalStoreTests : WorkSignalStoreTests
{
    protected override StoreKind Kind => StoreKind.Sqlite;

    // The memory signals: a raise gives a new tag, so a clear with the tag read before it fails, and a clear with the
    // current tag wins once.
    [Fact]
    public async Task AClearWithATagReadBeforeARaiseFailsAndTheSignalStaysRaised()
    {
        var signal = new MemoryWorkSignal();
        var idle = new WorkSignalIdle(new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc), 3, "runner-hash");
        WorkSignalState absent = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Equal(WorkSignalState.AbsentTag, absent.Tag);
        Assert.Null(absent.Idle);

        // Read, then a commit raises, then the claim that read first tries to clear: it fails.
        WorkSignalState read = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        signal.Raise(WorkSignalKind.Approval);
        Assert.False(await signal.TryClearAsync(WorkSignalKind.Approval, read.Tag!, idle, CancellationToken.None));
        WorkSignalState raised = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Null(raised.Idle);

        // A claim that read after the raise clears it; a second clear with the same tag fails.
        Assert.True(await signal.TryClearAsync(WorkSignalKind.Approval, raised.Tag!, idle, CancellationToken.None));
        Assert.False(await signal.TryClearAsync(WorkSignalKind.Approval, raised.Tag!, idle, CancellationToken.None));
        WorkSignalState cleared = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Equal(3, cleared.Idle!.ConfigurationVersion);
        Assert.True(cleared.Idle.HoldsAt(new DateTime(2026, 12, 12, 8, 59, 59, DateTimeKind.Utc)));
        Assert.False(cleared.Idle.HoldsAt(new DateTime(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc)));

        // The notice signal is its own.
        Assert.Null((await signal.ReadAsync(WorkSignalKind.Notice, CancellationToken.None)).Idle);
        Assert.Equal(WorkSignalState.AbsentTag, (await signal.ReadAsync(WorkSignalKind.Notice, CancellationToken.None)).Tag);
    }

    [Fact]
    public async Task NoSignalNeverClearsAndCountsAsWorkWaiting()
    {
        IWorkSignal none = NoWorkSignal.Instance;
        Assert.False(none.Enabled);
        none.Raise(WorkSignalKind.Approval);
        WorkSignalState state = await none.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.False(state.Readable);
        Assert.Null(state.Idle);
        Assert.False(await none.TryClearAsync(WorkSignalKind.Approval, WorkSignalState.AbsentTag, new WorkSignalIdle(DateTime.UtcNow, null, 1, "h"), CancellationToken.None));
    }
}

// Skipped unless PRODUCT_TEST_SQLSERVER is set. In the one Azure SQL collection, so its cases never run beside another
// class's on the shared database.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class SqlServerWorkSignalStoreTests : WorkSignalStoreTests
{
    protected override StoreKind Kind => StoreKind.SqlServer;
}
