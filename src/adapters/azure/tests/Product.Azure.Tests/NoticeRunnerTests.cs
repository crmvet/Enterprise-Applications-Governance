using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend.InProcess;
using Xunit;

namespace Product.Azure.Tests;

// The approval runner's notice routes end to end over HTTP (wave 10, W10-03; claim C-094), with a fake runner that plays
// the deliver-notices flow: the daily due-state refresh records a notice as an Audit Entry and the store opens its notice
// outbox row in the same commit; the runner claims it with a lease and gets the channel, the product's subject line and
// bodies, the record link and who to tell (the people, the current owners of the notice's owner role and their deputies,
// and the groups bound to its roles); it reports the message sent or gives it back. A notice with nobody to tell, or
// about a record that is gone, is settled as skipped. Only the approval runner uses the routes.
public sealed class NoticeRunnerTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(900);

    [Fact]
    public async Task TheDailyRefreshRecordsANoticeItsRowOpensInTheSameCommitAndTheRunnerDeliversIt()
    {
        await using ProductTestHost host = RunnerHost.Start(maxClaim: 50);
        (string approvalId, string decisionId) = await SubmitIntake(host);
        IRecordStore records = host.Get<IRecordStore>();

        // Two days on, the daily check repeats the reminder of the triage request (Balanced's approval-reminder repeats
        // every two days, by Outlook) and records it as an Audit Entry. The refresh's own commit opened its notice row.
        host.Clock.Advance(TimeSpan.FromDays(2));
        RuntimeOutcome refreshed = DueStateRefreshRunner.RunOnce(host.Get<EngineRuntime>(), DueStateRefreshRequest.CommandTrigger, dryRun: false, DueStateRefreshRequest.DefaultMaxItems, null, host.Get<InProcessBackend>());
        Assert.True(refreshed.Succeeded, refreshed.ToString() + host.Logs);
        StoredRow entry = Assert.Single(records.Query(RowQuery.For("audit-entry").Where("operation", "reminder-sent")), e => e.Text("rowId") == approvalId);
        NoticeOutboxItem row = Outbox(host).Get(entry.Id)!;
        Assert.Equal(NoticeOutboxStates.Pending, row.State);
        Assert.Equal(RecordEndpoints.Moment(entry.Text("occurredOn")), row.EnqueuedOnUtc);
        IReadOnlyList<StoredRow> notices = records.Query(RowQuery.For("audit-entry")).Where(e => e.Text("operation") is "reminder-sent" or "flag-notice-sent").ToList();
        Assert.Equal(notices.Select(n => n.Id).OrderBy(i => i, StringComparer.Ordinal), host.Get<IProductStore>().NoticeItems(1000).Select(i => i.AuditEntryId).OrderBy(i => i, StringComparer.Ordinal));
        Assert.DoesNotContain("NoticeOutbox", ((RowStore)host.Get<IProductStore>()).Dump(), StringComparison.Ordinal);

        // The claim: the product's words, the decision page, the platform admin role's group, by Outlook.
        var runner = new FakeNoticeRunner(host);
        (IReadOnlyList<NoticeItem> items, _) = await runner.Claim();
        NoticeItem item = Assert.Single(items, i => i.AuditEntryId == entry.Id);
        string number = records.Get("decision", decisionId)!.Text("recordNumber")!;
        string day = RecordEndpoints.Moment(records.Get("approval-record", approvalId)!.Text("requestedOn"))!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("outlook", item.Channel);
        Assert.Equal("repeat", item.Json["notice"]!.GetValue<string>());
        Assert.Equal("approval", item.Json["subjectKind"]!.GetValue<string>());
        Assert.Equal("Reminder: the approval request for " + number + " (Field inspections app) waits for an answer since " + day, item.Subject);
        Assert.Equal("https://product.example.org/records/decision/" + decisionId, item.Json["recordUrl"]!.GetValue<string>());
        Assert.Empty(item.PrincipalIds);
        Assert.Equal(new[] { Personas.PlatformAdminGroup }, item.GroupIds);
        Assert.Contains("Open the record: https://product.example.org/records/decision/" + decisionId, item.Json["bodyText"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://product.example.org/records/decision/" + decisionId + "\">Open the record</a>", item.Json["bodyHtml"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(NoticeOutboxStates.Claimed, Outbox(host).Get(entry.Id)!.State);
        Assert.Equal(host.Clock.UtcNow.Add(Lease), Outbox(host).Get(entry.Id)!.ClaimedUntilUtc);

        // Leased: a second claim does not offer it again.
        Assert.DoesNotContain((await runner.Claim()).Items, i => i.AuditEntryId == entry.Id);

        // The message went out: delivered, and the Admin page says so, apart from the recorded counts.
        HttpCall sent = await runner.Sent(item);
        Assert.True(sent.Status == 200, sent + "\n" + host.Logs);
        Assert.Equal("sent", sent.Json!["data"]!["state"]!.GetValue<string>());
        Assert.False(sent.Json["data"]!["repeated"]!.GetValue<bool>());
        NoticeOutboxItem delivered = Outbox(host).Get(entry.Id)!;
        Assert.Equal("run-0001:" + entry.Id, delivered.MessageRef);
        Assert.Equal(FakeNoticeRunner.RunUrl, delivered.RunnerRunUrl);

        JsonNode admin = await host.Call(Personas.Mike, "get_admin_status", "{}");
        Assert.True(admin["ok"]!.GetValue<bool>(), admin.ToJsonString());
        JsonNode delivery = admin["data"]!["notices"]!["delivery"]!;
        Assert.Equal(1, delivery["delivered"]!.GetValue<int>());
        Assert.Equal(1, delivery["counts"]!["sent"]!.GetValue<int>());
        Assert.Equal(notices.Count, delivery["counts"]!.AsObject().Sum(c => c.Value!.GetValue<int>()));
        Assert.Contains("recorded", admin["summary"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("1 notice delivered in all", admin["summary"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("notices were sent", admin["summary"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClaimTellsTheNoticesPeopleTheCurrentOwnersAndDeputiesAndTheGroupsOfItsRoles()
    {
        await using ProductTestHost host = RunnerHost.Start();
        host.Get<IStoreSeeder>().Seed("owner-assignment", CanonicalJson.Parse(
            "{\"businessApplication\":\"" + Personas.InspectionScheduler + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Personas.JasonId + "\",\"isDeputy\":true,\"startOn\":\"2025-01-06\"}"));
        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0042", "2026-11-20");

        // An escalation to the deputies: the person the notice names, then the current holder of the owner role (Sarah)
        // and its current deputy (Jason), each once, and the group bound to the platform admin role.
        string escalation = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, notice: "escalate", escalated: true, dueOn: "2026-11-20",
            principalIds: new[] { Personas.EmilyId, Personas.SarahId }, roleKeys: new[] { "platform-admin" }, ownerRoleKey: "business-owner", toDeputies: true);

        // A reminder to the owners: the holder only, no deputy, by Teams.
        string reminder = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow.AddSeconds(1), dueOn: "2026-12-14", ownerRoleKey: "business-owner");

        (IReadOnlyList<NoticeItem> items, _) = await new FakeNoticeRunner(host).Claim();
        NoticeItem escalated = Assert.Single(items, i => i.AuditEntryId == escalation);
        Assert.Equal(new[] { Personas.EmilyId, Personas.SarahId, Personas.JasonId }, escalated.PrincipalIds);
        Assert.Equal(new[] { Personas.PlatformAdminGroup }, escalated.GroupIds);
        Assert.Equal("teams", escalated.Channel);
        Assert.Equal("Escalation: review REV-0042 for Inspection Scheduler was due on 2026-11-20; as the deputy, please act", escalated.Subject);
        Assert.Equal("https://product.example.org/records/review/" + review, escalated.Json["recordUrl"]!.GetValue<string>());
        Assert.True(escalated.Json["escalated"]!.GetValue<bool>());
        Assert.True(escalated.Json["toDeputies"]!.GetValue<bool>());
        Assert.Equal("2026-11-20", escalated.Json["dueOn"]!.GetValue<string>());

        NoticeItem reminded = Assert.Single(items, i => i.AuditEntryId == reminder);
        Assert.Equal(new[] { Personas.SarahId }, reminded.PrincipalIds);
        Assert.Empty(reminded.GroupIds);
        Assert.Equal("Reminder: review REV-0042 for Inspection Scheduler is due on 2026-12-14", reminded.Subject);
    }

    [Fact]
    public async Task ANoticeWithNobodyToTellOrAGoneSubjectIsSkippedWithNoItem()
    {
        await using ProductTestHost host = RunnerHost.Start();
        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0043", "2026-12-14");

        // Nobody: no person, and a role no group is bound to.
        string nobody = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, roleKeys: new[] { "no-such-role" });

        // A person who has left (Sarah's leave, confirmed by the platform admin, starts today) is not told either, so the
        // notice has nobody.
        HttpCall leave = await host.Post("/api/record_owner_leave", Personas.MikeWeb, "{\"principalObjectId\":\"" + Personas.SarahId + "\",\"leavesOn\":\"2026-11-23\",\"kind\":\"leave\",\"note\":\"Leaves the organization.\"}");
        Assert.True(leave.Status == 200, leave + "\n" + host.Logs);
        string leaver = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });

        // Gone: the record the notice is about does not exist.
        string gone = NoticeSeed.Record(host, "review", "00000000-0000-4000-9000-0000000000ee", "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });

        (IReadOnlyList<NoticeItem> items, JsonNode data) = await new FakeNoticeRunner(host).Claim();
        Assert.DoesNotContain(items, i => i.AuditEntryId == nobody || i.AuditEntryId == leaver || i.AuditEntryId == gone);
        Assert.Equal(2, data["skipped"]!["no-recipient"]!.GetValue<int>());
        Assert.Equal(1, data["skipped"]!["no-subject"]!.GetValue<int>());
        foreach ((string id, string reason) in new[] { (nobody, NoticeSkipReasons.NoRecipient), (leaver, NoticeSkipReasons.NoRecipient), (gone, NoticeSkipReasons.NoSubject) })
        {
            NoticeOutboxItem skipped = Outbox(host).Get(id)!;
            Assert.Equal(NoticeOutboxStates.Skipped, skipped.State);
            Assert.Equal(reason, skipped.SkipReason);
        }

        // Settled: a later claim never offers them, and a sent report for one is a conflict.
        Assert.Empty((await new FakeNoticeRunner(host).Claim()).Items);
        HttpCall late = await host.Post(FakeNoticeRunner.SentPath(nobody), Personas.Runner, "{\"claimId\":\"claim-x\",\"messageRef\":\"run:1\",\"runnerRunUrl\":\"https://flows.example/run\"}");
        Assert.Equal(409, late.Status);
    }

    [Fact]
    public async Task SentAndReleaseFollowTheClaimAndTheLastAttemptMakesTheNoticeFailed()
    {
        await using ProductTestHost host = RunnerHost.Start(maxAttempts: 3);
        string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0044", "2026-12-14");
        string id = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, channelKey: "outlook", principalIds: new[] { Personas.SarahId });
        var runner = new FakeNoticeRunner(host);

        // A lease that runs out: claimed again under a new claim, with the lapse counted; the old claim is stale.
        NoticeItem first = Assert.Single((await runner.Claim(leaseSeconds: 30)).Items);
        host.Clock.Advance(TimeSpan.FromSeconds(31));
        NoticeItem second = Assert.Single((await runner.Claim()).Items);
        Assert.NotEqual(first.ClaimId, second.ClaimId);
        Assert.Equal(1, Outbox(host).Get(id)!.Attempts);
        Assert.Equal(409, (await runner.Sent(first)).Status);
        Assert.Equal("conflict", (await runner.Release(first)).Json!["error"]!["code"]!.GetValue<string>());

        // A release with a reason from the closed list: pending again with one more attempt.
        Assert.Equal(400, (await runner.Release(second, reason: "nobody home")).Status);
        HttpCall released = await runner.Release(second, reason: "no-address");
        Assert.True(released.Status == 200, released.ToString());
        Assert.Equal("pending", released.Json!["data"]!["state"]!.GetValue<string>());
        Assert.Equal(2, released.Json["data"]!["attempts"]!.GetValue<int>());
        Assert.Equal(409, (await runner.Release(second, reason: "no-address")).Status);

        // The body is closed and the run link is https.
        NoticeItem third = Assert.Single((await runner.Claim()).Items);
        Assert.Equal(400, (await host.Post(FakeNoticeRunner.SentPath(id), Personas.Runner, "{\"claimId\":\"" + third.ClaimId + "\",\"messageRef\":\"x\",\"runnerRunUrl\":\"http://flows.example/run\"}")).Status);
        HttpCall extra = await host.Post(FakeNoticeRunner.SentPath(id), Personas.Runner, "{\"claimId\":\"" + third.ClaimId + "\",\"messageRef\":\"x\",\"runnerRunUrl\":\"https://flows.example/run\",\"cardRef\":\"x\"}");
        Assert.Equal(400, extra.Status);
        Assert.Equal("validation", extra.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Equal(404, (await host.Post(FakeNoticeRunner.SentPath("00000000-0000-4000-9000-0000000000ff"), Personas.Runner, "{\"claimId\":\"c\",\"messageRef\":\"x\",\"runnerRunUrl\":\"https://flows.example/run\"}")).Status);
        Assert.Equal(404, (await host.Post(FakeNoticeRunner.ReleasePath("00000000-0000-4000-9000-0000000000ff"), Personas.Runner, "{\"claimId\":\"c\",\"reason\":\"other\"}")).Status);

        // The third release is the last attempt: failed, never claimed again.
        HttpCall last = await runner.Release(third, reason: "send-failed");
        Assert.Equal("failed", last.Json!["data"]!["state"]!.GetValue<string>());
        Assert.Contains("failed", last.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty((await runner.Claim()).Items);

        // A sent report: done once, repeated as a no-op, and another message for the same claim is a conflict.
        string other = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
        NoticeItem item = Assert.Single((await runner.Claim()).Items);
        Assert.Equal(other, item.AuditEntryId);
        Assert.Equal(200, (await runner.Sent(item)).Status);
        HttpCall repeated = await runner.Sent(item);
        Assert.Equal(200, repeated.Status);
        Assert.True(repeated.Json!["data"]!["repeated"]!.GetValue<bool>());
        Assert.Equal(409, (await runner.Sent(item, messageRef: "run-0002:" + other)).Status);
        Assert.Equal(409, (await runner.Release(item)).Status);
        Assert.Equal(NoticeOutboxStates.Sent, Outbox(host).Get(other)!.State);

        // The claim checks its body as the approval claim does.
        Assert.Equal(400, (await runner.ClaimCall("{\"max\":0}")).Status);
        Assert.Equal(400, (await runner.ClaimCall("{\"leaseSeconds\":5}")).Status);
        Assert.Equal(400, (await runner.ClaimCall("{\"who\":\"me\"}")).Status);
    }

    [Fact]
    public async Task OnlyTheApprovalRunnerUsesTheNoticeRoutesAndTheyAreOffUntilSwitchedOn()
    {
        await using (ProductTestHost host = RunnerHost.Start())
        {
            string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0045", "2026-12-14");
            string id = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
            NoticeOutboxItem before = Outbox(host).Get(id)!;
            string body = "{\"claimId\":\"c\",\"messageRef\":\"x\",\"runnerRunUrl\":\"https://flows.example/run\"}";
            foreach (string route in new[] { FakeNoticeRunner.ClaimsPath, FakeNoticeRunner.SentPath(id), FakeNoticeRunner.ReleasePath(id) })
            {
                Assert.Equal(401, (await host.Post(route, null, "{}")).Status);

                // A maker through an AI client, a platform admin on the web app, an agent user and a pipeline: refused by
                // the route's policy. The Approval.Write app role alone is not enough either: the workload must hold a
                // current approval writer Workload Grant.
                foreach (Persona persona in new[] { Personas.Emily, Personas.Mike, Personas.MikeWeb, Personas.Agent, Personas.Pipeline, Personas.UnknownWorkload, Personas.PipelineAsRunner })
                {
                    HttpCall refused = await host.Post(route, persona, route == FakeNoticeRunner.ClaimsPath ? "{}" : body);
                    Assert.True(refused.Status == 403, persona.Name + " on " + route + ": " + refused);
                    Assert.Equal("not_authorized", refused.Json!["error"]!["code"]!.GetValue<string>());
                }
            }

            Assert.Equal(before.RowVersion, Outbox(host).Get(id)!.RowVersion);
            Assert.Single((await new FakeNoticeRunner(host).Claim()).Items);
        }

        await using (ProductTestHost host = RunnerHost.Start(enabled: false))
        {
            string review = NoticeSeed.Review(host, Personas.InspectionScheduler, "REV-0046", "2026-12-14");
            string id = NoticeSeed.Record(host, "review", review, "review", Personas.InspectionScheduler, host.Clock.UtcNow, principalIds: new[] { Personas.SarahId });
            HttpCall off = await new FakeNoticeRunner(host).ClaimCall();
            Assert.Equal(404, off.Status);
            Assert.Equal("not_found", off.Json!["error"]!["code"]!.GetValue<string>());

            // The notice outbox fills either way, so switching the routes on later finds the work.
            Assert.Equal(NoticeOutboxStates.Pending, Outbox(host).Get(id)!.State);
        }
    }

    // ---- Helpers ----

    // Emily, through Claude Code, files and submits an intake; the engine opens one triage card for a platform admin.
    // What a decision did to a person's own work reaches them with the answer, not at the next daily check: a rejection
    // tells the requester the request is back, and a decline says how it was decided. The message never carries the reason
    // somebody typed, and links to the request, where it stands.
    [Fact]
    public async Task ARequesterIsToldAtOnceThatTheRequestCameBackAndHowItWasDecided()
    {
        await using ProductTestHost host = RunnerHost.Start(maxClaim: 50);
        IRecordStore records = host.Get<IRecordStore>();
        var runner = new FakeNoticeRunner(host);
        (string approval, string decision) = await SubmitIntake(host);
        string intake = records.Get("decision", decision)!.Text("subjectIntakeRequest")!;
        HttpCall rejected = await host.Post("/api/answer_approval", Personas.MikeWeb, "{\"approvalRecordId\":\"" + approval + "\",\"answer\":\"reject\",\"reason\":\"Name the sites it covers.\"}");
        Assert.True(rejected.Status == 200, rejected.ToString());

        NoticeItem back = Assert.Single((await runner.Claim()).Items);
        Assert.Equal("returned", back.Json["notice"]!.GetValue<string>());
        Assert.Equal("teams", back.Channel);
        Assert.Equal(new[] { Personas.EmilyId }, back.PrincipalIds);
        Assert.Empty(back.GroupIds);
        Assert.Equal("Sent back: the intake request Field inspections app went back to its draft; open it to see why, change it and submit it again", back.Subject);
        Assert.Equal("https://product.example.org/records/intake-request/" + intake, back.Json["recordUrl"]!.GetValue<string>());
        string body = back.Json["bodyText"]!.GetValue<string>();
        Assert.DoesNotContain("Name the sites", body, StringComparison.Ordinal);
        Assert.DoesNotContain("daily check", body, StringComparison.Ordinal);
        Assert.Equal(200, (await runner.Sent(back)).Status);

        // Submitted again, and declined by the platform admin with a decision of its own.
        JsonNode again = await host.Call(Personas.Emily, "submit_record", "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\"}");
        Assert.True(again["ok"]!.GetValue<bool>(), again.ToJsonString());
        JsonNode proposed = await host.Call(Personas.Mike, "save_decision_proposal", "{\"decisionTypeKey\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake
            + "\",\"statement\":\"Not this year\",\"context\":\"The field team has a tool for it\",\"proposedOutcomeKey\":\"decline\",\"reason\":\"Covered already\"}");
        Assert.True(proposed["ok"]!.GetValue<bool>(), proposed.ToJsonString());
        JsonNode asked = await host.Call(Personas.Mike, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + proposed["data"]!["recordId"]!.GetValue<string>() + "\"}");
        string card = asked["data"]!["approvalsRequested"]!.AsArray().Single(r => !r!["isConsultation"]!.GetValue<bool>())!["approvalRecordId"]!.GetValue<string>();
        HttpCall declined = await host.Post("/api/answer_approval", Personas.MikeWeb, "{\"approvalRecordId\":\"" + card + "\",\"answer\":\"approve\",\"reason\":\"Covered already.\"}");
        Assert.True(declined.Status == 200, declined.ToString());

        NoticeItem decided = Assert.Single((await runner.Claim()).Items);
        Assert.Equal("decided", decided.Json["notice"]!.GetValue<string>());
        Assert.Equal("Decided: the intake request Field inspections app is decided: Decline", decided.Subject);
        Assert.Equal(new[] { Personas.EmilyId }, decided.PrincipalIds);
        Assert.DoesNotContain("Covered already", decided.Json["bodyText"]!.GetValue<string>(), StringComparison.Ordinal);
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

    private static NoticeOutbox Outbox(ProductTestHost host)
    {
        return new NoticeOutbox(host.Get<IProductStore>());
    }
}
