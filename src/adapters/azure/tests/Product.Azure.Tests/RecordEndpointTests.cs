using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Tests;

// The record endpoint for the change tool's step (mcp/contracts/record-endpoint.json, operation
// record-change-authorization; document 23, P03 linked mode, step 3): POST /api/change-authorizations takes only an
// app-only token with the ChangeAuthorization.Record app role, and the engine writes the fact only for a workload with a
// current Workload Grant for the authorization reporter role. The fact is an Evidence Link of kind itsm-authorization on
// the change, with source kind itsm-step set by the engine from the caller. No workflow runs: a deployment record that
// arrives later takes its missing-approval flag from the fact, and records already written keep theirs.
public sealed class RecordEndpointTests
{
    private const string Path = RecordEndpoints.ChangeAuthorizationPath;

    // S-05.8 on the host: the change tool reports the authorization, and the change reads it.
    [Fact]
    public async Task TheChangeToolsStepReportsWithItsGrant()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        IRecordStore records = host.Get<IRecordStore>();
        string change = await LinkedChanges.SubmittedChange(host);

        // A deployment that arrives before any fact is flagged missing approval: a recorded number alone never counts.
        HttpCall before = await host.Post("/api/deployments", Personas.Pipeline, Deployment(change, "release-cases-1"));
        Assert.True(before.Status == 201, before.ToString());
        Assert.True(before.Json!["data"]!["flags"]!["missingApproval"]!.GetValue<bool>(), before.Body);
        Assert.Equal("Not authorized. A recorded number alone never counts.", (await LinkedChanges.Linked(host, Personas.HugoWeb, change))["linked"]!["words"]!.GetValue<string>());

        // A check first: what the change would read, and nothing written.
        string dump = Dump(host);
        HttpCall check = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-authorized-1", extra: ",\"validateOnly\":true"));
        Assert.True(check.Status == 200, check.ToString());
        Assert.False(check.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Null(check.Json["data"]!["evidenceLinkId"]);
        Assert.Equal("The report would be recorded, and the change would read: Authorized: reported by the change tool. Nothing was written (validateOnly).", check.Json["summary"]!.GetValue<string>());
        Assert.Equal(dump, Dump(host));

        HttpCall reported = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-authorized-1"));
        Assert.True(reported.Status == 201, reported.ToString() + "\n" + host.Logs);
        JsonNode data = reported.Json!["data"]!;
        Assert.True(data["created"]!.GetValue<bool>());
        Assert.Equal("itsm-step", data["sourceKind"]!.GetValue<string>());
        Assert.Equal("authorized", data["state"]!.GetValue<string>());
        Assert.Equal("2026-11-23T08:50:00Z", data["reportedOn"]!.GetValue<string>());
        Assert.Equal("pipeline", data["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.Equal(Personas.ChangeToolId, data["performedBy"]!["principal"]!["objectId"]!.GetValue<string>());
        Assert.False(data["isAiCreated"]!.GetValue<bool>());
        Assert.True(data["authorization"]!["authorized"]!.GetValue<bool>());
        Assert.Equal("itsm-step", data["authorization"]!["basis"]!.GetValue<string>());
        string fact = data["evidenceLinkId"]!.GetValue<string>();
        Assert.Equal(fact, data["authorization"]!["decidingFactId"]!.GetValue<string>());
        Assert.Equal("The change tool's report is recorded. Authorized: reported by the change tool.", reported.Json["summary"]!.GetValue<string>());
        Assert.Equal("https://product.example.org/records/change-request/" + change, reported.Json["links"]!["recordUrl"]!.GetValue<string>());

        // The fact as stored: an Evidence Link on the change, as reported by the step's workload identity.
        StoredRow row = records.Get("evidence-link", fact)!;
        Assert.Equal("itsm-authorization", row.Text("linkKind"));
        Assert.Equal(change, row.Text("subjectChangeRequest"));
        Assert.Equal("itsm-step", row.Text("authorizationSourceKind"));
        Assert.Equal("authorized", row.Text("authorizationState"));
        Assert.Equal("as-reported", row.Text("evidenceLevel"));
        Assert.Equal("pipeline", row.Text("performedByActorKind"));
        Assert.Equal(Personas.ChangeToolId, row.Text("performedByPrincipal"));

        // The change page reads it, and a deployment that arrives later takes its flag from it. The first record keeps
        // its own (class F).
        JsonNode authorization = await LinkedChanges.Linked(host, Personas.HugoWeb, change);
        Assert.Equal("itsm-step", authorization["linkedSource"]!.GetValue<string>());
        Assert.Equal("Authorized: reported by the change tool.", authorization["linked"]!["words"]!.GetValue<string>());
        HttpCall after = await host.Post("/api/deployments", Personas.Pipeline, Deployment(change, "release-cases-2"));
        Assert.True(after.Status == 201, after.ToString());
        Assert.False(after.Json!["data"]!["flags"]!["missingApproval"]!.GetValue<bool>(), after.Body);
        Assert.True(records.Get("deployment-record", before.Json["data"]!["deploymentRecordId"]!.GetValue<string>())!.Flag("isMissingApproval"));

        // The change tool cancels the change later: the latest fact decides, and the first one stays as history.
        HttpCall cancelled = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-cancelled-1", "cancelled", "2026-11-23T08:55:00Z"));
        Assert.True(cancelled.Status == 201, cancelled.ToString());
        Assert.False(cancelled.Json!["data"]!["authorization"]!["authorized"]!.GetValue<bool>());
        Assert.Equal("The change tool's report is recorded. Not authorized: the change tool reported the change canceled.", cancelled.Json["summary"]!.GetValue<string>());
        Assert.Equal(2, LinkedChanges.Facts(host, change));
        Assert.Equal("authorized", records.Get("evidence-link", fact)!.Text("authorizationState"));
    }

    // An app-only token with the app role is not enough: the engine checks the Workload Grant, per role.
    [Fact]
    public async Task WithoutTheGrantIsRefused()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);
        string dump = Dump(host);

        // The release pipeline holds a grant for the deployment recorder role only; the other identity holds none.
        foreach (Persona persona in new[] { Personas.PipelineAsChangeTool, Personas.UnknownWorkload })
        {
            HttpCall refused = await host.Post(Path, persona, LinkedChanges.Report(change, "chg0042-" + persona.Name));
            Assert.True(refused.Status == 403, persona.Name + ": " + refused);
            Assert.Equal("not_authorized", refused.Json!["error"]!["code"]!.GetValue<string>());
        }

        Assert.Equal(0, LinkedChanges.Facts(host, change));
        Assert.Equal(StoreDumps.WithoutAudit(dump), StoreDumps.WithoutAudit(host));
        Assert.Equal("none", (await LinkedChanges.Linked(host, Personas.HugoWeb, change))["linkedSource"]!.GetValue<string>());
    }

    // People attest on the change page, AI never attests, and no other workload reports here.
    [Fact]
    public async Task APersonOrAnAiTokenIsRefusedOnTheRoute()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);
        string body = LinkedChanges.Report(change, "chg0042-authorized-1");
        string dump = Dump(host);

        HttpCall anonymous = await host.Post(Path, null, body);
        Assert.Equal(401, anonymous.Status);
        Assert.Equal("not_signed_in", anonymous.Json!["error"]!["code"]!.GetValue<string>());
        foreach (Persona persona in new[] { Personas.Priya, Personas.Hugo, Personas.HugoWeb, Personas.Agent, Personas.Pipeline, Personas.Runner })
        {
            HttpCall refused = await host.Post(Path, persona, body);
            Assert.True(refused.Status == 403, persona.Name + ": " + refused);
            Assert.Equal("not_authorized", refused.Json!["error"]!["code"]!.GetValue<string>());
            Assert.Contains("ChangeAuthorization.Record", refused.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        Assert.Equal(dump, Dump(host));
        Assert.Equal(0, LinkedChanges.Facts(host, change));
    }

    [Fact]
    public async Task ARetryWithTheSameKeyReturns200AndAnotherBodyIs409()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);
        string body = LinkedChanges.Report(change, "chg0042-authorized-1");

        HttpCall created = await host.Post(Path, Personas.ChangeTool, body);
        Assert.True(created.Status == 201, created.ToString());
        string fact = created.Json!["data"]!["evidenceLinkId"]!.GetValue<string>();

        // The same bytes again, with the optional header: the first fact, and nothing new written.
        string dump = Dump(host);
        HttpCall replay = await host.Post(Path, Personas.ChangeTool, body, r => r.Headers.TryAddWithoutValidation("Idempotency-Key", "chg0042-authorized-1"));
        Assert.True(replay.Status == 200, replay.ToString());
        Assert.False(replay.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(fact, replay.Json["data"]!["evidenceLinkId"]!.GetValue<string>());
        Assert.StartsWith("This idempotency key was recorded before; the first fact is returned and nothing new was written.", replay.Json["summary"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(dump, Dump(host));

        // The same key with another body is a conflict; a header that differs from the body, or a body without the moment
        // the state held, is refused before the engine runs.
        HttpCall conflict = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-authorized-1", "cancelled"));
        Assert.True(conflict.Status == 409, conflict.ToString());
        Assert.Equal("conflict", conflict.Json!["error"]!["code"]!.GetValue<string>());
        HttpCall header = await host.Post(Path, Personas.ChangeTool, body, r => r.Headers.TryAddWithoutValidation("Idempotency-Key", "another-key"));
        Assert.Equal(400, header.Status);
        Assert.Equal("Idempotency-Key", header.Json!["error"]!["field"]!.GetValue<string>());
        HttpCall noMoment = await host.Post(Path, Personas.ChangeTool, "{\"idempotencyKey\":\"chg0042-authorized-2\",\"changeRequestId\":\"" + change + "\",\"state\":\"authorized\",\"evidenceUrl\":\"" + LinkedChanges.ChangeUrl + "\"}");
        Assert.Equal(400, noMoment.Status);
        Assert.Equal("validation", noMoment.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Equal(1, LinkedChanges.Facts(host, change));
    }

    // A step must not report another change's state: the number must be the change's own, the change must be in linked
    // mode, it must exist, and the state must already hold.
    [Fact]
    public async Task AReportTheRulesRefuseWritesNothing()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);

        // A change to Inspection Scheduler stays built in: Field operations keeps the product's own approvals.
        HttpCall builtInDraft = await host.Post("/api/save_change_request_draft", Personas.PriyaWeb, LinkedChanges.ChangeArguments(Personas.InspectionScheduler, withNumber: false));
        Assert.True(builtInDraft.Status == 200, builtInDraft.ToString());
        Assert.Equal("built-in", builtInDraft.Json!["data"]!["mode"]!.GetValue<string>());
        string builtIn = builtInDraft.Json["data"]!["recordId"]!.GetValue<string>();
        string dump = Dump(host);

        HttpCall mismatch = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0043-authorized-1", number: "CHG0043"));
        Assert.True(mismatch.Status == 422, mismatch.ToString());
        Assert.Equal("rule_violation", mismatch.Json!["error"]!["code"]!.GetValue<string>());
        HttpCall notLinked = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(builtIn, "builtin-authorized-1", number: "CHG0099"));
        Assert.True(notLinked.Status == 422, notLinked.ToString());
        Assert.Equal("rule_violation", notLinked.Json!["error"]!["code"]!.GetValue<string>());

        // The step always names the change's own number (security review of wave 5): a workload grant is not scoped
        // to a portfolio, so a report by ID alone is refused before the engine reads it.
        HttpCall noNumber = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-no-number-1", number: null));
        Assert.True(noNumber.Status == 400, noNumber.ToString());
        Assert.Equal("validation", noNumber.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Contains("externalChangeNumber", noNumber.Json!["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        HttpCall missing = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report("00000000-0000-4000-9000-0000000000ff", "missing-authorized-1"));
        Assert.True(missing.Status == 404, missing.ToString());
        Assert.Equal("not_found", missing.Json!["error"]!["code"]!.GetValue<string>());
        HttpCall later = await host.Post(Path, Personas.ChangeTool, LinkedChanges.Report(change, "chg0042-later-1", reportedOn: "2026-11-23T10:00:00Z"));
        Assert.True(later.Status == 400, later.ToString());
        Assert.Equal("reportedOn", later.Json!["error"]!["field"]!.GetValue<string>());

        Assert.Equal(StoreDumps.WithoutAudit(dump), StoreDumps.WithoutAudit(host));
        Assert.Equal(0, LinkedChanges.Facts(host, change));
        Assert.Equal(0, LinkedChanges.Facts(host, builtIn));
    }

    // Every operation of the record endpoint contract is mapped at its Azure path, as a POST, behind the app role the
    // contract names, and the host's defaults are those app roles.
    [Fact]
    public async Task EveryRecordEndpointOperationIsMappedWithItsAppRole()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        JsonNode contract = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(TestPaths.Source, "mcp", "contracts", "record-endpoint.json")))!;
        string defaultRole = contract["authentication"]!["appRole"]!.GetValue<string>();
        var auth = new ProductAuthOptions();
        var policies = new Dictionary<string, (string Policy, string Role)>(StringComparer.Ordinal)
        {
            [auth.RecordAppRole] = (ProductPolicies.RecordWriter, auth.RecordAppRole),
            [auth.ChangeAuthorizationAppRole] = (ProductPolicies.ChangeAuthorizationWriter, auth.ChangeAuthorizationAppRole),
        };
        List<RouteEndpoint> routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        foreach (JsonNode? endpoint in contract["endpoints"]!.AsArray())
        {
            string path = endpoint!["azurePath"]!.GetValue<string>();
            string role = endpoint["authentication"]?["appRole"]?.GetValue<string>() ?? defaultRole;
            Assert.Equal("POST", endpoint["method"]!.GetValue<string>());
            RouteEndpoint mapped = Assert.Single(routes, r => "/" + r.RoutePattern.RawText!.TrimStart('/') == path && (r.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Contains("POST") ?? false));
            Assert.True(policies.ContainsKey(role), path + " names the app role " + role + ", which the host does not take.");
            Assert.Contains(mapped.Metadata.OfType<Microsoft.AspNetCore.Authorization.IAuthorizeData>(), a => a.Policy == policies[role].Policy);
        }

        Assert.Equal("ChangeAuthorization.Record", auth.ChangeAuthorizationAppRole);
    }

    // A deployment of the case desk to Field Ops Prod, on the change, as the release pipeline reports it.
    private static string Deployment(string change, string key)
    {
        return "{\"idempotencyKey\":\"" + key + "\",\"businessApplicationId\":\"" + LinkedChanges.CaseDesk + "\",\"changeRequestId\":\"" + change + "\",\"artifactName\":\"CaseDesk_managed\",\"artifactVersion\":\"1.4.0\","
            + "\"artifactKindKey\":\"solution\",\"deploymentTargetId\":\"" + Personas.FieldOpsProd + "\",\"startedOn\":\"2026-11-23T08:40:00Z\",\"finishedOn\":\"2026-11-23T08:52:00Z\",\"resultMeaning\":\"succeeded\",\"codeApprovalKind\":\"person\"}";
    }

    private static string Dump(ProductTestHost host)
    {
        return ((RowStore)host.Get<IProductStore>()).Dump();
    }
}
