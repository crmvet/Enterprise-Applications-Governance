using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// Three opt-in measurements on Azure SQL (sql/README.md, "Measurements"). Each skips unless PRODUCT_MEASURE_SQLSERVER
// names a new, empty database of its own; the failover case also needs PRODUCT_MEASURE_FAILOVER_SIGNAL. CI and every
// Store=SqlServer run leave them out. Each writes a JSON report to PRODUCT_MEASURE_OUT (default: the test run's output
// folder). The numbers are indicative: one serverless database, one client, one run.
[Collection(SqlServerMeasureCollection.Name)]
[Trait("Store", "SqlServerMeasure")]
public sealed class SqlServerMeasureTests
{
    // The first version number the rounds of the row-level security case seed; each round takes the next four.
    private const int FirstRoundVersion = 1000;

    // The engine bootstrap on the empty store, measured once in the shared setup (MeasureTarget): the engine rows, the
    // store key rows per entity and key name, the store key table's space, the client time, and the query stats split
    // between the statements that touch host.StoreKey and all others. The store key rows equal those of the same
    // bootstrap on SQLite.
    [Fact]
    public void TheBootstrapWritesTheseStoreKeyRows()
    {
        MeasureTarget target = MeasureTarget.Require();
        BootstrapMeasurement m = target.Bootstrap;
        Dictionary<string, object?> report = target.Header("bootstrap store keys");
        report["presetKey"] = target.PresetKey;
        report["outcome"] = m.Outcome;
        report["reasons"] = m.Reasons;
        report["clientMilliseconds"] = Math.Round(m.ClientMilliseconds, 1);
        report["engineRowsWritten"] = m.EngineRowsWritten;
        report["engineRowsWrittenTotal"] = m.EngineRowsWritten.Values.Sum();
        report["storeKeyRowsWritten"] = m.StoreKeyRowsWritten;
        report["storeKeyRowsWrittenTotal"] = m.StoreKeyRowsWritten.Values.Sum();
        report["storeKeyRowsAfterTotal"] = m.StoreKeyRowsAfter.Values.Sum();
        report["storeKeyTableKb"] = new Dictionary<string, object?>
        {
            ["reservedBefore"] = m.SpaceBefore.ReservedKb,
            ["usedBefore"] = m.SpaceBefore.UsedKb,
            ["reservedAfter"] = m.SpaceAfter.ReservedKb,
            ["usedAfter"] = m.SpaceAfter.UsedKb,
        };
        report["statements"] = new Dictionary<string, object?>
        {
            ["storeKey"] = Totals(m.Statements.StoreKey),
            ["other"] = Totals(m.Statements.Other),
        };
        report["sqliteStoreKeyRowsWrittenTotal"] = m.SqliteStoreKeyRowsWritten.Values.Sum();
        MeasureTarget.WriteReport("bootstrap-store-keys.json", report);

        Assert.True(m.Outcome == "allowed", "the bootstrap of " + target.PresetKey + " was " + m.Outcome + " (" + m.Reasons + ")");
        Assert.Equal("allowed", m.SqliteOutcome);
        Assert.Equal(m.SqliteStoreKeyRowsWritten, m.StoreKeyRowsWritten);
    }

    // The cost of the row-level security predicates per engine call, for a product_app member (the measure_app user
    // through EXECUTE AS), whose predicates do their work; the owner's would short-circuit. Phases in the order on, off,
    // on: each starts with a cleared plan cache and one warm-up round that does not count, then PRODUCT_MEASURE_ROUNDS
    // rounds of the parity scenario's engine calls. Every round's estate is seeded before the first phase, as the owner,
    // and each round runs its calls on its own estate, so the estate is the same size in each phase and the tables differ
    // between phases only by the rows the calls write. Each round still seeds its version as the owner, outside the
    // measured part.
    [Fact]
    public void TheRowLevelSecurityCostPerCall()
    {
        MeasureTarget target = MeasureTarget.Require();
        int rounds = MeasureTarget.Rounds;
        IReadOnlyList<string> expected;
        using (IStoreUnderTest memory = Stores.Create(StoreKind.InMemory))
        {
            expected = EngineScenario.Run(memory, 1).Outcomes;
        }

        using RowStoreUnderTest owner = target.NewOwnerStore();
        using RowStoreUnderTest app = target.NewAppStore();
        var phases = new List<Phase> { new("on", true), new("off", false), new("on-again", true) };
        int allRounds = phases.Count * (rounds + 1);
        var estates = new Dictionary<int, string>();
        using (TestCaller.Enter())
        {
            for (int r = 1; r <= allRounds; r++)
            {
                estates[r] = World.SeedEstate(owner, r);
            }
        }

        int round = 0;
        try
        {
            foreach (Phase phase in phases)
            {
                target.SetPolicy(phase.PolicyOn);
                target.ClearProcedureCache();
                round++;
                RunRound(target, app, owner, round, estates[round], expected, null);
                for (int i = 0; i < rounds; i++)
                {
                    round++;
                    RunRound(target, app, owner, round, estates[round], expected, phase);
                }
            }
        }
        finally
        {
            target.SetPolicy(true);
        }

        Phase on = phases[0];
        Phase off = phases[1];
        Phase onAgain = phases[2];
        Dictionary<string, object?> report = target.Header("row-level security cost per call");
        report["roundsPerPhase"] = rounds;
        report["estatesSeededBeforeTheFirstPhase"] = allRounds;
        report["engineCallsPerRound"] = expected.Count;
        report["connectionPooling"] = false;
        report["phases"] = phases.Select(p => p.Report()).ToArray();
        report["onMinusOffPerCall"] = new Dictionary<string, object?>
        {
            ["workerTimeMicroseconds"] = Round(Mean(on.WorkerPerCall, onAgain.WorkerPerCall) - off.WorkerPerCall),
            ["logicalReads"] = Round(Mean(on.ReadsPerCall, onAgain.ReadsPerCall) - off.ReadsPerCall),
            ["statements"] = Round(Mean(on.StatementsPerCall, onAgain.StatementsPerCall) - off.StatementsPerCall),
            ["clientMedianMillisecondsPerStep"] = Round(Mean(on.MedianMs, onAgain.MedianMs) - off.MedianMs),
        };
        report["driftBetweenOnPhasesPercent"] = new Dictionary<string, object?>
        {
            ["workerTimeMicroseconds"] = Drift(on.WorkerPerCall, onAgain.WorkerPerCall),
            ["logicalReads"] = Drift(on.ReadsPerCall, onAgain.ReadsPerCall),
            ["statements"] = Drift(on.StatementsPerCall, onAgain.StatementsPerCall),
            ["clientMedianMillisecondsPerStep"] = Drift(on.MedianMs, onAgain.MedianMs),
        };
        MeasureTarget.WriteReport("rls-cost.json", report);

        Assert.True(target.PolicyEnabled(), "the security policy is on again after the case");
    }

    // What a planned failover returns to the store. Two stores on the database: raw (no retries) and default (the
    // product's retries), each with a connection pool of its own, so the default store's pool clear leaves the raw store
    // a no-retry baseline. Every 500 ms each alternates a read and a small commit. The report counts, for each store,
    // the reads and commits that failed through, with their error numbers and classes, and whether a commit's outcome
    // was unknown. It asserts only that a failover was observed: one run is indicative. When probing starts the case
    // writes the signal file; the failover itself is started from outside (the case never calls Azure management). It
    // stops 120 seconds after the first success that follows a failure, or after PRODUCT_MEASURE_FAILOVER_MINUTES, and
    // fails with "no failover observed" when no operation failed.
    [Fact]
    public async Task WhatAPlannedFailoverReturnsToTheStore()
    {
        MeasureTarget.SkipUnlessConfigured();
        string? signal = Environment.GetEnvironmentVariable(MeasureTarget.SignalVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(signal), "Set " + MeasureTarget.SignalVariable + " to the path of the file this case writes when probing starts, after which the failover is started.");
        MeasureTarget target = MeasureTarget.Require();
        if (File.Exists(signal))
        {
            File.Delete(signal!);
        }

        using RowStoreUnderTest raw = target.NewOwnerStore(retries: 0, pool: "Product measure failover raw");
        using RowStoreUnderTest standard = target.NewOwnerStore(pool: "Product measure failover default");
        string rawRow;
        string standardRow;
        using (TestCaller.Enter())
        {
            rawRow = raw.Seed("portfolio", "{\"level\":\"department\",\"isActive\":true,\"name\":\"Failover probe raw\"}");
            standardRow = standard.Seed("portfolio", "{\"level\":\"department\",\"isActive\":true,\"name\":\"Failover probe default\"}");
            Assert.NotNull(raw.Records.Get("portfolio", rawRow));
            Assert.NotNull(standard.Records.Get("portfolio", standardRow));
        }

        var log = new FailoverLog();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task[] probes =
        {
            Task.Factory.StartNew(() => Probe("raw", raw, rawRow, log, stop.Token), TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(() => Probe("default", standard, standardRow, log, stop.Token), TaskCreationOptions.LongRunning),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(signal!))!);
        File.WriteAllText(signal!, "probing since " + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + "\n");

        TimeSpan longest = TimeSpan.FromMinutes(MeasureTarget.FailoverMinutes);
        while (log.Elapsed < longest && !(log.RecoveredAt is double recovered && log.Elapsed.TotalSeconds - recovered >= 120))
        {
            await Task.Delay(1000, TestContext.Current.CancellationToken);
        }

        stop.Cancel();
        await Task.WhenAll(probes);

        Dictionary<string, object?> report = target.Header("planned failover errors");
        foreach (KeyValuePair<string, object?> part in log.Report())
        {
            report[part.Key] = part.Value;
        }

        report["probe"] = new Dictionary<string, object?>
        {
            ["intervalMilliseconds"] = 500,
            ["operations"] = "a read of one row and a commit that changes it, alternately",
            ["stores"] = new Dictionary<string, object?>
            {
                ["raw"] = new Dictionary<string, object?> { ["retries"] = 0 },
                ["default"] = new Dictionary<string, object?>
                {
                    ["retries"] = SqlTransientRetry.DefaultRetries,
                    ["firstDelaySeconds"] = SqlTransientRetry.DefaultFirstDelay.TotalSeconds,
                    ["brokenConnection"] = "retried after the open on a read and before the commit; the pool cleared once per call",
                },
            },
            ["stoppedAfterSeconds"] = Math.Round(log.Elapsed.TotalSeconds, 1),
        };
        MeasureTarget.WriteReport("failover-errors.json", report);

        Assert.True(log.Observed, "no failover observed in " + MeasureTarget.FailoverMinutes + " minutes");
    }

    private static void RunRound(MeasureTarget target, RowStoreUnderTest app, RowStoreUnderTest owner, int round, string application, IReadOnlyList<string> expected, Phase? phase)
    {
        ServerStats before = default;
        var times = new List<double>();
        EngineScenario run = EngineScenario.Run(app, new ScenarioOptions
        {
            VersionNumber = FirstRoundVersion + (4 * round),
            Round = round,
            SeedStore = owner,
            SeedDirectory = false,
            Application = application,
            AfterSeeding = () => before = target.Stats(),
            StepTimer = (_, elapsed) => times.Add(elapsed.TotalMilliseconds),
            CallerContexts = true,
            Dump = false,
        });
        ServerStats after = target.Stats();
        Assert.Equal(expected, run.Outcomes);
        phase?.Add(times, after.Minus(before).All, run.Outcomes.Count);
    }

    private static void Probe(string store, RowStoreUnderTest probed, string rowId, FailoverLog log, CancellationToken stop)
    {
        using IDisposable caller = TestCaller.Enter();
        for (int n = 0; !stop.IsCancellationRequested; n++)
        {
            string operation = n % 2 == 0 ? "read" : "commit";
            double at = log.Elapsed.TotalSeconds;
            long start = Stopwatch.GetTimestamp();
            try
            {
                if (n % 2 == 0)
                {
                    probed.Records.Get("portfolio", rowId);
                }
                else
                {
                    using IStoreTransaction tx = probed.Records.Begin();
                    tx.Update("portfolio", rowId, CanonicalJson.Parse("{\"name\":\"Failover probe " + store + " " + n.ToString(CultureInfo.InvariantCulture) + "\"}"));
                    tx.Commit();
                }

                log.Success(store, Stopwatch.GetElapsedTime(start));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                log.Failure(store, operation, at, Stopwatch.GetElapsedTime(start), e);
            }

            TimeSpan wait = TimeSpan.FromMilliseconds(500) - Stopwatch.GetElapsedTime(start);
            if (wait > TimeSpan.Zero)
            {
                stop.WaitHandle.WaitOne(wait);
            }
        }
    }

    private static Dictionary<string, object?> Totals(StatementTotals totals)
    {
        return new Dictionary<string, object?>
        {
            ["workerTimeMicroseconds"] = totals.WorkerTimeMicroseconds,
            ["logicalReads"] = totals.LogicalReads,
            ["executions"] = totals.Executions,
        };
    }

    private static double Mean(double a, double b)
    {
        return (a + b) / 2;
    }

    private static double Round(double value)
    {
        return Math.Round(value, 2);
    }

    // The second on phase against the first, in percent.
    private static double? Drift(double first, double second)
    {
        return first == 0 ? null : Math.Round((second - first) / first * 100, 1);
    }

    // One phase of the row-level security case: the client time of every step and the server totals of every round.
    private sealed class Phase
    {
        private readonly List<double> _stepMs = new();
        private StatementTotals _server;
        private int _calls;
        private int _rounds;

        public Phase(string name, bool policyOn)
        {
            Name = name;
            PolicyOn = policyOn;
        }

        public string Name { get; }

        public bool PolicyOn { get; }

        public double MedianMs => MeasureTarget.Median(_stepMs);

        public double WorkerPerCall => _calls == 0 ? 0 : (double)_server.WorkerTimeMicroseconds / _calls;

        public double ReadsPerCall => _calls == 0 ? 0 : (double)_server.LogicalReads / _calls;

        public double StatementsPerCall => _calls == 0 ? 0 : (double)_server.Executions / _calls;

        public void Add(IReadOnlyList<double> stepMs, StatementTotals server, int calls)
        {
            _stepMs.AddRange(stepMs);
            _server = _server.Plus(server);
            _calls += calls;
            _rounds++;
        }

        public Dictionary<string, object?> Report()
        {
            return new Dictionary<string, object?>
            {
                ["name"] = Name,
                ["policyOn"] = PolicyOn,
                ["rounds"] = _rounds,
                ["engineCalls"] = _calls,
                ["clientMillisecondsPerStep"] = new Dictionary<string, object?>
                {
                    ["median"] = Round(MedianMs),
                    ["p95"] = Round(MeasureTarget.Percentile(_stepMs, 0.95)),
                },
                ["serverPerEngineCall"] = new Dictionary<string, object?>
                {
                    ["workerTimeMicroseconds"] = Round(WorkerPerCall),
                    ["logicalReads"] = Round(ReadsPerCall),
                    ["statements"] = Round(StatementsPerCall),
                },
            };
        }
    }

    // What the two probes saw, in seconds since probing started. Thread-safe.
    private sealed class FailoverLog
    {
        private readonly object _lock = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<Dictionary<string, object?>> _failures = new();
        private readonly SortedSet<int> _numbers = new();
        private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _operations = new(StringComparer.Ordinal);
        private double? _firstFailure;
        private double? _lastFailure;
        private double _longestDefaultMs;

        public TimeSpan Elapsed => _clock.Elapsed;

        // The second of the first success, on either store, after that store had failed.
        public double? RecoveredAt { get; private set; }

        public bool Observed
        {
            get
            {
                lock (_lock)
                {
                    return _failures.Count > 0;
                }
            }
        }

        public void Success(string store, TimeSpan took)
        {
            lock (_lock)
            {
                Count(store, took);
                if (RecoveredAt == null && _failed.Contains(store))
                {
                    RecoveredAt = Math.Round(_clock.Elapsed.TotalSeconds, 1);
                }
            }
        }

        public void Failure(string store, string operation, double at, TimeSpan took, Exception exception)
        {
            var errors = new List<Dictionary<string, object?>>();
            SqlException? sql = null;
            for (Exception? e = exception; e != null; e = e.InnerException)
            {
                if (e is SqlException found)
                {
                    sql ??= found;
                    foreach (SqlError error in found.Errors)
                    {
                        errors.Add(new Dictionary<string, object?> { ["number"] = error.Number, ["class"] = error.Class, ["state"] = error.State });
                    }
                }
            }

            lock (_lock)
            {
                Count(store, took);
                _failed.Add(store);
                _firstFailure ??= Math.Round(at, 1);
                _lastFailure = Math.Round(at, 1);
                foreach (Dictionary<string, object?> error in errors)
                {
                    _numbers.Add((int)error["number"]!);
                }

                _failures.Add(new Dictionary<string, object?>
                {
                    ["store"] = store,
                    ["operation"] = operation,
                    ["second"] = Math.Round(at, 1),
                    ["milliseconds"] = Math.Round(took.TotalMilliseconds),
                    ["exceptionType"] = exception.GetType().FullName,
                    ["sqlExceptionFound"] = sql != null,
                    ["errors"] = errors,
                    ["isTransient"] = SqlTransientRetry.IsTransient(sql ?? exception),
                    ["isBrokenConnection"] = SqlTransientRetry.IsBrokenConnection(sql ?? exception),
                    ["commitOutcomeUnknown"] = IsUnknownOutcome(exception),
                });
            }
        }

        public Dictionary<string, object?> Report()
        {
            lock (_lock)
            {
                return new Dictionary<string, object?>
                {
                    ["failoverObserved"] = _failures.Count > 0,
                    ["outageWindow"] = new Dictionary<string, object?>
                    {
                        ["firstFailureSecond"] = _firstFailure,
                        ["lastFailureSecond"] = _lastFailure,
                        ["firstSuccessAfterFailureSecond"] = RecoveredAt,
                    },
                    ["operations"] = new SortedDictionary<string, int>(_operations, StringComparer.Ordinal),
                    ["failures"] = _failures.ToArray(),
                    ["failedThroughTheDefaultRetries"] = _failures.Where(f => (string?)f["store"] == "default").ToArray(),
                    ["byOperation"] = ByOperation(),
                    ["longestDefaultOperationMilliseconds"] = Math.Round(_longestDefaultMs),
                    ["errorNumbersSeen"] = _numbers.ToArray(),
                    ["errorNumbersNotInTheTransientList"] = _numbers.Where(n => !SqlTransientRetry.IsTransientNumber(n)).ToArray(),
                };
            }
        }

        // A commit the store answered as an unknown outcome (StoreCommitOutcomeUnknownException).
        private static bool IsUnknownOutcome(Exception exception)
        {
            return exception is StoreCommitOutcomeUnknownException;
        }

        // For each store, the reads and commits that failed through: how many, their errors as number and class, and
        // for commits how many had an unknown outcome. Called under the lock.
        private Dictionary<string, object?> ByOperation()
        {
            var stores = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            foreach (string store in new[] { "raw", "default" })
            {
                var operations = new SortedDictionary<string, object?>(StringComparer.Ordinal);
                foreach (string operation in new[] { "read", "commit" })
                {
                    Dictionary<string, object?>[] failed = _failures.Where(f => (string?)f["store"] == store && (string?)f["operation"] == operation).ToArray();
                    var part = new Dictionary<string, object?>
                    {
                        ["failedThrough"] = failed.Length,
                        ["errors"] = failed
                            .SelectMany(f => (List<Dictionary<string, object?>>)f["errors"]!)
                            .Select(e => ((int)e["number"]!).ToString(CultureInfo.InvariantCulture) + " class " + ((byte)e["class"]!).ToString(CultureInfo.InvariantCulture))
                            .GroupBy(text => text, StringComparer.Ordinal)
                            .OrderBy(g => g.Key, StringComparer.Ordinal)
                            .ToDictionary(g => g.Key, g => (object?)g.Count(), StringComparer.Ordinal),
                    };
                    if (operation == "commit")
                    {
                        part["outcomeUnknown"] = failed.Count(f => (bool)f["commitOutcomeUnknown"]!);
                    }

                    operations[operation] = part;
                }

                stores[store] = operations;
            }

            return new Dictionary<string, object?>(stores, StringComparer.Ordinal);
        }

        private void Count(string store, TimeSpan took)
        {
            _operations[store] = (_operations.TryGetValue(store, out int count) ? count : 0) + 1;
            if (store == "default")
            {
                _longestDefaultMs = Math.Max(_longestDefaultMs, took.TotalMilliseconds);
            }
        }
    }
}

// The measure cases run one at a time: they share the measure database, and the row-level security case turns the
// policy off for a while.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SqlServerMeasureCollection
{
    public const string Name = "Azure SQL measure database";
}

// The measure cases' connection seam is test-only: nothing public sets it, and the measure token cache asks its inner
// provider once per token life.
public sealed class SqlServerMeasureSeamTests
{
    [Fact]
    public void NoPublicMemberOfTheStoreOrItsOptionsSetsTheConnectionSeam()
    {
        foreach (Type type in new[] { typeof(SqlServerStoreOptions), typeof(SqlServerProductStore) })
        {
            foreach (MemberInfo member in type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                IEnumerable<Type> types = member switch
                {
                    PropertyInfo property => new[] { property.PropertyType },
                    FieldInfo field => new[] { field.FieldType },
                    MethodBase method => method.GetParameters().Select(p => p.ParameterType),
                    _ => Array.Empty<Type>(),
                };
                Assert.DoesNotContain(types, t => typeof(Delegate).IsAssignableFrom(t) && t.GetGenericArguments().Contains(typeof(SqlConnection)));
            }
        }

        ConstructorInfo[] constructors = typeof(SqlServerProductStore).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal(new[] { typeof(SqlServerStoreOptions) }, Assert.Single(constructors).GetParameters().Select(p => p.ParameterType));
        Assert.Contains(typeof(SqlServerProductStore).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance), c => c.IsAssembly && c.GetParameters().Any(p => p.ParameterType == typeof(Action<SqlConnection>)));
    }

    [Fact]
    public async Task TheMeasureTokenCacheAsksOncePerTokenLife()
    {
        DateTimeOffset now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        var inner = new FakeProvider(() => new SqlAuthenticationToken("token-" + now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), now.AddMinutes(60)));
        var cache = new MeasureTokenCache(inner, () => now);
        SqlAuthenticationParameters parameters = FakeParameters.For("https://database.windows.net/");

        SqlAuthenticationToken first = await cache.AcquireTokenAsync(parameters);
        now = now.AddMinutes(50);
        Assert.Same(first, await cache.AcquireTokenAsync(parameters));
        Assert.Equal(1, cache.Asked);

        // Five minutes or less before it expires, the inner provider is asked again.
        now = now.AddMinutes(6);
        Assert.NotSame(first, await cache.AcquireTokenAsync(parameters));
        Assert.Equal(2, cache.Asked);
        Assert.Equal(2, inner.Asked);

        // Another resource is another token.
        await cache.AcquireTokenAsync(FakeParameters.For("https://other.example/"));
        Assert.Equal(3, inner.Asked);
        Assert.True(cache.IsSupported(SqlAuthenticationMethod.ActiveDirectoryDefault));
    }

    private sealed class FakeProvider : SqlAuthenticationProvider
    {
        private readonly Func<SqlAuthenticationToken> _next;

        public FakeProvider(Func<SqlAuthenticationToken> next)
        {
            _next = next;
        }

        public int Asked { get; private set; }

        public override Task<SqlAuthenticationToken> AcquireTokenAsync(SqlAuthenticationParameters parameters)
        {
            Asked++;
            return Task.FromResult(_next());
        }

        public override bool IsSupported(SqlAuthenticationMethod authenticationMethod)
        {
            return authenticationMethod == SqlAuthenticationMethod.ActiveDirectoryDefault;
        }
    }

    private static class FakeParameters
    {
        public static SqlAuthenticationParameters For(string resource)
        {
            return new SqlAuthenticationParameters(SqlAuthenticationMethod.ActiveDirectoryDefault, "server.example", "measure", resource, "https://login.example/organizations", null, null, Guid.Empty, 30);
        }
    }
}
