using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Tests;

// The demo presenter (wave 10, W10-02). On a demo install with Product:WebApp:DemoPresenterObjectId and
// Product:WebApp:DemoPresenterFrom set, the approval runner's claim gives a card only for the requests of a decision a demo
// operator asked live through the persona switch after the start; the card asks the presenter, titled for the persona
// it stands for, and the presenter's answer counts as that persona's answer. The story's requests settle with no card
// and stay open on the decision page. Outside a demo install the settings refuse to start, and nothing changes.
public sealed class DemoPresenterTests
{
    // The demo operator: a person signed in to the web app, in none of the demo binding's groups.
    private const string OperatorId = "00000000-0000-4000-8000-000000000231";

    // A placeholder for the presenter's real account: not the fictional prefix of the demo data, as a real ID never is.
    private const string PresenterId = "00000000-0000-4000-9000-000000000901";

    // The runner's app registration (its client ID) and the presenter's start, an hour after the walkthrough starts.
    private const string RunnerClient = "00000000-0000-4000-8000-000000000311";
    private const string From = "2026-11-23T10:00:00Z";

    // Megan Ward, the business owner of Route Planner in the walkthrough estate: a fictional person who is no demo persona.
    private const string MeganId = "00000000-0000-4000-8000-000000000215";

    // Kevin Shaw, the data owner persona of seed/demo-personas.json.
    private const string KevinId = "00000000-0000-4000-8000-000000001119";

    private static string PersonasFile => System.IO.Path.Combine(TestPaths.Adapter, "seed", "demo-personas.json");

    [Fact]
    public async Task OnlyARequestAskedLiveGetsACardAndItAsksThePresenterForThePersona()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo());
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        IRecordStore records = host.Get<IRecordStore>();
        ApprovalOutbox outbox = host.Get<ApprovalOutbox>();

        // 1. Before the presenter's start, Emily asks for a change through the persona switch: a story request.
        string early = await AskChange(host, token, Personas.InspectionScheduler, "Inspection Scheduler 3.0", "w10-early");

        // 2. After the start, the same kind of request made without the persona switch, as the sandbox director's local
        //    server makes it ("Web app", not "Web app, demo operator"): a story request too.
        host.Clock.Advance(TimeSpan.FromHours(2));
        string directed = AskChangeAsDirector(host, "Inspection Scheduler 3.1");

        // 3. After the start, live: Emily asks through the persona switch.
        string live = await AskChange(host, token, Personas.InspectionScheduler, "Inspection Scheduler 3.2", "w10-live");
        Assert.Equal("Web app, demo operator", records.Get("approval-record", live)!.Text("clientApp"));

        HttpCall claim = await Claim(host);
        Assert.True(claim.Status == 200, claim + "\n" + host.Logs);
        JsonNode item = Assert.Single(claim.Json!["data"]!["items"]!.AsArray())!;
        Assert.Equal(live, item["approvalRecordId"]!.GetValue<string>());
        Assert.Equal(2, claim.Json["data"]!["demoPresenter"]!["notAskedLive"]!.GetValue<int>());
        Assert.Equal(0, claim.Json["data"]!["demoPresenter"]!["noPersona"]!.GetValue<int>());
        Assert.Contains("demo presenter", claim.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // The card asks the presenter only, for Sarah Mitchell, the business owner the request asks.
        Assert.StartsWith("For Sarah Mitchell, application owner: Approval requested: ", item["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(new[] { PresenterId }, item["ask"]!["principals"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Empty(item["ask"]!["groups"]!.AsArray());
        Assert.Equal("owner-role", item["ask"]!["kind"]!.GetValue<string>());
        Assert.Equal("sarah", item["demoPersona"]!["name"]!.GetValue<string>());
        Assert.StartsWith("**Demo:** this card is asked of Sarah Mitchell, application owner.", item["detailsMarkdown"]!.GetValue<string>(), StringComparison.Ordinal);

        // The story requests got no card: their rows are settled as cancelled, and the requests stay pending on the page.
        foreach (string story in new[] { early, directed })
        {
            Assert.Equal(ApprovalOutboxStates.Cancelled, outbox.Get(story)!.State);
            Assert.Null(outbox.Get(story)!.CardRef);
            Assert.Equal("pending", records.Get("approval-record", story)!.Text("outcomeMeaning"));
        }

        // 4. The presenter answers the card: it counts as Sarah's answer, and the store keeps no ID of the presenter.
        Assert.Equal(200, (await Sent(host, live, item["claimId"]!.GetValue<string>())).Status);
        DateTime respondedOn = host.Clock.UtcNow.AddMinutes(5);
        HttpCall answer = await Answer(host, item, PresenterId, respondedOn);
        Assert.True(answer.Status == 200, answer + "\n" + host.Logs);
        Assert.True(answer.Json!["data"]!["countsTowardRequirement"]!.GetValue<bool>(), answer.Body);
        StoredRow answered = records.Get("approval-record", live)!;
        Assert.Equal(Personas.SarahId, answered.Text("approver"));
        Assert.True(answered.Flag("approverHoldsRequiredRole"));
        Assert.Equal("approval runner, demo presenter", answered.Text("clientApp"));
        Assert.Contains(records.Query(RowQuery.For("audit-entry").Where("rowId", live)), a => a.Text("clientApp") == "approval runner, demo presenter");
        Assert.DoesNotContain(PresenterId, ((RowStore)host.Get<IProductStore>()).Dump(), StringComparison.OrdinalIgnoreCase);

        // The same answer again replays the first result and writes nothing.
        HttpCall again = await Answer(host, item, PresenterId, respondedOn);
        Assert.True(again.Status == 200, again.ToString());
        Assert.Contains("same Idempotency-Key", again.Json!["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // A later claim offers nothing: the story requests are settled, the live one is answered.
        Assert.Empty((await Claim(host)).Json!["data"]!["items"]!.AsArray());
    }

    [Fact]
    public async Task AProductRoleCardStandsForThePersonaOfTheRoleAndARequestNoPersonaAnswersGetsNoCard()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo());
        host.Clock.Advance(TimeSpan.FromHours(2));
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        IRecordStore records = host.Get<IRecordStore>();

        // An intake Emily submits live asks the platform admin role: the card stands for Mike Donovan, the persona of it.
        string triage = await AskIntake(host, token);

        // A change to Route Planner asks Megan Ward, its business owner, who is no demo persona: no card goes.
        string route = await AskChange(host, token, Personas.RoutePlanner, "Route Planner 2.0", "w10-route");

        HttpCall claim = await Claim(host);
        Assert.True(claim.Status == 200, claim + "\n" + host.Logs);
        JsonNode item = Assert.Single(claim.Json!["data"]!["items"]!.AsArray())!;
        Assert.Equal(triage, item["approvalRecordId"]!.GetValue<string>());
        Assert.Equal("role", item["ask"]!["kind"]!.GetValue<string>());
        Assert.Equal("platform-admin", item["ask"]!["roleKey"]!.GetValue<string>());
        Assert.Equal(new[] { PresenterId }, item["ask"]!["principals"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Empty(item["ask"]!["groups"]!.AsArray());
        Assert.StartsWith("For Mike Donovan, platform admin: ", item["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(1, claim.Json["data"]!["demoPresenter"]!["noPersona"]!.GetValue<int>());
        Assert.Equal(ApprovalOutboxStates.Cancelled, host.Get<ApprovalOutbox>().Get(route)!.State);
        Assert.Equal(new[] { MeganId }, ApprovalRequestCards.StoredAsked(records.Get("approval-record", route)!));

        // The presenter's answer counts as Mike's, who holds the role through his group.
        Assert.Equal(200, (await Sent(host, triage, item["claimId"]!.GetValue<string>())).Status);
        HttpCall answer = await Answer(host, item, PresenterId, host.Clock.UtcNow.AddMinutes(1));
        Assert.True(answer.Status == 200, answer + "\n" + host.Logs);
        Assert.True(answer.Json!["data"]!["countsTowardRequirement"]!.GetValue<bool>(), answer.Body);
        Assert.Equal(Personas.MikeId, records.Get("approval-record", triage)!.Text("approver"));

        // An answer from the presenter to the request no persona stands for is refused, and nothing is written.
        HttpCall refused = await Answer(host, Fake(route), PresenterId, host.Clock.UtcNow.AddMinutes(2));
        Assert.True(refused.Status == 403, refused.ToString());
        Assert.Contains("asks no demo persona", refused.Json!["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("pending", records.Get("approval-record", route)!.Text("outcomeMeaning"));
    }

    [Fact]
    public async Task AskedAgainALiveRequestGetsACardAndAStoryRequestDoesNot()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo());
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        string story = await AskChange(host, token, Personas.InspectionScheduler, "Inspection Scheduler 3.0", "w10-story");
        host.Clock.Advance(TimeSpan.FromHours(2));
        string live = await AskChange(host, token, Personas.InspectionScheduler, "Inspection Scheduler 3.2", "w10-live");

        JsonNode first = Assert.Single((await Claim(host)).Json!["data"]!["items"]!.AsArray())!;
        Assert.Equal(live, first["approvalRecordId"]!.GetValue<string>());
        Assert.Equal(200, (await Sent(host, live, first["claimId"]!.GetValue<string>())).Status);

        // Three and a half days on, both requests are in their last 48 hours, and Emily, who proposed both, asks again.
        host.Clock.Advance(TimeSpan.FromHours(84));
        string storyAgain = await AskAgain(host, token, story);
        string liveAgain = await AskAgain(host, token, live);

        // The new request of the live decision follows its first card to the presenter; the story's stays on the page.
        HttpCall claim = await Claim(host);
        JsonNode item = Assert.Single(claim.Json!["data"]!["items"]!.AsArray())!;
        Assert.Equal(liveAgain, item["approvalRecordId"]!.GetValue<string>());
        Assert.StartsWith("For Sarah Mitchell, application owner: ", item["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(ApprovalOutboxStates.Cancelled, host.Get<ApprovalOutbox>().Get(storyAgain)!.State);
    }

    [Fact]
    public async Task TwoRequestsAskedTogetherStandForTwoPersonasAndBothAnswersCount()
    {
        // The change authorization rule needs two answers, and Kevin Shaw, a demo persona, is a second business owner of
        // Inspection Scheduler: one submit opens two requests at the same moment, each asking Sarah and Kevin.
        HostSettings settings = Demo();
        settings.BindingOperations = "[" + RunnerHost.WithoutIntakeConsultations + ",{\"op\":\"upsert\",\"entity\":\"approval-rule\",\"key\":\"change-auth-owner\",\"values\":{\"minimumCount\":2}}]";
        await using ProductTestHost host = ProductTestHost.Start(settings);
        host.Get<IStoreSeeder>().Seed("owner-assignment", Product.Engine.Core.Canonical.CanonicalJson.Parse(
            "{\"businessApplication\":\"" + Personas.InspectionScheduler + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + KevinId + "\",\"isDeputy\":false,\"startOn\":\"2025-01-06\"}"));
        host.Clock.Advance(TimeSpan.FromHours(2));
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        string[] asked = await AskChangeOfTwo(host, token);
        IRecordStore records = host.Get<IRecordStore>();

        // Each card stands for the next persona in turn, so the presenter answers once as Sarah and once as Kevin.
        JsonNode[] items = (await Claim(host)).Json!["data"]!["items"]!.AsArray().Select(i => i!).OrderBy(i => i["approvalRecordId"]!.GetValue<string>(), StringComparer.Ordinal).ToArray();
        Assert.Equal(asked.OrderBy(i => i, StringComparer.Ordinal), items.Select(i => i["approvalRecordId"]!.GetValue<string>()));
        Assert.Equal(new[] { "sarah", "kevin" }, items.Select(i => i["demoPersona"]!["name"]!.GetValue<string>()));

        // Answered in the other order, each answer still counts as the persona its card named, and the decision is accepted.
        DateTime at = host.Clock.UtcNow;
        foreach (JsonNode item in items.Reverse())
        {
            Assert.Equal(200, (await Sent(host, item["approvalRecordId"]!.GetValue<string>(), item["claimId"]!.GetValue<string>())).Status);
            at = at.AddMinutes(1);
            HttpCall answer = await Answer(host, item, PresenterId, at);
            Assert.True(answer.Status == 200, answer + "\n" + host.Logs);
            Assert.True(answer.Json!["data"]!["countsTowardRequirement"]!.GetValue<bool>(), answer.Body);
        }

        Assert.Equal(new[] { Personas.SarahId, KevinId }, items.Select(i => records.Get("approval-record", i["approvalRecordId"]!.GetValue<string>())!.Text("approver")));
        string decision = records.Get("approval-record", asked[0])!.Text("decision")!;
        Assert.Equal("accepted", records.Get("decision", decision)!.Text("statusMeaning"));
    }

    [Fact]
    public async Task WithoutAPresenterADemoInstallsCardsAskThePeopleAsBefore()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo(presenter: false));
        string token = EntraTokens.Token(EntraTokens.WebApp(OperatorId));
        string early = await AskChange(host, token, Personas.InspectionScheduler, "Inspection Scheduler 3.0", "w10-early");

        HttpCall claim = await Claim(host);
        JsonNode item = Assert.Single(claim.Json!["data"]!["items"]!.AsArray())!;
        Assert.Equal(early, item["approvalRecordId"]!.GetValue<string>());
        Assert.Equal(new[] { Personas.SarahId }, item["ask"]!["principals"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.StartsWith("Approval requested: ", item["title"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(item["demoPersona"]);
        Assert.Null(claim.Json!["data"]!["demoPresenter"]);

        // An answer from an account the card did not ask is relayed as it is: an owner role it does not hold, so it does
        // not count, and no persona stands in for it.
        Assert.Equal(200, (await Sent(host, early, item["claimId"]!.GetValue<string>())).Status);
        HttpCall answer = await Answer(host, item, PresenterId, host.Clock.UtcNow.AddMinutes(1));
        Assert.True(answer.Status == 200, answer + "\n" + host.Logs);
        Assert.False(answer.Json!["data"]!["countsTowardRequirement"]!.GetValue<bool>());
        Assert.Equal(PresenterId, host.Get<IRecordStore>().Get("approval-record", early)!.Text("approver"));
        Assert.Equal("approval runner", host.Get<IRecordStore>().Get("approval-record", early)!.Text("clientApp"));
    }

    [Fact]
    public void ThePresenterSettingsWorkOnlyOnADemoInstallAndAreChecked()
    {
        const string refusal = "Product:WebApp:DemoPresenterObjectId and Product:WebApp:DemoPresenterFrom work only in the Demo environment";

        // The guard both hosts run before they build refuses the settings outside the Demo environment.
        IConfiguration presenter = Config((ProductDemo.PresenterKey, PresenterId), (ProductDemo.PresenterFromKey, From));
        IConfiguration onlyFrom = Config((ProductDemo.PresenterFromKey, From));
        foreach (string environment in new[] { "Production", "Development", "Staging" })
        {
            Assert.Contains(refusal, Assert.Throws<InvalidOperationException>(() => ProductDemo.Validate(Named(environment), presenter)).Message, StringComparison.Ordinal);
            Assert.Contains(refusal, Assert.Throws<InvalidOperationException>(() => ProductDemo.Validate(Named(environment), onlyFrom)).Message, StringComparison.Ordinal);
        }

        ProductDemo.Validate(Named(ProductDemo.EnvironmentName), presenter);

        // The host itself refuses to start with them in Production.
        HostSettings production = EntraTokens.Host("Production");
        production.Seed = false;
        production.Settings[ProductDemo.PresenterKey] = PresenterId;
        production.Settings[ProductDemo.PresenterFromKey] = From;
        Assert.Contains(refusal, StartupFailures.Messages(production), StringComparison.Ordinal);

        // In the Demo environment: a fictional ID, an ID in another form, no start, a start with no time, and an install
        // that is not a demo install are each refused.
        Assert.Contains("names a fictional ID", Failure(s => s.Settings[ProductDemo.PresenterKey] = Personas.SarahId), StringComparison.Ordinal);
        Assert.Contains("a GUID of 36 characters", Failure(s => s.Settings[ProductDemo.PresenterKey] = "{" + PresenterId + "}"), StringComparison.Ordinal);
        Assert.Contains("needs Product:WebApp:DemoPresenterFrom", Failure(s => s.Settings.Remove(ProductDemo.PresenterFromKey)), StringComparison.Ordinal);
        Assert.Contains("is a UTC date and time", Failure(s => s.Settings[ProductDemo.PresenterFromKey] = "2026-11-23"), StringComparison.Ordinal);
        Assert.Contains("works only on a demo install", Failure(s => s.Settings["Product:WebApp:Demo"] = "false"), StringComparison.Ordinal);

        // What the hosts read: a presenter only with the Demo environment, the demo flag and the personas.
        var options = new ProductWebAppOptions { Demo = true, DemoPresenterObjectId = PresenterId.ToUpperInvariant(), DemoPresenterFrom = From };
        options.DemoPersonas.Add(new ProductDemoPersona { Name = "sarah", Label = "Sarah Mitchell", ObjectId = Personas.SarahId, Groups = new[] { Personas.OwnerGroup } });
        DemoPresenter read = DemoPresenter.Of(options, Named(ProductDemo.EnvironmentName))!;
        Assert.Equal(PresenterId, read.ObjectId);
        Assert.Equal(new DateTime(2026, 11, 23, 10, 0, 0, DateTimeKind.Utc), read.FromUtc);
        Assert.Null(DemoPresenter.Of(options, Named("Production")));
        options.Demo = false;
        Assert.Null(DemoPresenter.Of(options, Named(ProductDemo.EnvironmentName)));
    }

    // Wave 10 (W10-03): on a demo install with a presenter, every notice the runner claims goes to the presenter only (one
    // principal, no group), its subject begins "For <persona>: " for the first of its people a demo persona is (or the
    // persona of a role it names), and only notices recorded at or after the start go out. A notice no persona stands for,
    // and one recorded before the start, is settled as skipped with its reason.
    [Fact]
    public async Task EveryNoticeGoesToThePresenterForItsPersonaAndOnlyFromTheStart()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo());
        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0050", "2026-12-14");

        // Before the start (the clock is at 09:00, the start at 10:00): a notice to Sarah, a persona.
        string early = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });

        // After it: Megan (no persona) then Sarah; the platform admin role only; and Megan alone.
        host.Clock.Advance(TimeSpan.FromHours(2));
        string owner = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, dueOn: "2026-12-14", principalIds: new[] { MeganId, Personas.SarahId });
        string role = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow.AddSeconds(1), roleKeys: new[] { "platform-admin" });
        string nobody = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow.AddSeconds(2), principalIds: new[] { MeganId });

        (IReadOnlyList<NoticeItem> items, JsonNode data) = await new FakeNoticeRunner(host, setup: Runner()).Claim();
        Assert.Equal(new[] { owner, role }, items.Select(i => i.AuditEntryId));
        Assert.Equal(3, data["demoPresenter"]!["noticesPerDay"]!.GetValue<int>());
        Assert.Equal(1, data["skipped"]!["before-presenter"]!.GetValue<int>());
        Assert.Equal(1, data["skipped"]!["no-persona"]!.GetValue<int>());

        NoticeItem toSarah = items[0];
        Assert.Equal(new[] { PresenterId }, toSarah.PrincipalIds);
        Assert.Empty(toSarah.GroupIds);
        Assert.Equal("For Sarah Mitchell, application owner: Reminder: review REV-0050 for Inspection Scheduler is due on 2026-12-14", toSarah.Subject);
        Assert.Equal("sarah", toSarah.Json["demoPersona"]!["name"]!.GetValue<string>());
        Assert.StartsWith("Demo: this message is for Sarah Mitchell, application owner.", toSarah.Json["bodyText"]!.GetValue<string>(), StringComparison.Ordinal);

        NoticeItem toMike = items[1];
        Assert.Equal(new[] { PresenterId }, toMike.PrincipalIds);
        Assert.Empty(toMike.GroupIds);
        Assert.StartsWith("For Mike Donovan, platform admin: Reminder: ", toMike.Subject, StringComparison.Ordinal);

        NoticeOutbox outbox = host.Get<NoticeOutbox>();
        Assert.Equal(NoticeSkipReasons.BeforePresenter, outbox.Get(early)!.SkipReason);
        Assert.Equal(NoticeSkipReasons.NoPersona, outbox.Get(nobody)!.SkipReason);
        Assert.Equal(NoticeOutboxStates.Skipped, outbox.Get(nobody)!.State);
    }

    // Wave 10 (W10-03): Product:WebApp:DemoPresenterNoticesPerDay caps the notices the presenter gets in one UTC day; the
    // rest are settled as skipped (demo-cap), the next day has its own count, and 0 sends none. The setting is checked
    // when the host starts.
    [Fact]
    public async Task TheDailyCapHoldsBackTheRestAndZeroSendsNone()
    {
        HostSettings two = Demo();
        two.Settings[ProductDemo.PresenterNoticesPerDayKey] = "2";
        await using (ProductTestHost host = ProductTestHost.Start(two))
        {
            string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0051", "2026-12-14");
            host.Clock.Advance(TimeSpan.FromHours(2));
            string[] ids = Enumerable.Range(0, 3).Select(n => NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow.AddSeconds(n), principalIds: new[] { Personas.SarahId })).ToArray();
            (IReadOnlyList<NoticeItem> items, JsonNode data) = await new FakeNoticeRunner(host, setup: Runner()).Claim();
            Assert.Equal(new[] { ids[0], ids[1] }, items.Select(i => i.AuditEntryId));
            Assert.Equal(1, data["skipped"]!["demo-cap"]!.GetValue<int>());
            Assert.Equal(NoticeSkipReasons.DemoCap, host.Get<NoticeOutbox>().Get(ids[2])!.SkipReason);
            foreach (NoticeItem item in items)
            {
                Assert.Equal(200, (await new FakeNoticeRunner(host, setup: Runner()).Sent(item)).Status);
            }

            // The next UTC day counts again.
            host.Clock.Advance(TimeSpan.FromDays(1));
            string next = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
            Assert.Equal(new[] { next }, (await new FakeNoticeRunner(host, setup: Runner()).Claim()).Items.Select(i => i.AuditEntryId));
        }

        HostSettings none = Demo();
        none.Settings[ProductDemo.PresenterNoticesPerDayKey] = "0";
        await using (ProductTestHost host = ProductTestHost.Start(none))
        {
            string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0052", "2026-12-14");
            host.Clock.Advance(TimeSpan.FromHours(2));
            string id = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
            (IReadOnlyList<NoticeItem> items, JsonNode data) = await new FakeNoticeRunner(host, setup: Runner()).Claim();
            Assert.Empty(items);
            Assert.Equal(1, data["skipped"]!["demo-cap"]!.GetValue<int>());
            Assert.Equal(NoticeOutboxStates.Skipped, host.Get<NoticeOutbox>().Get(id)!.State);
        }

        Assert.Contains("DemoPresenterNoticesPerDay", Failure(s => s.Settings[ProductDemo.PresenterNoticesPerDayKey] = "-1"), StringComparison.Ordinal);
        Assert.Contains("from 0 to 100", Failure(s => s.Settings[ProductDemo.PresenterNoticesPerDayKey] = "101"), StringComparison.Ordinal);
        Assert.Equal(3, new ProductWebAppOptions().DemoPresenterNoticesPerDay);
    }

    // Without a presenter, a demo install's notices go to the people they name, as on any install.
    [Fact]
    public async Task WithoutAPresenterANoticeGoesToItsOwnPeople()
    {
        await using ProductTestHost host = ProductTestHost.Start(Demo(presenter: false));
        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0053", "2026-12-14");
        string id = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
        (IReadOnlyList<NoticeItem> items, JsonNode data) = await new FakeNoticeRunner(host, setup: Runner()).Claim();
        NoticeItem item = Assert.Single(items);
        Assert.Equal(id, item.AuditEntryId);
        Assert.Equal(new[] { Personas.SarahId }, item.PrincipalIds);
        Assert.False(item.Json.AsObject().ContainsKey("demoPersona"));
        Assert.Null(data["demoPresenter"]);
    }

    // ---- Helpers ----

    // A demo install: the Demo environment, the demo flag, the demo personas, the runner's routes on and, unless told
    // otherwise, the presenter. The intake consultations are retired, as for the runner's own tests.
    private static HostSettings Demo(bool presenter = true)
    {
        HostSettings settings = EntraTokens.Host(ProductDemo.EnvironmentName);
        settings.Settings["Product:WebApp:Demo"] = "true";
        settings.Settings[ProductDemo.PersonasFileKey] = PersonasFile;
        settings.Settings[ApprovalRunnerOptions.SectionName + ":Enabled"] = "true";
        settings.BindingOperations = "[" + RunnerHost.WithoutIntakeConsultations + "]";
        if (presenter)
        {
            settings.Settings[ProductDemo.PresenterKey] = PresenterId;
            settings.Settings[ProductDemo.PresenterFromKey] = From;
        }

        return settings;
    }

    private static string Failure(Action<HostSettings> change)
    {
        HostSettings settings = Demo();
        settings.Seed = false;
        change(settings);
        return StartupFailures.Messages(settings);
    }

    private static IConfiguration Config(params (string Key, string Value)[] values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();
    }

    private static IHostEnvironment Named(string name)
    {
        return new HostingEnvironment { EnvironmentName = name, ApplicationName = "Product.Azure.Server", ContentRootPath = TestPaths.ServerProject };
    }

    // The runner's app-only token, as Entra issues it for its app registration with the Approval.Write app role.
    private static Action<HttpRequestMessage> Runner(string? key = null)
    {
        string token = EntraTokens.Token(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["oid"] = Personas.RunnerId,
            ["sub"] = Personas.RunnerId,
            ["tid"] = Personas.Tenant,
            ["azp"] = RunnerClient,
            ["idtyp"] = "app",
            ["roles"] = "Approval.Write",
            ["ver"] = "2.0",
        });
        return request =>
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            if (key != null)
            {
                request.Headers.TryAddWithoutValidation(ApprovalOutcomeEndpoint.IdempotencyHeader, key);
            }
        };
    }

    private static Task<HttpCall> Claim(ProductTestHost host)
    {
        return host.Send(HttpMethod.Post, FakeApprovalRunner.ClaimsPath, null, "{}", Runner());
    }

    private static Task<HttpCall> Sent(ProductTestHost host, string id, string claimId)
    {
        var body = new JsonObject { ["claimId"] = claimId, ["cardRef"] = "approval-card-" + id.Substring(id.Length - 4), ["runnerRunUrl"] = "https://make.powerautomate.example/environments/demo/flows/send-card-and-wait/runs/" + id.Replace("-", string.Empty, StringComparison.Ordinal) };
        return host.Send(HttpMethod.Post, FakeApprovalRunner.SentPath(id), null, body.ToJsonString(), Runner());
    }

    // The answer as the send-card-and-wait flow posts it: the responder's object ID, whether the card asked them, and the
    // Idempotency-Key <record>:<responder>:<respondedOn>.
    private static Task<HttpCall> Answer(ProductTestHost host, JsonNode item, string responder, DateTime respondedOnUtc)
    {
        string id = item["approvalRecordId"]!.GetValue<string>();
        string respondedOn = respondedOnUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        bool asked = item["ask"]?["principals"]?.AsArray().Any(p => string.Equals(p!.GetValue<string>(), responder, StringComparison.OrdinalIgnoreCase)) ?? false;
        var body = new JsonObject
        {
            ["outcome"] = "approval-approved",
            ["approver"] = responder,
            ["approverPrincipalKind"] = "user",
            ["approverActorKind"] = "person",
            ["respondedOn"] = respondedOn,
            ["channel"] = "teams",
            ["approverHoldsRequiredRole"] = asked,
            ["flowRunUrl"] = "https://make.powerautomate.example/environments/demo/flows/send-card-and-wait/runs/" + id.Replace("-", string.Empty, StringComparison.Ordinal),
        };
        return host.Send(HttpMethod.Post, FakeApprovalRunner.OutcomePath(id), null, body.ToJsonString(), Runner(id + ":" + responder + ":" + respondedOn));
    }

    // A claim item for a request no card went out for: only its ID and an ask of the presenter.
    private static JsonNode Fake(string id)
    {
        return new JsonObject { ["approvalRecordId"] = id, ["ask"] = new JsonObject { ["principals"] = new JsonArray(PresenterId) } };
    }

    // Emily, through the persona switch, drafts and submits a change: its one business owner request.
    private static async Task<string> AskChange(ProductTestHost host, string token, string application, string title, string key)
    {
        string args = "{\"businessApplicationId\":\"" + application + "\",\"changeTypeKey\":\"normal\",\"description\":\"" + title + " to production.\",\"plannedTargetId\":\"" + Personas.FieldOpsProd
            + "\",\"title\":\"" + title + "\",\"windowStart\":\"2026-12-10T06:00:00Z\",\"windowEnd\":\"2026-12-10T08:00:00Z\",\"clientRequestId\":\"" + key + "\"}";
        HttpCall draft = await host.Send(HttpMethod.Post, "/api/save_change_request_draft", null, args, EntraTokens.Bearer(token, "emily"));
        Assert.True(draft.Status == 200, draft + "\n" + host.Logs);
        string change = draft.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Send(HttpMethod.Post, "/api/submit_record", null, "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\",\"clientRequestId\":\"" + key + ":submit\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(submitted.Status == 200, submitted + "\n" + host.Logs);
        return Assert.Single(submitted.Json!["data"]!["approvalsRequested"]!.AsArray())!["approvalRecordId"]!.GetValue<string>();
    }

    // Emily, through the persona switch, drafts and submits a change that needs two business owner answers.
    private static async Task<string[]> AskChangeOfTwo(ProductTestHost host, string token)
    {
        string args = "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"changeTypeKey\":\"normal\",\"description\":\"Release 4.0 to production.\",\"plannedTargetId\":\"" + Personas.FieldOpsProd
            + "\",\"title\":\"Inspection Scheduler 4.0\",\"windowStart\":\"2026-12-10T06:00:00Z\",\"windowEnd\":\"2026-12-10T08:00:00Z\",\"clientRequestId\":\"w10-two\"}";
        HttpCall draft = await host.Send(HttpMethod.Post, "/api/save_change_request_draft", null, args, EntraTokens.Bearer(token, "emily"));
        Assert.True(draft.Status == 200, draft + "\n" + host.Logs);
        HttpCall submitted = await host.Send(HttpMethod.Post, "/api/submit_record", null, "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + draft.Json!["data"]!["recordId"]!.GetValue<string>() + "\",\"clientRequestId\":\"w10-two:submit\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(submitted.Status == 200, submitted + "\n" + host.Logs);
        string[] asked = submitted.Json!["data"]!["approvalsRequested"]!.AsArray().Select(r => r!["approvalRecordId"]!.GetValue<string>()).ToArray();
        Assert.Equal(2, asked.Length);
        return asked;
    }

    // Emily, through the persona switch, drafts and submits an intake: its triage request asks the platform admin role.
    private static async Task<string> AskIntake(ProductTestHost host, string token)
    {
        HttpCall draft = await host.Send(HttpMethod.Post, "/api/save_intake_draft", null, "{\"title\":\"Field inspections app\",\"need\":\"Inspectors fill in paper forms on site and retype them at the office.\",\"proposedKindKey\":\"power-platform-app\",\"clientRequestId\":\"w10-intake\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(draft.Status == 200, draft + "\n" + host.Logs);
        string intake = draft.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Send(HttpMethod.Post, "/api/submit_record", null, "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\",\"clientRequestId\":\"w10-intake:submit\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(submitted.Status == 200, submitted + "\n" + host.Logs);
        return Assert.Single(submitted.Json!["data"]!["approvalsRequested"]!.AsArray())!["approvalRecordId"]!.GetValue<string>();
    }

    // Emily asks a request again ("Ask again") through the persona switch; returns the request opened in its place.
    private static async Task<string> AskAgain(ProductTestHost host, string token, string id)
    {
        HttpCall renewed = await host.Send(HttpMethod.Post, "/api/renew_approval_request", null, "{\"approvalRecordId\":\"" + id + "\",\"clientRequestId\":\"w10-again:" + id + "\"}", EntraTokens.Bearer(token, "emily"));
        Assert.True(renewed.Status == 200, renewed + "\n" + host.Logs);
        return renewed.Json!["data"]!["request"]!["approvalRecordId"]!.GetValue<string>();
    }

    // The same change made the way the sandbox director's local server makes it: Emily on the person entry with the web
    // app's own label, not through the persona switch.
    private static string AskChangeAsDirector(ProductTestHost host, string title)
    {
        var backend = host.Get<Product.Mcp.Core.Backend.InProcess.InProcessBackend>();
        var contracts = host.Get<Product.Mcp.Core.Contracts.ContractSet>();
        var caller = new Product.Mcp.Core.Backend.BackendCaller(Product.Engine.Runtime.Callers.CallerEntry.Person, Personas.EmilyId, Product.Engine.Core.Contract.PrincipalKind.User, Personas.WebApp, new[] { Personas.RequesterGroup, Personas.MakerGroup }) { ClientAppLabel = "Web app" };
        Product.Mcp.Core.Backend.BackendSession session = backend.OpenSession(caller, "director").Session!;
        Product.Mcp.Core.Backend.ToolResult Call(string tool, string args)
        {
            Assert.True(contracts.TryGetTool(tool, out Product.Mcp.Core.Contracts.ToolContract contract));
            Product.Mcp.Core.Backend.ToolResult result = backend.Invoke(session, new Product.Mcp.Core.Backend.ToolInvocation(contract, Product.Engine.Core.Canonical.CanonicalJson.Parse(args), "director", Array.Empty<string>(), Array.Empty<string>()));
            Assert.True(result.Ok, tool + ": " + result.Error?.Message);
            return result;
        }

        Product.Mcp.Core.Backend.ToolResult draft = Call("save_change_request_draft", "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"changeTypeKey\":\"normal\",\"description\":\"" + title + " to production.\",\"plannedTargetId\":\""
            + Personas.FieldOpsProd + "\",\"title\":\"" + title + "\",\"windowStart\":\"2026-12-10T06:00:00Z\",\"windowEnd\":\"2026-12-10T08:00:00Z\"}");
        string change = Product.Mcp.Core.Json.Js.Text(draft.Data, "recordId")!;
        Product.Mcp.Core.Backend.ToolResult submitted = Call("submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        string id = Product.Mcp.Core.Json.Js.Text(Product.Mcp.Core.Json.Js.Items(submitted.Data, "approvalsRequested").Single(), "approvalRecordId")!;
        Assert.Equal("Web app", host.Get<IRecordStore>().Get("approval-record", id)!.Text("clientApp"));
        return id;
    }
}
