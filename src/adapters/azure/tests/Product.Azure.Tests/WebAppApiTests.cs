using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Tests;

// The REST API as the product's web app calls it: a token the web app asked for (its azp is one of
// Product:WebApp:ClientIds) is the person entry, so the engine runs as the person; every other client is an AI client
// acting for the person and passes the Known Client check, as on the MCP endpoint. The person reads and writes here
// (D-36), within the Tool Policy and the engine's guards; an AI client reads here and writes through the MCP endpoint.
public sealed class WebAppApiTests
{
    private const string Intake = "{\"title\":\"Field inspections app\",\"need\":\"Inspectors fill in paper forms on site and retype them at the office.\",\"proposedKindKey\":\"power-platform-app\"}";

    private const string RiskAcceptance = "{\"decisionTypeKey\":\"risk-acceptance\",\"subjectKind\":\"business-application\",\"subjectId\":\"" + Personas.InspectionScheduler
        + "\",\"statement\":\"Accept the paper checklist risk\",\"context\":\"Inspectors keep a paper copy while the app is offline\",\"proposedOutcomeKey\":\"accept\",\"reason\":\"Low impact\"}";

    // D-41, question 7, as the product owner changed it (data taxonomy slice 3): a data use whose governing rule is never is refused
    // when it is saved, for a person on the REST API too, and the refusal names the rule, the domain and where it is set.
    // The same person's use of data the rule allows is saved, confirmed, as the person's own act (D-36).
    [Fact]
    public async Task APersonsDataUseThatBreaksANeverRuleIsRefusedOnTheRestApi()
    {
        const string tree = "[{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"field-safety\",\"values\":{\"label\":\"Field safety\",\"levelKey\":\"domain\",\"classificationKey\":\"restricted\",\"aiUseRule\":\"never\"}},"
            + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"field-schedules\",\"values\":{\"label\":\"Field schedules\",\"levelKey\":\"domain\",\"classificationKey\":\"public\"}}]";
        await using ProductTestHost host = ProductTestHost.Start(new HostSettings { DraftOperations = tree });
        string use = "{\"applicationId\":\"" + Personas.InspectionScheduler + "\",\"domainKey\":\"field-safety\",\"access\":\"read\",\"purpose\":\"Summarize safety findings for inspectors.\",\"reachesAi\":true}";

        HttpCall refused = await host.Post("/api/save_data_use", Personas.NadiaWeb, use);
        Assert.True(refused.Status == 422, refused.ToString());
        Assert.Equal("rule_violation", refused.Json!["error"]!["code"]!.GetValue<string>());
        string message = refused.Json["error"]!["message"]!.GetValue<string>();
        Assert.Contains("Data rule never", message, StringComparison.Ordinal);
        Assert.Contains("Field safety", message, StringComparison.Ordinal);

        HttpCall saved = await host.Post("/api/save_data_use", Personas.NadiaWeb, use.Replace("field-safety", "field-schedules"));
        Assert.True(saved.Status == 200, saved.ToString());
        Assert.Equal("registered", saved.Json!["data"]!["status"]!["meaning"]!.GetValue<string>());
        Assert.Equal("person", saved.Json["data"]!["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Equal("not-needed", saved.Json["data"]!["use"]!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheWebAppsSessionIsThePersonAndAnAiClientsIsTheAiClient()
    {
        await using ProductTestHost host = ProductTestHost.Start();

        HttpCall web = await host.Get("/api/me", Personas.NadiaWeb);
        Assert.True(web.Status == 200, web.ToString());
        Assert.Equal("person", web.Json!["actorKind"]!.GetValue<string>());
        Assert.Equal("Nadia Ferreira", web.Json["name"]!.GetValue<string>());
        Assert.Equal(Personas.NadiaId, web.Json["objectId"]!.GetValue<string>());
        Assert.Contains(web.Json["roles"]!.AsArray(), r => r!["roleKey"]!.GetValue<string>() == "application-owner");

        HttpCall ai = await host.Get("/api/me", Personas.Nadia);
        Assert.Equal(200, ai.Status);
        Assert.Equal("ai-client-for-person", ai.Json!["actorKind"]!.GetValue<string>());

        // The same roles on both entries: roles come from the groups and the configuration, never from the entry.
        Assert.Equal(Roles(web.Json), Roles(ai.Json));
    }

    [Fact]
    public async Task ThePagesReadThroughTheWebAppAndTheEngineStampsThePersonNotAnAiClient()
    {
        var contexts = new List<StoreCallContext>();
        var settings = new HostSettings { Services = services => services.AddSingleton<IStartupFilter>(new CallContextRecorder(contexts)) };
        await using ProductTestHost host = ProductTestHost.Start(settings);

        foreach ((string tool, string input) in new[]
        {
            ("get_portfolio_summary", "{}"),
            ("find_applications", "{\"text\":\"inspection\"}"),
            ("get_application_card", "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\"}"),
            ("get_dependency_impact", "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\"}"),
        })
        {
            HttpCall call = await host.Post("/api/" + tool, Personas.NadiaWeb, input);
            Assert.True(call.Status == 200 && call.Json!["ok"]!.GetValue<bool>(), tool + " answered " + call);
        }

        // SESSION_CONTEXT carries the person: the person entry, the actor kind person, no On Behalf Of, the web app.
        StoreCallContext person = contexts.Last();
        Assert.Equal(Personas.NadiaId, person.PrincipalId);
        Assert.Equal(CallerEntry.Person, person.Entry);
        Assert.Equal(ActorKindMeaning.Person, person.ActorKind);
        Assert.Null(person.OnBehalfOfId);
        Assert.Equal("Web app", person.ClientApp);
        Assert.Contains("application-owner", person.RoleKeys);

        // The same person through Claude Code is the AI client acting for her.
        HttpCall viaAi = await host.Post("/api/get_portfolio_summary", Personas.Nadia, "{}");
        Assert.Equal(200, viaAi.Status);
        StoreCallContext ai = contexts.Last();
        Assert.Equal(CallerEntry.AiClient, ai.Entry);
        Assert.Equal(ActorKindMeaning.AiClientForPerson, ai.ActorKind);
        Assert.Equal(Personas.NadiaId, ai.OnBehalfOfId);
    }

    [Fact]
    public async Task APersonFilesAndSubmitsAnIntakeInTheWebAppAsThePerson()
    {
        var contexts = new List<StoreCallContext>();
        var settings = new HostSettings { Services = services => services.AddSingleton<IStartupFilter>(new CallContextRecorder(contexts)) };
        await using ProductTestHost host = ProductTestHost.Start(settings);
        IRecordStore records = host.Get<IRecordStore>();

        // The draft is the person's own act: actor kind person, no On Behalf Of, not AI created, the web app verified.
        HttpCall draft = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, Intake);
        Assert.True(draft.Status == 200 && draft.Json!["ok"]!.GetValue<bool>(), draft.ToString());
        JsonNode data = draft.Json!["data"]!;
        Assert.Equal("person", data["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Null(data["performedBy"]!["onBehalfOf"]);
        Assert.False(data["isAiCreated"]!.GetValue<bool>());
        string intake = data["recordId"]!.GetValue<string>();
        StoredRow row = records.Get("intake-request", intake)!;
        Assert.Equal("person", row.Text("performedByActorKind"));
        Assert.Null(row.Text("onBehalfOf"));
        Assert.False(row.Flag("isAiCreated"));
        Assert.Equal("Web app", row.Text("clientApp"));
        Assert.True(row.Flag("clientAppVerified"));

        // SESSION_CONTEXT names the person on the write, as on a read.
        StoreCallContext written = contexts.Last();
        Assert.Equal(Personas.PriyaId, written.PrincipalId);
        Assert.Equal(CallerEntry.Person, written.Entry);
        Assert.Equal(ActorKindMeaning.Person, written.ActorKind);
        Assert.Null(written.OnBehalfOfId);

        // Submitted by the person, the intake decision stays proposed and approval cards start: only people answer them.
        HttpCall submitted = await host.Post("/api/submit_record", Personas.PriyaWeb, "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\"}");
        Assert.True(submitted.Status == 200 && submitted.Json!["ok"]!.GetValue<bool>(), submitted.ToString());
        Assert.Equal("person", submitted.Json!["data"]!["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.NotEmpty(submitted.Json["data"]!["approvalsRequested"]!.AsArray());
        string decision = submitted.Json["data"]!["decisionId"]!.GetValue<string>();
        Assert.Equal("proposed", records.Get("decision", decision)!.Text("statusMeaning"));
        IReadOnlyList<StoredRow> approvals = records.Query(RowQuery.For("approval-record").Where("decision", decision));
        Assert.NotEmpty(approvals);
        Assert.All(approvals, r => Assert.Equal("pending", r.Text("outcomeMeaning")));
    }

    // A tool's arguments with a lone surrogate (half of a UTF-16 pair), escaped, in a key, another value or a property
    // name, are refused on the REST API as validation (400) with the field body, before the engine runs (document 25,
    // B25-28). The words name valid Unicode text and never repeat the key. Nothing is written to the SQLite store. A
    // whole pair is valid text, and the same draft is saved.
    [Fact]
    public async Task AToolBodyWithALoneSurrogateIs400()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        string dump = ((RowStore)host.Get<IProductStore>()).Dump();
        string draft = Intake.TrimEnd('}');

        foreach (string body in new[]
        {
            draft + ",\"clientRequestId\":\"web-7\\ud800\"}",
            draft + ",\"clientRequestId\":\"\\udc00web-7\"}",
            Intake.Replace("Field inspections app", "Field inspections \\ude00 app", StringComparison.Ordinal),
            Intake.Replace("\"title\"", "\"title\\ud83d\"", StringComparison.Ordinal),
        })
        {
            HttpCall refused = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, body);
            Assert.True(refused.Status == 400, refused.ToString());
            Assert.Equal("validation", refused.Json!["error"]!["code"]!.GetValue<string>());
            Assert.Equal("body", refused.Json["error"]!["field"]!.GetValue<string>());
            Assert.Equal("The body is the tool's arguments as one JSON object, sent as application/json, with every string valid Unicode text.", refused.Json["error"]!["message"]!.GetValue<string>());
            Assert.DoesNotContain("web-7", refused.Body, StringComparison.Ordinal);
        }

        Assert.Equal(dump, ((RowStore)host.Get<IProductStore>()).Dump());

        HttpCall saved = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, draft + ",\"clientRequestId\":\"web-7\\ud83d\\ude00\"}");
        Assert.True(saved.Status == 200, saved.ToString());
        Assert.True(saved.Json!["data"]!["created"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnAiClientStillWritesOnlyThroughTheMcpEndpointAndNoToolApproves()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        // The same person through Claude Code on the REST API: the write tools are served on the MCP endpoint.
        foreach ((string tool, string input) in new[]
        {
            ("save_intake_draft", Intake),
            ("submit_record", "{\"subjectKind\":\"intake-request\",\"subjectId\":\"00000000-0000-4000-9000-000000000001\"}"),
            ("save_decision_proposal", "{}"),
        })
        {
            HttpCall call = await host.Post("/api/" + tool, Personas.Priya, input);
            Assert.Equal(404, call.Status);
            Assert.Equal("not_found", call.Json!["error"]!["code"]!.GetValue<string>());
            Assert.Contains("MCP endpoint", call.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        // No approve tool on any entry, and the approval outcome route is closed to a person's token.
        Assert.Equal(404, (await host.Post("/api/approve_decision", Personas.OwenWeb, "{}")).Status);
        HttpCall outcome = await host.Post("/engine/v1/approval-records/00000000-0000-4000-9000-000000000001/outcome", Personas.OwenWeb, "{}");
        Assert.Equal(403, outcome.Status);
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());
    }

    [Fact]
    public async Task APersonWithoutTheRoleOrTheRightIsRefusedAndNothingIsWritten()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        IRecordStore records = host.Get<IRecordStore>();
        string intake = (await host.Post("/api/save_intake_draft", Personas.PriyaWeb, Intake)).Json!["data"]!["recordId"]!.GetValue<string>();
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        // The Tool Policy: a portfolio reader holds no role that may file an intake.
        HttpCall reader = await host.Post("/api/save_intake_draft", Personas.MateoWeb, Intake);
        Assert.True(reader.Status == 403, reader.ToString());
        Assert.Equal("not_authorized", reader.Json!["error"]!["code"]!.GetValue<string>());

        // Past the Tool Policy, the guards: only the intake's requester or creator submits it, and the platform admin is
        // neither.
        HttpCall notMine = await host.Post("/api/submit_record", Personas.OwenWeb, "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\"}");
        Assert.True(notMine.Status == 403, notMine.ToString());
        Assert.Equal("not_authorized", notMine.Json!["error"]!["code"]!.GetValue<string>());

        // The engine's proposal right (decision.propose-not-allowed): Priya is the technical owner of Inspection Scheduler,
        // but in Balanced only its business owner holds a letter for a risk acceptance. The answer names who holds it.
        HttpCall noLetter = await host.Post("/api/save_decision_proposal", Personas.PriyaWeb, RiskAcceptance);
        Assert.True(noLetter.Status == 403, noLetter.ToString());
        Assert.Equal("not_authorized", noLetter.Json!["error"]!["code"]!.GetValue<string>());
        string message = noLetter.Json["error"]!["message"]!.GetValue<string>();
        Assert.Contains("risk-acceptance", message, StringComparison.Ordinal);
        Assert.Contains("business-owner", message, StringComparison.Ordinal);

        // Nothing written but the three refused writes, each recorded with the tool and the code (document 25, B25-13).
        Assert.Equal(StoreDumps.WithoutAudit(before), StoreDumps.WithoutAudit(host));
        Assert.Equal(new[] { "save_decision_proposal", "save_intake_draft", "submit_record" }, StoreDumps.Refusals(host).Select(r => r.Text("entityName")).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.All(StoreDumps.Refusals(host), r => Assert.Equal("person", r.Text("actorKind")));

        // Nadia, the business owner, holds the accountable letter: her proposal is recorded as proposed, as her own act.
        HttpCall owner = await host.Post("/api/save_decision_proposal", Personas.NadiaWeb, RiskAcceptance);
        Assert.True(owner.Status == 200 && owner.Json!["ok"]!.GetValue<bool>(), owner.ToString());
        Assert.Equal("person", owner.Json!["data"]!["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Equal("proposed", owner.Json["data"]!["status"]!["meaning"]!.GetValue<string>());
        Assert.Equal("business-owner", owner.Json["data"]!["decider"]!["accountableOwnerRoleKey"]!.GetValue<string>());
        Assert.Equal("proposed", records.Get("decision", owner.Json["data"]!["recordId"]!.GetValue<string>())!.Text("statusMeaning"));
    }

    // D-38: a person answers the approval request they were asked on the product's decision page, through answer_approval
    // on the web app's entry. The engine records the answer only for the signed-in person the request asks (the token
    // names the responder), counts it as it counts a card's answer, and moves the decision; the outbox row settles in the
    // same transaction, so no card goes out for it.
    [Fact]
    public async Task APersonAnswersTheirApprovalOnTheWebPageAndTheEngineMovesTheDecision()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        IRecordStore records = host.Get<IRecordStore>();
        (string decision, string record) = await SubmittedRiskAcceptance(host);
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        // Priya is Inspection Scheduler's technical owner, not its business owner: the request does not ask her.
        HttpCall notAsked = await host.Post("/api/answer_approval", Personas.PriyaWeb, Answer(record, "approve", "Looks fine"));
        Assert.True(notAsked.Status == 403, notAsked.ToString());
        Assert.Equal("not_authorized", notAsked.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Contains("business-owner", notAsked.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        // The risk acceptance rule asks for a typed reason, so an approval without one is refused, naming the field.
        HttpCall noReason = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(record, "approve"));
        Assert.True(noReason.Status == 400, noReason.ToString());
        Assert.Equal("reason", noReason.Json!["error"]!["field"]!.GetValue<string>());

        // Nothing written but Priya's refused answer: a refusal by a rule is recorded, a missing input is not.
        Assert.Equal(StoreDumps.WithoutAudit(before), StoreDumps.WithoutAudit(host));
        StoredRow refusedAnswer = Assert.Single(StoreDumps.Refusals(host));
        Assert.Equal(Personas.PriyaId, refusedAnswer.Text("actor"));
        Assert.Equal(record, refusedAnswer.Text("rowId"));

        HttpCall answered = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(record, "approve", "The paper copy covers the offline gap."));
        Assert.True(answered.Status == 200 && answered.Json!["ok"]!.GetValue<bool>(), answered.ToString());
        JsonNode data = answered.Json!["data"]!;
        Assert.Equal("approved", data["status"]!["meaning"]!.GetValue<string>());
        Assert.Equal("person", data["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Null(data["performedBy"]!["onBehalfOf"]);
        Assert.Equal(Personas.NadiaId, data["performedBy"]!["principal"]!["objectId"]!.GetValue<string>());
        Assert.True(data["countsTowardRequirement"]!.GetValue<bool>());
        Assert.Equal("accepted", data["decisionStatus"]!["meaning"]!.GetValue<string>());

        StoredRow row = records.Get("approval-record", record)!;
        Assert.Equal(Personas.NadiaId, row.Text("approver"));
        Assert.Equal("person", row.Text("approverActorMeaning"));
        Assert.Equal("in-app", row.Text("channel"));
        Assert.Equal("The paper copy covers the offline gap.", row.Text("typedReason"));
        Assert.Equal("accepted", records.Get("decision", decision)!.Text("statusMeaning"));
        Assert.Equal(ApprovalOutboxStates.Answered, new ApprovalOutbox(host.Get<IProductStore>()).Get(record)!.State);

        // An answer is written once: the same answer again is a conflict, and nothing changes.
        string after = ((RowStore)host.Get<IProductStore>()).Dump();
        HttpCall again = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(record, "approve", "Once more"));
        Assert.True(again.Status == 409, again.ToString());
        Assert.Equal(after, ((RowStore)host.Get<IProductStore>()).Dump());
    }

    // D-38: step-up sign-in is a setting, off by default and in the demo. With it on, an answer from a sign-in that does
    // not say when it happened is refused with step_up_required (401) and a claims challenge header, and nothing is
    // written; a check (validateOnly) writes nothing, so it needs no fresh sign-in. The web app signs the person in again.
    [Fact]
    public async Task WithStepUpOnAnAnswerNeedsAFreshSignIn()
    {
        var settings = new HostSettings();
        settings.Settings["Product:WebApp:StepUp:Mode"] = "FreshSignIn";
        settings.Settings["Product:WebApp:StepUp:MaxAgeMinutes"] = "10";
        await using ProductTestHost host = ProductTestHost.Start(settings);
        (string decision, string record) = await SubmittedRiskAcceptance(host);
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        HttpCall refused = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(record, "approve", "The paper copy covers the offline gap."));
        Assert.True(refused.Status == 401, refused.ToString());
        Assert.Equal("step_up_required", refused.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Contains("insufficient_claims", refused.Headers["WWW-Authenticate"], StringComparison.Ordinal);
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());
        Assert.Equal("proposed", host.Get<IRecordStore>().Get("decision", decision)!.Text("statusMeaning"));

        HttpCall check = await host.Post("/api/answer_approval", Personas.NadiaWeb, "{\"approvalRecordId\":\"" + record + "\",\"answer\":\"approve\",\"reason\":\"Fine\",\"validateOnly\":true}");
        Assert.True(check.Status == 200, check.ToString());
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());
    }

    // AI never approves: Claude Code acting for the business owner is refused answer_approval on the REST API and on the
    // MCP endpoint, which does not list it; an app-only token is refused before any tool runs. Nothing is written.
    [Fact]
    public async Task AnAiClientOrAWorkloadNeverAnswersAnApprovalOnAnyEntry()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        (string decision, string record) = await SubmittedRiskAcceptance(host);
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        HttpCall rest = await host.Post("/api/answer_approval", Personas.Nadia, Answer(record, "approve", "Fine"));
        Assert.True(rest.Status == 403, rest.ToString());
        Assert.Equal("ai_cannot_do_this", rest.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Contains("AI never approves", rest.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        JsonNode mcp = await host.Call(Personas.Nadia, "answer_approval", Answer(record, "approve", "Fine"));
        Assert.Equal("ai_cannot_do_this", mcp["error"]!["code"]!.GetValue<string>());
        HttpCall list = await host.Mcp(Personas.AllRoles, "tools/list");
        Assert.DoesNotContain(list.Json!["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "answer_approval");

        HttpCall runner = await host.Post("/api/answer_approval", Personas.Runner, Answer(record, "approve", "Fine"));
        Assert.True(runner.Status == 403, runner.ToString());

        // Nothing written but the two refused AI calls, on REST and on MCP; the app-only token never reached a tool.
        Assert.Equal(StoreDumps.WithoutAudit(before), StoreDumps.WithoutAudit(host));
        Assert.Equal(2, StoreDumps.Refusals(host).Count);
        Assert.All(StoreDumps.Refusals(host), r => Assert.Equal("ai-client-for-person", r.Text("actorKind")));
        Assert.Equal("pending", host.Get<IRecordStore>().Get("approval-record", record)!.Text("outcomeMeaning"));
        Assert.Equal("proposed", host.Get<IRecordStore>().Get("decision", decision)!.Text("statusMeaning"));
    }

    // The Approvals list and the decision page read through the REST API (document 24, tools 53 and 54). The request asks
    // Nadia, so the web app offers her answer_approval; Claude Code acting for her reads the same list with no next tool.
    // The decision page evaluates the rules while the decision is proposed and shows the stored records once it is
    // settled. Reads write nothing.
    [Fact]
    public async Task TheApprovalsListAndTheDecisionPageReadThroughTheWebApp()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        (string decision, string record) = await SubmittedRiskAcceptance(host);
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        HttpCall mine = await host.Post("/api/list_approvals", Personas.NadiaWeb, "{\"view\":\"mine\"}");
        Assert.True(mine.Status == 200, mine.ToString());
        JsonNode item = Assert.Single(mine.Json!["data"]!["items"]!.AsArray(), i => i!["approvalRecordId"]!.GetValue<string>() == record)!;
        Assert.Equal("answer_approval", item["nextTool"]!.GetValue<string>());
        Assert.True(item["isOwnProposal"]!.GetValue<bool>());
        Assert.Equal("business-owner", item["askedOwnerRole"]!["key"]!.GetValue<string>());

        HttpCall viaAi = await host.Post("/api/list_approvals", Personas.Nadia, "{\"view\":\"mine\"}");
        Assert.True(viaAi.Status == 200, viaAi.ToString());
        Assert.Null(Assert.Single(viaAi.Json!["data"]!["items"]!.AsArray(), i => i!["approvalRecordId"]!.GetValue<string>() == record)!["nextTool"]);

        HttpCall page = await host.Post("/api/get_decision", Personas.NadiaWeb, "{\"decisionId\":\"" + decision + "\"}");
        Assert.True(page.Status == 200, page.ToString());
        JsonNode data = page.Json!["data"]!;
        Assert.Equal("proposed", data["decision"]!["status"]!["meaning"]!.GetValue<string>());
        Assert.Equal(Personas.NadiaId, data["decision"]!["proposedBy"]!["objectId"]!.GetValue<string>());
        Assert.False(data["decision"]!["isAiCreated"]!.GetValue<bool>());
        Assert.True(data["approvals"]!["evaluated"]!.GetValue<bool>());
        Assert.Equal("business-owner", data["approvals"]!["records"]![0]!["askedOwnerRole"]!["key"]!.GetValue<string>());
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());

        HttpCall answered = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(record, "approve", "The paper copy covers the offline gap."));
        Assert.True(answered.Status == 200, answered.ToString());
        JsonNode settled = (await host.Post("/api/get_decision", Personas.NadiaWeb, "{\"decisionId\":\"" + decision + "\"}")).Json!["data"]!;
        Assert.Equal("accepted", settled["decision"]!["status"]!["meaning"]!.GetValue<string>());
        Assert.False(settled["approvals"]!["evaluated"]!.GetValue<bool>());
        Assert.True(settled["approvals"]!["records"]![0]!["countsTowardRequirement"]!.GetValue<bool>());
        HttpCall answeredList = await host.Post("/api/list_approvals", Personas.NadiaWeb, "{\"view\":\"answered\"}");
        Assert.Equal("approved", Assert.Single(answeredList.Json!["data"]!["items"]!.AsArray(), i => i!["approvalRecordId"]!.GetValue<string>() == record)!["outcome"]!["meaning"]!.GetValue<string>());
    }

    // A rejection sends the work back to the draft (document 25, B25-26), on the web app, signed in as two people. Priya
    // files and submits an intake. Owen, the platform admin, rejects its triage request on the decision page with a
    // reason: in the same call the engine rejects the decision and sends the request back to Priya as a draft, and his
    // answer says so. Owen, who rejected it, cannot submit her draft for her. Priya reads who sent it back and why,
    // revises it and submits it again, which opens a new decision; the rejected one stays on record.
    [Fact]
    public async Task ARejectionOnTheDecisionPageSendsTheRequestBackAndTheRequesterSubmitsItAgain()
    {
        const string Reason = "Say which depots it covers, so the architect can check reuse.";
        await using ProductTestHost host = ProductTestHost.Start();
        IRecordStore records = host.Get<IRecordStore>();
        HttpCall draft = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, Intake);
        Assert.True(draft.Status == 200, draft.ToString());
        string intake = draft.Json!["data"]!["recordId"]!.GetValue<string>();
        string submit = "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\"}";
        HttpCall submitted = await host.Post("/api/submit_record", Personas.PriyaWeb, submit);
        Assert.True(submitted.Status == 200, submitted.ToString());
        string first = submitted.Json!["data"]!["decisionId"]!.GetValue<string>();
        StoredRow triage = Assert.Single(records.Query(RowQuery.For("approval-record").Where("decision", first).Where("outcomeMeaning", "pending")), r => !r.Flag("isConsultation"));

        HttpCall rejected = await host.Post("/api/answer_approval", Personas.OwenWeb, Answer(triage.Id, "reject", Reason));
        Assert.True(rejected.Status == 200 && rejected.Json!["ok"]!.GetValue<bool>(), rejected.ToString());
        JsonNode data = rejected.Json!["data"]!;
        Assert.Equal("rejected", data["decisionStatus"]!["meaning"]!.GetValue<string>());
        Assert.Equal("person", data["performedBy"]!["actorKind"]!.GetValue<string>());
        JsonNode returned = data["subjectReturned"]!;
        Assert.True(returned["returned"]!.GetValue<bool>(), rejected.Body);
        Assert.Equal("intake-request", returned["subjectKind"]!.GetValue<string>());
        Assert.Equal(intake, returned["subjectId"]!.GetValue<string>());
        Assert.Equal(Personas.PriyaId, returned["returnedTo"]!["objectId"]!.GetValue<string>());
        Assert.Equal("draft", returned["status"]!["meaning"]!.GetValue<string>());
        string summary = rejected.Json["summary"]!.GetValue<string>();
        Assert.Contains("The engine rejected the decision, and the request goes back to Priya Castell", summary, StringComparison.Ordinal);
        Assert.EndsWith("as a draft.", summary, StringComparison.Ordinal);

        // In the same transaction: the request is a draft again, written by the engine and still naming the rejected
        // decision, and nothing of the decision waits any more.
        StoredRow back = records.Get("intake-request", intake)!;
        Assert.Equal("draft", back.Text("statusMeaning"));
        Assert.Equal(first, back.Text("triageDecision"));
        Assert.Equal("engine", back.Text("performedByActorKind"));
        Assert.Equal("rejected", records.Get("decision", first)!.Text("statusMeaning"));
        Assert.Empty(records.Query(RowQuery.For("approval-record").Where("decision", first).Where("outcomeMeaning", "pending")));
        Assert.Single(records.Query(RowQuery.For("audit-entry").Where("operation", "subject-returned").Where("rowId", intake)));

        // Owen rejected it, and still cannot submit Priya's draft for her.
        HttpCall notHis = await host.Post("/api/submit_record", Personas.OwenWeb, submit);
        Assert.True(notHis.Status == 403, notHis.ToString());
        Assert.Equal("draft", records.Get("intake-request", intake)!.Text("statusMeaning"));

        // Priya reads who sent it back and why.
        HttpCall read = await host.Post("/api/get_intake_request", Personas.PriyaWeb, "{\"intakeRequestId\":\"" + intake + "\"}");
        Assert.True(read.Status == 200, read.ToString());
        JsonNode sentBack = read.Json!["data"]!["intake"]!["sentBack"]!;
        Assert.Equal(first, sentBack["decisionId"]!.GetValue<string>());
        Assert.Equal(Personas.OwenId, Assert.Single(sentBack["rejectedBy"]!.AsArray())!["objectId"]!.GetValue<string>());
        Assert.Equal(new[] { Reason }, sentBack["reasons"]!.AsArray().Select(r => r!.GetValue<string>()));

        // She revises it and submits it again: a new decision with a new request. The rejected one stays on record.
        HttpCall revised = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, "{\"intakeRequestId\":\"" + intake
            + "\",\"title\":\"Field inspections app\",\"need\":\"Inspectors at the three depots fill in paper forms on site and retype them at the office.\",\"proposedKindKey\":\"power-platform-app\"}");
        Assert.True(revised.Status == 200, revised.ToString());
        HttpCall again = await host.Post("/api/submit_record", Personas.PriyaWeb, submit);
        Assert.True(again.Status == 200, again.ToString());
        Assert.DoesNotContain(again.Json!["warnings"]!.AsArray(), w => w!["code"]?.GetValue<string>() == "submit.unchanged-since-rejection");
        string second = again.Json["data"]!["decisionId"]!.GetValue<string>();
        Assert.NotEqual(first, second);
        Assert.Equal("submitted", records.Get("intake-request", intake)!.Text("statusMeaning"));
        Assert.Equal(second, records.Get("intake-request", intake)!.Text("triageDecision"));
        Assert.Equal("rejected", records.Get("decision", first)!.Text("statusMeaning"));
        Assert.NotEmpty(records.Query(RowQuery.For("approval-record").Where("decision", second).Where("outcomeMeaning", "pending")));
    }

    // When an owner leaves, the open approvals that wait only on people who cannot act move, and the deputy acts
    // (document 23, P08; document 25, B25-26), on the web app. Mateo is Inspection Scheduler's deputy business owner
    // (test setup), and Nadia's risk acceptance waits on the business owner, her. Owen, the platform admin, checks the
    // leave first, which writes nothing, then records it for today as a person: it counts at once, and the engine moves
    // her request to the deputy in the same call. Nadia can no longer answer it; Mateo does, and the decision is
    // accepted. Nothing is approved by the move.
    [Fact]
    public async Task ALeaveRecordedOnTheWebAppMovesTheApprovalsAsThePerson()
    {
        var contexts = new List<StoreCallContext>();
        var settings = new HostSettings { Services = services => services.AddSingleton<IStartupFilter>(new CallContextRecorder(contexts)) };
        await using ProductTestHost host = ProductTestHost.Start(settings);
        IRecordStore records = host.Get<IRecordStore>();
        host.Get<IStoreSeeder>().Seed("owner-assignment", CanonicalJson.Parse(
            "{\"businessApplication\":\"" + Personas.InspectionScheduler + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Personas.MateoId + "\",\"isDeputy\":true,\"startOn\":\"2025-01-06\"}"));
        (string decision, string record) = await SubmittedRiskAcceptance(host);
        string today = host.Clock.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string leave = "{\"principalObjectId\":\"" + Personas.NadiaId + "\",\"leavesOn\":\"" + today + "\",\"kind\":\"leave\",\"note\":\"Leaves the organization.\"";

        // The check says what would move and writes nothing.
        string before = ((RowStore)host.Get<IProductStore>()).Dump();
        HttpCall check = await host.Post("/api/record_owner_leave", Personas.OwenWeb, leave + ",\"validateOnly\":true}");
        Assert.True(check.Status == 200, check.ToString());
        JsonNode wouldMove = Assert.Single(check.Json!["data"]!["movedApprovals"]!.AsArray())!;
        Assert.Equal(record, wouldMove["approvalRecordId"]!.GetValue<string>());
        Assert.Empty(wouldMove["newApprovalRecordIds"]!.AsArray());
        Assert.Contains("would move", check.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());

        HttpCall recorded = await host.Post("/api/record_owner_leave", Personas.OwenWeb, leave + "}");
        Assert.True(recorded.Status == 200 && recorded.Json!["ok"]!.GetValue<bool>(), recorded.ToString());
        JsonNode data = recorded.Json!["data"]!;
        Assert.True(data["leaveConfirmed"]!.GetValue<bool>(), recorded.Body);

        // The Principal Reference's stamp names Owen: as the person, or as the person the engine wrote Leave Confirmed By
        // for.
        JsonNode performedBy = data["performedBy"]!;
        string performer = performedBy["actorKind"]!.GetValue<string>() == "engine"
            ? performedBy["onBehalfOf"]!["objectId"]!.GetValue<string>()
            : performedBy["principal"]!["objectId"]!.GetValue<string>();
        Assert.Equal(Personas.OwenId, performer);
        Assert.Contains(performedBy["actorKind"]!.GetValue<string>(), new[] { "person", "engine" });
        JsonNode moved = Assert.Single(data["movedApprovals"]!.AsArray())!;
        Assert.Equal(record, moved["approvalRecordId"]!.GetValue<string>());
        Assert.Equal(Personas.MateoId, Assert.Single(moved["askedNow"]!.AsArray())!["objectId"]!.GetValue<string>());
        string fresh = Assert.Single(moved["newApprovalRecordIds"]!.AsArray())!.GetValue<string>();
        Assert.Contains("1 open approval moved to someone who can answer it.", recorded.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // The person's own act: SESSION_CONTEXT names Owen on the person entry, and the leave is confirmed.
        StoreCallContext context = contexts.Last();
        Assert.Equal(Personas.OwenId, context.PrincipalId);
        Assert.Equal(CallerEntry.Person, context.Entry);
        Assert.Equal(ActorKindMeaning.Person, context.ActorKind);
        Assert.Null(context.OnBehalfOfId);
        StoredRow reference = Assert.Single(records.Query(RowQuery.For("principal-reference").Where("entraObjectId", Personas.NadiaId)));
        Assert.NotNull(reference.Text("leaveConfirmedBy"));

        // In the same transaction: her request canceled, the deputy's opened naming it, the outbox rows settled and opened,
        // one Audit Entry for the move, and the decision still proposed.
        Assert.Equal("cancelled", records.Get("approval-record", record)!.Text("outcomeMeaning"));
        Assert.Equal(record, records.Get("approval-record", fresh)!.Text("movedFrom"));
        var outbox = new ApprovalOutbox(host.Get<IProductStore>());
        Assert.Equal(ApprovalOutboxStates.Cancelled, outbox.Get(record)!.State);
        Assert.Equal(ApprovalOutboxStates.Pending, outbox.Get(fresh)!.State);
        Assert.Equal("approval-moved|" + record, Assert.Single(records.Query(RowQuery.For("audit-entry").Where("operation", "approval-moved")))!.Text("requestKey"));
        Assert.Equal("proposed", records.Get("decision", decision)!.Text("statusMeaning"));

        // Nadia can no longer answer it, and the refusal never gives the date.
        HttpCall refused = await host.Post("/api/answer_approval", Personas.NadiaWeb, Answer(fresh, "approve", "The paper copy covers the offline gap."));
        Assert.True(refused.Status == 403, refused.ToString());
        string message = refused.Json!["error"]!["message"]!.GetValue<string>();
        Assert.StartsWith("You can no longer answer this request", message, StringComparison.Ordinal);
        Assert.DoesNotContain(today, message, StringComparison.Ordinal);
        Assert.Equal("pending", records.Get("approval-record", fresh)!.Text("outcomeMeaning"));

        // The deputy answers on the decision page: it counts, and the engine accepts the decision.
        HttpCall answered = await host.Post("/api/answer_approval", Personas.MateoWeb, Answer(fresh, "approve", "The paper copy covers the offline gap."));
        Assert.True(answered.Status == 200 && answered.Json!["ok"]!.GetValue<bool>(), answered.ToString());
        Assert.True(answered.Json!["data"]!["countsTowardRequirement"]!.GetValue<bool>(), answered.Body);
        Assert.Equal("accepted", answered.Json["data"]!["decisionStatus"]!["meaning"]!.GetValue<string>());
        Assert.Equal(Personas.MateoId, records.Get("approval-record", fresh)!.Text("approver"));
        Assert.Equal(ApprovalOutboxStates.Answered, outbox.Get(fresh)!.State);
    }

    // Linked change mode on the change page (document 23, P03 linked mode, step 4; S-05.9): where no step reports, the
    // change manager attests the change tool's authorization as the person, on the web app. Claude Code acting for him is
    // refused (AI never attests), and so is a person who holds no attester role. The change page reads the attestation,
    // and the same key again returns the first fact.
    [Fact]
    public async Task TheChangeManagerAttestsOnTheChangePage()
    {
        var contexts = new List<StoreCallContext>();
        HostSettings settings = LinkedChanges.Settings();
        settings.Services = services => services.AddSingleton<IStartupFilter>(new CallContextRecorder(contexts));
        await using ProductTestHost host = ProductTestHost.Start(settings);
        LinkedChanges.Seed(host);
        IRecordStore records = host.Get<IRecordStore>();
        string change = await LinkedChanges.SubmittedChange(host);

        // The change page: linked, the change tool's number, not authorized, and Hugo may attest. Priya may not.
        JsonNode page = await LinkedChanges.Linked(host, Personas.HugoWeb, change);
        Assert.Equal("none", page["linkedSource"]!.GetValue<string>());
        Assert.Equal("Not authorized. A recorded number alone never counts.", page["linked"]!["words"]!.GetValue<string>());
        Assert.True(page["linked"]!["canAttest"]!.GetValue<bool>(), page.ToJsonString());
        Assert.False((await LinkedChanges.Linked(host, Personas.PriyaWeb, change))["linked"]!["canAttest"]!.GetValue<bool>());
        string attestation = LinkedChanges.Attestation(change, "attest-chg0042-1");
        string before = StoreDumps.WithoutAudit(host);

        // Claude Code acting for Hugo: the tool is served to a person only, on REST and on MCP.
        HttpCall ai = await host.Post("/api/record_change_authorization", Personas.Hugo, attestation);
        Assert.True(ai.Status == 403, ai.ToString());
        Assert.Equal("ai_cannot_do_this", ai.Json!["error"]!["code"]!.GetValue<string>());
        HttpCall list = await host.Mcp(Personas.Hugo, "tools/list");
        Assert.DoesNotContain(list.Json!["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "record_change_authorization");

        // Priya, the technical owner, holds no attester role for the change.
        HttpCall notHers = await host.Post("/api/record_change_authorization", Personas.PriyaWeb, attestation.Replace("attest-chg0042-1", "attest-chg0042-priya", StringComparison.Ordinal));
        Assert.True(notHers.Status == 403, notHers.ToString());
        Assert.Equal("not_authorized", notHers.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Equal(before, StoreDumps.WithoutAudit(host));

        // Hugo attests on the change page: the person's own act.
        HttpCall attested = await host.Post("/api/record_change_authorization", Personas.HugoWeb, attestation);
        Assert.True(attested.Status == 200 && attested.Json!["ok"]!.GetValue<bool>(), attested.ToString());
        JsonNode data = attested.Json!["data"]!;
        Assert.Equal("attestation", data["sourceKind"]!.GetValue<string>());
        Assert.Equal("person", data["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Null(data["performedBy"]!["onBehalfOf"]);
        Assert.Equal(Personas.HugoId, data["performedBy"]!["principal"]!["objectId"]!.GetValue<string>());
        Assert.True(data["authorization"]!["authorized"]!.GetValue<bool>());
        Assert.Equal("attestation", data["authorization"]!["basis"]!.GetValue<string>());
        Assert.Equal("The attestation is recorded. Authorized: attested by Hugo Brandvold.", attested.Json["summary"]!.GetValue<string>());
        string fact = data["evidenceLinkId"]!.GetValue<string>();
        StoredRow row = records.Get("evidence-link", fact)!;
        Assert.Equal("itsm-authorization", row.Text("linkKind"));
        Assert.Equal("attestation", row.Text("authorizationSourceKind"));
        Assert.Equal("person", row.Text("performedByActorKind"));
        Assert.Equal("Web app", row.Text("clientApp"));
        StoreCallContext context = contexts.Last();
        Assert.Equal(Personas.HugoId, context.PrincipalId);
        Assert.Equal(CallerEntry.Person, context.Entry);
        Assert.Equal(ActorKindMeaning.Person, context.ActorKind);

        // The change page reads it.
        JsonNode read = await LinkedChanges.Linked(host, Personas.PriyaWeb, change);
        Assert.Equal("attestation", read["linkedSource"]!.GetValue<string>());
        Assert.Equal("Authorized: attested by Hugo Brandvold.", read["linked"]!["words"]!.GetValue<string>());
        Assert.Equal(fact, read["linked"]!["decidingFact"]!["evidenceLinkId"]!.GetValue<string>());

        // The same key again: the first fact, and nothing new written.
        string after = StoreDumps.WithoutAudit(host);
        HttpCall again = await host.Post("/api/record_change_authorization", Personas.HugoWeb, attestation);
        Assert.True(again.Status == 200, again.ToString());
        Assert.False(again.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(fact, again.Json["data"]!["evidenceLinkId"]!.GetValue<string>());
        Assert.Equal(after, StoreDumps.WithoutAudit(host));
        Assert.Equal(1, LinkedChanges.Facts(host, change));
    }

    // The attestation follows the approval answer's step-up setting (document 26, B26-23). With it on, an attestation
    // from a sign-in that does not say when it happened is refused with step_up_required, and nothing is written; a
    // check writes nothing, so it needs no fresh sign-in.
    [Fact]
    public async Task WithStepUpOnAnAttestationNeedsAFreshSignIn()
    {
        HostSettings settings = LinkedChanges.Settings();
        settings.Settings["Product:WebApp:StepUp:Mode"] = "FreshSignIn";
        settings.Settings["Product:WebApp:StepUp:MaxAgeMinutes"] = "10";
        await using ProductTestHost host = ProductTestHost.Start(settings);
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);
        string attestation = LinkedChanges.Attestation(change, "attest-chg0042-1");
        string before = ((RowStore)host.Get<IProductStore>()).Dump();

        HttpCall refused = await host.Post("/api/record_change_authorization", Personas.HugoWeb, attestation);
        Assert.True(refused.Status == 401, refused.ToString());
        Assert.Equal("step_up_required", refused.Json!["error"]!["code"]!.GetValue<string>());
        Assert.StartsWith("Attesting a change's authorization needs a fresh sign-in", refused.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("insufficient_claims", refused.Headers["WWW-Authenticate"], StringComparison.Ordinal);
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());

        HttpCall check = await host.Post("/api/record_change_authorization", Personas.HugoWeb, attestation.TrimEnd('}') + ",\"validateOnly\":true}");
        Assert.True(check.Status == 200, check.ToString());
        Assert.False(check.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(before, ((RowStore)host.Get<IProductStore>()).Dump());
        Assert.Equal(0, LinkedChanges.Facts(host, change));
    }

    // A configured trigger opens a review request (document 23, P04 step 1; document 25, B25-26), on the web app. Priya,
    // Inspection Scheduler's builder here (test setup), answers its tier questions: reach "organization" names the
    // architecture review, and the answers alone open nothing. She proposes the tier decision and submits it; Owen, the
    // platform admin, and Noor, the security reviewer, approve it on the decision page, and in the same call as the last
    // answer the engine accepts it and opens the review. The daily refresh that runs later opens nothing more, however
    // often it runs: a tier decision accepted earlier opens nothing later (document 25, B25-26).
    [Fact]
    public async Task AcceptingATierDecisionOnTheDecisionPageOpensTheReview()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        IRecordStore records = host.Get<IRecordStore>();
        host.Get<IStoreSeeder>().Seed("owner-assignment", CanonicalJson.Parse(
            "{\"businessApplication\":\"" + Personas.InspectionScheduler + "\",\"ownerRole\":\"builder\",\"principal\":\"" + Personas.PriyaId + "\",\"isDeputy\":false,\"startOn\":\"2025-01-06\"}"));
        const string answers = "[{\"questionKey\":\"data-change\",\"answerKey\":\"reads-only\"},{\"questionKey\":\"sensitivity\",\"answerKey\":\"none\"},"
            + "{\"questionKey\":\"reach\",\"answerKey\":\"organization\"},{\"questionKey\":\"failure-impact\",\"answerKey\":\"little\"}]";
        HttpCall answered = await host.Post("/api/answer_tier_questions", Personas.PriyaWeb, "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"answers\":" + answers + "}");
        Assert.True(answered.Status == 200 && answered.Json!["ok"]!.GetValue<bool>(), answered.ToString());
        Assert.Empty(records.Query(RowQuery.For("review").Where("businessApplication", Personas.InspectionScheduler)));

        HttpCall proposed = await host.Post("/api/save_decision_proposal", Personas.PriyaWeb, "{\"decisionTypeKey\":\"tier\",\"subjectKind\":\"business-application\",\"subjectId\":\"" + Personas.InspectionScheduler
            + "\",\"statement\":\"Raise Inspection Scheduler to tier 3\",\"context\":\"The whole organization uses it now\",\"proposedOutcomeKey\":\"raise\",\"tierKey\":\"tier-3\",\"reason\":\"Wider reach\"}");
        Assert.True(proposed.Status == 200, proposed.ToString());
        string decision = proposed.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Post("/api/submit_record", Personas.PriyaWeb, "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        Assert.True(submitted.Status == 200, submitted.ToString());
        Assert.Empty(records.Query(RowQuery.For("review").Where("businessApplication", Personas.InspectionScheduler)));

        // Every pending request answered on the decision page, the platform admin's by Owen and the security reviewer's by
        // Noor, until the decision settles.
        HttpCall? last = null;
        for (int round = 0; round < 4 && records.Get("decision", decision)!.Text("statusMeaning") == "proposed"; round++)
        {
            foreach (StoredRow request in records.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Where(r => !r.Flag("isConsultation")).OrderBy(r => r.Id, StringComparer.Ordinal).ToList())
            {
                Persona answerer = request.Text("requiredRole") == "security-reviewer" ? Personas.NoorWeb : Personas.OwenWeb;
                last = await host.Post("/api/answer_approval", answerer, Answer(request.Id, "approve", "The answers are checked."));
                Assert.True(last.Status == 200 && last.Json!["ok"]!.GetValue<bool>(), last.ToString());
            }
        }

        Assert.NotNull(last);
        Assert.Equal("accepted", last!.Json!["data"]!["decisionStatus"]!["meaning"]!.GetValue<string>());
        string review = Assert.Single(last.Json["data"]!["openedReviewIds"]!.AsArray())!.GetValue<string>();
        Assert.Contains("The rules opened the architecture review of Inspection Scheduler", last.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // The review: opened by the rules, due the review request days after the person's day, written by the engine in the
        // decision's own call, with one Audit Entry that names the decision.
        StoredRow row = records.Get("review", review)!;
        Assert.Equal("architecture", row.Text("reviewType"));
        Assert.Equal("tier-answer-trigger", row.Text("trigger"));
        Assert.Equal("due", row.Text("statusMeaning"));
        Assert.Equal(host.Clock.UtcNow.Date.AddDays(14).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), row.Text("dueOn"));
        Assert.Equal("engine", row.Text("performedByActorKind"));
        Assert.Single(records.Query(RowQuery.For("audit-entry").Where("operation", "review-triggered").Where("rowId", review)));

        // The Reviews list and the review page say the rules opened it, with the answer.
        HttpCall reviews = await host.Post("/api/list_reviews", Personas.OwenWeb, "{\"state\":\"due\"}");
        Assert.True(reviews.Status == 200, reviews.ToString());
        JsonNode item = Assert.Single(reviews.Json!["data"]!["items"]!.AsArray(), i => i!["reviewId"]!.GetValue<string>() == review)!;
        Assert.StartsWith("Opened by the rules: ", item["openedBy"]!["words"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(decision, item["openedBy"]!["decisionId"]!.GetValue<string>());
        HttpCall reviewPage = await host.Post("/api/get_review", Personas.OwenWeb, "{\"reviewId\":\"" + review + "\"}");
        Assert.True(reviewPage.Status == 200, reviewPage.ToString());
        Assert.Equal(item["openedBy"]!["words"]!.GetValue<string>(), reviewPage.Json!["data"]!["review"]!["openedBy"]!["words"]!.GetValue<string>());

        // The daily refresh, as the timer runs it: it opens no review from the tier answers, the second run as the first.
        string reviewsBefore = string.Join("\n", ((RowStore)host.Get<IProductStore>()).Dump().Split('\n').Where(l => l.StartsWith("review ", StringComparison.Ordinal)));
        DueStateRefreshRunner refresh = host.Get<DueStateRefreshRunner>();
        for (int run = 0; run < 2; run++)
        {
            Assert.True(refresh.Run(DueStateRefreshRequest.TimerTrigger).Succeeded);
            Assert.Equal(reviewsBefore, string.Join("\n", ((RowStore)host.Get<IProductStore>()).Dump().Split('\n').Where(l => l.StartsWith("review ", StringComparison.Ordinal))));
        }

        Assert.Single(records.Query(RowQuery.For("review").Where("businessApplication", Personas.InspectionScheduler)));
        Assert.Single(records.Query(RowQuery.For("audit-entry").Where("operation", "review-triggered")));
    }

    // Four risk tiers (document 21, C08 Tier; B21-12): the web app's reads on a four-tier configuration
    // (Balanced with the fixture overlay that adds Tier 4 at rank 4, src/fixtures/presets/fixture-four-tiers). The tier
    // list is four rows in rank order, an answer implies Tier 4, an intake's answers compute it, and the register, the
    // Overview counts and the application card take an application at Tier 4 (test setup) as any other tier.
    [Fact]
    public async Task AFourTierConfigurationServesTheWebApp()
    {
        const string Dosing = "00000000-0000-4000-8000-000000000518";
        var settings = new HostSettings
        {
            Overlays = new[] { "fixture-four-tiers" },
            Services = services => services.Replace(ServiceDescriptor.Singleton(DemoSeed.FixtureCatalog)),
        };
        await using ProductTestHost host = ProductTestHost.Start(settings);
        host.Get<IStoreSeeder>().Seed("business-application", CanonicalJson.Parse("{\"name\":\"Dose Checks\",\"recordNumber\":\"APP-0118\",\"purpose\":\"Record the night shift's dose checks\",\"applicationKind\":\"power-platform-app\","
            + "\"portfolio\":\"" + Personas.FieldOperations + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-4\",\"lifecycleStage\":\"operate\",\"stageSince\":\"2026-03-01T00:00:00Z\",\"configurationSetVersion\":1}"), id: Dosing);

        HttpCall me = await host.Get("/api/me", Personas.NadiaWeb);
        Assert.True(me.Status == 200, me.ToString());

        // The tier list in force: four rows, in rank order, Tier 4 the highest.
        HttpCall configuration = await host.Post("/api/get_configuration", Personas.OwenWeb, "{\"entity\":\"tier\"}");
        Assert.True(configuration.Status == 200, configuration.ToString());
        var tiers = configuration.Json!["data"]!["rows"]!.AsArray().Where(r => r!["entity"]!.GetValue<string>() == "tier" && r["isActive"]!.GetValue<bool>())
            .Select(r => (Key: r!["key"]!.GetValue<string>(), Label: r["label"]!.GetValue<string>(), Rank: r["fields"]!["rank"]!.GetValue<long>())).OrderBy(t => t.Rank).ToList();
        Assert.Equal(new[] { "tier-1", "tier-2", "tier-3", "tier-4" }, tiers.Select(t => t.Key));
        Assert.Equal(new long[] { 1, 2, 3, 4 }, tiers.Select(t => t.Rank));
        Assert.Equal("Tier 4", tiers[3].Label);

        // The questions: the critical system answer implies Tier 4.
        HttpCall questions = await host.Post("/api/get_tier_questions", Personas.PriyaWeb, "{}");
        Assert.True(questions.Status == 200, questions.ToString());
        JsonNode dataChange = questions.Json!["data"]!["questions"]!.AsArray().Single(q => q!["questionKey"]!.GetValue<string>() == "data-change")!;
        Assert.Equal("tier-4", dataChange["answers"]!.AsArray().Single(a => a!["answerKey"]!.GetValue<string>() == "critical-system")!["impliedTier"]!["key"]!.GetValue<string>());

        // Priya's intake on the web app: the answers compute Tier 4, as a suggestion.
        HttpCall draft = await host.Post("/api/save_intake_draft", Personas.PriyaWeb, Intake);
        Assert.True(draft.Status == 200, draft.ToString());
        string intake = draft.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall computed = await host.Post("/api/answer_tier_questions", Personas.PriyaWeb, "{\"intakeRequestId\":\"" + intake + "\",\"answers\":[{\"questionKey\":\"data-change\",\"answerKey\":\"critical-system\"},"
            + "{\"questionKey\":\"sensitivity\",\"answerKey\":\"none\"},{\"questionKey\":\"reach\",\"answerKey\":\"small-team\"},{\"questionKey\":\"failure-impact\",\"answerKey\":\"little\"}]}");
        Assert.True(computed.Status == 200, computed.ToString());
        Assert.Equal("tier-4", computed.Json!["data"]!["computedTier"]!["key"]!.GetValue<string>());
        Assert.Equal(4, computed.Json["data"]!["computedTier"]!["rank"]!.GetValue<long>());
        Assert.Contains("The answers suggest Tier 4.", computed.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);

        // Overview: the counts by tier follow the rank, Tier 4 last.
        HttpCall summary = await host.Post("/api/get_portfolio_summary", Personas.NadiaWeb, "{\"groupBy\":\"tier\"}");
        Assert.True(summary.Status == 200, summary.ToString());
        List<string?> buckets = summary.Json!["data"]!["buckets"]!.AsArray().Select(b => b!["key"]?.GetValue<string>()).ToList();
        Assert.Equal(1, summary.Json["data"]!["buckets"]!.AsArray().Single(b => b!["key"]?.GetValue<string>() == "tier-4")!["count"]!.GetValue<long>());
        Assert.True(buckets.IndexOf("tier-1") < buckets.IndexOf("tier-2") && buckets.IndexOf("tier-2") < buckets.IndexOf("tier-4"), string.Join(",", buckets));
        Assert.Equal("tier-4", buckets.Last());

        // The register's tier facet and the application card.
        HttpCall found = await host.Post("/api/find_applications", Personas.NadiaWeb, "{\"tierKeys\":[\"tier-4\"]}");
        Assert.True(found.Status == 200, found.ToString());
        Assert.Equal(Dosing, Assert.Single(found.Json!["data"]!["items"]!.AsArray())!["businessApplicationId"]!.GetValue<string>());
        HttpCall card = await host.Post("/api/get_application_card", Personas.NadiaWeb, "{\"businessApplicationId\":\"" + Dosing + "\"}");
        Assert.True(card.Status == 200, card.ToString());
        Assert.Contains("Tier 4", card.Body, StringComparison.Ordinal);
    }

    // Nadia, Inspection Scheduler's business owner, proposes a risk acceptance in the web app and submits it: one pending
    // request, which asks the business owner (Balanced, risk-acceptance-approval, with a typed reason).
    private static async Task<(string Decision, string Record)> SubmittedRiskAcceptance(ProductTestHost host)
    {
        HttpCall proposed = await host.Post("/api/save_decision_proposal", Personas.NadiaWeb, RiskAcceptance);
        Assert.True(proposed.Status == 200, proposed.ToString());
        string decision = proposed.Json!["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Post("/api/submit_record", Personas.NadiaWeb, "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        Assert.True(submitted.Status == 200, submitted.ToString());
        StoredRow record = Assert.Single(host.Get<IRecordStore>().Query(RowQuery.For("approval-record").Where("decision", decision)));
        Assert.Equal("business-owner", record.Text("requiredOwnerRole"));
        return (decision, record.Id);
    }

    private static string Answer(string record, string answer, string? reason = null)
    {
        return "{\"approvalRecordId\":\"" + record + "\",\"answer\":\"" + answer + "\"" + (reason == null ? string.Empty : ",\"reason\":\"" + reason + "\"") + "}";
    }

    [Fact]
    public async Task OnlyTheDeclaredWebAppIsThePersonAndAnAgentHoldsNoRoleOnAnyEntry()
    {
        await using ProductTestHost host = ProductTestHost.Start();

        // An AI client that is not a Known Client gets nothing, though the same person reads through the web app.
        HttpCall unknownClient = await host.Post("/api/get_portfolio_summary", Personas.PriyaOtherClient, "{}");
        Assert.Equal(403, unknownClient.Status);
        Assert.Equal("not_authorized", unknownClient.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Equal(200, (await host.Post("/api/get_portfolio_summary", Personas.PriyaWeb, "{}")).Status);

        // An agent user signed in through the web app is still an agent: no role, no read.
        HttpCall agent = await host.Post("/api/get_portfolio_summary", Personas.AgentWeb, "{}");
        Assert.Equal(403, agent.Status);
        Assert.Equal("not_authorized", agent.Json!["error"]!["code"]!.GetValue<string>());
        HttpCall agentWhoAmI = await host.Post("/api/whoami", Personas.AgentWeb, "{}");
        Assert.Equal(403, agentWhoAmI.Status);

        // The web app's token is for the REST API only: the MCP endpoint wants its own scope.
        HttpCall mcp = await host.Mcp(Personas.NadiaWeb, "tools/call", "{\"name\":\"whoami\",\"arguments\":{}}");
        Assert.True(mcp.Status == 403, mcp.ToString());
    }

    [Fact]
    public async Task WhoamiThroughTheWebAppAnswersPersonWithTheSameRoles()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        HttpCall web = await host.Post("/api/whoami", Personas.OwenWeb, "{}");
        Assert.True(web.Status == 200, web.ToString());
        Assert.Equal("person", web.Json!["data"]!["actorKind"]!.GetValue<string>());
        Assert.Equal("Web app", web.Json["data"]!["clientApp"]!["label"]!.GetValue<string>());

        JsonNode ai = await host.Call(Personas.Owen, "whoami");
        Assert.Equal("ai-client-for-person", ai["data"]!["actorKind"]!.GetValue<string>());
        Assert.Equal(
            ai["data"]!["productRoles"]!.AsArray().Select(r => r!["roleKey"]!.GetValue<string>()).OrderBy(k => k, StringComparer.Ordinal),
            web.Json["data"]!["productRoles"]!.AsArray().Select(r => r!["roleKey"]!.GetValue<string>()).OrderBy(k => k, StringComparer.Ordinal));
    }

    private static IEnumerable<string> Roles(JsonNode me)
    {
        return me["roles"]!.AsArray().Select(r => r!["roleKey"]!.GetValue<string>()).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    // Records the store call context each request ran under (what the Azure SQL store writes to SESSION_CONTEXT).
    private sealed class CallContextRecorder : IStartupFilter
    {
        private readonly List<StoreCallContext> _contexts;

        public CallContextRecorder(List<StoreCallContext> contexts)
        {
            _contexts = contexts;
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    await nextMiddleware(context);
                    StoreCallContext? recorded = ProductRequest.CallContext(context);
                    if (recorded != null)
                    {
                        lock (_contexts)
                        {
                            _contexts.Add(recorded);
                        }
                    }
                });
                next(app);
            };
        }
    }
}
