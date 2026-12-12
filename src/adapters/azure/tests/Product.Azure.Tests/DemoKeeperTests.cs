using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Tests;

// The demo keeper (wave 10, W10-01). On a demo install the timer of the due-state refresh also asks again, once a day,
// every story approval request that expired or expires within 48 hours, as demo refresh does by hand: get_demo_freshness,
// then renew_approval_request as the platform admin persona, stamped "Web app, demo keeper". It runs in the daily check's
// hour, or in hour 0 UTC when none is set (demo idle cost, 2026-12-11: the timer's other hours open no store). It never
// runs the director, and it is off on every other install, a local run with the demo flag among them.
public sealed class DemoKeeperTests
{
    private const string OperatorId = "00000000-0000-4000-8000-000000000231";

    private static string PersonasFile => System.IO.Path.Combine(TestPaths.Adapter, "seed", "demo-personas.json");

    [Fact]
    public async Task OnADemoInstallTheTimerAsksAgainOnceADayEveryStoryRequestInItsLastTwoDays()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo());
        IRecordStore records = host.Get<IRecordStore>();
        DemoKeeper keeper = host.Get<DemoKeeper>();
        DueStateRefreshRunner timer = host.Get<DueStateRefreshRunner>();
        Assert.True(keeper.IsOn);
        string first = await AskChange(host);
        string decision = records.Get("approval-record", first)!.Text("decision")!;

        // Five days to go: nothing to ask again.
        DemoKeeperRun fresh = keeper.Run("timer")!;
        Assert.Equal("mike", fresh.Persona);
        Assert.Empty(fresh.Renewed);
        Assert.Equal("pending", records.Get("approval-record", first)!.Text("outcomeMeaning"));

        // Three and a half days on, the request is in its last 48 hours. No daily check hour is set, so the refresh itself
        // does not run, and the keeper waits for hour 0 UTC: the timer's other hours do nothing.
        host.Clock.Advance(TimeSpan.FromHours(84));
        DueStateSchedule schedule = host.Get<DueStateSchedule>();
        Assert.NotEqual(DemoKeeper.DefaultHourUtc, host.Clock.UtcNow.Hour);
        Assert.False(schedule.AnyDue(host.Clock.UtcNow));
        Assert.Null(timer.RunIfDue(host.Clock.UtcNow));
        Assert.Equal("pending", records.Get("approval-record", first)!.Text("outcomeMeaning"));

        // In the keeper's hour it asks the request again as Mike Donovan, the platform admin persona.
        DateTime keeperHour = host.Clock.UtcNow.Date.AddDays(1).AddHours(DemoKeeper.DefaultHourUtc).AddMinutes(5);
        Assert.True(schedule.AnyDue(keeperHour));
        Assert.Null(timer.RunIfDue(keeperHour));
        Assert.Equal("cancelled", records.Get("approval-record", first)!.Text("outcomeMeaning"));
        StoredRow second = Assert.Single(Pending(records, decision));
        Assert.NotEqual(first, second.Id);
        Assert.Equal(Personas.MikeId, second.Text("createdByPrincipal"));
        Assert.Equal("Web app, demo keeper", second.Text("clientApp"));
        Assert.True(RecordEndpoints.Moment(second.Text("expiresOn")) > host.Clock.UtcNow.AddHours(DemoKeeper.WithinHours), second.Text("expiresOn"));
        var keeperAudits = records.Query(RowQuery.For("audit-entry")).Where(a => a.Text("clientApp") == "Web app, demo keeper").ToList();
        Assert.NotEmpty(keeperAudits);
        Assert.All(keeperAudits, a => Assert.Equal(Personas.MikeId, a.Text("actor")));

        // The next hour finds nothing to do.
        host.Clock.Advance(TimeSpan.FromHours(1));
        DemoKeeperRun after = keeper.Run("timer")!;
        Assert.Empty(after.Renewed);
        Assert.Empty(after.NotRenewed);

        // Six days on, with no keeper in between, the new request has expired: the keeper asks it again too.
        host.Clock.Advance(TimeSpan.FromDays(6));
        DemoKeeperRun expired = keeper.Run("timer")!;
        Assert.Equal(second.Id, Assert.Single(expired.Renewed).Key);
        Assert.Equal("expired", records.Get("approval-record", second.Id)!.Text("outcomeMeaning"));
        StoredRow third = Assert.Single(Pending(records, decision));
        Assert.True(RecordEndpoints.Moment(third.Text("expiresOn")) > host.Clock.UtcNow.AddHours(DemoKeeper.WithinHours));
    }

    [Fact]
    public async Task TheKeeperIsOffOutsideADemoInstall()
    {
        // A local run, with and without the demo flag: Development is never a demo install for the keeper.
        foreach (bool demoFlag in new[] { false, true })
        {
            var settings = new HostSettings();
            settings.Settings["Product:WebApp:Demo"] = demoFlag ? "true" : "false";
            await using ProductTestHost host = ProductTestHost.Start(settings);
            IRecordStore records = host.Get<IRecordStore>();
            DemoKeeper keeper = host.Get<DemoKeeper>();
            Assert.False(keeper.IsOn);

            System.Text.Json.Nodes.JsonNode draft = await host.Call(Personas.Emily, "save_change_request_draft", ChangeArgs("w10-off"));
            Assert.True(draft["ok"]!.GetValue<bool>(), draft.ToJsonString());
            System.Text.Json.Nodes.JsonNode submitted = await host.Call(Personas.Emily, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + draft["data"]!["recordId"]!.GetValue<string>() + "\"}");
            Assert.True(submitted["ok"]!.GetValue<bool>(), submitted.ToJsonString());
            string request = Assert.Single(submitted["data"]!["approvalsRequested"]!.AsArray())!["approvalRecordId"]!.GetValue<string>();

            host.Clock.Advance(TimeSpan.FromHours(84));
            Assert.Null(keeper.Run("timer"));
            Assert.Null(host.Get<DueStateRefreshRunner>().RunIfDue(host.Clock.UtcNow));
            Assert.False(host.Get<DueStateSchedule>().AnyDue(host.Clock.UtcNow.Date.AddHours(DemoKeeper.DefaultHourUtc)));
            Assert.Equal("pending", records.Get("approval-record", request)!.Text("outcomeMeaning"));
        }
    }

    // A demo install: the Demo environment, the demo flag and the demo personas. No presenter and no runner are needed.
    private static HostSettings Demo()
    {
        HostSettings settings = EntraTokens.Host(ProductDemo.EnvironmentName);
        settings.Settings["Product:WebApp:Demo"] = "true";
        settings.Settings[ProductDemo.PersonasFileKey] = PersonasFile;
        settings.BindingOperations = "[" + RunnerHost.WithoutIntakeConsultations + "]";
        return settings;
    }

    private static string ChangeArgs(string key)
    {
        return "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"changeTypeKey\":\"normal\",\"description\":\"Release 3.5 to production.\",\"plannedTargetId\":\"" + Personas.FieldOpsProd
            + "\",\"title\":\"Inspection Scheduler 3.5\",\"windowStart\":\"2026-12-20T06:00:00Z\",\"windowEnd\":\"2026-12-20T08:00:00Z\",\"clientRequestId\":\"" + key + "\"}";
    }

    // Emily, through the persona switch, drafts and submits a change: one business owner request, five days to answer.
    private static async Task<string> AskChange(ProductTestHost host)
    {
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        HttpCall draft = await host.Send(HttpMethod.Post, "/api/save_change_request_draft", null, ChangeArgs("w10-keeper"), EntraTokens.Bearer(token, "emily"));
        Assert.True(draft.Status == 200, draft + "\n" + host.Logs);
        string change = draft.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Send(HttpMethod.Post, "/api/submit_record", null, "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\",\"clientRequestId\":\"w10-keeper:submit\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(submitted.Status == 200, submitted + "\n" + host.Logs);
        return Assert.Single(submitted.Json!["data"]!["approvalsRequested"]!.AsArray())!["approvalRecordId"]!.GetValue<string>();
    }

    private static System.Collections.Generic.List<StoredRow> Pending(IRecordStore records, string decision)
    {
        return records.Query(RowQuery.For("approval-record").Where("decision", decision)).Where(r => r.Text("outcomeMeaning") == "pending").ToList();
    }
}
