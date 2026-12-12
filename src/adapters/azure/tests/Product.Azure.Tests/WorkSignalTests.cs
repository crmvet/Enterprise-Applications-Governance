using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Product.Azure.Host;
using Product.Azure.Stores;
using Xunit;

namespace Product.Azure.Tests;

// The work signals over HTTP (demo idle cost, 2026-12-11). The runner's flows poll both claims routes every five minutes;
// with a signal on, a poll that finds the signal idle answers the empty claim from the signal alone and never touches the
// store, so a serverless Azure SQL database can pause. A tripwire in front of the store counts every call once armed. The
// rules the tests hold: an idle poll opens no store and answers what the store would; a new outbox row, a release and a
// lease that runs out each bring the next poll back to the store; a clear never wins over a raise that came in during the
// claim; a signal that cannot be read counts as work waiting; a caller without the role gets 403 before the signal is
// read, and the idle answer goes only to the runner a claim on the store resolved.
public sealed class WorkSignalTests
{
    private const string ApprovalClaims = FakeApprovalRunner.ClaimsPath;
    private const string NoticeClaims = FakeNoticeRunner.ClaimsPath;

    [Theory]
    [InlineData(WorkSignalKind.Approval)]
    [InlineData(WorkSignalKind.Notice)]
    public async Task AnIdlePollOpensNoStoreAndAnswersTheEmptyClaimTheStoreGives(WorkSignalKind kind)
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        string path = PathOf(kind);
        await PollUntilIdle(host, kind);

        // The reference: a poll on the store with nothing to do (a raise sends it there), which clears the signal again.
        host.Get<IWorkSignal>().Raise(kind);
        tripwire.Armed = true;
        HttpCall onTheStore = await host.Post(path, Personas.Runner, "{}");
        Assert.True(onTheStore.Status == 200, onTheStore + "\n" + host.Logs);
        Assert.True(tripwire.Calls > 0, "The raised poll ran on the store.");
        Assert.Empty(onTheStore.Json!["data"]!["items"]!.AsArray());
        Assert.NotNull((await Read(host, kind)).Idle);

        // The idle poll: not one store call, and the same answer.
        tripwire.Reset();
        HttpCall idle = await host.Post(path, Personas.Runner, "{}");
        Assert.True(idle.Status == 200, idle + "\n" + host.Logs);
        Assert.True(tripwire.Calls == 0, "The idle poll called the store: " + tripwire);
        Assert.Equal(onTheStore.Json!["data"]!.ToJsonString(), idle.Json!["data"]!.ToJsonString());
        Assert.Equal(onTheStore.Json["summary"]!.GetValue<string>(), idle.Json["summary"]!.GetValue<string>());
        Assert.Equal(onTheStore.Json["configurationSetVersion"]!.GetValue<int>(), idle.Json["configurationSetVersion"]!.GetValue<int>());
        Assert.True(idle.Json["ok"]!.GetValue<bool>());
        Assert.NotNull(idle.Header(ProductRequest.CorrelationHeader));

        // The body's lease is the answer's, still with no store.
        HttpCall leased = await host.Post(path, Personas.Runner, "{\"max\":5,\"leaseSeconds\":600}");
        Assert.Equal(200, leased.Status);
        Assert.Equal(600, leased.Json!["data"]!["leaseSeconds"]!.GetValue<int>());
        Assert.True(tripwire.Calls == 0, tripwire.ToString());

        // A body the store path refuses goes on to the store, which answers its error as before.
        HttpCall refused = await host.Post(path, Personas.Runner, "{\"max\":0}");
        Assert.Equal(400, refused.Status);
        Assert.True(tripwire.Calls > 0);
    }

    // A Functions instance that starts cold for an idle poll never even opens its store: nothing on the idle path makes a
    // service that needs one. The local server's store warm-up is left out here, as the Functions app has none.
    [Fact]
    public async Task AnIdlePollOnAColdInstanceNeverOpensTheStore()
    {
        int opened = 0;
        var signal = new MemoryWorkSignal();
        var settings = new HostSettings();
        settings.Settings[WorkSignalOptions.SectionName + ":Mode"] = "Memory";
        settings.Services = services =>
        {
            foreach (ServiceDescriptor warmup in services.Where(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) && d.ImplementationType?.Name == "StoreWarmup").ToList())
            {
                services.Remove(warmup);
            }

            ServiceDescriptor inner = services.Last(d => d.ServiceType == typeof(IProductStore));
            Func<IServiceProvider, object> factory = inner.ImplementationFactory!;
            services.AddSingleton<IProductStore>(sp =>
            {
                Interlocked.Increment(ref opened);
                return (IProductStore)factory(sp);
            });
            services.AddSingleton<IWorkSignal>(signal);
        };
        await using ProductTestHost host = RunnerHost.Start(settings);

        // Idle signals an earlier instance's claim on the store left for this runner, under version 1, until tomorrow.
        var idle = new WorkSignalIdle(host.Clock.UtcNow, host.Clock.UtcNow.AddDays(1), 1, RunnerPoll.RunnerHash(Personas.RunnerId));
        foreach (WorkSignalKind kind in WorkSignalKinds.All)
        {
            Assert.True(await signal.TryClearAsync(kind, WorkSignalState.AbsentTag, idle, CancellationToken.None));
            HttpCall poll = await host.Post(PathOf(kind), Personas.Runner, "{}");
            Assert.True(poll.Status == 200, poll + "\n" + host.Logs);
            Assert.Empty(poll.Json!["data"]!["items"]!.AsArray());
            Assert.Equal(1, poll.Json["configurationSetVersion"]!.GetValue<int>());
        }

        Assert.Equal(0, Volatile.Read(ref opened));

        // Another workload's poll goes on to the store, which opens then, and refuses it as before.
        Assert.Equal(403, (await host.Post(ApprovalClaims, Personas.PipelineAsRunner, "{}")).Status);
        Assert.Equal(1, Volatile.Read(ref opened));
    }

    [Fact]
    public async Task ANewApprovalRequestRaisesTheSignalAndTheNextPollSendsItsCard()
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        await PollUntilIdle(host, WorkSignalKind.Approval);

        (string approvalId, _) = await SubmitIntake(host);
        Assert.Null((await Read(host, WorkSignalKind.Approval)).Idle);
        RunnerItem item = Assert.Single(await new FakeApprovalRunner(host).Claim());
        Assert.Equal(approvalId, item.ApprovalRecordId);
    }

    [Fact]
    public async Task ANewNoticeRaisesTheSignalAndTheNextPollDeliversIt()
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        await PollUntilIdle(host, WorkSignalKind.Notice);

        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0091", "2026-12-14");
        string entry = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, roleKeys: new[] { "platform-admin" });
        Assert.Null((await Read(host, WorkSignalKind.Notice)).Idle);
        (IReadOnlyList<NoticeItem> items, _) = await new FakeNoticeRunner(host).Claim();
        Assert.Contains(items, i => i.AuditEntryId == entry);
    }

    [Fact]
    public async Task AClearNeverWinsOverARaiseThatCameInDuringTheClaim()
    {
        var tripwire = new StoreTripwire();
        var race = new RaceSignal();
        await using ProductTestHost host = Start(tripwire, services => services.AddSingleton<IWorkSignal>(race));
        await PollUntilIdle(host, WorkSignalKind.Approval);

        // The next poll runs on the store; right after it reads the signal, a commit elsewhere raises it. The claim finds
        // nothing (its row was not there yet when it read), and its clear names the tag it read: the clear fails.
        race.Raise(WorkSignalKind.Approval);
        race.RaiseAfterNextRead = true;
        HttpCall poll = await host.Post(ApprovalClaims, Personas.Runner, "{}");
        Assert.Equal(200, poll.Status);
        Assert.Empty(poll.Json!["data"]!["items"]!.AsArray());
        Assert.Equal(1, race.FailedClears);
        Assert.Null((await Read(host, WorkSignalKind.Approval)).Idle);

        // So the next poll runs on the store again.
        tripwire.Armed = true;
        Assert.Equal(200, (await host.Post(ApprovalClaims, Personas.Runner, "{}")).Status);
        Assert.True(tripwire.Calls > 0);
    }

    [Fact]
    public async Task ALeaseThatRunsOutWakesTheSignalAndTheItemIsClaimedAgain()
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        (string approvalId, _) = await SubmitIntake(host);
        var runner = new FakeApprovalRunner(host);
        RunnerItem first = Assert.Single(await runner.Claim());
        DateTime leaseEnd = new ApprovalOutbox(host.Get<IProductStore>()).Get(approvalId)!.ClaimedUntilUtc!.Value;

        // The runner never reports the card. The next poll finds nothing claimable and clears the signal until the lease
        // ends, the earliest moment work can come back.
        Assert.Empty(await runner.Claim());
        WorkSignalIdle idle = (await Read(host, WorkSignalKind.Approval)).Idle!;
        Assert.Equal(leaseEnd, idle.WakeAtUtc);

        tripwire.Armed = true;
        Assert.Empty(await runner.Claim());
        Assert.True(tripwire.Calls == 0, tripwire.ToString());

        // The lease runs out: the next poll runs on the store and claims the item again, with one more attempt.
        host.Clock.Advance(leaseEnd - host.Clock.UtcNow + TimeSpan.FromSeconds(1));
        RunnerItem again = Assert.Single(await runner.Claim());
        Assert.Equal(approvalId, again.ApprovalRecordId);
        Assert.NotEqual(first.ClaimId, again.ClaimId);
        Assert.True(tripwire.Calls > 0);
        Assert.Equal(1, new ApprovalOutbox(host.Get<IProductStore>()).Get(approvalId)!.Attempts);
    }

    [Fact]
    public async Task AReleaseRaisesTheSignalAndTheNextPollClaimsTheItemAgain()
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        (string approvalId, _) = await SubmitIntake(host);
        var runner = new FakeApprovalRunner(host);
        RunnerItem item = Assert.Single(await runner.Claim());
        Assert.Empty(await runner.Claim());
        Assert.NotNull((await Read(host, WorkSignalKind.Approval)).Idle);

        HttpCall released = await runner.Release(item, "send-failed");
        Assert.True(released.Status == 200, released.ToString());
        Assert.Null((await Read(host, WorkSignalKind.Approval)).Idle);
        Assert.Equal(approvalId, Assert.Single(await runner.Claim()).ApprovalRecordId);
    }

    [Fact]
    public async Task ASignalThatCannotBeReadCountsAsWorkWaiting()
    {
        var tripwire = new StoreTripwire();
        var broken = new UnreadableSignal();
        await using ProductTestHost host = Start(tripwire, services => services.AddSingleton<IWorkSignal>(broken));
        tripwire.Armed = true;
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(200, (await host.Post(ApprovalClaims, Personas.Runner, "{}")).Status);
            Assert.Equal(200, (await host.Post(NoticeClaims, Personas.Runner, "{}")).Status);
        }

        Assert.True(tripwire.Calls > 0);
        Assert.Equal(4, broken.Reads);
        Assert.Equal(0, broken.Clears);

        // A commit still opens the row, and the poll finds it.
        tripwire.Armed = false;
        (string approvalId, _) = await SubmitIntake(host);
        Assert.Equal(approvalId, Assert.Single(await new FakeApprovalRunner(host).Claim()).ApprovalRecordId);
    }

    [Fact]
    public async Task ACallerWithoutTheRoleGets403BeforeTheSignalIsRead()
    {
        var tripwire = new StoreTripwire();
        var counting = new RaceSignal();
        await using ProductTestHost host = Start(tripwire, services => services.AddSingleton<IWorkSignal>(counting));
        tripwire.Armed = true;
        foreach (string path in new[] { ApprovalClaims, NoticeClaims })
        {
            Assert.Equal(401, (await host.Post(path, null, "{}")).Status);
            foreach (Persona persona in new[] { Personas.Emily, Personas.Mike, Personas.Agent, Personas.Pipeline, Personas.ChangeTool })
            {
                HttpCall refused = await host.Post(path, persona, "{}");
                Assert.True(refused.Status == 403, persona.Name + " on " + path + ": " + refused);
                Assert.Equal("not_authorized", refused.Json!["error"]!["code"]!.GetValue<string>());
            }
        }

        Assert.Equal(0, counting.Reads);
    }

    [Fact]
    public async Task TheIdleAnswerGoesOnlyToTheRunnerAClaimOnTheStoreResolved()
    {
        var tripwire = new StoreTripwire();
        await using ProductTestHost host = Start(tripwire);
        await PollUntilIdle(host, WorkSignalKind.Approval);
        await PollUntilIdle(host, WorkSignalKind.Notice);
        string runnerHash = (await Read(host, WorkSignalKind.Approval)).Idle!.RunnerHash;
        Assert.Equal(RunnerPoll.RunnerHash(Personas.RunnerId), runnerHash);
        Assert.DoesNotContain(Personas.RunnerId, runnerHash, StringComparison.OrdinalIgnoreCase);

        // A workload with the Approval.Write app role but no approval writer Workload Grant goes on to the store, where
        // the configuration in force refuses it, as before: the idle signal tells it nothing.
        tripwire.Armed = true;
        foreach (string path in new[] { ApprovalClaims, NoticeClaims })
        {
            foreach (Persona persona in new[] { Personas.UnknownWorkload, Personas.PipelineAsRunner })
            {
                HttpCall refused = await host.Post(path, persona, "{}");
                Assert.True(refused.Status == 403, persona.Name + " on " + path + ": " + refused);
                Assert.Equal("not_authorized", refused.Json!["error"]!["code"]!.GetValue<string>());
            }
        }

        Assert.True(tripwire.Calls > 0);

        // The runner itself still gets the idle answer.
        tripwire.Reset();
        Assert.Equal(200, (await host.Post(ApprovalClaims, Personas.Runner, "{}")).Status);
        Assert.Equal(200, (await host.Post(NoticeClaims, Personas.Runner, "{}")).Status);
        Assert.True(tripwire.Calls == 0, tripwire.ToString());
    }

    [Fact]
    public async Task AnIdlePollIsNotCountedAndAPollOnTheStoreIs()
    {
        var tripwire = new StoreTripwire();
        var settings = new HostSettings();
        settings.Settings["Product:Limits:ApprovalPerMinute"] = "4";
        await using ProductTestHost host = Start(tripwire, settings: settings);
        int counted = await PollUntilIdle(host, WorkSignalKind.Approval);

        // Within the same minute, ten idle polls: none is counted.
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(200, (await host.Post(ApprovalClaims, Personas.Runner, "{}")).Status);
        }

        // Polls on the store are counted as before, up to the limit.
        IWorkSignal signal = host.Get<IWorkSignal>();
        for (int i = counted; i < 4; i++)
        {
            signal.Raise(WorkSignalKind.Approval);
            Assert.Equal(200, (await host.Post(ApprovalClaims, Personas.Runner, "{}")).Status);
        }

        signal.Raise(WorkSignalKind.Approval);
        HttpCall over = await host.Post(ApprovalClaims, Personas.Runner, "{}");
        Assert.Equal(429, over.Status);
        Assert.NotNull(over.Header("Retry-After"));
    }

    [Fact]
    public async Task TheHourlyTimerOpensNoStoreOutsideItsHours()
    {
        // The settings-only schedule: the daily check in its hour; the demo keeper once a day, in the check's hour or in
        // hour 0 when none is set; nothing otherwise.
        var six = new ProductDueStateRefreshOptions { HourUtc = 6 };
        var unset = new ProductDueStateRefreshOptions();
        DateTime At(int hour) => new(2026, 12, 11, hour, 5, 0, DateTimeKind.Utc);
        Assert.True(DueStateSchedule.RefreshDue(six, At(6)));
        Assert.False(DueStateSchedule.RefreshDue(six, At(7)));
        Assert.False(DueStateSchedule.RefreshDue(unset, At(6)));
        Assert.True(DueStateSchedule.KeeperDue(six, true, At(6)));
        Assert.False(DueStateSchedule.KeeperDue(six, true, At(0)));
        Assert.True(DueStateSchedule.KeeperDue(unset, true, At(DemoKeeper.DefaultHourUtc)));
        Assert.False(DueStateSchedule.KeeperDue(unset, true, At(13)));
        Assert.False(DueStateSchedule.KeeperDue(six, false, At(6)));

        // A host with the check at 06 UTC: every other hour of a day is not due, and the runner's call touches no store.
        var tripwire = new StoreTripwire();
        var settings = new HostSettings();
        settings.Settings["Product:DueStateRefresh:HourUtc"] = "6";
        await using ProductTestHost host = Start(tripwire, settings: settings);
        DueStateSchedule schedule = host.Get<DueStateSchedule>();
        DueStateRefreshRunner runner = host.Get<DueStateRefreshRunner>();
        tripwire.Armed = true;
        for (int hour = 0; hour < 24; hour++)
        {
            Assert.Equal(hour == 6, schedule.AnyDue(At(hour)));
            if (hour != 6)
            {
                Assert.Null(runner.RunIfDue(At(hour)));
            }
        }

        Assert.True(tripwire.Calls == 0, tripwire.ToString());

        // The check itself runs on the store, then raises both signals, so the next polls run while the database is awake.
        await PollUntilIdle(host, WorkSignalKind.Approval);
        await PollUntilIdle(host, WorkSignalKind.Notice);
        Assert.NotNull(runner.RunIfDue(At(6)));
        Assert.True(tripwire.Calls > 0);
        Assert.Null((await Read(host, WorkSignalKind.Approval)).Idle);
        Assert.Null((await Read(host, WorkSignalKind.Notice)).Idle);
    }

    [Fact]
    public void TheBlobSignalsNeedAnHttpsEndpointAndAContainerName()
    {
        var validator = new WorkSignalOptionsValidator();
        Assert.True(validator.Validate(null, new WorkSignalOptions()).Succeeded);
        Assert.False(validator.Validate(null, new WorkSignalOptions { Mode = WorkSignalMode.Blob }).Succeeded);
        Assert.False(validator.Validate(null, new WorkSignalOptions { Mode = WorkSignalMode.Blob, BlobServiceUri = "http://account.blob.example/" }).Succeeded);
        Assert.False(validator.Validate(null, new WorkSignalOptions { Mode = WorkSignalMode.Blob, BlobServiceUri = "https://account.blob.example/", Container = "Work_Signals" }).Succeeded);
        Assert.True(validator.Validate(null, new WorkSignalOptions { Mode = WorkSignalMode.Blob, BlobServiceUri = "https://account.blob.example/" }).Succeeded);
        Assert.False(validator.Validate(null, new WorkSignalOptions { MaxIdleMinutes = 5 }).Succeeded);
        Assert.False(validator.Validate(null, new WorkSignalOptions { MaxIdleMinutes = 20000 }).Succeeded);
    }

    [Fact]
    public async Task TheBlobSignalRaisesReadsAndClearsWithTheBlobsETag()
    {
        var service = new FakeBlobService();
        int tokens = 0;
        using var signal = new BlobWorkSignal(BlobOptions(), _ =>
        {
            tokens++;
            return new WorkSignalToken("token-" + tokens, DateTimeOffset.UtcNow.AddHours(1));
        }, NullLogger.Instance, service);
        var idle = new WorkSignalIdle(new DateTime(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 11, 9, 15, 0, DateTimeKind.Utc), 4, RunnerPoll.RunnerHash(Personas.RunnerId));

        // Never written, and no container yet: absent, and a create-only clear makes the container and the blob.
        WorkSignalState absent = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Equal(WorkSignalState.AbsentTag, absent.Tag);
        Assert.True(await signal.TryClearAsync(WorkSignalKind.Approval, absent.Tag!, idle, CancellationToken.None));
        Assert.Contains("PUT /signals?restype=container", service.Requests);
        WorkSignalState cleared = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Equal(idle.WakeAtUtc, cleared.Idle!.WakeAtUtc);
        Assert.Equal(idle.ClearedOnUtc, cleared.Idle.ClearedOnUtc);
        Assert.Equal(4, cleared.Idle.ConfigurationVersion);
        Assert.Equal(idle.RunnerHash, cleared.Idle.RunnerHash);
        Assert.DoesNotContain(Personas.RunnerId, service.Body("approval-outbox.json"), StringComparison.OrdinalIgnoreCase);

        // A second create-only clear fails: the blob exists.
        Assert.False(await signal.TryClearAsync(WorkSignalKind.Approval, WorkSignalState.AbsentTag, idle, CancellationToken.None));

        // A raise gives a new ETag, so a clear with the ETag read before it fails and the signal stays raised.
        signal.Raise(WorkSignalKind.Approval);
        WorkSignalState raised = await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.Null(raised.Idle);
        Assert.NotEqual(cleared.Tag, raised.Tag);
        Assert.False(await signal.TryClearAsync(WorkSignalKind.Approval, cleared.Tag!, idle, CancellationToken.None));
        Assert.Null((await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None)).Idle);
        Assert.True(await signal.TryClearAsync(WorkSignalKind.Approval, raised.Tag!, idle, CancellationToken.None));
        Assert.NotNull((await signal.ReadAsync(WorkSignalKind.Approval, CancellationToken.None)).Idle);

        // Every request named the API version and carried the token, which was fetched once and kept.
        Assert.All(service.Headers, h => Assert.Equal("Bearer token-1|" + BlobWorkSignal.ApiVersion, h));
        Assert.Equal(1, tokens);
        Assert.Contains("PUT /signals/approval-outbox.json", service.Requests);
        Assert.DoesNotContain(service.Requests, r => r.Contains("notice-outbox", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABlobSignalThatFailsCountsAsWorkWaitingAndNeverThrows()
    {
        var service = new FakeBlobService { FailWith = HttpStatusCode.ServiceUnavailable };
        using var signal = new BlobWorkSignal(BlobOptions(), _ => new WorkSignalToken("token", DateTimeOffset.UtcNow.AddHours(1)), NullLogger.Instance, service);
        WorkSignalState state = await signal.ReadAsync(WorkSignalKind.Notice, CancellationToken.None);
        Assert.False(state.Readable);
        Assert.Null(state.Idle);
        Assert.False(await signal.TryClearAsync(WorkSignalKind.Notice, "\"0x1\"", new WorkSignalIdle(DateTime.UtcNow, null, 1, "h"), CancellationToken.None));

        // A raise tries twice, then logs and returns.
        int before = service.Requests.Count;
        signal.Raise(WorkSignalKind.Notice);
        Assert.Equal(Enumerable.Repeat("PUT /signals/notice-outbox.json", 2), service.Requests.Skip(before));

        // No token: the same.
        using var noToken = new BlobWorkSignal(BlobOptions(), _ => throw new InvalidOperationException("No managed identity here."), NullLogger.Instance, new FakeBlobService());
        noToken.Raise(WorkSignalKind.Approval);
        Assert.False((await noToken.ReadAsync(WorkSignalKind.Approval, CancellationToken.None)).Readable);

        // A raise into a storage account without the container makes it, then writes.
        var fresh = new FakeBlobService();
        using var raiser = new BlobWorkSignal(BlobOptions(), _ => new WorkSignalToken("token", DateTimeOffset.UtcNow.AddHours(1)), NullLogger.Instance, fresh);
        raiser.Raise(WorkSignalKind.Approval);
        Assert.Equal(new[] { "PUT /signals/approval-outbox.json", "PUT /signals?restype=container", "PUT /signals/approval-outbox.json" }, fresh.Requests);
        WorkSignalState written = await raiser.ReadAsync(WorkSignalKind.Approval, CancellationToken.None);
        Assert.True(written.Readable);
        Assert.Null(written.Idle);
        Assert.NotEqual(WorkSignalState.AbsentTag, written.Tag);

        // Text this build cannot read counts as work waiting.
        Assert.Null(BlobWorkSignal.ParseIdle("{\"state\":\"idle\",\"configurationVersion\":\"x\"}"));
        Assert.Null(BlobWorkSignal.ParseIdle("not json"));
        Assert.Null(BlobWorkSignal.ParseIdle(Encoding.UTF8.GetString(BlobWorkSignal.WaitingBody(DateTime.UtcNow))));
    }

    // ---- Helpers ----

    // A runner host with the memory signals and the tripwire in front of its store.
    private static ProductTestHost Start(StoreTripwire tripwire, Action<IServiceCollection>? more = null, HostSettings? settings = null)
    {
        settings ??= new HostSettings();
        settings.Settings[WorkSignalOptions.SectionName + ":Mode"] = "Memory";
        settings.Services = services =>
        {
            tripwire.Install(services);
            more?.Invoke(services);
        };
        return RunnerHost.Start(settings);
    }

    private static string PathOf(WorkSignalKind kind)
    {
        return kind == WorkSignalKind.Approval ? ApprovalClaims : NoticeClaims;
    }

    private static Task<WorkSignalState> Read(ProductTestHost host, WorkSignalKind kind)
    {
        return host.Get<IWorkSignal>().ReadAsync(kind, CancellationToken.None);
    }

    // Polls on the store until the signal is idle (the first polls of a seeded host may find work the refresh does, whose
    // commits raise the signal again); returns how many polls it took.
    private static async Task<int> PollUntilIdle(ProductTestHost host, WorkSignalKind kind)
    {
        for (int i = 1; i <= 3; i++)
        {
            HttpCall poll = await host.Post(PathOf(kind), Personas.Runner, "{}");
            Assert.True(poll.Status == 200, poll + "\n" + host.Logs);
            if ((await Read(host, kind)).Idle != null)
            {
                return i;
            }
        }

        Assert.Fail("The " + WorkSignalKinds.Name(kind) + " signal did not go idle.\n" + host.Logs);
        return 0;
    }

    private static async Task<(string ApprovalId, string DecisionId)> SubmitIntake(ProductTestHost host)
    {
        JsonNode draft = await host.Call(Personas.Emily, "save_intake_draft", "{\"title\":\"Field inspections app\",\"need\":\"Inspectors fill in paper forms on site and retype them at the office.\",\"proposedKindKey\":\"power-platform-app\"}");
        Assert.True(draft["ok"]!.GetValue<bool>(), draft.ToJsonString() + "\n" + host.Logs);
        string intake = draft["data"]!["recordId"]!.GetValue<string>();
        JsonNode submitted = await host.Call(Personas.Emily, "submit_record", "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\"}");
        Assert.True(submitted["ok"]!.GetValue<bool>(), submitted.ToJsonString());
        JsonNode card = Assert.Single(submitted["data"]!["approvalsRequested"]!.AsArray())!;
        return (card["approvalRecordId"]!.GetValue<string>(), submitted["data"]!["decisionId"]!.GetValue<string>());
    }

    private static WorkSignalOptions BlobOptions()
    {
        return new WorkSignalOptions { Mode = WorkSignalMode.Blob, BlobServiceUri = "https://account.blob.example/", Container = "signals" };
    }

    // The memory signals, with a raise right after the next read (a commit that lands while a claim runs), and counts.
    private sealed class RaceSignal : IWorkSignal
    {
        private readonly MemoryWorkSignal _inner = new();
        private int _reads;
        private int _failedClears;

        public bool RaiseAfterNextRead { get; set; }

        public int Reads => Volatile.Read(ref _reads);

        public int FailedClears => Volatile.Read(ref _failedClears);

        public bool Enabled => true;

        public void Raise(WorkSignalKind kind)
        {
            _inner.Raise(kind);
        }

        public async Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            WorkSignalState state = await _inner.ReadAsync(kind, cancellationToken);
            if (RaiseAfterNextRead)
            {
                RaiseAfterNextRead = false;
                _inner.Raise(kind);
            }

            return state;
        }

        public async Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
        {
            bool cleared = await _inner.TryClearAsync(kind, tag, idle, cancellationToken);
            if (!cleared)
            {
                Interlocked.Increment(ref _failedClears);
            }

            return cleared;
        }
    }

    // A signal whose storage is down: every read fails.
    private sealed class UnreadableSignal : IWorkSignal
    {
        private int _reads;
        private int _clears;

        public int Reads => Volatile.Read(ref _reads);

        public int Clears => Volatile.Read(ref _clears);

        public bool Enabled => true;

        public void Raise(WorkSignalKind kind)
        {
        }

        public Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult(WorkSignalState.Unreadable);
        }

        public Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _clears);
            return Task.FromResult(false);
        }
    }

    // Plays the Blob service: one container, blobs with ETags, If-Match and If-None-Match, and a failure mode.
    private sealed class FakeBlobService : HttpMessageHandler
    {
        private readonly Dictionary<string, (string ETag, byte[] Body)> _blobs = new(StringComparer.Ordinal);
        private bool _container;
        private int _etag;

        public HttpStatusCode? FailWith { get; set; }

        public List<string> Requests { get; } = new();

        // The token and API version of each request, as "Bearer <token>|<version>".
        public List<string> Headers { get; } = new();

        public string Body(string name)
        {
            return Encoding.UTF8.GetString(_blobs.First(b => b.Key.EndsWith("/" + name, StringComparison.Ordinal)).Value.Body);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(Send(request, cancellationToken));
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_blobs)
            {
                string path = request.RequestUri!.PathAndQuery;
                Requests.Add(request.Method.Method + " " + path);
                Headers.Add(request.Headers.Authorization + "|" + string.Join(",", request.Headers.GetValues("x-ms-version")));
                if (FailWith.HasValue)
                {
                    return new HttpResponseMessage(FailWith.Value);
                }

                if (path.EndsWith("?restype=container", StringComparison.Ordinal))
                {
                    bool made = !_container;
                    _container = true;
                    return new HttpResponseMessage(made ? HttpStatusCode.Created : HttpStatusCode.Conflict);
                }

                bool exists = _blobs.TryGetValue(path, out (string ETag, byte[] Body) blob);
                if (request.Method == HttpMethod.Get)
                {
                    if (!exists)
                    {
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    }

                    var found = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob.Body) };
                    found.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(blob.ETag);
                    return found;
                }

                if (!_container)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                if (request.Headers.TryGetValues("If-Match", out IEnumerable<string>? match) && (!exists || match.Single() != blob.ETag))
                {
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                }

                if (request.Headers.TryGetValues("If-None-Match", out IEnumerable<string>? none) && none.Single() == "*" && exists)
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                byte[] body = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
                _blobs[path] = ("\"0x" + (++_etag).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + "\"", body);
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
        }
    }
}

// Stands in front of the host's store and counts every call made through it once armed, so a test can show that a
// request never touched the store. Wraps the store the host registered last, as StoreProbe does.
internal sealed class StoreTripwire
{
    private readonly ConcurrentQueue<string> _calls = new();

    public bool Armed { get; set; }

    public int Calls => _calls.Count;

    public void Reset()
    {
        _calls.Clear();
    }

    public void Install(IServiceCollection services)
    {
        ServiceDescriptor inner = services.Last(d => d.ServiceType == typeof(IProductStore));
        Func<IServiceProvider, object> factory = inner.ImplementationFactory
            ?? throw new InvalidOperationException("The host registers its store with a factory.");
        services.AddSingleton<IProductStore>(sp =>
        {
            IProductStore proxy = DispatchProxy.Create<IProductStore, Forwarder>();
            var forwarder = (Forwarder)(object)proxy;
            forwarder.Inner = (IProductStore)factory(sp);
            forwarder.Tripwire = this;
            return proxy;
        });
    }

    public override string ToString()
    {
        return Calls + " store call(s): " + string.Join(", ", _calls);
    }

    // Public with a parameterless constructor, as DispatchProxy needs.
    public class Forwarder : DispatchProxy
    {
        internal IProductStore? Inner { get; set; }

        internal StoreTripwire? Tripwire { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null || Inner == null || Tripwire == null)
            {
                throw new InvalidOperationException("The tripwire is not set up.");
            }

            if (Tripwire.Armed && targetMethod.Name != nameof(IDisposable.Dispose))
            {
                Tripwire._calls.Enqueue(targetMethod.Name);
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException wrapped) when (wrapped.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(wrapped.InnerException).Throw();
                throw;
            }
        }
    }
}
