using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Configuration.Model;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Facts;
using Product.Engine.Runtime.Ports;

namespace Product.Engine.Runtime;

// Who a hand-off is to, as the caller's directory read answered it (wave 9, W9-03-4; critique fix 7). The engine has no
// directory, so the MCP core reads the target's product roles through the install's directory reader and passes them;
// RolesKnown is false when the install cannot read the directory, and a product role request is then refused.
public sealed class ReassignTarget
{
    public ReassignTarget(string principalId, IEnumerable<string>? roleKeys, bool rolesKnown, string? principalKind = null)
    {
        if (string.IsNullOrEmpty(principalId))
        {
            throw new ArgumentException("A hand-off names the person it is handed to.", nameof(principalId));
        }

        PrincipalId = principalId;
        RoleKeys = (roleKeys ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToList();
        RolesKnown = rolesKnown;
        PrincipalKind = principalKind;
    }

    public string PrincipalId { get; }

    public IReadOnlyList<string> RoleKeys { get; }

    public bool RolesKnown { get; }

    // The directory's kind of the object (user, group, service principal, agent), when the caller read it; null when not.
    public string? PrincipalKind { get; }
}

// One ask to fix a health board item, with the facts the MCP core read for it (wave 9, W9-04). The board, the tool policy,
// the directory and the read rules are the MCP core's, so it judges them and passes what it found; the engine checks the
// person rules (a person asks, a user who can act is asked, not the asker), that a basis is given for each side, that the
// item stands and that no other ask is open on it, and writes the row and its Audit Entry.
public sealed class FixAsk
{
    public string Signal { get; set; } = string.Empty;

    public string ItemEntity { get; set; } = string.Empty;

    public string ItemId { get; set; } = string.Empty;

    public string? SubjectApplicationId { get; set; }

    public string AskedPrincipalId { get; set; } = string.Empty;

    public string? Note { get; set; }

    public string? DueOn { get; set; }

    // Why the caller may ask (W9-04-3): platform-admin, pmo, accountable or team-lead; null when none holds.
    public string? AskerBasis { get; set; }

    // Why the asked person can fix it (W9-04-4): role, owner or accountable; null when none holds.
    public string? AskedBasis { get; set; }

    // The asked person's directory kind, when read (user, group, agent, service principal).
    public string? AskedPrincipalKind { get; set; }

    // True when the board lists the item now (W9-04-5).
    public bool ItemStands { get; set; }

    // True when the asked person may read the item (intake and claim visibility; critique fix 14).
    public bool AskedCanRead { get; set; } = true;
}

public sealed partial class EngineRuntime
{
    public const string ApprovalReassignedOperation = "approval-reassigned";
    public const string FixRequestedOperation = "fix-requested";
    public const string FixAnsweredOperation = "fix-answered";
    public const string FixWithdrawnOperation = "fix-withdrawn";
    public const string FixClearedOperation = "fix-cleared";
    public const string TeamLeadSetOperation = "team-lead-set";

    public const int ReassignReasonMin = 10;
    public const int ReassignReasonMax = 500;
    public const int FixNoteMax = 1000;

    // The most open fix requests one person may be asked at once (security review S9-07, W9-SEC-5).
    public const int FixOpenPerPersonMax = 25;

    // How the daily check closes an ask whose item is gone: cleared, or handed-off when the approval request it was about
    // was handed to someone else (security review note, W9-SEC-7).
    public const string FixClearedReason = "cleared";
    public const string FixHandedOffReason = "handed-off";

    // ---- W9-03: hand an approval request to another holder ----

    // Whether a request may be handed off at all, and by the caller (W9-03-2, W9-03-3), read only: the reads' reassignable
    // flag. Null when it may; else the refusal's code and words. The target is not judged here.
    internal (string Code, string Message)? ComposedReassignBlock(RuntimeCall call, string approvalRecordId)
    {
        try
        {
            ReassignBasis(call, approvalRecordId, out _, out _, out _, out _);
            return null;
        }
        catch (CallFailure failure)
        {
            Reason? reason = failure.FailureReasons.FirstOrDefault();
            return (reason?.Code ?? ReasonCodes.ApprovalReassignNotAllowed, reason?.Message ?? "It cannot be handed off.");
        }
    }

    // The refusal the engine would give for handing the request to one person now, or null when it would take it
    // (the dry run's candidate list, W9-03-9). Writes nothing.
    internal (string Code, string Message)? ComposedReassignTargetBlock(RuntimeCall call, string approvalRecordId, ReassignTarget target)
    {
        try
        {
            ReassignBasis(call, approvalRecordId, out StoredRow record, out DecisionScope scope, out string number, out _);
            CheckReassignTarget(call, scope, record, number, target);
            return null;
        }
        catch (CallFailure failure)
        {
            Reason? reason = failure.FailureReasons.FirstOrDefault();
            return (reason?.Code ?? ReasonCodes.ApprovalReassignNotHolder, reason?.Message ?? "It cannot be handed to this person.");
        }
    }

    // The hand-off (W9-03-1): the engine cancels the pending request and opens a new pending request for the same
    // requirement, with the same rule or decision right, role or owner role, consultation flag and Expires On, asking the
    // one person it is handed to (Asked Principals Json), with Asked Principal empty, so who may answer does not change.
    // The new record names the old one as Reassigned From, the caller as Reassigned By, and the typed reason. One Audit
    // Entry, approval-reassigned, IDs and keys only. preview judges and writes nothing.
    internal JsonTreeNode ComposedReassignApprovalRequest(RuntimeCall call, string approvalRecordId, ReassignTarget target, string reason, bool preview)
    {
        string trimmed = (reason ?? string.Empty).Trim();
        if (trimmed.Length < ReassignReasonMin || trimmed.Length > ReassignReasonMax)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputRequired, "A hand-off needs a reason of " + ReassignReasonMin + " to " + ReassignReasonMax + " characters; the person it is handed to reads it.", "Approval Record", approvalRecordId);
        }

        ReassignBasis(call, approvalRecordId, out StoredRow record, out DecisionScope scope, out string number, out string callerBasis);
        CheckReassignTarget(call, scope, record, number, target);
        IReadOnlyList<string> askedBefore = AskedOf(scope, record);
        string? newId = null;
        if (!preview && !call.DryRun)
        {
            GuardedWrite(call, new WriteSpec("approval-record", WriteOperation.Update)
            {
                RowId = record.Id,
                After = RuntimeJson.Object(("outcome", JsonTreeNode.FromString(DefaultStatus(call.Snapshot, "approval-record", "cancelled")))),
                Nested = true,
            });

            JsonTreeNode after = RuntimeJson.Object(
                ("askedPrincipalsJson", RuntimeJson.Strings(new[] { target.PrincipalId })),
                ("reassignedFrom", JsonTreeNode.FromString(record.Id)),
                ("reassignedBy", JsonTreeNode.FromString(call.Actor.PrincipalId)),
                ("reassignReason", JsonTreeNode.FromString(trimmed)),
                ("decision", JsonTreeNode.FromString(scope.Decision.Id)),
                ("approvalRule", RuntimeJson.OptionalText(record.Text("approvalRule"))),
                ("decisionRight", RuntimeJson.OptionalText(record.Text("decisionRight"))),
                ("requiredRole", RuntimeJson.OptionalText(record.Text("requiredRole"))),
                ("requiredOwnerRole", RuntimeJson.OptionalText(record.Text("requiredOwnerRole"))),
                ("isConsultation", JsonTreeNode.FromBoolean(record.Flag("isConsultation"))),
                ("outcome", JsonTreeNode.FromString(DefaultStatus(call.Snapshot, "approval-record", "pending"))),
                ("requestedOn", JsonTreeNode.FromUtcDateTime(call.AsOfUtc)),
                ("expiresOn", record.Column("expiresOn") is JsonTreeNode expires && expires.Kind == JsonTreeKind.String ? expires : null),
                ("countsTowardRequirement", JsonTreeNode.False));
            WriteStep step = GuardedWrite(call, new WriteSpec("approval-record", WriteOperation.Create) { After = after, Nested = true })!;
            newId = step.RowId;
            WriteAudit(call, call.Snapshot, "Approval Record", record.Id, ApprovalReassignedOperation, RuntimeJson.Object(
                ("decisionId", JsonTreeNode.FromString(scope.Decision.Id)),
                ("requirementKey", RuntimeJson.OptionalText(record.Text("approvalRule") ?? record.Text("decisionRight"))),
                ("canceledRecordId", JsonTreeNode.FromString(record.Id)),
                ("newRecordId", JsonTreeNode.FromString(newId)),
                ("askedBefore", RuntimeJson.Strings(askedBefore)),
                ("askedNow", RuntimeJson.Strings(new[] { target.PrincipalId })),
                ("callerBasis", JsonTreeNode.FromString(callerBasis))), null, null);
        }

        return RuntimeJson.Object(
            ("approvalRecordId", JsonTreeNode.FromString(record.Id)),
            ("decisionId", JsonTreeNode.FromString(scope.Decision.Id)),
            ("newRecordId", RuntimeJson.OptionalText(newId)),
            ("handedTo", JsonTreeNode.FromString(target.PrincipalId)),
            ("askedBefore", RuntimeJson.Strings(askedBefore)),
            ("expiresOn", record.Column("expiresOn") is JsonTreeNode e && e.Kind == JsonTreeKind.String ? e : JsonTreeNode.Null));
    }

    // The request may be handed off, and the caller may hand it off (W9-03-2, W9-03-3, W9-03-5).
    // callerBasis is why the caller may (W9-SEC-8): asked, platform-admin or proposer, for the Audit Entry.
    private void ReassignBasis(RuntimeCall call, string approvalRecordId, out StoredRow record, out DecisionScope scope, out string number, out string callerBasis)
    {
        callerBasis = string.Empty;
        record = call.Tx.Get("approval-record", approvalRecordId)
            ?? throw CallFailure.Of(RuntimeOutcome.NotFound, ReasonCodes.RefNotFound, "Approval Record " + approvalRecordId + " does not exist.", "Approval Record", approvalRecordId);
        string decisionId = record.Text("decision")
            ?? throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputRequired, "Approval Record " + approvalRecordId + " names no decision.", "Approval Record", approvalRecordId);
        scope = Scope(call, decisionId);
        number = scope.Decision.Text("recordNumber") ?? decisionId;

        // Never an AI client (W9-03-5; D-36, D-38): who looks at an approval is part of the approval.
        ActorInfo actor = call.Actor;
        if (actor.ActorKind != ActorKindMeaning.Person || actor.PrincipalKind != PrincipalKind.User)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignNotAllowed, "A person hands an approval request to someone else, in the web app. The caller is " + EngineContract.ActorKindMeanings.ToWire(actor.ActorKind) + ".", "Approval Record", record.Id);
        }

        string? status = scope.Decision.Text("statusMeaning");
        if (status != "proposed")
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignByName, "Decision " + number + " is " + (status ?? "without a status") + ", so its requests are not handed off.", "Decision", decisionId);
        }

        string? outcome = record.Text("outcomeMeaning");
        if (outcome != "pending" || IsDue(record, call.AsOfUtc))
        {
            string why = outcome == "pending" || outcome == "expired" ? "has expired; ask it again instead" : "is " + (outcome == "cancelled" ? "canceled" : outcome ?? "closed");
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignByName, "Approval request " + record.Id + " of decision " + number + " " + why + ". Only a pending request in its time is handed off.", "Approval Record", record.Id);
        }

        if (record.Text("askedPrincipal") != null || (record.Text("requiredRole") == null && record.Text("requiredOwnerRole") == null))
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignByName, "Approval request " + record.Id + " asks one person by name, as the rules chose them, so it is never handed off.", "Approval Record", record.Id);
        }

        JsonTreeNode? requirement = RequirementOf(call, scope, record);
        if (IsConsent(record, requirement) || (requirement != null && IsDataOwnerSubject(RuntimeJson.Text(requirement, "ownerSubject"))))
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignByName, "Approval request " + record.Id + " is " + (IsConsent(record, requirement) ? "a consent, which is personal" : "a data owner's, whom the rules chose") + ", so it is never handed off.", "Approval Record", record.Id);
        }

        // Who may hand it off: a person it asks now, the decision's proposer, or a platform admin (W9-03-3).
        IReadOnlyList<string> asked = AskedOf(scope, record);
        bool askedNow = asked.Count > 0
            ? asked.Contains(actor.PrincipalId, StringComparer.OrdinalIgnoreCase)
            : record.Text("requiredRole") is string role && actor.HoldsRole(role);
        if (askedNow || actor.HoldsRole(EngineKeys.PlatformAdminRole) || IsProposer(call, scope.Decision, actor.PrincipalId))
        {
            callerBasis = askedNow ? "asked" : actor.HoldsRole(EngineKeys.PlatformAdminRole) ? "platform-admin" : "proposer";
            return;
        }

        throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignNotAllowed, "Only a person the request asks, the person who proposed decision " + number + ", or a platform admin hands this request to someone else.", "Approval Record", record.Id);
    }

    // The requirement a stored request answers, from OP-02 as the decision's stamped version resolves it now; null when
    // the requirement is gone.
    private JsonTreeNode? RequirementOf(RuntimeCall call, DecisionScope scope, StoredRow record)
    {
        string key = record.Text("approvalRule") ?? record.Text("decisionRight") ?? string.Empty;
        EvaluationResult<JsonTreeNode?> required = RequiredApprovals(call, scope, StampedSnapshot(call, scope.Decision));
        return Items(required.Payload ?? RuntimeJson.Empty, record.Flag("isConsultation") ? "consultations" : "requirements").FirstOrDefault(r => RequirementKey(r) == key);
    }

    // The proposer rule of RequireRenewer: the admin who instructed a configuration draft, else the person an AI client
    // drafted for, else the creator.
    private static string? ProposerOf(RuntimeCall call, StoredRow decision)
    {
        string? proposer = decision.Text("subjectConfigurationDraft") is string draftId ? call.Tx.Get("configuration-draft", draftId)?.Text("instructedBy") : null;
        return proposer ?? decision.Text("draftedForPrincipal") ?? decision.Text("createdByPrincipal");
    }

    private static bool IsProposer(RuntimeCall call, StoredRow decision, string principalId)
    {
        string? proposer = ProposerOf(call, decision);
        return proposer != null && string.Equals(proposer, principalId, StringComparison.OrdinalIgnoreCase);
    }

    // The person it is handed to (W9-03-4): a user who can act, not the caller, not asked already, not the decision's
    // proposer, drafter for or creator, a holder of the role it asks, and a person the approval answer check would let
    // answer it now.
    private void CheckReassignTarget(RuntimeCall call, DecisionScope scope, StoredRow record, string number, ReassignTarget target)
    {
        string person = target.PrincipalId;
        string Name() => "the person";
        CallFailure Refuse(string why) => CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ApprovalReassignNotHolder, "Decision " + number + "'s request cannot be handed to " + Name() + ": " + why + ".", "Approval Record", record.Id);

        // The kind as the directory read it, else the stored reference's (S9-02, W9-SEC-2); unknown is refused.
        StoredRow? reference = PrincipalRow(call, person);
        string? kind = target.PrincipalKind ?? reference?.Text("principalKind");
        if (kind == null)
        {
            throw Refuse("neither the directory nor a stored reference says the object is a user");
        }

        if (!string.Equals(kind, "user", StringComparison.Ordinal))
        {
            throw Refuse("an approval is handed only to a person signed in as a user, never to a group, an agent or a service principal");
        }

        if (!CanAct(call, person))
        {
            throw Refuse("they can no longer act");
        }

        if (string.Equals(person, call.Actor.PrincipalId, StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse("a person does not hand a request to themselves");
        }

        if (AskedOf(scope, record).Contains(person, StringComparer.OrdinalIgnoreCase))
        {
            throw Refuse("the request asks them already");
        }

        StoredRow decision = scope.Decision;
        if (IsProposer(call, decision, person)
            || string.Equals(decision.Text("draftedForPrincipal"), person, StringComparison.OrdinalIgnoreCase)
            || string.Equals(decision.Text("createdByPrincipal"), person, StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse("they proposed the decision, and a hand-off never steers a decision to the person who proposed it");
        }

        IReadOnlyList<string> roleKeys = target.RoleKeys;
        if (record.Text("requiredOwnerRole") is string ownerRole && record.Text("requiredRole") == null)
        {
            bool holds = scope.Owners.Any(o => string.Equals(o.Text("ownerRole"), ownerRole, StringComparison.Ordinal) && string.Equals(o.Text("principal"), person, StringComparison.OrdinalIgnoreCase));
            if (!holds)
            {
                throw Refuse("they do not hold or deputize the " + ownerRole.Replace('-', ' ') + " role on the decision's application");
            }
        }
        else if (record.Text("requiredRole") is string role)
        {
            if (!target.RolesKnown)
            {
                throw Refuse("membership of the " + role.Replace('-', ' ') + " role is managed in Entra and this install cannot read it");
            }

            if (!roleKeys.Contains(role, StringComparer.Ordinal))
            {
                throw Refuse("they do not hold the " + role.Replace('-', ' ') + " role");
            }
        }

        // The approval answer check run as them now, as NewHolderRefused runs it for W8-06-7.
        CompiledSnapshot stamped = StampedSnapshot(call, decision);
        EvaluationContext context = call.Context(stamped);
        var asTarget = new EvaluationContext(context.ConfigurationVersion, context.SnapshotHash, context.AsOfUtc,
            new ActorInfo(person, PrincipalKind.User, ActorKindMeaning.Person, roleKeys), context.CorrelationId, context.ClientApp);
        EvaluationResult<ApprovalAnswerResult?> check = ApprovalAnswerOperation.Evaluate(stamped.Snapshot, asTarget,
            AnswerCheckInput(call, scope, record, person, approve: true, hasReason: true, cannotAct: false));
        if (check.Outcome != ApprovalAnswerOperation.Allowed)
        {
            Reason? refusal = check.Reasons.FirstOrDefault(r => r.Severity == ReasonSeverity.Error) ?? check.Reasons.FirstOrDefault();
            string why = refusal?.Code == ReasonCodes.ApprovalAnswerSeparation
                ? "the separation rule " + SeparationLabel(stamped, refusal.Ref) + " keeps them from answering it"
                : "the approval answer check would refuse their answer (" + (refusal?.Message ?? refusal?.Code ?? "refused") + ")";
            throw Refuse(why);
        }
    }

    // The object's Principal Reference, whatever the case of the object ID (S9-03): the exact and lower-case spellings
    // first, through the index, then any spelling.
    private static StoredRow? PrincipalRow(RuntimeCall call, string principalId)
    {
        return call.Tx.Query(RowQuery.For("principal-reference").Where("entraObjectId", principalId)).FirstOrDefault()
            ?? call.Tx.Query(RowQuery.For("principal-reference").Where("entraObjectId", principalId.ToLowerInvariant())).FirstOrDefault()
            ?? call.Tx.Query(RowQuery.For("principal-reference")).FirstOrDefault(r => string.Equals(r.Text("entraObjectId"), principalId, StringComparison.OrdinalIgnoreCase));
    }

    // ---- W9-04: fix requests ----

    internal JsonTreeNode ComposedAskForFix(RuntimeCall call, FixAsk ask)
    {
        if (ask == null)
        {
            throw new ArgumentNullException(nameof(ask));
        }

        ActorInfo actor = call.Actor;
        if (actor.ActorKind != ActorKindMeaning.Person || actor.PrincipalKind != PrincipalKind.User)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAskNotAllowed, "A person asks someone to fix an item, in the web app. The caller is " + EngineContract.ActorKindMeanings.ToWire(actor.ActorKind) + ".", "Fix Request", null);
        }

        if (!MeasureSettings.HealthSignalKeys.Contains(ask.Signal, StringComparer.Ordinal))
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputContractValueUnknown, "signal \"" + ask.Signal + "\" is not one of: " + string.Join(", ", MeasureSettings.HealthSignalKeys) + ".", "Fix Request", null);
        }

        if (string.IsNullOrEmpty(ask.ItemEntity) || string.IsNullOrEmpty(ask.ItemId) || ask.ItemEntity.Length > 64 || ask.ItemId.Length > 200)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputRequired, "An ask names the board item: its entity (up to 64 characters) and its ID (up to 200).", "Fix Request", null);
        }

        if (ask.Note != null && ask.Note.Length > FixNoteMax)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputMalformed, "The note is at most " + FixNoteMax + " characters.", "Fix Request", null);
        }

        if (ask.DueOn != null && !DateTime.TryParseExact(ask.DueOn, "yyyy'-'MM'-'dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputMalformed, "dueOn is a day, yyyy-mm-dd.", "Fix Request", null);
        }

        if (ask.AskerBasis == null)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAskNotAllowed, "Only a platform admin or a PMO, the accountable person of the item's portfolio, or the lead of the team that holds its application asks someone to fix it.", "Fix Request", null);
        }

        if (!ask.ItemStands)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixItemNotOpen, "The health board does not list this item now, so there is nothing to ask a fix for.", "Fix Request", ask.ItemId);
        }

        StoredRow? open = OpenFixRequest(call, ask.Signal, ask.ItemEntity, ask.ItemId);
        if (open != null)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAlreadyAsked, (open.Text("recordNumber") ?? open.Id) + " already asks someone to fix this item. Withdraw it first, or wait for its answer.", "Fix Request", open.Id);
        }

        string person = ask.AskedPrincipalId;
        CallFailure Cannot(string why) => CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAskedCannotFix, "The fix cannot be asked of this person: " + why + ".", "Fix Request", null);
        if (string.IsNullOrEmpty(person))
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputRequired, "An ask names the person asked.", "Fix Request", null);
        }

        string? kind = ask.AskedPrincipalKind ?? PrincipalRow(call, person)?.Text("principalKind");
        if (kind == null)
        {
            throw Cannot("neither the directory nor a stored reference says the object is a user");
        }

        if (!string.Equals(kind, "user", StringComparison.Ordinal))
        {
            throw Cannot("a fix is asked of a person signed in as a user, never a group, an agent or a service principal");
        }

        if (string.Equals(person, actor.PrincipalId, StringComparison.OrdinalIgnoreCase))
        {
            throw Cannot("a person does not ask themselves");
        }

        if (!CanAct(call, person))
        {
            throw Cannot("they can no longer act");
        }

        if (!ask.AskedCanRead)
        {
            throw Cannot("they may not read the item");
        }

        if (ask.AskedBasis == null)
        {
            throw Cannot("they hold no role, owner role or portfolio that may fix it");
        }

        // A cap on open asks per person (S9-07, W9-SEC-5): nobody's My work fills with the whole board.
        int openAsks = call.Tx.Query(RowQuery.For("fix-request").Where("askedPrincipal", person)).Count(r => r.Text("state") == "open");
        if (openAsks >= FixOpenPerPersonMax)
        {
            throw Cannot("they have " + openAsks + " open asks already, the most one person is asked at once (" + FixOpenPerPersonMax + "); wait for some to close");
        }

        JsonTreeNode after = RuntimeJson.Object(
            ("name", JsonTreeNode.FromString("Fix: " + ask.Signal)),
            ("signalKey", JsonTreeNode.FromString(ask.Signal)),
            ("itemEntity", JsonTreeNode.FromString(ask.ItemEntity)),
            ("itemId", JsonTreeNode.FromString(ask.ItemId)),
            ("subjectApplication", RuntimeJson.OptionalText(ask.SubjectApplicationId)),
            ("askedPrincipal", JsonTreeNode.FromString(person)),
            ("askedBy", JsonTreeNode.FromString(actor.PrincipalId)),
            ("askedOn", JsonTreeNode.FromUtcDateTime(call.AsOfUtc)),
            ("note", string.IsNullOrWhiteSpace(ask.Note) ? null : JsonTreeNode.FromString(ask.Note!.Trim())),
            ("dueOn", RuntimeJson.OptionalText(ask.DueOn)),
            ("state", JsonTreeNode.FromString("open")));
        if (call.DryRun)
        {
            return RuntimeJson.Object(("fixRequestId", JsonTreeNode.Null), ("recordNumber", JsonTreeNode.Null));
        }

        WriteStep step = GuardedWrite(call, new WriteSpec("fix-request", WriteOperation.Create) { After = after, Nested = true, EngineOperation = EngineKeys.FixRequestOperation })!;
        StoredRow? row = call.Tx.Get("fix-request", step.RowId);
        WriteAudit(call, call.Snapshot, "Fix Request", step.RowId, FixRequestedOperation, RuntimeJson.Object(
            ("fixRequestId", JsonTreeNode.FromString(step.RowId)),
            ("signal", JsonTreeNode.FromString(ask.Signal)),
            ("itemEntity", JsonTreeNode.FromString(ask.ItemEntity)),
            ("itemId", JsonTreeNode.FromString(ask.ItemId)),
            ("askedPrincipal", JsonTreeNode.FromString(person)),
            ("askerBasis", JsonTreeNode.FromString(ask.AskerBasis)),
            ("askedBasis", JsonTreeNode.FromString(ask.AskedBasis))), null, null);
        return RuntimeJson.Object(("fixRequestId", JsonTreeNode.FromString(step.RowId)), ("recordNumber", RuntimeJson.OptionalText(row?.Text("recordNumber"))));
    }

    private static StoredRow? OpenFixRequest(RuntimeCall call, string signal, string itemEntity, string itemId)
    {
        return call.Tx.Query(RowQuery.For("fix-request").Where("state", "open"))
            .Where(r => r.Text("signalKey") == signal && r.Text("itemEntity") == itemEntity && r.Text("itemId") == itemId)
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    // The asked person answers (done or declined; a decline needs a note), or the asker or a platform admin withdraws it
    // (W9-04-6). Only an open request. It never changes the item.
    internal JsonTreeNode ComposedAnswerFixRequest(RuntimeCall call, string fixRequestId, string action, string? note)
    {
        ActorInfo actor = call.Actor;
        StoredRow row = call.Tx.Get("fix-request", fixRequestId)
            ?? throw CallFailure.Of(RuntimeOutcome.NotFound, ReasonCodes.RefNotFound, "Fix Request " + fixRequestId + " does not exist.", "Fix Request", fixRequestId);
        string number = row.Text("recordNumber") ?? fixRequestId;
        if (actor.ActorKind != ActorKindMeaning.Person || actor.PrincipalKind != PrincipalKind.User)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAnswerNotAllowed, "A person answers or withdraws a fix request, in the web app. The caller is " + EngineContract.ActorKindMeanings.ToWire(actor.ActorKind) + ".", "Fix Request", fixRequestId);
        }

        if (action != "done" && action != "declined" && action != "withdraw")
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputContractValueUnknown, "action is done, declined or withdraw.", "Fix Request", fixRequestId);
        }

        if (row.Text("state") != "open")
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixClosed, number + " is closed already (" + (row.Text("closeReason") ?? "closed") + "), so it takes no answer.", "Fix Request", fixRequestId);
        }

        string? text = string.IsNullOrWhiteSpace(note) ? null : note!.Trim();
        if (text != null && text.Length > FixNoteMax)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputMalformed, "The note is at most " + FixNoteMax + " characters.", "Fix Request", fixRequestId);
        }

        bool asked = string.Equals(row.Text("askedPrincipal"), actor.PrincipalId, StringComparison.OrdinalIgnoreCase);
        bool asker = string.Equals(row.Text("askedBy"), actor.PrincipalId, StringComparison.OrdinalIgnoreCase);
        if (action == "withdraw" ? !(asker || actor.HoldsRole(EngineKeys.PlatformAdminRole)) : !asked)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAnswerNotAllowed, action == "withdraw"
                ? "Only the person who asked, or a platform admin, withdraws " + number + "."
                : "Only the person " + number + " asks answers it.", "Fix Request", fixRequestId);
        }

        if (action == "declined" && text == null)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputRequired, "A decline needs a note: say who can fix it, or why it cannot be fixed.", "Fix Request", fixRequestId);
        }

        string reason = action == "withdraw" ? "withdrawn" : action;
        if (!call.DryRun)
        {
            GuardedWrite(call, new WriteSpec("fix-request", WriteOperation.Update)
            {
                RowId = fixRequestId,
                After = RuntimeJson.Object(
                    ("state", JsonTreeNode.FromString("closed")),
                    ("closeReason", JsonTreeNode.FromString(reason)),
                    ("closedOn", JsonTreeNode.FromUtcDateTime(call.AsOfUtc)),
                    ("closedBy", JsonTreeNode.FromString(actor.PrincipalId)),
                    ("closeNote", RuntimeJson.OptionalText(text))),
                Nested = true,
                EngineOperation = EngineKeys.FixRequestOperation,
            });
            WriteAudit(call, call.Snapshot, "Fix Request", fixRequestId, action == "withdraw" ? FixWithdrawnOperation : FixAnsweredOperation, RuntimeJson.Object(
                ("fixRequestId", JsonTreeNode.FromString(fixRequestId)),
                ("closeReason", JsonTreeNode.FromString(reason))), null, null);
        }

        return RuntimeJson.Object(("fixRequestId", JsonTreeNode.FromString(fixRequestId)), ("closeReason", JsonTreeNode.FromString(reason)));
    }

    // The daily check's clear step (W9-04-6): every open request named here, whose item the board no longer lists, closes
    // as cleared, by the engine; as handed-off when reasons names it so (an approval request handed to someone else,
    // W9-SEC-7). Only the engine's own caller (S9-05, W9-SEC-6). Returns the IDs it closed; one closed already is skipped.
    internal IReadOnlyList<string> ComposedCloseClearedFixRequests(RuntimeCall call, IReadOnlyCollection<string> fixRequestIds, IReadOnlyDictionary<string, string>? reasons = null)
    {
        if (call.Caller.Entry != Callers.CallerEntry.Engine || call.Actor.ActorKind != ActorKindMeaning.Engine)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.FixAnswerNotAllowed, "Only the engine's daily check closes a fix request as cleared. The caller is " + EngineContract.ActorKindMeanings.ToWire(call.Actor.ActorKind) + ".", "Fix Request", null);
        }

        var closed = new List<string>();
        foreach (string id in fixRequestIds.Distinct(StringComparer.Ordinal).OrderBy(i => i, StringComparer.Ordinal))
        {
            StoredRow? row = call.Tx.Get("fix-request", id);
            if (row == null || row.Text("state") != "open")
            {
                continue;
            }

            string reason = reasons != null && reasons.TryGetValue(id, out string? named) && named == FixHandedOffReason ? FixHandedOffReason : FixClearedReason;
            if (!call.DryRun)
            {
                GuardedWrite(call, new WriteSpec("fix-request", WriteOperation.Update)
                {
                    RowId = id,
                    After = RuntimeJson.Object(
                        ("state", JsonTreeNode.FromString("closed")),
                        ("closeReason", JsonTreeNode.FromString(reason)),
                        ("closedOn", JsonTreeNode.FromUtcDateTime(call.AsOfUtc))),
                    Nested = true,
                    EngineOperation = EngineKeys.FixRequestOperation,
                });
                WriteAudit(call, call.Snapshot, "Fix Request", id, FixClearedOperation, RuntimeJson.Object(
                    ("fixRequestId", JsonTreeNode.FromString(id)),
                    ("closeReason", JsonTreeNode.FromString(reason))), null, null);
            }

            closed.Add(id);
        }

        return closed;
    }

    // ---- W9-05: team leads ----

    // A platform admin, as a person, names or clears a team's lead (W9-05-2): a group the install knows (groupKnown, as the
    // MCP core read it), a lead who is a user who can act. The group's Principal Reference is created when the group is
    // known only through a binding or the directory (S9-03), with a lower-case object ID. One Audit Entry, team-lead-set.
    internal JsonTreeNode ComposedSaveTeamLead(RuntimeCall call, string groupObjectId, string? leadObjectId, bool groupKnown, string? groupLabel, string? leadKind)
    {
        ActorInfo actor = call.Actor;
        if (actor.ActorKind != ActorKindMeaning.Person || actor.PrincipalKind != PrincipalKind.User || !actor.HoldsRole(EngineKeys.PlatformAdminRole))
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.TeamLeadNotAllowed, "Only a platform admin, signed in as a person, names a team's lead.", "Principal Reference", groupObjectId);
        }

        StoredRow? group = PrincipalRow(call, groupObjectId);
        if (group != null && group.Text("principalKind") != "group")
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.TeamUnknownGroup, "The object " + groupObjectId + " is not a group, so it has no lead.", "Principal Reference", groupObjectId);
        }

        if (!groupKnown && group == null)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.TeamUnknownGroup, "The group " + groupObjectId + " is not a team this install knows: no group reference or role binding names it, and the directory does not confirm it is a group.", "Principal Reference", groupObjectId);
        }

        if (leadObjectId != null)
        {
            string? kind = leadKind ?? PrincipalRow(call, leadObjectId)?.Text("principalKind");
            if (kind != "user")
            {
                throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.TeamLeadInvalid, "A team's lead is a person signed in as a user, never a group, an agent or a service principal.", "Principal Reference", leadObjectId);
            }

            if (!CanAct(call, leadObjectId))
            {
                throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.TeamLeadInvalid, "The person named can no longer act, so they cannot lead the team.", "Principal Reference", leadObjectId);
            }
        }

        string? previous = group?.Text("teamLead");
        string? rowId = group?.Id;
        if (!call.DryRun && !string.Equals(previous, leadObjectId, StringComparison.OrdinalIgnoreCase))
        {
            if (group == null)
            {
                WriteStep step = GuardedWrite(call, new WriteSpec("principal-reference", WriteOperation.Create)
                {
                    After = RuntimeJson.Object(
                        ("name", JsonTreeNode.FromString(groupLabel ?? groupObjectId)),
                        ("principalKind", JsonTreeNode.FromString(EngineContract.PrincipalKinds.ToWire(PrincipalKind.Group))),
                        ("entraObjectId", JsonTreeNode.FromString(groupObjectId.ToLowerInvariant())),
                        ("displayLabel", JsonTreeNode.FromString(groupLabel ?? groupObjectId)),
                        ("isErased", JsonTreeNode.False),
                        ("teamLead", RuntimeJson.OptionalText(leadObjectId))),
                    Nested = true,
                })!;
                rowId = step.RowId;
            }
            else
            {
                GuardedWrite(call, new WriteSpec("principal-reference", WriteOperation.Update)
                {
                    RowId = group.Id,
                    After = RuntimeJson.Object(("teamLead", leadObjectId == null ? JsonTreeNode.Null : JsonTreeNode.FromString(leadObjectId))),
                    Nested = true,
                });
            }

            call.PrincipalFacts.Remove(groupObjectId);
            WriteAudit(call, call.Snapshot, "Principal Reference", rowId, TeamLeadSetOperation, RuntimeJson.Object(
                ("groupObjectId", JsonTreeNode.FromString(groupObjectId)),
                ("leadObjectId", RuntimeJson.OptionalText(leadObjectId)),
                ("previousLeadObjectId", RuntimeJson.OptionalText(previous))), null, null);
        }

        return RuntimeJson.Object(
            ("groupObjectId", JsonTreeNode.FromString(groupObjectId)),
            ("principalReferenceId", RuntimeJson.OptionalText(rowId)),
            ("leadObjectId", RuntimeJson.OptionalText(leadObjectId)),
            ("previousLeadObjectId", RuntimeJson.OptionalText(previous)),
            ("changed", JsonTreeNode.FromBoolean(!string.Equals(previous, leadObjectId, StringComparison.OrdinalIgnoreCase))));
    }
}
