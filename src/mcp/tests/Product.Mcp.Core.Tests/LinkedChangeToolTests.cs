using System;
using System.Linq;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Linked change mode end to end through the tools (document 23, P03 linked mode; document 25, OP-14 and B25-26): one
// portfolio keeps its own change tool while the rest of the install stays built in. A change in that portfolio takes the
// change tool's number and link and asks nobody; the change tool's step reports its authorization through the record
// endpoint, or a person who holds an attester role attests it on the change page (record_change_authorization, served
// only on the person entry: AI never attests). The change reads authorized from those facts, and a deployment record that
// arrives later takes its missing-approval flag from them. A recorded number alone never counts.
public sealed class LinkedChangeToolTests
{
    // A second portfolio that keeps its own change tool, with one registered application the owner owns.
    private const string CustomerServices = "00000000-0000-4000-8000-000000000502";
    private const string CaseDesk = "00000000-0000-4000-8000-000000000513";

    private const string ChangeNumber = "CHG0042";
    private const string ChangeUrl = "https://itsm.example.org/change/CHG0042";

    // The narrowing row (V38; 28 Q2), the attester's extra binding for the refusal test (the architects' group also holds
    // the application owner role, with no owner role on the case desk), and the change tool's grant: the harness pipeline
    // identity holds the authorization reporter role through a Workload Grant (C42).
    private static readonly string Operations = "["
        + "{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"change-management-mode-customer-services\",\"values\":{\"label\":\"Customer services keeps its own change tool\","
        + "\"valueType\":\"contract:change-management-mode\",\"value\":\"linked\",\"narrowsSettingKey\":\"change-management-mode\",\"portfolioId\":\"" + CustomerServices + "\"}},"
        + "{\"op\":\"upsert\",\"entity\":\"role-group-binding\",\"key\":\"architect-owner-group\",\"values\":{\"label\":\"Architects as application owners\",\"roleKey\":\"application-owner\","
        + "\"entraGroupObjectId\":\"" + McpHarness.ArchitectGroup + "\",\"bindingMethod\":\"entra-app-role-assignment\",\"bindingDetail\":\"App role application-owner\"}},"
        + "{\"op\":\"upsert\",\"entity\":\"workload-grant\",\"key\":\"change-tool\",\"values\":{\"label\":\"change-tool\",\"principalObjectId\":\"" + McpHarness.Pipeline + "\","
        + "\"workloadRoleKey\":\"authorization-reporter\",\"reason\":\"Fixture change tool step\",\"usesFederatedCredential\":true,\"bindingDetail\":\"App role assignment change-tool\",\"expiresOn\":\"2027-06-30\"}}"
        + "]";

    private static McpHarness Linked()
    {
        McpHarness h = McpHarness.Create(Operations);
        h.Store.Seed("portfolio", "{\"name\":\"Fixture customer services\",\"level\":\"department\",\"isActive\":true}", id: CustomerServices);
        h.Store.Seed("business-application", "{\"name\":\"Fixture case desk\",\"recordNumber\":\"APP-0003\",\"purpose\":\"Track customer cases\",\"applicationKind\":\"power-platform-app\","
            + "\"portfolio\":\"" + CustomerServices + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\","
            + "\"stageSince\":\"2026-03-01T00:00:00Z\",\"configurationSetVersion\":1}", id: CaseDesk);
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + CaseDesk + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + McpHarness.Owner + "\",\"isDeputy\":false,\"startOn\":\"2026-03-01\"}");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + CaseDesk + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + McpHarness.Owner + "\",\"isDeputy\":false,\"startOn\":\"2026-03-01\"}");
        return h;
    }

    private static string ChangeArguments(string app, bool withNumber = true)
    {
        return "{\"title\":\"Route urgent cases first\",\"businessApplicationId\":\"" + app + "\",\"changeTypeKey\":\"normal\",\"description\":\"Adds a priority queue for urgent cases\","
            + "\"windowStart\":\"2026-11-22T06:00:00Z\",\"windowEnd\":\"2026-11-22T10:00:00Z\",\"plannedTargetId\":\"" + McpHarness.Production + "\""
            + (withNumber ? ",\"externalChangeNumber\":\"" + ChangeNumber + "\",\"externalChangeUrl\":\"" + ChangeUrl + "\"" : string.Empty) + "}";
    }

    // Priya's step in S-05.7 on the harness: the owner drafts the change through Claude Code and submits it.
    private static string SubmittedLinkedChange(McpHarness h)
    {
        string change = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(CaseDesk))), "recordId");
        h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        return change;
    }

    private static string Attestation(string change, string key, string state = "authorized", string? number = ChangeNumber)
    {
        return "{\"changeRequestId\":\"" + change + "\",\"state\":\"" + state + "\",\"evidenceUrl\":\"" + ChangeUrl + "\",\"idempotencyKey\":\"" + key + "\""
            + (number == null ? string.Empty : ",\"externalChangeNumber\":\"" + number + "\"") + ",\"note\":\"Authorized by the change board in the change tool.\"}";
    }

    // The same, with the moment the state held: before the harness's deployments finish.
    private static string AttestationAt(string change, string key, string reportedOn = "2026-11-22T08:30:00Z")
    {
        return Attestation(change, key).TrimEnd('}') + ",\"reportedOn\":\"" + reportedOn + "\"}";
    }

    [Fact]
    public void AChangeInALinkedPortfolioTakesTheChangeToolsNumberAndAsksNobody()
    {
        McpHarness h = Linked();

        // Without the change tool's number and link, the draft is refused, and says why.
        JsonTreeNode missing = h.Fails(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(CaseDesk, withNumber: false), McpErrorCodes.Validation);
        Assert.Contains("keeps its own change tool", McpHarness.Text(missing, "error.message"));

        JsonTreeNode saved = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(CaseDesk)));
        string change = McpHarness.Text(saved, "recordId");
        Assert.Equal("linked", McpHarness.Text(saved, "mode"));
        Assert.Empty(Js.Items(Js.Member(saved, "requirementsPreview"), "approvals"));
        Assert.Equal("linked", h.Store.Get("change-request", change)!.Text("mode"));

        JsonTreeNode submitted = h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        Assert.Equal("Submitted. Nobody is asked here: the change tool authorizes this change.", Js.Text(submitted, "summary"));
        Assert.Empty(Js.Items(McpHarness.Data(submitted), "approvalsRequested"));
        Assert.Equal("null", McpHarness.Text(McpHarness.Data(submitted), "decisionId"));
        Assert.Contains(Js.Items(submitted, "warnings"), w => Js.Text(w, "code") == "change.linked-mode");
        Assert.Empty(h.Store.Query(RowQuery.For("decision").Where("subjectChangeRequest", change)));

        // The change page: linked, not authorized, and a recorded number alone never counts. An AI client never attests.
        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}"));
        Assert.Equal("linked", McpHarness.Text(read, "change.mode"));
        Assert.Equal(ChangeNumber, McpHarness.Text(read, "change.externalChangeNumber"));
        Assert.Equal("none", McpHarness.Text(read, "authorization.linkedSource"));
        JsonTreeNode linked = Js.Member(Js.Member(read, "authorization"), "linked")!;
        Assert.Equal("false", McpHarness.Text(linked, "authorized"));
        Assert.Equal("Not authorized. A recorded number alone never counts.", McpHarness.Text(linked, "words"));
        Assert.Equal("null", McpHarness.Text(linked, "decidingFact"));
        Assert.Empty(Js.Items(linked, "facts"));
        Assert.Equal(new[] { "business-owner", "change-manager" }, Js.Items(linked, "attesterRoles").Select(r => McpHarness.Text(r, "key")).ToArray());
        Assert.Equal("false", McpHarness.Text(linked, "canAttest"));

        // The change tool owns the workflow, so the submitted change closes with its result.
        Assert.Equal("true", McpHarness.Text(read, "closable"));
        JsonTreeNode closed = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "complete_change", "{\"changeRequestId\":\"" + change + "\",\"resultKey\":\"succeeded\"}", server: h.PersonServer()));
        Assert.Equal("completed", McpHarness.Text(closed, "status.meaning"));
    }

    [Fact]
    public void AChangeInABuiltInPortfolioBesideItKeepsItsApprovals()
    {
        McpHarness h = Linked();
        JsonTreeNode saved = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", Scenarios.ChangeArguments()));
        string change = McpHarness.Text(saved, "recordId");
        Assert.Equal("built-in", McpHarness.Text(saved, "mode"));
        Assert.NotEmpty(Js.Items(Js.Member(saved, "requirementsPreview"), "approvals"));

        JsonTreeNode submitted = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}"));
        Assert.NotEmpty(Js.Items(submitted, "approvalsRequested"));
        Assert.NotEqual("null", McpHarness.Text(submitted, "decisionId"));
        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}"));
        Assert.Equal("built-in", McpHarness.Text(read, "change.mode"));
        Assert.Equal("null", McpHarness.Text(read, "authorization.linkedSource"));
        Assert.Equal("null", McpHarness.Text(read, "authorization.linked"));

        // A draft keeps the mode it was created with, so it never moves to an application of the other mode (security review
        // of wave 5): a start of a new change is the way.
        JsonTreeNode draft = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(McpHarness.Expense, withNumber: false)));
        string other = McpHarness.Text(draft, "recordId");
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(CaseDesk).TrimEnd('}') + ",\"changeRequestId\":\"" + other + "\"}", McpErrorCodes.RuleViolation);
        Assert.Contains("Start a new change for this application.", McpHarness.Text(refused, "error.message"));
        Assert.Equal(McpHarness.Expense, h.Store.Get("change-request", other)!.Text("businessApplication"));
    }

    // A linked draft moved to an application of a built-in portfolio would ask nobody there and skip its approvals
    // (security review of wave 5): the edit is refused, and the draft stays with its application.
    [Fact]
    public void ALinkedDraftMovedToABuiltInApplicationIsRefused()
    {
        McpHarness h = Linked();
        string change = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(CaseDesk))), "recordId");
        Assert.Equal("linked", h.Store.Get("change-request", change)!.Text("mode"));
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwner, "save_change_request_draft", ChangeArguments(McpHarness.Expense).TrimEnd('}') + ",\"changeRequestId\":\"" + change + "\"}", McpErrorCodes.RuleViolation);
        Assert.Contains("linked mode", McpHarness.Text(refused, "error.message"));
        Assert.Equal(CaseDesk, h.Store.Get("change-request", change)!.Text("businessApplication"));
        Assert.Equal("linked", h.Store.Get("change-request", change)!.Text("mode"));
    }

    // S-05.9 on the harness: the change manager attests on the change page where no step reports.
    [Fact]
    public void AnAttestationByTheChangeManagerCounts()
    {
        McpHarness h = Linked();
        McpServerCore web = h.PersonServer();
        string change = SubmittedLinkedChange(h);

        // A deployment that arrives before any fact is flagged missing approval.
        string before = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "record_deployment", Deployment(change, "run-linked-1"))), "deploymentRecordId");
        Assert.True(h.Store.Get("deployment-record", before)!.Flag("isMissingApproval"));

        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}", server: web));
        Assert.Equal("true", McpHarness.Text(page, "authorization.linked.canAttest"));

        JsonTreeNode attested = h.Ok(McpHarness.TokenOwnerWeb, "record_change_authorization", AttestationAt(change, "attest-1"), server: web);
        JsonTreeNode data = McpHarness.Data(attested);
        Assert.Equal("attestation", McpHarness.Text(data, "sourceKind"));
        Assert.Equal("authorized", McpHarness.Text(data, "state"));
        Assert.Equal("true", McpHarness.Text(data, "created"));
        Assert.Equal("person", McpHarness.Text(data, "performedBy.actorKind"));
        Assert.Equal("null", McpHarness.Text(data, "status"));
        Assert.Equal("true", McpHarness.Text(data, "authorization.authorized"));
        Assert.Equal("attestation", McpHarness.Text(data, "authorization.basis"));
        string fact = McpHarness.Text(data, "evidenceLinkId");
        Assert.Equal(fact, McpHarness.Text(data, "authorization.decidingFactId"));
        Assert.Equal("The attestation is recorded. Authorized: attested by Fixture user 201.", Js.Text(attested, "summary"));
        StoredRow row = h.Store.Get("evidence-link", fact)!;
        Assert.Equal("itsm-authorization", row.Text("linkKind"));
        Assert.Equal(change, row.Text("subjectChangeRequest"));

        // The change page and the Changes list read it.
        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}", server: web));
        Assert.Equal("attestation", McpHarness.Text(read, "authorization.linkedSource"));
        JsonTreeNode linked = Js.Member(Js.Member(read, "authorization"), "linked")!;
        Assert.Equal("Authorized: attested by Fixture user 201.", McpHarness.Text(linked, "words"));
        Assert.Equal(fact, McpHarness.Text(linked, "decidingFact.evidenceLinkId"));
        Assert.Equal("deciding", McpHarness.Text(linked, "decidingFact.standing"));
        Assert.Equal("Authorized by the change board in the change tool.", McpHarness.Text(linked, "decidingFact.note"));
        Assert.Equal(McpHarness.Owner, McpHarness.Text(linked, "decidingFact.reportedBy.principal.objectId"));
        JsonTreeNode item = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_change_schedule", "{\"from\":\"2026-11-22\",\"to\":\"2026-11-22\"}")), "items").Single(i => McpHarness.Text(i, "changeRequestId") == change);
        Assert.Equal("linked", McpHarness.Text(item, "mode"));
        Assert.Equal("true", McpHarness.Text(item, "authorized"));
        Assert.Equal("attestation", McpHarness.Text(item, "linkedSource"));

        // A deployment that arrives later takes its flag from the fact; the first record keeps its own (class F).
        string after = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "record_deployment", Deployment(change, "run-linked-2"))), "deploymentRecordId");
        Assert.False(h.Store.Get("deployment-record", after)!.Flag("isMissingApproval"));
        Assert.True(h.Store.Get("deployment-record", before)!.Flag("isMissingApproval"));

        // The audit trail names the fact in words.
        JsonTreeNode trail = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_audit_trail", "{}"));
        Assert.Contains(Js.Items(trail, "items"), e => McpHarness.Text(e, "what") == "Change authorization recorded");
    }

    // The change tool's step (S-05.8) reports through the record endpoint, as its host calls the engine: the change reads
    // authorized by the change tool, and the answer the host builds is the record endpoint's response. A later cancellation
    // removes the authorization.
    [Fact]
    public void TheChangeToolsReportReadsAsReportedByTheChangeTool()
    {
        McpHarness h = Linked();
        string change = SubmittedLinkedChange(h);
        CallerIdentity step = CallerIdentity.Workload(McpHarness.Pipeline, clientApp: "Fixture change tool step");
        JsonTreeNode body = Js.Parse("{\"idempotencyKey\":\"chg0042-authorized-1\",\"changeRequestId\":\"" + change + "\",\"state\":\"authorized\",\"evidenceUrl\":\"" + ChangeUrl
            + "\",\"externalChangeNumber\":\"" + ChangeNumber + "\",\"reportedOn\":\"2026-11-22T08:50:00Z\"}");
        Assert.True(ContractSet.Embedded.Schemas.Evaluate(body, "record-endpoint/change-authorization.request.schema.json").IsValid);
        ChangeAuthorizationReport report = RecordEndpointAnswers.ChangeAuthorizationReportFrom(body, h.Clock.UtcNow, out _, out _)!;
        Assert.Equal(new DateTime(2026, 11, 22, 8, 50, 0, DateTimeKind.Utc), report.ReportedOnUtc);

        RuntimeOutcome reported = h.Runtime.RecordChangeAuthorization(step, report);
        Assert.True(reported.Succeeded, reported.ToString());
        StoredRow fact = h.Store.Get("evidence-link", reported.RowId!)!;
        CompiledSnapshot snapshot = h.Runtime.Cache.Load(h.Store, SnapshotPurpose.Read, h.Clock.UtcNow).Snapshot!;
        var context = new RecordAnswerContext(h.Records, snapshot.Snapshot, h.Clock.UtcNow, McpHarness.Pipeline, null, "pipeline");
        JsonTreeNode data = RecordEndpointAnswers.ChangeAuthorizationData(context, reported, fact);
        Assert.Equal("itsm-step", McpHarness.Text(data, "sourceKind"));
        Assert.Equal("pipeline", McpHarness.Text(data, "performedBy.actorKind"));
        Assert.Equal("itsm-step", McpHarness.Text(data, "authorization.basis"));
        JsonTreeNode envelope = Js.Obj(
            ("ok", JsonTreeNode.True),
            ("summary", JsonTreeNode.FromString("The change tool's report is recorded.")),
            ("data", data),
            ("links", Js.Obj(("recordUrl", JsonTreeNode.FromString("https://product.example.org/records/change-request/" + change)))),
            ("asOf", Js.Utc(h.Clock.UtcNow)),
            ("configurationSetVersion", JsonTreeNode.FromInt64(1)),
            ("couldNotRead", Js.EmptyArray),
            ("warnings", Js.EmptyArray),
            ("untrustedFields", Js.EmptyArray),
            ("nextSteps", Js.EmptyArray),
            ("correlationId", JsonTreeNode.FromString("record-0003")));
        var check = ContractSet.Embedded.Schemas.Evaluate(envelope, "record-endpoint/change-authorization.response.schema.json");
        Assert.True(check.IsValid, string.Join(" | ", check.Issues.Take(5).Select(i => i.ToString())) + "\n" + Js.Write(envelope));

        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}"));
        Assert.Equal("itsm-step", McpHarness.Text(read, "authorization.linkedSource"));
        Assert.Equal("Authorized: reported by the change tool.", McpHarness.Text(read, "authorization.linked.words"));

        // The change tool cancels the change later: the latest fact decides, and the earlier one stays as history.
        ChangeAuthorizationReport cancelled = new("chg0042-cancelled-1", change, AuthorizationState.Cancelled, ChangeUrl, new DateTime(2026, 11, 22, 8, 55, 0, DateTimeKind.Utc)) { ExternalChangeNumber = ChangeNumber };
        Assert.True(h.Runtime.RecordChangeAuthorization(step, cancelled).Succeeded);
        JsonTreeNode after = Js.Member(Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}")), "authorization"), "linked")!;
        Assert.Equal("false", McpHarness.Text(after, "authorized"));
        Assert.Equal("Not authorized: the change tool reported the change canceled.", McpHarness.Text(after, "words"));
        Assert.Equal(new[] { "deciding", "earlier" }, Js.Items(after, "facts").Select(f => McpHarness.Text(f, "standing")).ToArray());
    }

    [Fact]
    public void APersonWithoutAnAttesterRoleIsRefused()
    {
        McpHarness h = Linked();
        McpServerCore web = h.PersonServer();
        string change = SubmittedLinkedChange(h);

        // The architect holds the application owner role here, but no owner role on the case desk and not the change
        // manager role: the engine refuses the attestation and writes nothing.
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenArchitectWeb, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}", server: web));
        Assert.Equal("false", McpHarness.Text(page, "authorization.linked.canAttest"));
        JsonTreeNode refused = h.Fails(McpHarness.TokenArchitectWeb, "record_change_authorization", Attestation(change, "attest-2"), McpErrorCodes.NotAuthorized, server: web);
        Assert.Contains("attester role", McpHarness.Text(refused, "error.message"));

        // A reader holds no role the Tool Policy serves the tool to.
        h.Fails(McpHarness.TokenReaderWeb, "record_change_authorization", Attestation(change, "attest-3"), McpErrorCodes.NotAuthorized, server: web);
        Assert.DoesNotContain(h.Store.Rows("evidence-link"), l => l.Text("subjectChangeRequest") == change);
    }

    [Fact]
    public void AnAiClientIsNeverServedTheTool()
    {
        McpHarness h = Linked();
        string change = SubmittedLinkedChange(h);
        McpResponse list = h.Rpc(McpHarness.TokenOwner, "tools/list", "{}");
        Assert.DoesNotContain(Js.Items(list.Result, "tools"), t => Js.Text(t, "name") == "record_change_authorization");
        h.Fails(McpHarness.TokenOwner, "record_change_authorization", Attestation(change, "attest-ai"), McpErrorCodes.AiCannotDoThis);
        Assert.DoesNotContain(h.Store.Rows("evidence-link"), l => l.Text("subjectChangeRequest") == change);
        Assert.True(ContractSet.Embedded.Tools.Single(t => t.Name == "record_change_authorization").IsPersonOnly);
    }

    [Fact]
    public void ANumberMismatchIsRefused()
    {
        McpHarness h = Linked();
        string change = SubmittedLinkedChange(h);
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-4", number: "CHG0043"), McpErrorCodes.RuleViolation, server: h.PersonServer());
        Assert.Contains("CHG0043", McpHarness.Text(refused, "error.message"));

        // A date ahead of now is refused before the engine: an attestation says what already holds.
        h.Fails(McpHarness.TokenOwnerWeb, "record_change_authorization", AttestationAt(change, "attest-5", "2026-11-23T09:00:00Z"), McpErrorCodes.Validation, server: h.PersonServer());
    }

    [Fact]
    public void AFactOnABuiltInChangeIsRefused()
    {
        McpHarness h = Linked();
        string change = Scenarios.Change(h);
        h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-6", number: null), McpErrorCodes.RuleViolation, server: h.PersonServer());
        Assert.Contains("built-in mode", McpHarness.Text(refused, "error.message"));
    }

    [Fact]
    public void TheSameKeyReturnsTheFirstFact()
    {
        McpHarness h = Linked();
        McpServerCore web = h.PersonServer();
        string change = SubmittedLinkedChange(h);
        string first = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-7"), server: web)), "evidenceLinkId");

        JsonTreeNode again = h.Ok(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-7"), server: web);
        Assert.Equal(first, McpHarness.Text(McpHarness.Data(again), "evidenceLinkId"));
        Assert.Equal("false", McpHarness.Text(McpHarness.Data(again), "created"));
        Assert.StartsWith("This idempotency key was recorded before", Js.Text(again, "summary"), StringComparison.Ordinal);
        Assert.Single(h.Store.Rows("evidence-link"), l => l.Text("subjectChangeRequest") == change);

        h.Fails(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-7", state: "not-authorized"), McpErrorCodes.Conflict, server: web);

        // A check writes nothing and names no new fact.
        JsonTreeNode check = h.Ok(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-8").TrimEnd('}') + ",\"validateOnly\":true}", server: web);
        Assert.Contains("the change would read: Authorized: attested by Fixture user 201.", Js.Text(check, "summary"));
        JsonTreeNode dry = McpHarness.Data(check);
        Assert.Equal("null", McpHarness.Text(dry, "evidenceLinkId"));
        Assert.Equal("false", McpHarness.Text(dry, "created"));
        Assert.Single(h.Store.Rows("evidence-link"), l => l.Text("subjectChangeRequest") == change);
    }

    // The change page offers the attestation only when the engine would take it (security review of wave 5): Balanced
    // refuses self-approval at tier 3, so the change manager who created a tier 3 linked change reads canAttest false on
    // the change page, and the engine refuses the attestation by the same separation rule.
    [Fact]
    public void TheCreatorOfATierThreeLinkedChangeIsNotOfferedTheAttestation()
    {
        const string ClaimsDesk = "00000000-0000-4000-8000-000000000514";
        McpHarness h = Linked();
        h.Store.Seed("business-application", "{\"name\":\"Fixture claims desk\",\"recordNumber\":\"APP-0004\",\"purpose\":\"Settle customer claims\",\"applicationKind\":\"power-platform-app\","
            + "\"portfolio\":\"" + CustomerServices + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-3\",\"lifecycleStage\":\"operate\","
            + "\"stageSince\":\"2026-03-01T00:00:00Z\",\"configurationSetVersion\":1}", id: ClaimsDesk);
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + ClaimsDesk + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + McpHarness.Owner + "\",\"isDeputy\":false,\"startOn\":\"2026-03-01\"}");
        McpServerCore web = h.PersonServer();
        string change = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "save_change_request_draft", ChangeArguments(ClaimsDesk), server: web)), "recordId");
        h.Ok(McpHarness.TokenOwnerWeb, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}", server: web);
        Assert.Equal("linked", h.Store.Get("change-request", change)!.Text("mode"));

        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_change_request", "{\"changeRequestId\":\"" + change + "\"}", server: web));
        Assert.Equal("false", McpHarness.Text(page, "authorization.linked.canAttest"));
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwnerWeb, "record_change_authorization", Attestation(change, "attest-own"), McpErrorCodes.RuleViolation, server: web);
        Assert.Contains("separation rule", McpHarness.Text(refused, "error.message"), StringComparison.Ordinal);
        Assert.DoesNotContain(h.Store.Rows("evidence-link"), l => l.Text("subjectChangeRequest") == change);
    }

    // A key answers only the caller that recorded it (security review of wave 5), and every caller has keys of their own
    // (G-15 per caller, fix round 3): the change tool's step that sends the key and the report of the person's
    // attestation is never handed the attestation as its own report. Its report is recorded as the step's own fact, and
    // its retry replays that fact; its other key records another fact.
    [Fact]
    public void TheChangeToolNeverReplaysAPersonsAttestation()
    {
        McpHarness h = Linked();
        McpServerCore web = h.PersonServer();
        string change = SubmittedLinkedChange(h);
        h.Ok(McpHarness.TokenOwnerWeb, "record_change_authorization", AttestationAt(change, "attest-shared"), server: web);
        string attestation = h.Store.Rows("evidence-link").Single(l => l.Text("subjectChangeRequest") == change).Id;
        CallerIdentity step = CallerIdentity.Workload(McpHarness.Pipeline, clientApp: "Fixture change tool step");
        ChangeAuthorizationReport same = new("attest-shared", change, AuthorizationState.Authorized, ChangeUrl, new DateTime(2026, 11, 22, 8, 30, 0, DateTimeKind.Utc))
        {
            ExternalChangeNumber = ChangeNumber,
            Note = "Authorized by the change board in the change tool.",
        };

        RuntimeOutcome reported = h.Runtime.RecordChangeAuthorization(step, same);
        Assert.True(reported.Succeeded, reported.ToString());
        Assert.True(reported.Created);
        Assert.False(reported.IsReplay);
        Assert.NotEqual(attestation, reported.RowId);
        Assert.Equal("itsm-step", h.Store.Rows("evidence-link").Single(l => l.Id == reported.RowId).Text("authorizationSourceKind"));
        RuntimeOutcome retry = h.Runtime.RecordChangeAuthorization(step, same);
        Assert.True(retry.IsReplay);
        Assert.Equal(reported.RowId, retry.RowId);
        Assert.Equal(2, h.Store.Rows("evidence-link").Count(l => l.Text("subjectChangeRequest") == change));

        ChangeAuthorizationReport own = new("chg0042-authorized-own", change, AuthorizationState.Authorized, ChangeUrl, new DateTime(2026, 11, 22, 8, 40, 0, DateTimeKind.Utc)) { ExternalChangeNumber = ChangeNumber };
        Assert.True(h.Runtime.RecordChangeAuthorization(step, own).Succeeded);
        Assert.Equal(3, h.Store.Rows("evidence-link").Count(l => l.Text("subjectChangeRequest") == change));
    }

    private static string Deployment(string change, string key)
    {
        return "{\"idempotencyKey\":\"" + key + "\",\"businessApplicationId\":\"" + CaseDesk + "\",\"artifactName\":\"Case desk solution\",\"artifactVersion\":\"1.0.0\","
            + "\"deploymentTargetId\":\"" + McpHarness.Production + "\",\"changeRequestId\":\"" + change + "\",\"finishedOn\":\"2026-11-22T08:58:00Z\",\"resultMeaning\":\"succeeded\"}";
    }
}
