using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Product.Engine.Configuration.Schema;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Envelope;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The record endpoint for pipeline record steps (mcp/contracts/record-endpoint.json): an app-only token with the
/// <c>Deployment.Record</c> app role, the same contract as the MCP tools <c>record_deployment</c> and
/// <c>record_deployment_correction</c>, and the same envelope back. The engine records the run as the pipeline's workload
/// identity (actor kind pipeline, route pipeline-step) when it holds a current Workload Grant for the deployment
/// recorder role, and sets the route, the flags and the gate level itself. Idempotency keys are per caller: a retry from
/// the same caller with the same key returns that caller's first record (200); the same key from that caller with a
/// different body is a conflict (409); and a key another caller's record holds is recorded as this caller's own new
/// record (201), and nothing of the other record is returned. A key that starts with <c>caller|</c>,
/// <c>approval-moved|</c> or <c>due-state|</c> is refused (400), because the engine keeps those forms for itself.
/// <para>
/// The same endpoint takes the change tool's step for a change in linked mode (<c>POST /api/change-authorizations</c>,
/// operation record-change-authorization): an app-only token with the <c>ChangeAuthorization.Record</c> app role, the
/// contract of <c>record_change_authorization</c> with <c>reportedOn</c> required, and the same envelope back. The engine
/// writes the fact as the step's workload identity when it holds a current Workload Grant for the authorization reporter
/// role, sets the source kind itsm-step itself, and reads the change's authorization again (OP-14). No workflow runs.
/// </para>
/// </summary>
public static class RecordEndpoints
{
    private const string DeploymentSchema = "record-endpoint/deployment.request.schema.json";
    private const string CorrectionSchema = "record-endpoint/deployment-correction.request.schema.json";
    private const string DeploymentResponseSchema = "record-endpoint/deployment.response.schema.json";
    private const string CorrectionResponseSchema = "record-endpoint/deployment-correction.response.schema.json";
    private const string ChangeAuthorizationSchema = "record-endpoint/change-authorization.request.schema.json";
    private const string ChangeAuthorizationResponseSchema = "record-endpoint/change-authorization.response.schema.json";

    /// <summary>The path of the change tool's step on the record endpoint.</summary>
    public const string ChangeAuthorizationPath = "/api/change-authorizations";

    // A change tool's clock a little ahead of the product's is a clock difference, not a report about the future. A
    // reportedOn further ahead is refused: the step reports a state the change tool already holds.
    private static readonly TimeSpan ReportedOnSkew = TimeSpan.FromMinutes(5);

    /// <summary><c>POST /api/deployments</c>: records one deployment.</summary>
    public static Task HandleDeployment(HttpContext context)
    {
        return Handle(context, correction: false);
    }

    /// <summary><c>POST /api/deployments/corrections</c>: records a correction as a new record that names the old one.</summary>
    public static Task HandleCorrection(HttpContext context)
    {
        return Handle(context, correction: true);
    }

    /// <summary>
    /// <c>POST /api/change-authorizations</c>: records what the change tool says about one change in linked mode
    /// (authorized, not authorized or canceled) as one authorization fact. 201 when a new fact was written; 200 for a retry
    /// with the same idempotency key (the first fact, nothing new written) or a check (validateOnly, nothing written); 409
    /// for the same key with another body. The step fails soft on any other answer.
    /// </summary>
    public static async Task HandleChangeAuthorization(HttpContext context)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        IServiceProvider services = context.RequestServices;
        ContractSet contracts = services.GetRequiredService<ContractSet>();
        CallerClaims? caller = ProductRequest.Caller(context);
        if (caller == null || !caller.IsAppOnly)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.NotAuthorized, "This route takes only the change tool's app-only token with the ChangeAuthorization.Record app role. A person attests a change's authorization on the change page; AI never attests."), contracts).ConfigureAwait(false);
            return;
        }

        string? text = await HttpJson.ReadBody(context, services.GetRequiredService<IOptions<ProductHostOptions>>().Value.MaxRequestBytes).ConfigureAwait(false);
        if (text == null || !HttpJson.IsJson(context.Request.ContentType) || !CanonicalJson.TryParse(text, out JsonTreeNode? body, out _) || body.Kind != JsonTreeKind.Object)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, text == null ? "The request body is larger than this server reads." : HttpJson.ObjectBodyWords, "body"), contracts).ConfigureAwait(false);
            return;
        }

        SchemaResult check = contracts.Schemas.Evaluate(body, ChangeAuthorizationSchema);
        if (!check.IsValid)
        {
            SchemaIssue first = check.Issues[0];
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "The body does not match the request schema: " + first + ".", FieldName(first.InstancePath)), contracts).ConfigureAwait(false);
            return;
        }

        string key = Js.Text(body, "idempotencyKey")!;
        if (context.Request.Headers.TryGetValue("Idempotency-Key", out var header) && header.Count > 0 && !string.Equals(header.ToString(), key, StringComparison.Ordinal))
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "The Idempotency-Key header must equal idempotencyKey in the body.", "Idempotency-Key"), contracts).ConfigureAwait(false);
            return;
        }

        EngineRuntime runtime = services.GetRequiredService<EngineRuntime>();
        IRecordStore records = services.GetRequiredService<IRecordStore>();
        CallerFacts facts = services.GetRequiredService<CallerFacts>();
        DateTime now = CallerFacts.Utc(runtime.Clock.UtcNow);
        CompiledSnapshot? snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, now).Snapshot;

        // The report as the record_change_authorization tool reads it (the MCP core's function), so both entries take the
        // same fields the same way. The engine sets the source kind from the caller, never from the body.
        ChangeAuthorizationReport? report = RecordEndpointAnswers.ChangeAuthorizationReportFrom(body, now, out string? field, out string? problem);
        if (report == null)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, problem ?? "The report does not read.", field ?? "body"), contracts, now, snapshot?.VersionNumber).ConfigureAwait(false);
            return;
        }

        if (report.ReportedOnUtc > now + ReportedOnSkew)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "reportedOn is later than now. The step reports a state the change tool already holds; check the step's clock.", "reportedOn"), contracts, now, snapshot?.VersionNumber).ConfigureAwait(false);
            return;
        }

        bool validateOnly = Js.Flag(body, "validateOnly") == true;
        CallerIdentity identity = facts.Identity(caller);
        Func<string, string> label = objectId => facts.DisplayLabel(objectId) ?? "a person";
        RuntimeOutcome outcome;
        JsonTreeNode data;
        string words;
        if (validateOnly)
        {
            // A check: every rule and the write run, then the transaction rolls back. The words read the engine's own
            // answer inside the call, so they name the fact the report would write as deciding.
            JsonTreeNode? dryData = null;
            string? dryWords = null;
            var request = new ComposeRequest(EngineRuntime.ChangeAuthorizationApi, report.ToJson()) { DryRun = true, CorrelationId = ProductRequest.CorrelationId(context) };
            outcome = runtime.Compose(identity, request, composed =>
            {
                ComposedWrite write = composed.RecordChangeAuthorization(report, out JsonTreeNode? payload);
                StoredRow fact = composed.Rows.Get("evidence-link", write.RowId) ?? throw new InvalidOperationException("Evidence Link " + write.RowId + " cannot be read inside its own call.");
                var dry = new RecordAnswerContext(composed.Rows, composed.Snapshot.Snapshot, now, caller.ObjectId, caller.ClientAppId, "pipeline", isDryRun: true);
                dryData = RecordEndpointAnswers.ChangeAuthorizationData(dry, fact, write.Created, payload);
                dryWords = AuthorizationWords(Js.Member(payload, "authorization"), composed.Rows, label);
                return dryData;
            });
            if (!outcome.Succeeded)
            {
                await HttpJson.WriteFailure(context, ProductErrorMap.Map(outcome, contracts, aiCaller: false), contracts, now, outcome.ConfigurationVersion).ConfigureAwait(false);
                return;
            }

            data = dryData ?? throw new InvalidOperationException("The check of a change authorization report answered no data.");
            words = dryWords!;
        }
        else
        {
            outcome = runtime.RecordChangeAuthorization(identity, report);
            if (!outcome.Succeeded)
            {
                await HttpJson.WriteFailure(context, ProductErrorMap.Map(outcome, contracts, aiCaller: false), contracts, now, outcome.ConfigurationVersion).ConfigureAwait(false);
                return;
            }

            snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, now).Snapshot;
            StoredRow fact = records.Get("evidence-link", outcome.RowId!) ?? throw new InvalidOperationException("The authorization fact " + outcome.RowId + " was written but cannot be read back.");

            // The same data the record_change_authorization tool answers, from the same function.
            var answer = new RecordAnswerContext(records, snapshot?.Snapshot, now, caller.ObjectId, caller.ClientAppId, "pipeline");
            data = RecordEndpointAnswers.ChangeAuthorizationData(answer, outcome, fact);
            words = AuthorizationWords(Js.Member(data, "authorization"), records, label);
        }

        bool created = Js.Flag(data, "created") == true;
        string summary = validateOnly
            ? "The report would be recorded, and the change would read: " + words + " Nothing was written (validateOnly)."
            : created ? "The change tool's report is recorded. " + words : "This idempotency key was recorded before; the first fact is returned and nothing new was written. " + words;
        string changeId = Js.Text(data, "changeRequestId") ?? report.ChangeRequestId;
        string recordUrl = services.GetRequiredService<InProcessBackend>().Options.RecordUrlBase.TrimEnd('/') + "/change-request/" + changeId;
        JsonTreeNode envelope = Envelope.Success(data, summary, now, outcome.ConfigurationVersion ?? snapshot?.VersionNumber ?? 1, ProductRequest.CorrelationId(context), recordUrl, outcome.Reasons);
        CheckOutput(services, contracts, envelope, ChangeAuthorizationResponseSchema);
        await HttpJson.Write(context, created ? StatusCodes.Status201Created : StatusCodes.Status200OK, envelope).ConfigureAwait(false);
    }

    // The change's authorization in words, as the change page reads it (the record_change_authorization tool's words):
    // who authorized it, or why it is not authorized. authorization is { authorized, basis, decidingFactId } as the engine
    // answered; rows reads the deciding fact; label names a person by Entra object ID.
    internal static string AuthorizationWords(JsonTreeNode? authorization, IRecordReader rows, Func<string, string> label)
    {
        bool authorized = Js.Flag(authorization, "authorized") == true;
        string basis = Js.Text(authorization, "basis") ?? "none";
        StoredRow? deciding = Js.Text(authorization, "decidingFactId") is string id ? rows.Get("evidence-link", id) : null;
        string? person = deciding?.Text("createdByPrincipal") ?? deciding?.Text("performedByPrincipal");
        string who = person == null ? "a person" : label(person);
        if (authorized)
        {
            return basis == "itsm-step" ? "Authorized: reported by the change tool." : "Authorized: attested by " + who + ".";
        }

        if (deciding == null)
        {
            return "Not authorized. A recorded number alone never counts.";
        }

        bool cancelled = deciding.Text("authorizationState") == "cancelled";
        return deciding.Text("authorizationSourceKind") == "itsm-step"
            ? "Not authorized: the change tool reported the change " + (cancelled ? "canceled." : "not authorized.")
            : "Not authorized: " + who + " attested that the change is " + (cancelled ? "canceled." : "not authorized.");
    }

    private static async Task Handle(HttpContext context, bool correction)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        IServiceProvider services = context.RequestServices;
        ContractSet contracts = services.GetRequiredService<ContractSet>();
        CallerClaims? caller = ProductRequest.Caller(context);
        if (caller == null || !caller.IsAppOnly)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.NotAuthorized, "The record endpoint takes only an app-only token with the Deployment.Record app role."), contracts).ConfigureAwait(false);
            return;
        }

        string? text = await HttpJson.ReadBody(context, services.GetRequiredService<IOptions<ProductHostOptions>>().Value.MaxRequestBytes).ConfigureAwait(false);
        if (text == null || !HttpJson.IsJson(context.Request.ContentType) || !CanonicalJson.TryParse(text, out JsonTreeNode? body, out _) || body.Kind != JsonTreeKind.Object)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, text == null ? "The request body is larger than this server reads." : HttpJson.ObjectBodyWords, "body"), contracts).ConfigureAwait(false);
            return;
        }

        SchemaResult check = contracts.Schemas.Evaluate(body, correction ? CorrectionSchema : DeploymentSchema);
        if (!check.IsValid)
        {
            SchemaIssue first = check.Issues[0];
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "The body does not match the request schema: " + first + ".", FieldName(first.InstancePath)), contracts).ConfigureAwait(false);
            return;
        }

        string key = Js.Text(body, "idempotencyKey")!;
        if (context.Request.Headers.TryGetValue("Idempotency-Key", out var header) && header.Count > 0 && !string.Equals(header.ToString(), key, StringComparison.Ordinal))
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "The Idempotency-Key header must equal idempotencyKey in the body.", "Idempotency-Key"), contracts).ConfigureAwait(false);
            return;
        }

        EngineRuntime runtime = services.GetRequiredService<EngineRuntime>();
        IRecordStore records = services.GetRequiredService<IRecordStore>();
        DateTime now = CallerFacts.Utc(runtime.Clock.UtcNow);
        CompiledSnapshot? snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, now).Snapshot;
        var warnings = new List<(string Message, string? Code, string? Ref)>();

        ReportBuild built = correction ? BuildCorrection(body, records, now) : BuildDeployment(body, records, warnings);
        if (built.Error != null)
        {
            await HttpJson.WriteFailure(context, built.Error, contracts, now, snapshot?.VersionNumber).ConfigureAwait(false);
            return;
        }

        DeploymentReport report = built.Report!;

        // The caller's own record under the key, as the engine's record step finds it (keys per caller, document 25,
        // B25-27): the route never computes the caller's form of the key, because the actor kind comes from the workload
        // grants, and it never reads another caller's record. A key in a form the engine keeps for itself is refused here
        // (400), as is a workload without the deployment recorder grant (403).
        CallerIdentity identity = services.GetRequiredService<CallerFacts>().Identity(caller);
        RuntimeOutcome own = runtime.OwnDeploymentRecordId(identity, key);
        if (!own.Succeeded)
        {
            await HttpJson.WriteFailure(context, ProductErrorMap.Map(own, contracts, aiCaller: false), contracts, now, own.ConfigurationVersion ?? snapshot?.VersionNumber).ConfigureAwait(false);
            return;
        }

        StoredRow? earlier = own.RowId == null ? null : records.Get("deployment-record", own.RowId);
        if (earlier != null && !SameRun(earlier, report, records, snapshot))
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Conflict, "This caller recorded the idempotency key " + key + " before with a different body. Send a new key for a new run; a retry sends the same body."), contracts, now, snapshot?.VersionNumber).ConfigureAwait(false);
            return;
        }

        RuntimeOutcome outcome = runtime.RecordDeployment(identity, report);
        if (!outcome.Succeeded)
        {
            await HttpJson.WriteFailure(context, ProductErrorMap.Map(outcome, contracts, aiCaller: false), contracts, now, outcome.ConfigurationVersion).ConfigureAwait(false);
            return;
        }

        snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, now).Snapshot;
        StoredRow record = records.Get("deployment-record", outcome.RowId!) ?? throw new InvalidOperationException("The deployment record " + outcome.RowId + " was written but cannot be read back.");

        // The same data the record_deployment and record_deployment_correction tools answer, from the same function.
        var answer = new RecordAnswerContext(records, snapshot?.Snapshot, now, caller.ObjectId, caller.ClientAppId, "pipeline");
        JsonTreeNode data = correction
            ? RecordEndpointAnswers.CorrectionData(answer, outcome, record, report.CorrectsRecordId!)
            : RecordEndpointAnswers.DeploymentData(answer, outcome, record, Js.Text(body, "codeApprovalKind"));

        string summary = correction
            ? outcome.Created ? "The correction is recorded as a new deployment record; the old record stays." : "This idempotency key was recorded before; the first correction is returned and nothing new was written."
            : outcome.Created ? "The deployment is recorded as reported. The engine set the route and the flags." : "This idempotency key was recorded before; the first record is returned and nothing new was written.";
        string recordUrl = services.GetRequiredService<InProcessBackend>().Options.RecordUrlBase.TrimEnd('/') + "/deployment-record/" + record.Id;
        JsonTreeNode envelope = Envelope.Success(data, summary, now, outcome.ConfigurationVersion ?? snapshot?.VersionNumber ?? 1, ProductRequest.CorrelationId(context), recordUrl, outcome.Reasons, warnings);
        CheckOutput(services, contracts, envelope, correction ? CorrectionResponseSchema : DeploymentResponseSchema);
        await HttpJson.Write(context, outcome.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK, envelope).ConfigureAwait(false);
    }

    // ---- Reports ----

    private sealed class ReportBuild
    {
        public ReportBuild(DeploymentReport? report, McpError? error)
        {
            Report = report;
            Error = error;
        }

        public DeploymentReport? Report { get; }

        public McpError? Error { get; }
    }

    // The record step's report, as the walkthrough's record run and the record_deployment tool build it.
    private static ReportBuild BuildDeployment(JsonTreeNode body, IRecordReader records, List<(string, string?, string?)> warnings)
    {
        string? changeId = Js.Text(body, "changeRequestId");
        StoredRow? change = null;
        if (changeId != null)
        {
            change = records.Get("change-request", changeId);
            if (change == null)
            {
                return new ReportBuild(null, new McpError(McpErrorCodes.NotFound, "Change Request " + changeId + " does not exist.", "changeRequestId"));
            }
        }

        string? appId = Js.Text(body, "businessApplicationId") ?? change?.Text("businessApplication");
        if (appId == null)
        {
            return new ReportBuild(null, new McpError(McpErrorCodes.Validation, "businessApplicationId is required when no change request names the application.", "businessApplicationId"));
        }

        string? pipelineId = Js.Text(body, "pipelineReferenceId");
        string? pipelineExternal = Js.Text(body, "pipelineExternalId");
        if (pipelineId == null && pipelineExternal != null)
        {
            pipelineId = records.Query(RowQuery.For("pipeline-reference").Where("externalId", pipelineExternal)).FirstOrDefault()?.Id;
            if (pipelineId == null)
            {
                warnings.Add(("The pipeline " + pipelineExternal + " matches no Pipeline Reference yet, so the record names no pipeline. A platform admin maps it.", "pipeline.not-mapped", pipelineExternal));
            }
        }

        string codeApproval = Js.Text(body, "codeApprovalKind") ?? "unknown";
        var report = new DeploymentReport(Js.Text(body, "idempotencyKey")!, appId, Js.Text(body, "artifactName")!, Js.Text(body, "artifactVersion")!, Moment(Js.Text(body, "finishedOn"))!.Value)
        {
            ArtifactKindKey = Js.Text(body, "artifactKindKey") ?? "other",
            Digest = Js.Text(body, "digest"),
            SourceCommit = Js.Text(body, "sourceCommit"),
            TargetId = Js.Text(body, "deploymentTargetId"),
            TargetExternalId = Js.Text(body, "targetExternalId"),
            ChangeRequestId = changeId,
            PipelineReferenceId = pipelineId,
            RunUrl = Js.Text(body, "runUrl"),
            StartedOnUtc = Moment(Js.Text(body, "startedOn")),
            ResultMeaning = Js.Text(body, "resultMeaning") ?? "succeeded",
            VersionBefore = Js.Text(body, "versionBefore"),
            VersionAfter = Js.Text(body, "versionAfter"),
            StartedByAiClient = Js.Text(body, "startedByAiClient"),
            CodeApprovalKind = EngineContract.CodeApprovalKinds.TryParse(codeApproval, out CodeApprovalKind parsed) ? parsed : CodeApprovalKind.Unknown,
        };
        RecordEndpointAnswers.ReadReportedFacts(body, report);
        return new ReportBuild(report, null);
    }

    // The correction's report, as the record_deployment_correction tool builds it: fields left out are copied from the
    // corrected record, which is never edited.
    private static ReportBuild BuildCorrection(JsonTreeNode body, IRecordReader records, DateTime now)
    {
        string oldId = Js.Text(body, "correctsDeploymentRecordId")!;
        StoredRow? old = records.Get("deployment-record", oldId);
        if (old == null)
        {
            return new ReportBuild(null, new McpError(McpErrorCodes.NotFound, "Deployment Record " + oldId + " does not exist.", "correctsDeploymentRecordId"));
        }

        string? appId = old.Text("businessApplication");
        if (appId == null || records.Get("business-application", appId) == null)
        {
            return new ReportBuild(null, new McpError(McpErrorCodes.NotFound, "The corrected record's Business Application does not exist.", "correctsDeploymentRecordId"));
        }

        string? newChange = Js.Text(body, "changeRequestId");
        if (newChange != null && records.Get("change-request", newChange) == null)
        {
            return new ReportBuild(null, new McpError(McpErrorCodes.NotFound, "Change Request " + newChange + " does not exist.", "changeRequestId"));
        }

        StoredRow? artifact = records.Get("artifact-version", old.Text("artifactVersion") ?? string.Empty);
        var report = new DeploymentReport(
            Js.Text(body, "idempotencyKey")!,
            appId,
            artifact?.Text("artifactName") ?? "unknown",
            Js.Text(body, "artifactVersion") ?? artifact?.Text("version") ?? "unknown",
            Moment(Js.Text(body, "finishedOn")) ?? Moment(old.Text("finishedOn")) ?? now)
        {
            ArtifactKindKey = artifact?.Text("artifactKind") ?? "other",
            TargetId = old.Text("deploymentTarget"),
            ChangeRequestId = newChange ?? old.Text("changeRequest"),
            PipelineReferenceId = old.Text("pipelineReference"),
            RunUrl = Js.Text(body, "runUrl") ?? old.Text("runUrl"),
            StartedOnUtc = Moment(old.Text("startedOn")),
            ResultMeaning = Js.Text(body, "resultMeaning") ?? old.Text("resultMeaning") ?? "succeeded",
            VersionBefore = old.Text("versionBefore"),
            VersionAfter = old.Text("versionAfter"),
            CorrectsRecordId = old.Id,
            Description = Js.Text(body, "reason"),
        };
        report.KeepFactsOf(old, artifact);
        return new ReportBuild(report, null);
    }

    // True when the caller's own earlier record under the same idempotency key reports the same run, so the call is a
    // retry. Another caller's record is never compared: the engine's read gives only this caller's own.
    private static bool SameRun(StoredRow earlier, DeploymentReport report, IRecordReader records, CompiledSnapshot? snapshot)
    {
        if (!Same(earlier.Text("businessApplication"), report.ApplicationId))
        {
            return false;
        }

        if (report.CorrectsRecordId != null || earlier.Text("correctsRecord") != null)
        {
            return Same(earlier.Text("correctsRecord"), report.CorrectsRecordId) && string.Equals(earlier.Text("description"), report.Description, StringComparison.Ordinal);
        }

        if (report.TargetId != null && !Same(earlier.Text("deploymentTarget"), report.TargetId))
        {
            return false;
        }

        if (report.TargetId == null && report.TargetExternalId != null)
        {
            StoredRow? target = records.Get("deployment-target", earlier.Text("deploymentTarget") ?? string.Empty);
            if (target == null || !string.Equals(target.Text("externalId"), report.TargetExternalId, StringComparison.Ordinal))
            {
                return false;
            }
        }

        StoredRow? artifact = records.Get("artifact-version", earlier.Text("artifactVersion") ?? string.Empty);
        if (artifact != null && (!string.Equals(artifact.Text("artifactName"), report.ArtifactName, StringComparison.Ordinal) || !string.Equals(artifact.Text("version"), report.Version, StringComparison.Ordinal)))
        {
            return false;
        }

        DateTime? finished = Moment(earlier.Text("finishedOn"));
        if (finished.HasValue && finished.Value != report.FinishedOnUtc)
        {
            return false;
        }

        string? meaning = earlier.Text("resultMeaning") ?? StatusMeaning(snapshot, earlier.Text("result"));
        if (meaning != null && !string.Equals(meaning, report.ResultMeaning, StringComparison.Ordinal))
        {
            return false;
        }

        return (report.ChangeRequestId == null || Same(earlier.Text("changeRequest"), report.ChangeRequestId))
            && (report.RunUrl == null || string.Equals(earlier.Text("runUrl"), report.RunUrl, StringComparison.Ordinal));
    }

    private static string? StatusMeaning(CompiledSnapshot? snapshot, string? statusKey)
    {
        return snapshot != null && statusKey != null && snapshot.Snapshot.TryGetRow("status", statusKey, out SnapshotRow? row) ? row.EngineMeaning : null;
    }

    private static bool Same(string? a, string? b)
    {
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    internal static DateTime? Moment(string? text)
    {
        DateTime? value = Js.ParseMoment(text);
        return value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
    }

    internal static JsonTreeNode Merge(List<(string, JsonTreeNode?)> members, params (string Name, JsonTreeNode? Value)[] more)
    {
        var all = new List<(string, JsonTreeNode?)>(members);
        foreach ((string name, JsonTreeNode? value) in more)
        {
            all.RemoveAll(m => m.Item1 == name);
            all.Add((name, value));
        }

        return Js.Obj(all.ToArray());
    }

    internal static void CheckOutput(IServiceProvider services, ContractSet contracts, JsonTreeNode envelope, string schemaId)
    {
        if (!services.GetRequiredService<Product.Mcp.Core.McpServerOptions>().ValidateOutputs)
        {
            return;
        }

        SchemaResult check = contracts.Schemas.Evaluate(envelope, schemaId);
        if (!check.IsValid)
        {
            throw new InvalidOperationException("The answer does not match " + schemaId + ": " + string.Join(" | ", check.Issues.Take(5)));
        }
    }

    // "/answers/0/questionKey" becomes "answers[0].questionKey"; the root is "body".
    internal static string FieldName(string instancePath)
    {
        if (string.IsNullOrEmpty(instancePath))
        {
            return "body";
        }

        var text = new System.Text.StringBuilder();
        foreach (string raw in instancePath.Split('/').Where(p => p.Length > 0))
        {
            string part = raw.Replace("~1", "/").Replace("~0", "~");
            if (part.All(char.IsDigit))
            {
                text.Append('[').Append(part).Append(']');
            }
            else
            {
                if (text.Length > 0)
                {
                    text.Append('.');
                }

                text.Append(part);
            }
        }

        return text.Length == 0 ? "body" : text.ToString();
    }
}

// Reads the status of a stored row as the MCP tools show it ({ label, meaning }), for the approval outcome endpoint. The
// record endpoint builds its whole answer with the MCP core's RecordEndpointAnswers.
internal sealed class RowFacts
{
    private readonly CompiledSnapshot? _snapshot;

    public RowFacts(CompiledSnapshot? snapshot)
    {
        _snapshot = snapshot;
    }

    // { label, meaning } of a row's status, or JSON null.
    public JsonTreeNode StatusValue(StoredRow row, string statusColumn, string meaningColumn)
    {
        string? key = row.Text(statusColumn);
        SnapshotRow? status = _snapshot != null && key != null && _snapshot.Snapshot.TryGetRow("status", key, out SnapshotRow? found) ? found : null;
        string? meaning = row.Text(meaningColumn) ?? status?.EngineMeaning;
        if (meaning == null)
        {
            return JsonTreeNode.Null;
        }

        string? label = status == null ? null : Js.Text(status.Columns, "label");
        return Js.Obj(("label", JsonTreeNode.FromString(label ?? Labelize(meaning))), ("meaning", JsonTreeNode.FromString(meaning)));
    }

    private static string Labelize(string meaning)
    {
        string spaced = meaning.Replace('-', ' ');
        return spaced.Length == 0 ? meaning : char.ToUpperInvariant(spaced[0]) + spaced.Substring(1);
    }
}
