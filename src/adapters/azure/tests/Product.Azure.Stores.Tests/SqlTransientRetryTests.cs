using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The Azure SQL store's retries of transient failures (SqlTransientRetry): which failures, how long it waits, how often,
// and that a write is never retried once its commit may have happened. No database is needed: the waits are recorded,
// not slept, and a closed loopback port stands in for a database that cannot be reached.
public sealed class SqlTransientRetryTests
{
    // Nothing can listen at this address, so opening a connection fails within a second.
    private const string Unreachable = "Server=tcp:0.0.0.0,1;Database=product;Encrypt=True;Connect Timeout=1;ConnectRetryCount=0;Pooling=false";

    [Fact]
    public void ATransientFailureIsTriedAgainAfterAtLeastFiveSecondsThenTwiceAsLong()
    {
        var waits = new List<TimeSpan>();
        var retry = new SqlTransientRetry(sleep: waits.Add, random: () => 0, isTransient: e => e is TimeoutException);
        int attempts = 0;
        string result = retry.Run(() =>
        {
            attempts++;
            return attempts < 3 ? throw new TimeoutException("transient " + attempts) : "done";
        });

        Assert.Equal("done", result);
        Assert.Equal(3, attempts);
        Assert.Equal(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) }, waits);
    }

    [Fact]
    public void TheWaitGrowsToSixtySecondsAtMostWithUpToAQuarterMoreAtRandom()
    {
        var low = new SqlTransientRetry(retries: 10, random: () => 0);
        Assert.Equal(new[] { 5, 10, 20, 40, 60, 60 }, Enumerable.Range(1, 6).Select(r => (int)low.DelayBefore(r).TotalSeconds));
        var high = new SqlTransientRetry(retries: 10, random: () => 1);
        Assert.Equal(TimeSpan.FromSeconds(6.25), high.DelayBefore(1));
        Assert.Equal(TimeSpan.FromSeconds(50), high.DelayBefore(4));
        Assert.Equal(TimeSpan.FromSeconds(60), high.DelayBefore(5));
        Assert.All(Enumerable.Range(1, 10), r => Assert.InRange(new SqlTransientRetry(retries: 10).DelayBefore(r), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)));
        Assert.Equal(SqlTransientRetry.DefaultFirstDelay, new SqlTransientRetry().FirstDelay);
        Assert.Equal(3, new SqlTransientRetry().Retries);
        Assert.Throws<ArgumentOutOfRangeException>(() => low.DelayBefore(0));
    }

    [Fact]
    public void AFailureThatIsNotTransientGoesToTheCallerAtOnce()
    {
        var waits = new List<TimeSpan>();
        var retry = new SqlTransientRetry(sleep: waits.Add, isTransient: e => e is TimeoutException);
        int attempts = 0;
        Assert.Throws<InvalidOperationException>(() => retry.Run<int>(() =>
        {
            attempts++;
            throw new InvalidOperationException("not transient");
        }));
        Assert.Equal(1, attempts);
        Assert.Empty(waits);
    }

    [Fact]
    public void TheLastTransientFailureGoesToTheCallerAfterTheLastRetry()
    {
        var waits = new List<TimeSpan>();
        var retry = new SqlTransientRetry(retries: 2, firstDelay: TimeSpan.FromSeconds(7), sleep: waits.Add, random: () => 0, isTransient: e => e is TimeoutException);
        int attempts = 0;
        TimeoutException last = Assert.Throws<TimeoutException>(() => retry.Run(() =>
        {
            attempts++;
            throw new TimeoutException("attempt " + attempts);
        }));
        Assert.Equal("attempt 3", last.Message);
        Assert.Equal(new[] { TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(14) }, waits);

        var off = new SqlTransientRetry(retries: 0, sleep: waits.Add, isTransient: e => true);
        attempts = 0;
        Assert.Throws<TimeoutException>(() => off.Run(() =>
        {
            attempts++;
            throw new TimeoutException("once");
        }));
        Assert.Equal(1, attempts);
    }

    // A commit is retried only while the failure came before the transaction was told to commit.
    [Fact]
    public void AFailureTheCallerMarksAsNotRetryableIsNotTried()
    {
        var waits = new List<TimeSpan>();
        var retry = new SqlTransientRetry(sleep: waits.Add, isTransient: e => e is TimeoutException);
        bool committing = false;
        int attempts = 0;
        Assert.Throws<TimeoutException>(() => retry.Run(
            () =>
            {
                committing = false;
                attempts++;
                committing = true;
                throw new TimeoutException("during the commit");
            },
            _ => !committing));
        Assert.Equal(1, attempts);
        Assert.Empty(waits);
    }

    [Fact]
    public void TheTransientErrorsAreSqlClientsListPlusConnectionDrops()
    {
        foreach (int number in new[] { 40613, 40197, 40501, 40540, 40143, 49918, 49919, 49920, 10928, 10929, 4060, 4221, 1205, 233, 10060, 64, 10053, 10054 })
        {
            Assert.True(SqlTransientRetry.IsTransientNumber(number), number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // Login failures, duplicate keys, row-level security refusals and conversion errors are answers, not faults.
        foreach (int number in new[] { 18456, 2601, 2627, 33504, 547, 245, 0, -2 })
        {
            Assert.False(SqlTransientRetry.IsTransientNumber(number), number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.All(SqlConfigurableRetryFactory.BaselineTransientErrors, n => Assert.True(SqlTransientRetry.IsTransientNumber(n)));
        Assert.False(SqlTransientRetry.IsTransient(new TimeoutException()));
        Assert.False(SqlTransientRetry.IsTransient(new InvalidOperationException()));
    }

    [Fact]
    public void TheStoreOptionsBoundTheRetries()
    {
        const string connection = "Server=tcp:contoso-fixture.database.windows.net,1433;Database=product;Authentication=Active Directory Default;Encrypt=True";
        using (new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetries = 0 }))
        using (new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetries = 10, TransientRetryFirstDelay = TimeSpan.FromSeconds(60) }))
        {
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetries = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetries = 11 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetryFirstDelay = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = connection, TransientRetryFirstDelay = TimeSpan.FromSeconds(61) }));
        Assert.Equal(3, new SqlServerStoreOptions().TransientRetries);
        Assert.Equal(TimeSpan.FromSeconds(5), new SqlServerStoreOptions().TransientRetryFirstDelay);
    }

    // The store retries its reads, its commits, its counter's connection and its schema check through the policy: here
    // every failure to connect counts as transient, so each operation is tried twice and waits once before the failure
    // reaches the caller. Nothing listens at the address, so every attempt fails without a database.
    [Fact]
    public void TheStoreRetriesReadsCommitsAndTheSchemaCheckThroughThePolicy()
    {
        var waits = new List<TimeSpan>();
        var retry = new SqlTransientRetry(retries: 1, sleep: waits.Add, random: () => 0, isTransient: e => e is SqlException);
        using var database = new SqlServerRowDatabase(Unreachable, EntityCatalog.Embedded, 5, setSessionContext: true, retry);
        EntityInfo portfolio = EntityCatalog.Embedded.Get("portfolio");

        Assert.Throws<SqlException>(() => database.Get(portfolio, Guid.NewGuid().ToString("D")));
        Assert.Equal(new[] { TimeSpan.FromSeconds(5) }, waits);

        var context = new StoreCallContext("00000000-0000-4000-8000-000000000201", CallerEntry.Person, ActorKindMeaning.Person, "req-retry");
        RowChange insert = RowChange.Insert(portfolio, Guid.NewGuid().ToString("D"), null, CanonicalJson.Parse("{}"));
        Assert.Throws<SqlException>(() => database.Apply(new[] { insert }, context, RowStoreOperations.Write));
        Assert.Equal(2, waits.Count);

        Assert.Throws<SqlException>(() => database.Increment("calls:retry", new DateTime(2026, 11, 23, 9, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)));
        Assert.Equal(3, waits.Count);

        Assert.Throws<SqlException>(() => database.EnsureSchema(EntityCatalog.Embedded));
        Assert.Equal(4, waits.Count);

        // The readiness probe answers at once and never retries.
        Assert.False(database.CanConnect());
        Assert.Equal(4, waits.Count);
    }

    // With the store's own classification, a server that refuses the connection is not a transient fault of Azure SQL,
    // so the store does not wait before it answers.
    [Fact]
    public void ARefusedConnectionIsNotRetriedByDefault()
    {
        var waits = new List<TimeSpan>();
        using var database = new SqlServerRowDatabase(Unreachable, EntityCatalog.Embedded, 5, setSessionContext: true, new SqlTransientRetry(sleep: waits.Add));
        SqlException refused = Assert.Throws<SqlException>(() => database.Get(EntityCatalog.Embedded.Get("portfolio"), Guid.NewGuid().ToString("D")));
        Assert.False(SqlTransientRetry.IsTransient(refused), "error numbers " + string.Join(", ", refused.Errors.Cast<SqlError>().Select(e => e.Number)));
        Assert.Empty(waits);
    }

    // The migrate command's first connection wakes a serverless database that paused itself, which refuses it meanwhile.
    [Fact]
    public void TheMigrationRunnerWaitsForADatabaseThatIsNotAvailableYet()
    {
        var variables = new Dictionary<string, string> { ["AppIdentityName"] = "app" };
        var waits = new List<TimeSpan>();
        using var log = new System.IO.StringWriter();
        var paused = new SqlTransientRetry(retries: SqlServerMigrations.OpenRetries, sleep: waits.Add, random: () => 0, isTransient: e => e is SqlException);
        Assert.Throws<SqlException>(() => SqlServerMigrations.Apply(Unreachable, variables, log, paused));
        Assert.Equal(new[] { 5, 10, 20, 40, 60 }, waits.Select(w => (int)w.TotalSeconds));
        Assert.Equal(5, log.ToString().Split("The database is not available yet").Length - 1);

        // With the runner's own classification, a server that refuses the connection is answered at once.
        waits.Clear();
        Assert.Throws<SqlException>(() => SqlServerMigrations.Apply(Unreachable, variables, log, new SqlTransientRetry(sleep: waits.Add)));
        Assert.Empty(waits);
    }

    // The error a planned failover returned at the moment it cut the connection (2026-12-01): number 0, class 20.
    [Fact]
    public void ABrokenConnectionIsNumberZeroAtClassTwentyOrMore()
    {
        Assert.True(SqlTransientRetry.IsBrokenConnection(new[] { (0, (byte)20) }));
        Assert.True(SqlTransientRetry.IsBrokenConnection(new[] { (0, (byte)21) }));
        Assert.True(SqlTransientRetry.IsBrokenConnection(new[] { (4060, (byte)11), (0, (byte)20) }));
        Assert.False(SqlTransientRetry.IsBrokenConnection(new[] { (0, (byte)16) }));
        Assert.False(SqlTransientRetry.IsBrokenConnection(new[] { (40613, (byte)20) }));
        Assert.False(SqlTransientRetry.IsBrokenConnection(Array.Empty<(int, byte)>()));
        Assert.Throws<ArgumentNullException>(() => SqlTransientRetry.IsBrokenConnection((IEnumerable<(int, byte)>)null!));
    }

    // The same reading over a SqlException the client builds, and the policy's three kinds: a transient number wins over
    // a broken connection in one exception, and anything that is not a SqlException is neither.
    [Fact]
    public void ARealSqlExceptionIsClassifiedTransientBrokenOrNeither()
    {
        SqlException broken = FabricatedSql.Exception((0, 20));
        SqlException fatal = FabricatedSql.Exception((0, 21));
        SqlException severe = FabricatedSql.Exception((0, 16));
        SqlException unavailable = FabricatedSql.Exception((40613, 20));
        SqlException both = FabricatedSql.Exception((0, 20), (10054, 20));
        Assert.Equal(new[] { 0 }, broken.Errors.Cast<SqlError>().Select(e => e.Number));
        Assert.Equal(new byte[] { 20 }, broken.Errors.Cast<SqlError>().Select(e => e.Class));

        Assert.True(SqlTransientRetry.IsBrokenConnection(broken));
        Assert.True(SqlTransientRetry.IsBrokenConnection(fatal));
        Assert.False(SqlTransientRetry.IsBrokenConnection(severe));
        Assert.False(SqlTransientRetry.IsBrokenConnection(unavailable));
        Assert.False(SqlTransientRetry.IsBrokenConnection(new TimeoutException()));
        Assert.False(SqlTransientRetry.IsTransient(broken));
        Assert.True(SqlTransientRetry.IsTransient(unavailable));

        var policy = new SqlTransientRetry();
        Assert.Equal(SqlFailureKind.BrokenConnection, policy.Classify(broken));
        Assert.Equal(SqlFailureKind.BrokenConnection, policy.Classify(fatal));
        Assert.Equal(SqlFailureKind.Other, policy.Classify(severe));
        Assert.Equal(SqlFailureKind.Transient, policy.Classify(unavailable));
        Assert.Equal(SqlFailureKind.Transient, policy.Classify(both));
        Assert.Equal(SqlFailureKind.Other, policy.Classify(new InvalidOperationException()));
        Assert.Equal(SqlFailureKind.Transient, new SqlTransientRetry(isTransient: e => e is TimeoutException).Classify(new TimeoutException()));
    }

    // Each call site's rule: a transient failure is retried by every rule; a broken connection only after the open, and
    // never by a statement that commits on its own; nothing once the commit was asked for.
    [Fact]
    public void EachRuleRetriesWhatItNamesAndNothingDuringTheCommit()
    {
        foreach (StoreRetryRule rule in new[] { StoreRetryRule.Read, StoreRetryRule.Commit, StoreRetryRule.OpenOnly })
        {
            Assert.True(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.Transient, opened: false, committing: false), rule + " transient at the open");
            Assert.True(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.Transient, opened: true, committing: false), rule + " transient after the open");
            Assert.False(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.BrokenConnection, opened: false, committing: false), rule + " broken at the open");
            Assert.False(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.Other, opened: true, committing: false), rule + " other");
            Assert.False(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.Transient, opened: true, committing: true), rule + " transient in the commit");
            Assert.False(SqlTransientRetry.ShouldRetry(rule, SqlFailureKind.BrokenConnection, opened: true, committing: true), rule + " broken in the commit");
        }

        Assert.True(SqlTransientRetry.ShouldRetry(StoreRetryRule.Read, SqlFailureKind.BrokenConnection, opened: true, committing: false));
        Assert.True(SqlTransientRetry.ShouldRetry(StoreRetryRule.Commit, SqlFailureKind.BrokenConnection, opened: true, committing: false));
        Assert.False(SqlTransientRetry.ShouldRetry(StoreRetryRule.OpenOnly, SqlFailureKind.BrokenConnection, opened: true, committing: false));
    }

    // RunWhen lets the caller's rule alone decide, and runs the hook before each wait.
    [Fact]
    public void TheCallersRuleAloneDecidesAndTheHookRunsBeforeEachWait()
    {
        var events = new List<string>();
        var retry = new SqlTransientRetry(retries: 2, sleep: w => events.Add("wait " + w.TotalSeconds), random: () => 0, isTransient: _ => false);
        int attempts = 0;
        Assert.Throws<InvalidOperationException>(() => retry.RunWhen<int>(
            () =>
            {
                attempts++;
                throw new InvalidOperationException("attempt " + attempts);
            },
            _ => true,
            e => events.Add("before " + e.Message)));
        Assert.Equal(3, attempts);
        Assert.Equal(new[] { "before attempt 1", "wait 5", "before attempt 2", "wait 10" }, events);

        attempts = 0;
        Assert.Throws<TimeoutException>(() => new SqlTransientRetry(sleep: _ => events.Add("never")).RunWhen<int>(
            () =>
            {
                attempts++;
                throw new TimeoutException();
            },
            _ => false));
        Assert.Equal(1, attempts);
        Assert.DoesNotContain("never", events);
    }

    // The call sites through the seams, with no database: the Open seam stands in for Open(), so the connection stays
    // closed and the call's first statement fails after the open, and the classifier marks that failure as a broken
    // connection. Every read kind and the part of a commit before the commit try once more after one wait, and the pool
    // is cleared once before the retry.
    [Fact]
    public void ABrokenConnectionAfterTheOpenIsRetriedOnEveryReadAndBeforeTheCommit()
    {
        var probe = new SeamProbe(retries: 1, classify: e => e is InvalidOperationException ? SqlFailureKind.BrokenConnection : SqlFailureKind.Other);
        using SqlServerRowDatabase database = probe.Database(setSessionContext: false);
        foreach ((string name, Action call) in ReadCalls(database).Append(("apply", () => database.Apply(new[] { Insert() }, Context(), RowStoreOperations.Write))))
        {
            probe.Reset();
            Assert.Throws<InvalidOperationException>(call);
            Assert.True(probe.Opens == 2, name + ": " + probe.Opens + " opens");
            Assert.True(probe.Waits.Count == 1, name + ": " + probe.Waits.Count + " waits");
            Assert.True(probe.Clears == 1, name + ": " + probe.Clears + " pool clears");
        }

        // Setting the session context counts as after the open.
        using SqlServerRowDatabase withContext = probe.Database(setSessionContext: true);
        probe.Reset();
        using (StoreCallContext.Enter(Context()))
        {
            Assert.Throws<InvalidOperationException>(() => withContext.Get(Portfolio, Guid.NewGuid().ToString("D")));
        }

        Assert.Equal(2, probe.Opens);
        Assert.Equal(1, probe.Clears);
    }

    // However many retries a call takes, the pool is cleared once.
    [Fact]
    public void ThePoolIsClearedOncePerCall()
    {
        var probe = new SeamProbe(retries: 3, classify: e => e is InvalidOperationException ? SqlFailureKind.BrokenConnection : SqlFailureKind.Other);
        using SqlServerRowDatabase database = probe.Database(setSessionContext: false);
        Assert.Throws<InvalidOperationException>(() => database.GetMany(Portfolio, new[] { Guid.NewGuid().ToString("D") }));
        Assert.Equal(4, probe.Opens);
        Assert.Equal(3, probe.Waits.Count);
        Assert.Equal(1, probe.Clears);

        // A transient failure after the open is retried as before, with no pool clear.
        var transient = new SeamProbe(retries: 2, classify: e => e is InvalidOperationException ? SqlFailureKind.Transient : SqlFailureKind.Other);
        using SqlServerRowDatabase other = transient.Database(setSessionContext: false);
        Assert.Throws<InvalidOperationException>(() => other.Get(Portfolio, Guid.NewGuid().ToString("D")));
        Assert.Equal(3, transient.Opens);
        Assert.Equal(0, transient.Clears);
    }

    // A counter increment, a record number, an outbox update and a seed bundle insert run one statement that commits on
    // its own: a broken connection after the open goes to the caller at once, with no wait and no pool clear.
    [Fact]
    public void ABrokenConnectionAfterTheOpenGoesToTheCallerAtOnceOnAStatementThatCommitsOnItsOwn()
    {
        var probe = new SeamProbe(retries: 3, classify: e => e is InvalidOperationException ? SqlFailureKind.BrokenConnection : SqlFailureKind.Other);
        using SqlServerRowDatabase database = probe.Database(setSessionContext: false);
        foreach ((string name, Action call) in OpenOnlyCalls(database))
        {
            probe.Reset();
            Assert.Throws<InvalidOperationException>(call);
            Assert.True(probe.Opens == 1, name + ": " + probe.Opens + " opens");
            Assert.True(probe.Waits.Count == 0, name + ": " + probe.Waits.Count + " waits");
            Assert.True(probe.Clears == 0, name + ": " + probe.Clears + " pool clears");
        }
    }

    // A broken connection at Open() itself is not retried by any rule: here every SqlException counts as broken, and the
    // refused connection never opened.
    [Fact]
    public void ABrokenConnectionAtTheOpenIsNotRetried()
    {
        var waits = new List<TimeSpan>();
        int clears = 0;
        var seams = new SqlStoreSeams { Classify = e => e is SqlException ? SqlFailureKind.BrokenConnection : SqlFailureKind.Other, ClearPool = () => clears++ };
        using var database = new SqlServerRowDatabase(Unreachable, EntityCatalog.Embedded, 5, setSessionContext: true, new SqlTransientRetry(sleep: waits.Add), seams: seams);
        Assert.Throws<SqlException>(() => database.Get(Portfolio, Guid.NewGuid().ToString("D")));
        Assert.Throws<SqlException>(() => database.Apply(new[] { Insert() }, Context(), RowStoreOperations.Write));
        Assert.Throws<SqlException>(() => database.Increment("calls:retry", new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)));
        Assert.Throws<SqlException>(() => database.EnsureSchema(EntityCatalog.Embedded));
        Assert.Empty(waits);
        Assert.Equal(0, clears);
    }

    // A failure of the commit itself reaches the caller as an unknown outcome, with the failure as its inner exception
    // (a SqlException keeps its numbers and classes there). It is no conflict, the store's classifier reads it as
    // neither transient nor broken, and the commit rule never retries a failure during the commit, so it is tried once.
    [Fact]
    public void AFailureInTheCommitReachesTheCallerAsAnUnknownOutcome()
    {
        SqlException broken = FabricatedSql.Exception((0, 20));
        StoreCommitOutcomeUnknownException unknown = Assert.Throws<StoreCommitOutcomeUnknownException>(
            () => SqlServerRowDatabase.CommitOrUnknown(() => throw broken, RowStoreOperations.Write));
        Assert.Same(broken, unknown.InnerException);
        Assert.Contains("(operation " + RowStoreOperations.Write + ")", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("whether the transaction was saved is unknown", unknown.Message, StringComparison.Ordinal);
        Assert.False(typeof(StoreConflictException).IsAssignableFrom(unknown.GetType()));

        var closed = new InvalidOperationException("The connection was closed.");
        Assert.Same(closed, Assert.Throws<StoreCommitOutcomeUnknownException>(() => SqlServerRowDatabase.CommitOrUnknown(() => throw closed, RowStoreOperations.Seed)).InnerException);

        int commits = 0;
        SqlServerRowDatabase.CommitOrUnknown(() => commits++, RowStoreOperations.Write);
        Assert.Equal(1, commits);

        Assert.Equal(SqlFailureKind.Other, new SqlTransientRetry().Classify(unknown));
        foreach (SqlFailureKind kind in new[] { SqlFailureKind.Transient, SqlFailureKind.BrokenConnection, SqlFailureKind.Other })
        {
            Assert.False(SqlTransientRetry.ShouldRetry(StoreRetryRule.Commit, kind, opened: true, committing: true));
        }
    }

    // The store's own classifier at its call sites, with a SqlException the client builds, thrown by the seam that runs
    // after the open: a broken connection is retried by a read, not by a statement that commits on its own; a transient
    // number is retried by both, since for those the open (and the session context) is what is retried.
    [Fact]
    public void TheStoreClassifiesARealSqlExceptionAtItsCallSites()
    {
        var waits = new List<TimeSpan>();
        int clears = 0;
        int opens = 0;
        SqlException? next = null;
        var seams = new SqlStoreSeams { Open = _ => opens++, ClearPool = () => clears++ };
        void Fail(SqlConnection connection)
        {
            SqlException? thrown = next;
            next = null;
            if (thrown != null)
            {
                throw thrown;
            }
        }

        using var database = new SqlServerRowDatabase(Unreachable, EntityCatalog.Embedded, 5, setSessionContext: false, new SqlTransientRetry(retries: 1, sleep: waits.Add), Fail, seams);

        next = FabricatedSql.Exception((0, 20));
        Assert.Throws<InvalidOperationException>(() => database.Get(Portfolio, Guid.NewGuid().ToString("D")));
        Assert.Equal(2, opens);
        Assert.Single(waits);
        Assert.Equal(1, clears);

        opens = 0;
        next = FabricatedSql.Exception((0, 20));
        SqlException broken = Assert.Throws<SqlException>(() => database.Increment("calls:retry", new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)));
        Assert.True(SqlTransientRetry.IsBrokenConnection(broken));
        Assert.Equal(1, opens);
        Assert.Single(waits);

        opens = 0;
        next = FabricatedSql.Exception((40613, 20));
        Assert.Throws<InvalidOperationException>(() => database.Increment("calls:retry", new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(1)));
        Assert.Equal(2, opens);
        Assert.Equal(2, waits.Count);
        Assert.Equal(1, clears);

        opens = 0;
        next = FabricatedSql.Exception((0, 16));
        Assert.Throws<SqlException>(() => database.Get(Portfolio, Guid.NewGuid().ToString("D")));
        Assert.Equal(1, opens);
        Assert.Equal(2, waits.Count);
    }

    private static readonly EntityInfo Portfolio = EntityCatalog.Embedded.Get("portfolio");

    private static StoreCallContext Context()
    {
        return new StoreCallContext("00000000-0000-4000-8000-000000000201", CallerEntry.Person, ActorKindMeaning.Person, "req-retry");
    }

    private static RowChange Insert()
    {
        return RowChange.Insert(Portfolio, Guid.NewGuid().ToString("D"), null, CanonicalJson.Parse("{}"));
    }

    // One call of each read kind.
    private static IEnumerable<(string Name, Action Call)> ReadCalls(SqlServerRowDatabase database)
    {
        string id = Guid.NewGuid().ToString("D");
        yield return ("get", () => database.Get(Portfolio, id));
        yield return ("get by key", () => database.GetByKey(EntityCatalog.Embedded.Get("configuration-set"), "balanced"));
        yield return ("get many", () => database.GetMany(Portfolio, new[] { id }));
        yield return ("query", () => database.Query(Portfolio, new[] { new KeyValuePair<string, string>("name", "Retry") }));
        yield return ("query in", () => database.QueryIn(Portfolio, "name", new[] { "Retry", "Again" }));
        yield return ("probe in force", () => database.ProbeInForce());
        yield return ("version rows", () => database.GetVersionRows("balanced", 1));
        yield return ("outbox get", () => database.OutboxGet(id));
        yield return ("outbox claimable", () => database.OutboxClaimable(new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), 5));
        yield return ("outbox all", () => database.OutboxAll(5));
        yield return ("notice get", () => database.NoticeGet(id));
        yield return ("notice claimable", () => database.NoticeClaimable(new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), 5));
        yield return ("notice all", () => database.NoticeAll(5));
        yield return ("notice counts", () => database.NoticeCounts());
        yield return ("seed bundle list", () => database.SeedBundleList("balanced"));
        yield return ("schema version", () => database.EnsureSchema(EntityCatalog.Embedded));
    }

    // One call of each statement that commits on its own.
    private static IEnumerable<(string Name, Action Call)> OpenOnlyCalls(SqlServerRowDatabase database)
    {
        var on = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        yield return ("increment", () => database.Increment("calls:retry", on, TimeSpan.FromHours(1)));
        yield return ("record number", () => database.NextRecordNumber(EntityCatalog.Embedded.Get("intake-request"), "REQ"));
        yield return ("outbox set", () => database.OutboxSet(new ApprovalOutboxItem(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), on, ApprovalOutboxStates.Pending, null, null, 0, null, null, on, 2)));
        yield return ("notice set", () => database.NoticeSet(new NoticeOutboxItem(Guid.NewGuid().ToString("D"), on, NoticeOutboxStates.Pending, null, null, 0, null, null, null, on, 2)));
        yield return ("seed bundle add", () => database.SeedBundleAdd(new SeedBundle(Guid.NewGuid().ToString("D"), "balanced", SeedBundleSources.Seed, 1, null, new[] { "starter" }, CanonicalJson.Parse("{}"), on)));
    }

    // Counts what the seams see: the opens, the waits and the pool clears.
    private sealed class SeamProbe
    {
        private readonly int _retries;
        private readonly Func<Exception, SqlFailureKind> _classify;

        public SeamProbe(int retries, Func<Exception, SqlFailureKind> classify)
        {
            _retries = retries;
            _classify = classify;
        }

        public int Opens { get; private set; }

        public int Clears { get; private set; }

        public List<TimeSpan> Waits { get; } = new();

        public SqlServerRowDatabase Database(bool setSessionContext)
        {
            var seams = new SqlStoreSeams { Classify = _classify, Open = _ => Opens++, ClearPool = () => Clears++ };
            return new SqlServerRowDatabase(Unreachable, EntityCatalog.Embedded, 5, setSessionContext, new SqlTransientRetry(_retries, sleep: Waits.Add, random: () => 0), seams: seams);
        }

        public void Reset()
        {
            Opens = 0;
            Clears = 0;
            Waits.Clear();
        }
    }
}

// The retry rules on a live Azure SQL database (PRODUCT_TEST_SQLSERVER; skipped without it), where Open() really
// returns: a broken connection after the open is retried on a read, with the store's own pool clear, and a commit that
// fails is an unknown outcome, never retried.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class SqlRetryLiveTests
{
    private static readonly EntityInfo Portfolio = EntityCatalog.Embedded.Get("portfolio");

    [Fact]
    public void ABrokenConnectionAfterTheOpenIsRetriedOnARead()
    {
        string connection = SqlServerTarget.RequireConnectionString();
        var waits = new List<TimeSpan>();
        int fails = 1;
        void Fail(SqlConnection opened)
        {
            if (fails-- > 0)
            {
                throw FabricatedSql.Exception((0, 20));
            }
        }

        using var database = new SqlServerRowDatabase(connection, EntityCatalog.Embedded, 30, setSessionContext: true, new SqlTransientRetry(sleep: waits.Add), Fail);
        string id = Guid.NewGuid().ToString("D");
        database.Apply(new[] { RowChange.Insert(Portfolio, id, null, CanonicalJson.Parse("{\"level\":\"department\",\"isActive\":true,\"name\":\"Retry probe\"}")) }, null, RowStoreOperations.Seed);
        Assert.Single(waits);
        fails = 1;
        Assert.NotNull(database.Get(Portfolio, id));
        Assert.Equal(2, waits.Count);
    }

    // The commit seam closes the connection after the transaction was told to commit: the commit fails, the caller gets
    // an unknown outcome at once (no wait, no retry, no pool clear), and the transaction was not saved.
    [Fact]
    public void ACommitThatFailsIsAnUnknownOutcomeAndIsNotRetried()
    {
        string connection = SqlServerTarget.RequireConnectionString();
        var waits = new List<TimeSpan>();
        int clears = 0;
        var seams = new SqlStoreSeams { ClearPool = () => clears++, BeforeCommit = opened => opened.Close() };
        using var database = new SqlServerRowDatabase(connection, EntityCatalog.Embedded, 30, setSessionContext: true, new SqlTransientRetry(sleep: waits.Add), seams: seams);
        string id = Guid.NewGuid().ToString("D");
        StoreCommitOutcomeUnknownException unknown = Assert.Throws<StoreCommitOutcomeUnknownException>(() => database.Apply(
            new[] { RowChange.Insert(Portfolio, id, null, CanonicalJson.Parse("{\"level\":\"department\",\"isActive\":true,\"name\":\"Commit probe\"}")) },
            null,
            RowStoreOperations.Seed));
        Assert.NotNull(unknown.InnerException);
        Assert.Empty(waits);
        Assert.Equal(0, clears);

        using var reader = new SqlServerRowDatabase(connection, EntityCatalog.Embedded, 30, setSessionContext: true, new SqlTransientRetry(sleep: waits.Add));
        Assert.Null(reader.Get(Portfolio, id));
    }
}

// SqlException has no public constructor. The tests build one the way the client does, through its internal factory, so
// the store's own classifier reads a real exception. Reflection on the client's internals: if a later client changes
// them, these helpers fail loudly with the member they could not find.
internal static class FabricatedSql
{
    public static SqlException Exception(params (int Number, byte Class)[] errors)
    {
        var collection = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        MethodInfo add = typeof(SqlErrorCollection).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(SqlError) }, null)
            ?? throw new InvalidOperationException("SqlErrorCollection.Add(SqlError) not found.");
        foreach ((int number, byte errorClass) in errors)
        {
            add.Invoke(collection, new object[] { Error(number, errorClass) });
        }

        MethodInfo create = typeof(SqlException).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(m => m.Name == "CreateException")
            .Where(m => m.GetParameters().Length >= 2 && m.GetParameters()[0].ParameterType == typeof(SqlErrorCollection) && m.GetParameters()[1].ParameterType == typeof(string))
            .OrderBy(m => m.GetParameters().Length)
            .FirstOrDefault() ?? throw new InvalidOperationException("SqlException.CreateException(SqlErrorCollection, string) not found.");
        object?[] arguments = create.GetParameters().Select((p, i) => i == 0 ? collection : i == 1 ? "16.00.0000" : Default(p)).ToArray();
        return (SqlException)create.Invoke(null, arguments)!;
    }

    private static SqlError Error(int number, byte errorClass)
    {
        ConstructorInfo constructor = typeof(SqlError).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(c =>
            {
                ParameterInfo[] p = c.GetParameters();
                return p.Length >= 7 && p[0].ParameterType == typeof(int) && p[1].ParameterType == typeof(byte) && p[2].ParameterType == typeof(byte)
                    && p[3].ParameterType == typeof(string) && p[4].ParameterType == typeof(string) && p[5].ParameterType == typeof(string) && p[6].ParameterType == typeof(int);
            })
            .OrderBy(c => c.GetParameters().Length)
            .FirstOrDefault() ?? throw new InvalidOperationException("SqlError(int, byte, byte, string, string, string, int, ...) not found.");
        object?[] arguments = constructor.GetParameters()
            .Select((p, i) => i switch
            {
                0 => number,
                1 => (byte)1,
                2 => errorClass,
                3 => "fabricated",
                4 => "A fabricated error " + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", class " + errorClass.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".",
                5 => string.Empty,
                6 => 0,
                _ => Default(p),
            })
            .ToArray();
        return (SqlError)constructor.Invoke(arguments);
    }

    private static object? Default(ParameterInfo parameter)
    {
        if (parameter.HasDefaultValue)
        {
            return parameter.DefaultValue;
        }

        return parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null;
    }
}
