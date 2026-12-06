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
        Assert.Equal("Not authorized. A recorded number alone never counts.", (await LinkedChanges.Linked(host, Personas.GregWeb, change))["linked"]!["words"]!.GetValue<string>());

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
        JsonNode authorization = await LinkedChanges.Linked(host, Personas.GregWeb, change);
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
        Assert.Equal("none", (await LinkedChanges.Linked(host, Personas.GregWeb, change))["linkedSource"]!.GetValue<string>());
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
        foreach (Persona persona in new[] { Personas.Emily, Personas.Greg, Personas.GregWeb, Personas.Agent, Personas.Pipeline, Personas.Runner })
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
        HttpCall builtInDraft = await host.Post("/api/save_change_request_draft", Personas.EmilyWeb, LinkedChanges.ChangeArguments(Personas.InspectionScheduler, withNumber: false));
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

    // Deployment keys are per caller (document 25, B25-27). An AI client whose person may record a deployment sends the
    // release pipeline's key first, through MCP, with a body of its own. The pipeline's real report under that key is still
    // recorded, as the pipeline's own new record under its own form of the key, and nothing of the AI client's record
    // reaches the pipeline. The route compares a retry only with the pipeline's own record: the same body again is 200
    // with the same ID, and another body from the pipeline is 409. The AI client's own retry still finds its own record.
    [Fact]
    public async Task AKeyAnotherCallerHoldsIsRecordedAsThePipelinesOwn()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        IRecordStore records = host.Get<IRecordStore>();
        const string key = "release-400-prod";

        JsonNode taken = await host.Call(Personas.Emily, "record_deployment", Inspection(key, "4.0.0", "2026-11-23T08:30:00Z"));
        Assert.True(taken["ok"]!.GetValue<bool>(), taken.ToJsonString() + "\n" + host.Logs);
        string aiRecord = taken["data"]!["deploymentRecordId"]!.GetValue<string>();
        Assert.Equal("ai-client-for-person", records.Get("deployment-record", aiRecord)!.Text("performedByActorKind"));
        string aiRow = Rows(host, "deployment-record", aiRecord);

        // The pipeline's report under the same key, with another body: a new record of the pipeline's own.
        string body = Inspection(key, "4.0.1", "2026-11-23T08:52:00Z");
        HttpCall created = await host.Post("/api/deployments", Personas.Pipeline, body);
        Assert.True(created.Status == 201, created.ToString() + "\n" + host.Logs);
        JsonNode data = created.Json!["data"]!;
        Assert.True(data["created"]!.GetValue<bool>());
        string pipelineRecord = data["deploymentRecordId"]!.GetValue<string>();
        Assert.NotEqual(aiRecord, pipelineRecord);
        Assert.DoesNotContain(aiRecord, created.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("pipeline-step", data["route"]!["meaning"]!.GetValue<string>());
        Assert.Equal("pipeline", data["performedBy"]!["actorKind"]!.GetValue<string>());
        Assert.DoesNotContain(created.Json["warnings"]?.AsArray() ?? new JsonArray(), w => w!["code"]?.GetValue<string>() == "request.idempotency-key-reused");

        // As stored: the pipeline's record holds its own form of the key (71 characters), the AI client's record keeps the
        // key as sent and is unchanged, and exactly one record holds the key as sent.
        StoredRow pipelineRow = records.Get("deployment-record", pipelineRecord)!;
        Assert.Equal("pipeline", pipelineRow.Text("performedByActorKind"));
        string stored = pipelineRow.Text("idempotencyKey")!;
        Assert.StartsWith(Product.Engine.Runtime.EngineRuntime.CallerKeyPrefix, stored, StringComparison.Ordinal);
        Assert.Equal(71, stored.Length);
        Assert.DoesNotContain(stored, created.Body, StringComparison.Ordinal);
        Assert.Equal(aiRow, Rows(host, "deployment-record", aiRecord));
        Assert.Equal(aiRecord, Assert.Single(records.Query(RowQuery.For("deployment-record").Where("idempotencyKey", key))).Id);

        // The pipeline's retry: the same bytes and the optional header give its own first record, and nothing new.
        string before = Rows(host, "deployment-record") + "\n" + Rows(host, "artifact-version");
        HttpCall replay = await host.Post("/api/deployments", Personas.Pipeline, body, r => r.Headers.TryAddWithoutValidation("Idempotency-Key", key));
        Assert.True(replay.Status == 200, replay.ToString());
        Assert.False(replay.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(pipelineRecord, replay.Json["data"]!["deploymentRecordId"]!.GetValue<string>());
        Assert.DoesNotContain(aiRecord, replay.Body, StringComparison.OrdinalIgnoreCase);

        // Another body from the pipeline under its key is the route's conflict, compared with the pipeline's own record.
        HttpCall conflict = await host.Post("/api/deployments", Personas.Pipeline, Inspection(key, "4.0.2", "2026-11-23T08:52:00Z"));
        Assert.True(conflict.Status == 409, conflict.ToString());
        Assert.Equal("conflict", conflict.Json!["error"]!["code"]!.GetValue<string>());
        Assert.StartsWith("This caller recorded the idempotency key", conflict.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain(aiRecord, conflict.Body, StringComparison.OrdinalIgnoreCase);

        // The AI client's own retry, with its own body, still returns its own record.
        JsonNode again = await host.Call(Personas.Emily, "record_deployment", Inspection(key, "4.0.0", "2026-11-23T08:30:00Z"));
        Assert.True(again["ok"]!.GetValue<bool>(), again.ToJsonString());
        Assert.False(again["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(aiRecord, again["data"]!["deploymentRecordId"]!.GetValue<string>());

        Assert.Equal(before, Rows(host, "deployment-record") + "\n" + Rows(host, "artifact-version"));
        Assert.Equal(2, records.Query(RowQuery.For("deployment-record")).Count);
    }

    // A key in a form the engine keeps for itself (caller|, approval-moved|, due-state|) is refused on both deployment
    // routes as validation (400) with the field idempotencyKey, before anything is written, and the answer never repeats
    // the key.
    [Fact]
    public async Task AKeyInAnEngineFormIs400()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        HttpCall recorded = await host.Post("/api/deployments", Personas.Pipeline, Inspection("release-500-prod", "5.0.0", "2026-11-23T08:52:00Z"));
        Assert.True(recorded.Status == 201, recorded.ToString() + "\n" + host.Logs);
        string record = recorded.Json!["data"]!["deploymentRecordId"]!.GetValue<string>();
        string dump = StoreDumps.WithoutAudit(host);

        foreach (string prefix in new[] { Product.Engine.Runtime.EngineRuntime.CallerKeyPrefix, Product.Engine.Runtime.EngineRuntime.ApprovalMovedKeyPrefix, Product.Engine.Runtime.EngineRuntime.DueStateKeyPrefix })
        {
            string key = prefix + "release-501-prod";
            HttpCall report = await host.Post("/api/deployments", Personas.Pipeline, Inspection(key, "5.0.1", "2026-11-23T08:52:00Z"));
            AssertReservedKey(report, prefix, key);
            HttpCall correction = await host.Post("/api/deployments/corrections", Personas.Pipeline,
                "{\"correctsDeploymentRecordId\":\"" + record + "\",\"idempotencyKey\":\"" + key + "\",\"reason\":\"The run reported the wrong version.\",\"artifactVersion\":\"5.0.2\"}");
            AssertReservedKey(correction, prefix, key);
        }

        Assert.Equal(dump, StoreDumps.WithoutAudit(host));
        Assert.Single(host.Get<IRecordStore>().Query(RowQuery.For("deployment-record")));
    }

    // A key with a lone surrogate (half of a UTF-16 pair) is refused on the three record routes as validation (400) with
    // the field body, before the engine runs: the route's JSON reader refuses it (document 25, B25-28). The answer names
    // valid Unicode text and never repeats the key, and nothing is written. The body reader decodes UTF-8 leniently, so
    // bytes that are not UTF-8 (ED A0 80, a surrogate encoded as UTF-8) read as U+FFFD and the report is recorded; two
    // keys of the pipeline that differ only in such bytes are one key, so the second is a replay or a conflict, never a
    // second record. A header key with a lone surrogate does not equal the body's key and is refused on its own field.
    [Fact]
    public async Task AKeyWithALoneSurrogateIs400()
    {
        await using ProductTestHost host = ProductTestHost.Start(LinkedChanges.Settings());
        LinkedChanges.Seed(host);
        string change = await LinkedChanges.SubmittedChange(host);
        IRecordStore records = host.Get<IRecordStore>();
        HttpCall recorded = await host.Post("/api/deployments", Personas.Pipeline, Inspection("release-700-prod", "7.0.0", "2026-11-23T08:52:00Z"));
        Assert.True(recorded.Status == 201, recorded.ToString() + "\n" + host.Logs);
        string record = recorded.Json!["data"]!["deploymentRecordId"]!.GetValue<string>();
        string dump = Dump(host);

        foreach (string key in new[] { "run-9\\ud800", "\\udc00run-9", "run-9\\ude00\\ud83d" })
        {
            foreach ((string path, Persona persona, string body) in new[]
            {
                ("/api/deployments", Personas.Pipeline, Inspection(key, "7.0.1", "2026-11-23T08:52:00Z")),
                ("/api/deployments/corrections", Personas.Pipeline, "{\"correctsDeploymentRecordId\":\"" + record + "\",\"idempotencyKey\":\"" + key + "\",\"reason\":\"The run reported the wrong version.\",\"artifactVersion\":\"7.0.2\"}"),
                (Path, Personas.ChangeTool, LinkedChanges.Report(change, key)),
            })
            {
                HttpCall refused = await host.Post(path, persona, body);
                Assert.True(refused.Status == 400, path + " " + key + ": " + refused);
                Assert.Equal("validation", refused.Json!["error"]!["code"]!.GetValue<string>());
                Assert.Equal("body", refused.Json["error"]!["field"]!.GetValue<string>());
                Assert.Equal("The body is one JSON object, sent as application/json, with every string valid Unicode text.", refused.Json["error"]!["message"]!.GetValue<string>());
                Assert.DoesNotContain("run-9", refused.Body, StringComparison.Ordinal);
            }
        }

        Assert.Equal(dump, Dump(host));

        // Not UTF-8: read as U+FFFD, recorded, and the same key for the pipeline whatever the invalid bytes were.
        HttpCall fromBytes = await host.Send(System.Net.Http.HttpMethod.Post, "/api/deployments", Personas.Pipeline, null, r => r.Content = KeyBytes(Inspection("release-701-#", "7.0.1", "2026-11-23T08:52:00Z"), 0xED, 0xA0, 0x80));
        Assert.True(fromBytes.Status == 201, fromBytes.ToString() + "\n" + host.Logs);
        string first = fromBytes.Json!["data"]!["deploymentRecordId"]!.GetValue<string>();
        string stored = records.Get("deployment-record", first)!.Text("idempotencyKey")!;
        Assert.StartsWith("release-701-�", stored, StringComparison.Ordinal);
        Assert.False(Product.Engine.Core.Canonical.CanonicalJson.HasLoneSurrogate(stored));
        HttpCall replay = await host.Send(System.Net.Http.HttpMethod.Post, "/api/deployments", Personas.Pipeline, null, r => r.Content = KeyBytes(Inspection("release-701-#", "7.0.1", "2026-11-23T08:52:00Z"), 0xED, 0xA0, 0x81));
        Assert.True(replay.Status == 200, replay.ToString());
        Assert.False(replay.Json!["data"]!["created"]!.GetValue<bool>());
        Assert.Equal(first, replay.Json["data"]!["deploymentRecordId"]!.GetValue<string>());
        HttpCall conflict = await host.Send(System.Net.Http.HttpMethod.Post, "/api/deployments", Personas.Pipeline, null, r => r.Content = KeyBytes(Inspection("release-701-#", "7.0.2", "2026-11-23T08:52:00Z"), 0xED, 0xBF, 0xBF));
        Assert.True(conflict.Status == 409, conflict.ToString());
        Assert.Equal("conflict", conflict.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Single(records.Query(RowQuery.For("deployment-record")), r => r.Text("idempotencyKey")!.StartsWith("release-701-", StringComparison.Ordinal));

        // A header key with a lone surrogate: not the body's key, refused on the header's own field.
        string before = Dump(host);
        HttpCall header = await host.Post("/api/deployments", Personas.Pipeline, Inspection("release-702-prod", "7.0.3", "2026-11-23T08:52:00Z"), r => r.Headers.TryAddWithoutValidation("Idempotency-Key", "release-702-prod" + (char)0xD800));
        Assert.True(header.Status == 400, header.ToString());
        Assert.Equal("Idempotency-Key", header.Json!["error"]!["field"]!.GetValue<string>());
        Assert.DoesNotContain("release-702-prod", header.Body, StringComparison.Ordinal);
        Assert.Equal(before, Dump(host));
    }

    // The body as UTF-8 with the given bytes in place of its one "#".
    private static System.Net.Http.ByteArrayContent KeyBytes(string body, params byte[] bytes)
    {
        string[] parts = body.Split('#');
        byte[] all = System.Text.Encoding.UTF8.GetBytes(parts[0]).Concat(bytes).Concat(System.Text.Encoding.UTF8.GetBytes(parts[1])).ToArray();
        var content = new System.Net.Http.ByteArrayContent(all);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return content;
    }

    private static void AssertReservedKey(HttpCall call, string prefix, string key)
    {
        Assert.True(call.Status == 400, prefix + ": " + call);
        Assert.Equal("validation", call.Json!["error"]!["code"]!.GetValue<string>());
        Assert.Equal("idempotencyKey", call.Json["error"]!["field"]!.GetValue<string>());
        Assert.Contains("\"" + prefix + "\"", call.Json["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain(key, call.Body, StringComparison.Ordinal);
    }

    // A deployment of Inspection Scheduler to Field Ops Prod with no change named, as the pipeline or an AI client
    // reports it.
    private static string Inspection(string key, string version, string finishedOn)
    {
        return "{\"idempotencyKey\":\"" + key + "\",\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"artifactName\":\"InspectionScheduler_managed\",\"artifactVersion\":\"" + version + "\",\"artifactKindKey\":\"managed-solution\","
            + "\"deploymentTargetId\":\"" + Personas.FieldOpsProd + "\",\"startedOn\":\"2026-11-23T08:10:00Z\",\"finishedOn\":\"" + finishedOn + "\",\"resultMeaning\":\"succeeded\",\"codeApprovalKind\":\"person\"}";
    }

    // The store's dump lines of one entity, or of one row.
    private static string Rows(ProductTestHost host, string entity, string? id = null)
    {
        string prefix = entity + " " + (id ?? string.Empty);
        return string.Join("\n", Dump(host).Split('\n').Where(l => l.StartsWith(prefix, StringComparison.Ordinal)));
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
