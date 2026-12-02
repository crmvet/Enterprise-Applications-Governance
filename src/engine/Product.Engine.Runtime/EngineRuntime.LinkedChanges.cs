using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Facts;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;

namespace Product.Engine.Runtime;

// What the change tool's step or an attester reports about one linked change (document 25, section 12,
// <prefix>_RecordChangeAuthorization and POST /engine/v1/change-requests/{changeRequestId}/authorization-facts; the
// record_change_authorization tool). The source kind is not here: the engine sets it from the caller, itsm-step for the
// change tool's workload and attestation for a person.
public sealed class ChangeAuthorizationReport
{
    public ChangeAuthorizationReport(string idempotencyKey, string changeRequestId, AuthorizationState state, string evidenceUrl, DateTime reportedOnUtc)
    {
        if (string.IsNullOrEmpty(idempotencyKey))
        {
            throw new ArgumentException("A change authorization report carries its idempotency key.", nameof(idempotencyKey));
        }

        if (string.IsNullOrEmpty(changeRequestId))
        {
            throw new ArgumentException("A change authorization report names its change request.", nameof(changeRequestId));
        }

        if (string.IsNullOrEmpty(evidenceUrl))
        {
            throw new ArgumentException("A change authorization report links to the change tool's record.", nameof(evidenceUrl));
        }

        IdempotencyKey = idempotencyKey;
        ChangeRequestId = changeRequestId;
        State = state;
        EvidenceUrl = evidenceUrl;
        ReportedOnUtc = reportedOnUtc.Kind == DateTimeKind.Utc ? reportedOnUtc : throw new ArgumentException("Reported On is a UTC date-time.", nameof(reportedOnUtc));
    }

    public string IdempotencyKey { get; }

    public string ChangeRequestId { get; }

    // Authorized, not authorized or canceled, as the change tool or the attester reports it.
    public AuthorizationState State { get; }

    // The link to the change tool's record. A fact counts only with an https link (OP-14 rule 2).
    public string EvidenceUrl { get; }

    // When the change tool or the attester says the state held.
    public DateTime ReportedOnUtc { get; }

    // The change tool's number, when the report names it. It must be the change's own.
    public string? ExternalChangeNumber { get; set; }

    // A short note, kept as the Evidence Link's Description. Untrusted text from the caller.
    public string? Note { get; set; }

    // The report as the request hash of its idempotency key reads it: every field, in a fixed form.
    public JsonTreeNode ToJson()
    {
        return RuntimeJson.Object(
            ("changeRequestId", JsonTreeNode.FromString(ChangeRequestId)),
            ("state", JsonTreeNode.FromString(EngineContract.AuthorizationStates.ToWire(State))),
            ("evidenceUrl", JsonTreeNode.FromString(EvidenceUrl)),
            ("reportedOn", JsonTreeNode.FromUtcDateTime(ReportedOnUtc)),
            ("externalChangeNumber", RuntimeJson.OptionalText(ExternalChangeNumber)),
            ("note", RuntimeJson.OptionalText(Note)),
            ("idempotencyKey", JsonTreeNode.FromString(IdempotencyKey)));
    }
}

public sealed partial class EngineRuntime
{
    // The name the request hash of a change authorization report carries, on every entry (the record endpoint route and
    // the web app's tool).
    public const string ChangeAuthorizationApi = "record_change_authorization";

    // The Audit Entry operation that keeps a report's idempotency key and request hash.
    public const string ChangeAuthorizationRecordedOperation = "change-authorization-recorded";

    // The change tool's step reports a linked change's authorization through the record endpoint (document 25, section 12;
    // document 23, P03 linked mode, step 3): an app-only caller with a current Workload Grant for the authorization reporter
    // role. The engine writes one authorization fact (an Evidence Link of kind itsm-authorization, class A), then reads the
    // change's authorization again (OP-14). No workflow runs: a deployment record that arrives later reads it for its
    // missing-approval flag, and records already written keep theirs. A retry with the same idempotency key returns the
    // first fact and writes nothing; the same key with another report is a conflict.
    public RuntimeOutcome RecordChangeAuthorization(CallerIdentity caller, ChangeAuthorizationReport report)
    {
        if (report == null)
        {
            throw new ArgumentNullException(nameof(report));
        }

        return Run(caller, SnapshotPurpose.Write, call => RecordChangeAuthorizationIn(call, report));
    }

    // The report inside a call: the record endpoint's call above, and a composed call (the web app's attestation through
    // record_change_authorization, a person's own entry).
    private CallAnswer RecordChangeAuthorizationIn(RuntimeCall call, ChangeAuthorizationReport report)
    {
        // The key is checked before the report's JSON is built, since the JSON holds the key (document 25, B25-28).
        RefuseMalformedKey(report.IdempotencyKey, IdempotencyKeyField);
        JsonTreeNode parameters = RuntimeJson.Object(("api", JsonTreeNode.FromString(ChangeAuthorizationApi)), ("parameters", report.ToJson()));
        CallAnswer? replay = ApiReplay(call, report.IdempotencyKey, IdempotencyKeyField, parameters, out string? requestHash, out string? recordKey);
        if (replay != null)
        {
            // The first fact, as its call answered, and nothing new is written.
            JsonTreeNode first = replay.Payload == null ? RuntimeJson.Empty : RuntimeJson.With(replay.Payload, "created", JsonTreeNode.False);
            return new CallAnswer(RuntimeOutcome.Allowed, replay.RowId, false, first, isReplay: true);
        }

        LinkedChangeScope scope = LinkedScope(call, report.ChangeRequestId)
            ?? throw CallFailure.Of(RuntimeOutcome.NotFound, ReasonCodes.RefNotFound, "Change Request " + report.ChangeRequestId + " does not exist.", "Change Request", report.ChangeRequestId);
        ActorInfo actor = call.Actor;
        bool workload = actor.ActorKind == ActorKindMeaning.Pipeline || actor.ActorKind == ActorKindMeaning.ApprovalRunner;
        AuthorizationFactSourceKind source = workload ? AuthorizationFactSourceKind.ItsmStep : AuthorizationFactSourceKind.Attestation;
        ChangeAuthorizationFact fact = AuthorizationFactOf(call, scope, report.ExternalChangeNumber, workload);

        string state = EngineContract.AuthorizationStates.ToWire(report.State);
        string sourceWire = EngineContract.AuthorizationFactSourceKinds.ToWire(source);
        JsonTreeNode after = RuntimeJson.Object(
            ("subjectKind", JsonTreeNode.FromString("change-request")),
            ("subjectChangeRequest", JsonTreeNode.FromString(scope.Change.Id)),
            ("linkKind", JsonTreeNode.FromString(EngineKeys.ItsmAuthorizationLinkKind)),
            ("url", JsonTreeNode.FromString(report.EvidenceUrl)),
            ("label", JsonTreeNode.FromString(FactLabel(source, report.State))),
            ("evidenceLevel", JsonTreeNode.FromString(source == AuthorizationFactSourceKind.ItsmStep ? "as-reported" : "checked")),
            ("capturedOn", JsonTreeNode.FromUtcDateTime(call.AsOfUtc)),
            ("description", RuntimeJson.OptionalText(report.Note)),
            ("authorizationSourceKind", JsonTreeNode.FromString(sourceWire)),
            ("authorizationState", JsonTreeNode.FromString(state)),
            ("reportedOn", JsonTreeNode.FromUtcDateTime(report.ReportedOnUtc)));
        WriteStep step = GuardedWrite(call, new WriteSpec("evidence-link", WriteOperation.Create) { After = after, ChangeAuthorization = fact })!;

        // The change's authorization as it reads now, the new fact included (OP-14 after the write; document 25, section 12).
        LinkedChangeScope written = LinkedScope(call, scope.Change.Id)!;
        EvaluationResult<JsonTreeNode?> authorization = LinkedAuthorizationIn(call, written);
        JsonTreeNode payload = RuntimeJson.Object(
            ("recordId", JsonTreeNode.FromString(step.RowId)),
            ("evidenceLinkId", JsonTreeNode.FromString(step.RowId)),
            ("changeRequestId", JsonTreeNode.FromString(scope.Change.Id)),
            ("created", JsonTreeNode.True),
            ("sourceKind", JsonTreeNode.FromString(sourceWire)),
            ("state", JsonTreeNode.FromString(state)),
            ("reportedOn", JsonTreeNode.FromUtcDateTime(report.ReportedOnUtc)),
            ("authorization", AuthorizationSummary(authorization)));
        WriteAudit(call, call.Snapshot, "Evidence Link", step.RowId, ChangeAuthorizationRecordedOperation, payload, recordKey, requestHash);
        return new CallAnswer(RuntimeOutcome.Allowed, step.RowId, true, payload);
    }

    // What the change authorization step reads about the change and the caller (ChangeAuthorizationFact): the write's
    // facts, and the change page's canAttest read, which judges the same caller the same way. reportedNumber is the number
    // the report names (null for the read); workload is true for the change tool's step, which holds no attester role.
    internal static ChangeAuthorizationFact AuthorizationFactOf(RuntimeCall call, LinkedChangeScope scope, string? reportedNumber, bool workload)
    {
        ActorInfo actor = call.Actor;
        IReadOnlyList<string> attesters = AttesterRoles(call, scope);
        bool holds = !workload && HoldsAttesterRole(call, scope, attesters);
        return new ChangeAuthorizationFact(
            scope.Change.Id,
            EngineContract.ChangeManagementModes.TryParse(scope.Change.Text("mode"), out ChangeManagementMode mode) ? mode : ChangeManagementMode.BuiltIn,
            scope.Change.Text("externalChangeNumber"),
            reportedNumber,
            attesters,
            holds,
            attesterCannotAct: !workload && !holds && HoldsAttesterOwnerRole(scope, attesters, actor.PrincipalId) && !CanActIn(call, actor.PrincipalId),
            proposerPrincipalIds: new[] { scope.Change.Text("createdByPrincipal"), scope.Change.Text("draftedForPrincipal") }.Where(p => p != null).Select(p => p!),
            tierKey: Key(scope.Application?.Text("tier")),
            targetStageKey: Key(scope.Target?.Text("targetStage")));
    }

    // The label a fact's Evidence Link carries: who reported what, in words.
    private static string FactLabel(AuthorizationFactSourceKind source, AuthorizationState state)
    {
        string what = state == AuthorizationState.Authorized ? "authorized" : state == AuthorizationState.NotAuthorized ? "not authorized" : "canceled";
        return (source == AuthorizationFactSourceKind.ItsmStep ? "Change tool report: " : "Attestation: ") + what;
    }

    // { authorized, basis, decidingFactId } from an OP-14 result. A result that did not answer reads as not authorized.
    private static JsonTreeNode AuthorizationSummary(EvaluationResult<JsonTreeNode?> result)
    {
        JsonTreeNode payload = result.Payload ?? RuntimeJson.Empty;
        return RuntimeJson.Object(
            ("authorized", JsonTreeNode.FromBoolean(RuntimeJson.Flag(payload, "authorized"))),
            ("basis", JsonTreeNode.FromString(RuntimeJson.Text(payload, "basis") ?? "none")),
            ("decidingFactId", RuntimeJson.OptionalText(RuntimeJson.Text(payload, "decidingFactId"))));
    }

    // ---- The linked change's reads (OP-14 over the stored facts) ----

    // One change request with what linked change mode reads about it: its application and portfolio path, the current
    // owners, its planned target, and every Evidence Link on it (the authorization facts among them).
    internal sealed class LinkedChangeScope
    {
        public LinkedChangeScope(StoredRow change, StoredRow? application, StoredRow? target, IReadOnlyList<string> portfolioPath, IReadOnlyList<StoredRow> owners, IReadOnlyList<StoredRow> links)
        {
            Change = change;
            Application = application;
            Target = target;
            PortfolioPath = portfolioPath;
            Owners = owners;
            Links = links;
        }

        public StoredRow Change { get; }

        public StoredRow? Application { get; }

        public StoredRow? Target { get; }

        public IReadOnlyList<string> PortfolioPath { get; }

        public IReadOnlyList<StoredRow> Owners { get; }

        public IReadOnlyList<StoredRow> Links { get; }
    }

    internal static LinkedChangeScope? LinkedScope(RuntimeCall call, string changeRequestId)
    {
        FactSet facts = FactSet.Run(call.Tx, f => LinkedChangePlan(f, changeRequestId));
        call.FactRounds += facts.Rounds;
        StoredRow? change = facts.One("change");
        return change == null
            ? null
            : new LinkedChangeScope(change, facts.One("application"), facts.One("target"), DecisionScope.PortfolioPathOf(facts), DecisionScope.CurrentOwners(facts.All("owners"), call.AsOfUtc), facts.All("change-links"));
    }

    private static IEnumerable<FactPlan> LinkedChangePlan(FactSet facts, string changeRequestId)
    {
        yield return FactPlan.Of(
            FactQuery.ById("change", "change-request", changeRequestId),
            FactQuery.Where("change-links", RowQuery.For("evidence-link").Where("subjectChangeRequest", changeRequestId)));
        StoredRow? change = facts.One("change");
        if (change == null)
        {
            yield break;
        }

        string? app = change.Text("businessApplication");
        string? target = change.Text("plannedTarget");
        yield return FactPlan.Of(
            app == null ? null : FactQuery.ById("application", "business-application", app),
            target == null ? null : FactQuery.ById("target", "deployment-target", target));
        foreach (FactPlan plan in DecisionScope.ApplicationPlan(facts))
        {
            yield return plan;
        }
    }

    // The roles allowed to attest the change in its scope: the accountable holder of change authorization and the change
    // manager (LinkedChanges.AttesterRoleKeys).
    internal static IReadOnlyList<string> AttesterRoles(RuntimeCall call, LinkedChangeScope scope)
    {
        var request = new ApprovalScopeRequest(
            EngineKeys.ChangeAuthorizationDecisionType,
            tierKey: Key(scope.Application?.Text("tier")),
            changeTypeKey: Key(scope.Change.Text("changeType")),
            applicationKindKey: Key(scope.Application?.Text("applicationKind")),
            targetStageKey: Key(scope.Target?.Text("targetStage")),
            portfolioPath: scope.PortfolioPath);
        return LinkedChanges.AttesterRoleKeys(call.Snapshot.Snapshot, request);
    }

    // Whether the caller holds one of the attester roles now: a C29 role through a group binding, or a current owner
    // assignment (main holder or deputy) of a C28 owner role on the change's application by a person who can still act
    // (security review of wave 5): an attestation is judged like an approval answer, and an owner past a confirmed
    // leave date, or with a disabled or deleted account, no longer answers for the owner role (PrincipalFacts).
    internal static bool HoldsAttesterRole(RuntimeCall call, LinkedChangeScope scope, IReadOnlyList<string> roles)
    {
        ActorInfo actor = call.Actor;
        foreach (string role in roles)
        {
            if (call.Snapshot.Snapshot.TryGetRow("role", role, out Core.Snapshots.SnapshotRow? row) && row.IsActive)
            {
                if (actor.HoldsRole(role))
                {
                    return true;
                }

                continue;
            }

            if (scope.Owners.Any(o => string.Equals(o.Text("ownerRole"), role, StringComparison.Ordinal) && string.Equals(o.Text("principal"), actor.PrincipalId, StringComparison.OrdinalIgnoreCase))
                && CanActIn(call, actor.PrincipalId))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the person holds a current assignment of one of the attester owner roles on the change's application,
    // whether or not they can act now: the refusal of one who cannot act says why.
    private static bool HoldsAttesterOwnerRole(LinkedChangeScope scope, IReadOnlyList<string> roles, string principalId)
    {
        return scope.Owners.Any(o => roles.Contains(o.Text("ownerRole") ?? string.Empty, StringComparer.Ordinal)
            && string.Equals(o.Text("principal"), principalId, StringComparison.OrdinalIgnoreCase));
    }

    // OP-14 for the change, over every authorization fact stored on it (document 25, section 5.15). Built-in mode gives
    // OP-14's not-applicable answer.
    internal static EvaluationResult<JsonTreeNode?> LinkedAuthorizationIn(RuntimeCall call, LinkedChangeScope scope)
    {
        string mode = scope.Change.Text("mode") ?? EngineContract.ChangeManagementModes.ToWire(ChangeManagementMode.BuiltIn);
        if (!EngineContract.ChangeManagementModes.IsDefined(mode))
        {
            mode = EngineContract.ChangeManagementModes.ToWire(ChangeManagementMode.BuiltIn);
        }

        IEnumerable<JsonTreeNode> facts = scope.Links
            .Select(l => LinkedChanges.FactFromRow(l.Id, l.Columns))
            .Where(f => f != null)
            .Select(f => f!.ToJson());
        JsonTreeNode input = RuntimeJson.Object(
            ("changeManagementMode", JsonTreeNode.FromString(mode)),
            ("hasExternalChangeNumber", JsonTreeNode.FromBoolean(scope.Change.Text("externalChangeNumber") != null)),
            ("facts", JsonTreeNode.CreateArray(facts)),
            ("attesterRoleKeys", RuntimeJson.Strings(AttesterRoles(call, scope))));
        return Evaluate(call, EngineOperation.EvaluateLinkedAuthorization, call.Snapshot, input);
    }

    // The mode a new change of the application takes: the most specific change-management-mode row on its portfolio path
    // (28 Q2). The application must exist.
    internal static string ChangeManagementModeIn(RuntimeCall call, string businessApplicationId)
    {
        FactSet facts = FactSet.Run(call.Tx, f => ModePlan(f, businessApplicationId));
        call.FactRounds += facts.Rounds;
        if (facts.One("application") == null)
        {
            throw CallFailure.Of(RuntimeOutcome.NotFound, ReasonCodes.RefNotFound, "Business Application " + businessApplicationId + " does not exist.", "Business Application", businessApplicationId);
        }

        return EngineContract.ChangeManagementModes.ToWire(LinkedChanges.ModeFor(call.Snapshot.Snapshot, DecisionScope.PortfolioPathOf(facts)));
    }

    // The mode fact of a caller's change request write (OP-08, facts.applicationChangeMode; security review of wave 5):
    // for a create, or an update that names a Business Application, the mode that application's portfolio path
    // gives now. Null for every other write, and when the application does not exist (the guard then reads built-in).
    internal static ChangeManagementMode? ApplicationModeOf(RuntimeCall call, CompiledSnapshot snapshot, WriteSpec spec)
    {
        if (spec.Entity != "change-request" || spec.Nested || spec.Operation == WriteOperation.Delete)
        {
            return null;
        }

        string? app = RuntimeJson.Text(spec.After, "businessApplication");
        if (app == null)
        {
            return null;
        }

        FactSet facts = FactSet.Run(call.Tx, f => ModePlan(f, app));
        call.FactRounds += facts.Rounds;
        return facts.One("application") == null ? null : LinkedChanges.ModeFor(snapshot.Snapshot, DecisionScope.PortfolioPathOf(facts));
    }

    private static IEnumerable<FactPlan> ModePlan(FactSet facts, string businessApplicationId)
    {
        yield return FactPlan.Of(FactQuery.ById("application", "business-application", businessApplicationId));
        foreach (FactPlan plan in DecisionScope.ApplicationPlan(facts))
        {
            yield return plan;
        }
    }

    private static string? Key(string? value)
    {
        return value != null && ConfigurationKey.IsValid(value) ? value : null;
    }

    internal ComposedWrite ComposedRecordChangeAuthorization(RuntimeCall call, ChangeAuthorizationReport report, out JsonTreeNode? payload)
    {
        CallAnswer answer = RecordChangeAuthorizationIn(call, report);
        payload = answer.Payload;
        return new ComposedWrite(answer.RowId!, answer.Created, answer.IsReplay, answer.IsNoOp, null);
    }
}
