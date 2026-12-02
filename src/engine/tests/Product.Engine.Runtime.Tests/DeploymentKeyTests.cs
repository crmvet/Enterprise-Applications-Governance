using System;
using System.Linq;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// Deployment record keys are per caller (G-15 per caller; document 25, B25-27), as Audit Entry keys are since fix round
// 3. A key another caller's Deployment Record holds is this caller's own new report: it is written under the caller's
// own form of the key, its retry returns its own record, and nothing of the other caller's record is ever returned. No
// caller may send a key in a form the engine keeps for itself. The record endpoint asks the engine for the caller's own
// record (OwnDeploymentRecordId), so it compares a retry's body only with that caller's record. Reason: an AI client whose
// person may record a deployment could send a pipeline's predictable key first, and the pipeline's real report then
// failed as a conflict, so the AI client's record, with any body it chose, stood in the evidence in its place.
public sealed class DeploymentKeyTests
{
    // A pipeline's key, in the form a pipeline step builds it from its run (predictable from outside).
    private const string PipelineKey = "gh-fixture-app-1001-deploy-1";

    // The AI client of person 1 sends the pipeline's key first, with a deployment that finished inside the change window.
    // The pipeline's real report, which finished after the window, is still recorded: a new record with its own ID, under
    // the pipeline's own form of the key, flagged outside the window. Each caller's retry returns its own record, and the
    // AI client's record keeps the key as sent.
    [Fact]
    public void AnAiClientThatTakesAPipelinesKeyFirstDoesNotStopItsReport()
    {
        Harness h = Harness.Create();
        string change = WindowedChange(h);

        RuntimeOutcome first = Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, PipelineKey, change, At(9, 0))));
        Assert.True(first.Created);
        StoredRow taken = h.Row("deployment-record", first.RowId!);
        Assert.False(taken.Flag("isOutsideWindow"));
        Assert.Equal(PipelineKey, Harness.Text(taken, "idempotencyKey"));

        RuntimeOutcome pipeline = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, PipelineKey, change, At(14, 30))));
        Assert.True(pipeline.Created);
        Assert.False(pipeline.HasReason(ReasonCodes.RequestIdempotencyKeyReused), pipeline.ToString());
        Assert.NotEqual(first.RowId, pipeline.RowId);
        Assert.Equal(pipeline.RowId, RuntimeJsonTestHelpers.Text(pipeline.Payload, "deploymentRecordId"));
        StoredRow real = h.Row("deployment-record", pipeline.RowId!);
        Assert.True(real.Flag("isOutsideWindow"));
        Assert.True(pipeline.HasReason(ReasonCodes.GateOutsideWindow), pipeline.ToString());
        Assert.Equal("pipeline-step", Harness.Text(real, "deploymentRoute"));
        Assert.Equal("pipeline", Harness.Text(real, "performedByActorKind"));
        Assert.Equal("2026-11-22T14:30:00Z", Harness.Text(real, "finishedOn"));
        Assert.StartsWith(EngineRuntime.CallerKeyPrefix, Harness.Text(real, "idempotencyKey"), StringComparison.Ordinal);
        Assert.Equal(EngineRuntime.CallerKeyPrefix.Length + 64, Harness.Text(real, "idempotencyKey").Length);

        string dump = h.Store.Dump();
        RuntimeOutcome pipelineRetry = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, PipelineKey, change, At(14, 30))));
        Assert.False(pipelineRetry.Created);
        Assert.Equal(pipeline.RowId, pipelineRetry.RowId);
        RuntimeOutcome aiRetry = Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, PipelineKey, change, At(9, 0))));
        Assert.False(aiRetry.Created);
        Assert.Equal(first.RowId, aiRetry.RowId);
        Assert.Equal(dump, h.Store.Dump());
        Assert.Equal(PipelineKey, Harness.Text(h.Row("deployment-record", first.RowId!), "idempotencyKey"));
    }

    // Every key form the engine keeps for itself ("caller|", "approval-moved|", "due-state|") is refused on a deployment
    // report and on a correction, from a pipeline and from an AI client alike: invalid input, the field at fault is
    // idempotencyKey (never the key), and nothing is written. The own-record read refuses them the same way.
    [Fact]
    public void ADeploymentKeyInAnEngineFormIsRefused()
    {
        Harness h = Harness.Create();
        string recorded = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, "run-5001-prod", null, At(8, 30)))).RowId!;
        string dump = h.Store.Dump();

        Assert.Equal(3, EngineRuntime.ReservedKeyPrefixes.Count);
        foreach (string prefix in EngineRuntime.ReservedKeyPrefixes)
        {
            string key = prefix + (prefix == EngineRuntime.CallerKeyPrefix ? new string('0', 64) : "fixture-" + recorded);
            DeploymentReport correction = Report(h, key, null, At(8, 30));
            correction.CorrectsRecordId = recorded;
            correction.Description = "The first report named the wrong version.";

            foreach ((Callers.CallerIdentity caller, DeploymentReport report) in new[]
            {
                (Harness.BuildPipeline, Report(h, key, null, At(8, 30))),
                (Harness.AiClientOf1, Report(h, key, null, At(8, 30))),
                (Harness.BuildPipeline, correction),
                (Harness.AiClientOf1, correction),
            })
            {
                RuntimeOutcome refused = h.Runtime.RecordDeployment(caller, report);
                Assert.Equal(OperationOutcomes.InvalidInput, refused.Outcome);
                Reason reason = Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.InputMalformed);
                Assert.Equal(EngineRuntime.IdempotencyKeyField, reason.Ref);
                Assert.Contains("may not start with \"" + prefix + "\"", reason.Message, StringComparison.Ordinal);
                Assert.Null(refused.Payload);
            }

            RuntimeOutcome read = h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, key);
            Assert.Equal(OperationOutcomes.InvalidInput, read.Outcome);
            Assert.Equal(EngineRuntime.IdempotencyKeyField, Assert.Single(read.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
            Assert.Null(read.RowId);
        }

        Assert.Equal(dump, h.Store.Dump());
    }

    // The reserved forms are refused in the readings a store that ignores case, accents and width is most likely to
    // make, because a Dataverse alternate key compares text that way: a key that differs from another caller's own form
    // only in case or marks would be the same key there, so a caller could take that form first. A store that weighs a
    // code point as letters its decomposition does not give could still read a key as a form; today's stores compare
    // keys by code point, and the build note on the engine records it. The check refuses a key when any of its readings
    // starts with a form, where a code point outside ASCII reads either as nothing or as the ASCII of its
    // decomposition, and a control character as nothing. So a form with a soft hyphen, a zero-width space, a byte order
    // mark, a control character, an emoji, a letter outside ASCII, a mathematical bold C or a subscript a inside is
    // refused too, whatever weight a store's collation gives that code point. On a deployment report, a keyed write and
    // an engine API call alike; the refusal names the form as the engine writes it, and nothing is written. A key that
    // holds a form only after printable ASCII ("run-caller|", "ccaller|x"), or has another ASCII letter in its place
    // ("kaller|"), is a key like any other: an ASCII character always reads as itself.
    [Fact]
    public void AReservedFormInAnotherCaseOrWithMarksIsRefused()
    {
        Harness h = Harness.Create();
        string decision = h.IntakeDecision(tierTwo: true);
        const string body = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture\",\"need\":\"Fixture need\"}";
        string dump = h.Store.Dump();
        string hash = new string('0', 64);

        foreach ((string key, string form) in new[]
        {
            ("CALLER|" + hash, EngineRuntime.CallerKeyPrefix),
            ("Caller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0x0327) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            (Chars(0x00E7) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            (Chars(0xFF43, 0xFF41, 0xFF4C, 0xFF4C, 0xFF45, 0xFF52, 0xFF5C) + hash, EngineRuntime.CallerKeyPrefix),
            ("Approval-Moved|fixture", EngineRuntime.ApprovalMovedKeyPrefix),
            ("DUE-STATE|fixture", EngineRuntime.DueStateKeyPrefix),
            ("d" + Chars(0x00FC) + "e-state|fixture", EngineRuntime.DueStateKeyPrefix),
            ("c" + Chars(0x00AD) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0x200B) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            (Chars(0xFEFF) + "Caller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("cal" + Chars(0x0007) + "ler|" + hash, EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0xD83D, 0xDE00) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0x0221) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("due" + Chars(0xD83D, 0xDE00) + "-STATE|fixture", EngineRuntime.DueStateKeyPrefix),
            ("c" + Chars(0xD835, 0xDC02) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0x2090) + "aller|" + hash, EngineRuntime.CallerKeyPrefix),
            (Chars(0xD835, 0xDC02) + "caller|x", EngineRuntime.CallerKeyPrefix),
            (Chars(0xFF43, 0xD835, 0xDC02, 0xFF41, 0xFF4C, 0xFF4C, 0xFF45, 0xFF52, 0xFF5C) + hash, EngineRuntime.CallerKeyPrefix),
            (Chars(0xFF23, 0x00C1) + "LLER" + Chars(0xFF5C) + "abc", EngineRuntime.CallerKeyPrefix),
        })
        {
            RuntimeOutcome report = h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, key, null, At(8, 30)));
            Assert.Equal(OperationOutcomes.InvalidInput, report.Outcome);
            Reason reason = Assert.Single(report.Reasons, r => r.Code == ReasonCodes.InputMalformed);
            Assert.Equal(EngineRuntime.IdempotencyKeyField, reason.Ref);
            Assert.Contains("may not start with \"" + form + "\"", reason.Message, StringComparison.Ordinal);

            RuntimeOutcome write = h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, key));
            Assert.Equal(OperationOutcomes.InvalidInput, write.Outcome);
            Assert.True(write.HasReason(ReasonCodes.InputMalformed), write.ToString());
            RuntimeOutcome api = h.Runtime.RequestApprovals(Harness.AiClientOf1, decision, key);
            Assert.Equal(OperationOutcomes.InvalidInput, api.Outcome);
            Assert.True(api.HasReason(ReasonCodes.InputMalformed), api.ToString());
        }

        // A lone surrogate reads as nothing, and the rest of the key is still read, so a full-width form with one inside
        // is still refused, with the reserved form's words: on every keyed path, the reserved check runs before the lone
        // surrogate check.
        string lone = Chars(0xFF43, 0xFF41, 0xFF4C, 0xD800, 0xFF4C, 0xFF45, 0xFF52, 0xFF5C) + hash;
        foreach (RuntimeOutcome refused in new[]
        {
            h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, lone, null, At(8, 30))),
            h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, lone),
            h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, lone)),
            h.Runtime.RequestApprovals(Harness.AiClientOf1, decision, lone),
        })
        {
            Assert.Equal(OperationOutcomes.InvalidInput, refused.Outcome);
            Reason reason = Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.InputMalformed);
            Assert.Equal(EngineRuntime.IdempotencyKeyField, reason.Ref);
            Assert.Contains("may not start with \"" + EngineRuntime.CallerKeyPrefix + "\"", reason.Message, StringComparison.Ordinal);
        }

        Assert.Equal(dump, h.Store.Dump());

        // Not a reserved form: the form only after printable ASCII, or another ASCII letter in its place (an ASCII
        // character always reads as itself, so "ccaller|" never reads as "caller|").
        Assert.True(Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, "run-caller|" + hash, null, At(8, 30)))).Created);
        Assert.True(Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, "kaller|" + hash, null, At(8, 30)))).Created);
        Assert.True(Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, "ccaller|x", null, At(8, 30)))).Created);
    }

    // A key that holds a lone surrogate (half of a UTF-16 pair) is not valid Unicode text and has no UTF-8 form, so it
    // cannot be hashed, put in JSON or sent to a store as a parameter (document 25, B25-28). Every keyed path refuses it
    // as the invalid key it is, before anything hashes it or reads with it: invalid input, one input.malformed, the
    // field that carried the key as the field at fault, and words that never include the key. No exception escapes,
    // nothing is written and no Audit Entry is left. Before, the keyed write, the engine API calls, the composed calls
    // and the change authorization report threw. A key with a whole pair is valid text: it is recorded and replays.
    [Fact]
    public void AKeyWithALoneSurrogateIsInvalidInputOnEveryKeyedPath()
    {
        Harness h = Harness.Create();
        string decision = h.IntakeDecision(tierTwo: true);
        const string body = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture\",\"need\":\"Fixture need\"}";
        string intake = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body))).RowId!;
        const string patch = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":[]}";
        const string change = "change-request-999999";
        string dump = h.Store.Dump();
        int audits = h.Store.Count("audit-entry");

        foreach (string key in new[]
        {
            Chars(0xD800),
            "run-7" + Chars(0xD83D),
            Chars(0xDE00) + "run-7",
            "run-7" + Chars(0xDE00, 0xD83D),
        })
        {
            ConfigurationProposal Proposal() => new(CanonicalJson.Parse(patch), 1, "Fixture proposal.") { IdempotencyKey = key };
            ChangeAuthorizationReport Authorization() => new(key, change, AuthorizationState.Authorized, "https://itsm.example.test/change/CHG0042", At(8, 50));
            foreach ((string path, string field, RuntimeOutcome refused) in new[]
            {
                ("write create", EngineRuntime.IdempotencyKeyField, h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, key))),
                ("write update", EngineRuntime.IdempotencyKeyField, h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Update("intake-request", intake, "{\"title\":\"Fixture renamed\"}", key))),
                ("composed write", EngineRuntime.IdempotencyKeyField, h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft"), call =>
                    RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", body, key)).RowId))))),
                ("request approvals", EngineRuntime.IdempotencyKeyField, h.Runtime.RequestApprovals(Harness.AiClientOf1, decision, key)),
                ("propose", EngineRuntime.IdempotencyKeyField, h.Runtime.ProposeConfigurationChange(Harness.AiClientOf1, Proposal())),
                ("composed propose", EngineRuntime.IdempotencyKeyField, h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("propose_configuration_change"), call =>
                {
                    call.ProposeConfigurationChange(Proposal(), out JsonTreeNode? payload);
                    return payload;
                })),
                ("compose", EngineRuntime.ClientRequestIdField, h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft") { IdempotencyKey = key }, call =>
                    RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", body)).RowId))))),
                ("compose dry run", EngineRuntime.ClientRequestIdField, h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft") { IdempotencyKey = key, DryRun = true }, call =>
                    RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", body)).RowId))))),
                ("change authorization", EngineRuntime.IdempotencyKeyField, h.Runtime.RecordChangeAuthorization(Harness.BuildPipeline, Authorization())),
                ("composed change authorization", EngineRuntime.IdempotencyKeyField, h.Runtime.Compose(Harness.PersonOne, new ComposeRequest(EngineRuntime.ChangeAuthorizationApi), call =>
                {
                    call.RecordChangeAuthorization(Authorization(), out JsonTreeNode? payload);
                    return payload;
                })),
                ("deployment report", EngineRuntime.IdempotencyKeyField, h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, key, null, At(8, 30)))),
                ("own-record read", EngineRuntime.IdempotencyKeyField, h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, key)),
            })
            {
                Assert.True(OperationOutcomes.InvalidInput == refused.Outcome, path + ": " + refused);
                Reason reason = Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.InputMalformed);
                Assert.Equal(field, reason.Ref);
                Assert.Equal("The " + field + " holds a lone surrogate (half of a UTF-16 pair), which is not valid Unicode text. Use another key.", reason.Message);
                Assert.DoesNotContain("run-7", reason.Message, StringComparison.Ordinal);
                Assert.Null(refused.RowId);
                Assert.Null(refused.Payload);
            }
        }

        Assert.Equal(dump, h.Store.Dump());
        Assert.Equal(audits, h.Store.Count("audit-entry"));

        // A whole pair is valid text: the key is recorded as sent, and the same request again replays.
        string pair = "run-7" + Chars(0xD83D, 0xDE00);
        RuntimeOutcome created = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, pair)));
        Assert.True(created.Created);
        Assert.Single(h.Store.Rows("audit-entry"), r => r.Text("requestKey") == pair);
        RuntimeOutcome replayed = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, pair)));
        Assert.True(replayed.IsReplay);
        Assert.Equal(created.RowId, replayed.RowId);
        RuntimeOutcome recorded = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, pair, null, At(8, 30))));
        Assert.True(recorded.Created);
        Assert.Equal(pair, Harness.Text(h.Row("deployment-record", recorded.RowId!), "idempotencyKey"));
        Assert.Equal(recorded.RowId, Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, pair)).RowId);
    }

    // A check (validateOnly, a dry run of a composed call) refuses the keys the real call refuses (document 24, B24-28):
    // a reserved form in any case and a key with a lone surrogate are invalid input on clientRequestId, as on the real
    // call. A key the real call takes passes the check, and the check writes nothing.
    [Fact]
    public void ACheckRefusesTheKeysTheCallRefuses()
    {
        Harness h = Harness.Create();
        const string body = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture\",\"need\":\"Fixture need\"}";
        Func<ComposedCall, JsonTreeNode?> write = call => RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", body)).RowId)));
        string dump = h.Store.Dump();

        foreach ((string key, string words) in new[]
        {
            ("caller|x", "may not start with \"" + EngineRuntime.CallerKeyPrefix + "\""),
            ("Due-State|x", "may not start with \"" + EngineRuntime.DueStateKeyPrefix + "\""),
            ("run-7" + Chars(0xD83D), "holds a lone surrogate"),
        })
        {
            foreach (bool dryRun in new[] { true, false })
            {
                RuntimeOutcome refused = h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft") { IdempotencyKey = key, DryRun = dryRun }, write);
                Assert.Equal(OperationOutcomes.InvalidInput, refused.Outcome);
                Reason reason = Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.InputMalformed);
                Assert.Equal(EngineRuntime.ClientRequestIdField, reason.Ref);
                Assert.Contains(words, reason.Message, StringComparison.Ordinal);
                Assert.Null(refused.Payload);
            }
        }

        RuntimeOutcome check = Harness.Ok(h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft") { IdempotencyKey = "run-ok-1", DryRun = true }, write));
        Assert.Equal(RuntimeOutcome.Allowed, check.Outcome);
        Assert.False(check.IsReplay);
        Assert.Equal(dump, h.Store.Dump());
    }

    // A string of the given UTF-16 code units, so the test source stays ASCII.
    private static string Chars(params int[] codes) => new string(codes.Select(c => (char)c).ToArray());

    // The own-record read the record endpoint uses: each caller finds only the record they wrote under the key, whoever
    // else holds it. Person 1 in the app and their AI client are two callers (G-15), so the person finds nothing under
    // the AI client's key. A workload without the deployment recorder grant is refused, as the record step refuses it.
    // The read writes nothing.
    [Fact]
    public void TheOwnRecordReadFindsOnlyTheCallersRecord()
    {
        Harness h = Harness.Create();
        string pipeline = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, PipelineKey, null, At(8, 30)))).RowId!;
        string dump = h.Store.Dump();

        Assert.Equal(pipeline, Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, PipelineKey)).RowId);
        RuntimeOutcome none = Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.AiClientOf1, PipelineKey));
        Assert.Equal(RuntimeOutcome.Allowed, none.Outcome);
        Assert.Null(none.RowId);
        Assert.Null(none.Payload);
        Assert.Null(Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, "run-9999-prod")).RowId);
        Assert.Equal(dump, h.Store.Dump());

        string ai = Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, PipelineKey, null, At(8, 30)))).RowId!;
        Assert.NotEqual(pipeline, ai);
        Assert.Equal(ai, Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.AiClientOf1, PipelineKey)).RowId);
        Assert.Equal(pipeline, Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, PipelineKey)).RowId);
        Assert.Null(Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.PersonOne, PipelineKey)).RowId);
        Assert.Null(Harness.Ok(h.Runtime.OwnDeploymentRecordId(Harness.PersonTwo, PipelineKey)).RowId);

        RuntimeOutcome noGrant = h.Runtime.OwnDeploymentRecordId(Harness.ReleasePipeline, PipelineKey);
        Assert.Equal(OperationOutcomes.Refused, noGrant.Outcome);
        Assert.True(noGrant.HasReason(ReasonCodes.ActorWorkloadGrantMissing), noGrant.ToString());
        Assert.Null(noGrant.RowId);
        Assert.Throws<ArgumentException>(() => h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, string.Empty));
    }

    // Should another caller hold this caller's own form of the key (a row written outside the engine, since no caller may
    // send that form), the report is refused as a reused key, returns nothing of that row and writes nothing; the
    // own-record read gives the same conflict. Here the pipeline's own form is first written by the engine, then the row
    // is changed outside it to read as person 2's.
    [Fact]
    public void ACallersOwnFormHeldByAnotherCallerIsAConflict()
    {
        Harness h = Harness.Create();
        Harness.Ok(h.Runtime.RecordDeployment(Harness.AiClientOf1, Report(h, PipelineKey, null, At(8, 30))));
        string own = Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, PipelineKey, null, At(8, 30)))).RowId!;
        StoredRow row = h.Row("deployment-record", own);
        h.Store.Tamper("deployment-record", own, JsonTreeNode.CreateObject(row.Columns.Members
            .Where(m => m.Key != "performedByPrincipal" && m.Key != "performedByActorKind")
            .Concat(CanonicalJson.Parse("{\"performedByPrincipal\":\"" + Harness.Person2 + "\",\"performedByActorKind\":\"person\"}").Members)));
        string dump = h.Store.Dump();

        RuntimeOutcome refused = h.Runtime.RecordDeployment(Harness.BuildPipeline, Report(h, PipelineKey, null, At(8, 30)));
        Assert.Equal(RuntimeOutcome.Conflict, refused.Outcome);
        Reason reason = Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.RequestIdempotencyKeyReused);
        Assert.Contains("was used before by another caller", reason.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(own, reason.Message, StringComparison.Ordinal);
        Assert.Null(refused.RowId);
        Assert.Null(refused.Payload);
        Assert.Equal(dump, h.Store.Dump());

        RuntimeOutcome read = h.Runtime.OwnDeploymentRecordId(Harness.BuildPipeline, PipelineKey);
        Assert.Equal(RuntimeOutcome.Conflict, read.Outcome);
        Assert.True(read.HasReason(ReasonCodes.RequestIdempotencyKeyReused), read.ToString());
        Assert.Null(read.RowId);
    }

    // ---- Helpers ----

    private static DateTime At(int hour, int minute)
    {
        return new DateTime(2026, 11, 22, hour, minute, 0, DateTimeKind.Utc);
    }

    // A normal change of the harness application with a window from 08:00 to 10:00 UTC on the harness day.
    private static string WindowedChange(Harness h)
    {
        return Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Fixture windowed change\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-draft\","
            + "\"plannedTarget\":\"" + h.TargetId + "\",\"windowStart\":\"2026-11-22T08:00:00Z\",\"windowEnd\":\"2026-11-22T10:00:00Z\"}"))).RowId!;
    }

    private static DeploymentReport Report(Harness h, string key, string? change, DateTime finishedOn)
    {
        return new DeploymentReport(key, h.ApplicationId, "fixture-solution", "1.0.0", finishedOn)
        {
            TargetExternalId = "fixture-env-prod",
            ArtifactKindKey = "solution",
            ChangeRequestId = change,
            RunUrl = "https://pipelines.example.test/runs/1001",
            CodeApprovalKind = CodeApprovalKind.Person,
        };
    }
}
