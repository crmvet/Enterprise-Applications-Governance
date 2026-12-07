using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Facts;
using Product.Engine.Runtime.Ports;

namespace Product.Engine.Runtime;

// One request a move judged (document 23, P08 steps 2 and 3; document 25, B25-26): canceled and asked again of someone who
// can act, or left open because nobody else can answer it.
public sealed class ApprovalMove
{
    internal ApprovalMove(string decisionId, string approvalRecordId, string requirementKey, bool moved, IReadOnlyList<string> cannotAct, IReadOnlyList<string> askedNow)
    {
        DecisionId = decisionId;
        ApprovalRecordId = approvalRecordId;
        RequirementKey = requirementKey;
        Moved = moved;
        CannotAct = cannotAct;
        AskedNow = askedNow;
    }

    public string DecisionId { get; }

    // The request nobody it asked can answer: canceled when it moves.
    public string ApprovalRecordId { get; }

    // The approval rule or decision right it answers.
    public string RequirementKey { get; }

    // True when it moves (or would move, for a check); false when nobody else can answer it.
    public bool Moved { get; }

    // The people it asked, none of whom can act now.
    public IReadOnlyList<string> CannotAct { get; }

    // Who it is asked of now: the person by name, or the holders who can act, else the deputies who can act.
    public IReadOnlyList<string> AskedNow { get; }

    // The requests opened in its place, each naming it as Moved From. Empty for a check, and when it does not move.
    public IReadOnlyList<string> NewRecordIds { get; internal set; } = Array.Empty<string>();

    public JsonTreeNode ToJson()
    {
        return RuntimeJson.Object(
            ("decisionId", JsonTreeNode.FromString(DecisionId)),
            ("approvalRecordId", JsonTreeNode.FromString(ApprovalRecordId)),
            ("requirementKey", JsonTreeNode.FromString(RequirementKey)),
            ("moved", JsonTreeNode.FromBoolean(Moved)),
            ("cannotAct", RuntimeJson.Strings(CannotAct)),
            ("askedNow", RuntimeJson.Strings(AskedNow)),
            ("newRecordIds", RuntimeJson.Strings(NewRecordIds)));
    }
}

// When an owner can no longer act, the open approvals that wait only on people who cannot act move, and the deputy acts
// (document 23, P08; document 25, B25-26). One "can act" rule (PrincipalFacts) for every person: from their confirmed
// leave date, once their account is disabled or deleted, or once erased. A pending request of a proposed decision moves
// when nobody it asked can act and someone else can: the engine cancels it and opens a new pending request for the same
// requirement, resolved as a first request is, with fresh dates, naming the old one as Moved From, and writes one Audit
// Entry (approval-moved) that holds IDs and keys only. Never moved: a consent (personal), a product role request (Entra
// decides who holds the role), and a request nobody else can answer, which stays and says so. A move never settles the
// decision: the recompute that opens the new request counts it as pending.
//
// A move runs when the approvals are brought up to date: a leave recorded or confirmed with today's or an earlier date
// (record_owner_leave), an owner check that finds someone disabled, deleted or past a confirmed leave date, the daily
// due-state refresh and its "Run it now", and the approval runner's claim refresh. A request's own answer moves nothing
// else.
public sealed partial class EngineRuntime
{
    // The operation of the Audit Entry of one move.
    public const string ApprovalMovedOperation = "approval-moved";

    // The Principal Reference facts of one person, read once per call (O05 matched on the Entra object ID, ignoring case).
    // A person the directory holds no reference for can act.
    private static Core.Operations.PrincipalFacts PrincipalFactsOf(RuntimeCall call, string principalId)
    {
        if (call.PrincipalFacts.TryGetValue(principalId, out Core.Operations.PrincipalFacts? known))
        {
            return known;
        }

        StoredRow? row = call.Tx.Query(RowQuery.For("principal-reference").Where("entraObjectId", principalId)).FirstOrDefault()
            ?? call.Tx.Query(RowQuery.For("principal-reference").Where("entraObjectId", principalId.ToLowerInvariant())).FirstOrDefault()
            ?? call.Tx.Query(RowQuery.For("principal-reference").Where("entraObjectId", principalId.ToUpperInvariant())).FirstOrDefault();
        Core.Operations.PrincipalFacts facts = Core.Operations.PrincipalFacts.FromRow(principalId, row?.Columns);
        call.PrincipalFacts[principalId] = facts;
        return facts;
    }

    private static bool CanAct(RuntimeCall call, string principalId)
    {
        return PrincipalFactsOf(call, principalId).CanAct(Day(call));
    }

    internal static bool CanActIn(RuntimeCall call, string principalId)
    {
        return CanAct(call, principalId);
    }

    private static string Day(RuntimeCall call)
    {
        return call.AsOfUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static string MoveKey(string requirementKey, bool consultation)
    {
        return (consultation ? "consultation|" : "requirement|") + requirementKey;
    }

    // Who a new request asks (O10 Asked Principals Json): the person by name; for an owner role, its main holders on the
    // decision's application who can act, else its deputies who can act; nobody for a product role.
    private static IReadOnlyList<string> AskedFor(RuntimeCall call, string decisionId, AskTarget ask)
    {
        if (ask.PrincipalId != null)
        {
            return new[] { ask.PrincipalId };
        }

        if (ask.OwnerRoleKey == null || ask.RoleKey != null)
        {
            return Array.Empty<string>();
        }

        StoredRow? decision = call.Tx.Get("decision", decisionId);
        string? appId = decision == null ? null : decision.Text("subjectApplication") ?? ApplicationOfDecision(call, decision);
        if (appId == null)
        {
            return Array.Empty<string>();
        }

        IReadOnlyList<StoredRow> owners = DecisionScope.CurrentOwners(call.Tx.Query(RowQuery.For("owner-assignment").Where("businessApplication", appId)), call.AsOfUtc);
        return ActingOf(call, owners, ask.OwnerRoleKey);
    }

    // The main holders of the owner role who can act, else its deputies who can act, in ID order.
    private static IReadOnlyList<string> ActingOf(RuntimeCall call, IReadOnlyList<StoredRow> owners, string ownerRoleKey)
    {
        IReadOnlyList<string> Of(bool deputy) => owners
            .Where(o => string.Equals(o.Text("ownerRole"), ownerRoleKey, StringComparison.Ordinal) && o.Flag("isDeputy") == deputy && o.Text("principal") != null)
            .Select(o => o.Text("principal")!)
            .Where(p => CanAct(call, p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        IReadOnlyList<string> main = Of(false);
        return main.Count > 0 ? main : Of(true);
    }

    // Who a stored request asked: its Asked Principals Json; for a request an earlier build made, the person it names, else
    // today's main holders of its owner role, else their deputies. Nobody for a product role request.
    private static IReadOnlyList<string> AskedOf(DecisionScope scope, StoredRow record)
    {
        JsonTreeNode? stored = record.Column("askedPrincipalsJson");
        if (stored != null && stored.Kind == JsonTreeKind.Array)
        {
            return stored.Items.Where(i => i.Kind == JsonTreeKind.String && i.GetString().Length > 0).Select(i => i.GetString()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        if (record.Text("askedPrincipal") is string named)
        {
            return new[] { named };
        }

        string? ownerRole = record.Text("requiredOwnerRole");
        if (ownerRole == null || record.Text("requiredRole") != null)
        {
            return Array.Empty<string>();
        }

        IReadOnlyList<string> Of(bool deputy) => scope.Owners
            .Where(o => string.Equals(o.Text("ownerRole"), ownerRole, StringComparison.Ordinal) && o.Flag("isDeputy") == deputy && o.Text("principal") != null)
            .Select(o => o.Text("principal")!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        IReadOnlyList<string> main = Of(false);
        return main.Count > 0 ? main : Of(true);
    }

    // A consent is personal: the named business owner's consent on an intake, and a proposed owner's (document 23, P08
    // steps 4 and 6). It is never moved.
    private static bool IsConsent(StoredRow record, JsonTreeNode? requirement)
    {
        return record.Text("approvalRule") == "intake-business-owner-consent" || (requirement != null && RuntimeJson.Flag(requirement, "approverProposedOwners"));
    }

    // The decision's pending requests that nobody they asked can answer now, and whether each can move (preview), or the
    // moves themselves: each moving request is canceled, and the recompute opens its replacement (a consultation is opened
    // again from OP-02, as "Ask again" does), each naming it as Moved From, with one Audit Entry per move. A decision that
    // is not proposed moves nothing.
    private IReadOnlyList<ApprovalMove> MoveUnanswerableRequests(RuntimeCall call, string decisionId, string trigger, bool preview, bool forNewOwner = false)
    {
        StoredRow? decision = call.Tx.Get("decision", decisionId);
        if (decision == null || decision.Text("statusMeaning") != "proposed")
        {
            return Array.Empty<ApprovalMove>();
        }

        List<StoredRow> pending = Records(call, decisionId).Where(r => r.Text("outcomeMeaning") == "pending").OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        if (pending.Count == 0)
        {
            return Array.Empty<ApprovalMove>();
        }

        DecisionScope scope = Scope(call, decisionId);
        var stuck = new List<(StoredRow Record, IReadOnlyList<string> Asked, bool ToNewOwner)>();
        foreach (StoredRow record in pending)
        {
            // A product role request is never moved (Entra decides who holds the role), unless it was handed to a person
            // (wave 9, W9-03-12): when that person can no longer act it goes back to the rules, role wide.
            bool handed = record.Text("reassignedFrom") != null;
            if ((record.Text("requiredRole") != null && !handed) || record.Text("approvalRule") == "intake-business-owner-consent")
            {
                continue;
            }

            IReadOnlyList<string> asked = AskedOf(scope, record);
            if (asked.Count > 0 && asked.All(p => !CanAct(call, p)))
            {
                stuck.Add((record, asked, false));
            }
            else if (forNewOwner && !handed && CoveredByDeputy(call, scope, record, asked))
            {
                // The new holder must be able to count on the request, or the move only takes it from a deputy who can
                // answer to a person who cannot (wave 8 security review S8-03, W8-06-7): it stays where it is, and says why.
                Reason? kept = NewHolderRefused(call, scope, record);
                if (kept == null)
                {
                    stuck.Add((record, asked, true));
                }
                else if (!preview)
                {
                    call.AddReasons(new[] { kept });
                    call.NewOwnerKept.Add(RuntimeJson.Object(
                        ("decisionId", JsonTreeNode.FromString(decisionId)),
                        ("approvalRecordId", JsonTreeNode.FromString(record.Id)),
                        ("requirementKey", RuntimeJson.OptionalText(record.Text("approvalRule") ?? record.Text("decisionRight"))),
                        ("askedNow", RuntimeJson.Strings(asked)),
                        ("why", JsonTreeNode.FromString(kept.Message))));
                }
            }
        }

        if (stuck.Count == 0)
        {
            return Array.Empty<ApprovalMove>();
        }

        // The requirement each stuck request answers, from OP-02 as the decision's stamped version resolves it now.
        EvaluationResult<JsonTreeNode?> required = RequiredApprovals(call, scope, StampedSnapshot(call, scope.Decision));
        JsonTreeNode op02 = required.Payload ?? RuntimeJson.Empty;
        var moves = new List<ApprovalMove>();
        var consultations = new List<(ApprovalMove Move, JsonTreeNode Requirement, AskTarget Target)>();
        var toNewOwner = new HashSet<string>(StringComparer.Ordinal);
        foreach ((StoredRow record, IReadOnlyList<string> asked, bool newOwner) in stuck)
        {
            string key = record.Text("approvalRule") ?? record.Text("decisionRight") ?? string.Empty;
            bool consultation = record.Flag("isConsultation");
            JsonTreeNode? requirement = Items(op02, consultation ? "consultations" : "requirements").FirstOrDefault(r => RequirementKey(r) == key);
            if (requirement == null || IsConsent(record, requirement) || (newOwner && RuntimeJson.Text(requirement, "ownerSubject") == "touched-data-domains"))
            {
                continue;
            }

            AskTarget target = RuntimeJson.Text(requirement, "ownerSubject") == "touched-data-domains"
                ? new AskTarget(null, RuntimeJson.Text(requirement, "approverOwnerRoleKey") ?? EngineKeys.DataOwnerRole, TouchedOwners(scope, RuntimeJson.Text(requirement, "approverOwnerRoleKey") ?? EngineKeys.DataOwnerRole).FirstOrDefault(p => !asked.Contains(p, StringComparer.OrdinalIgnoreCase)))
                : AskOf(scope, requirement);
            IReadOnlyList<string> now = AskedFor(call, decisionId, target).Where(p => CanAct(call, p)).ToList();
            // A handed-off product role request goes back to the role as the rules ask it, which names nobody (W9-03-12).
            bool roleWide = record.Text("reassignedFrom") != null && record.Text("requiredRole") != null;
            bool moves1 = roleWide || (now.Count > 0 && now.Any(p => !asked.Contains(p, StringComparer.OrdinalIgnoreCase)));
            var move = new ApprovalMove(decisionId, record.Id, key, moves1, newOwner ? asked.Where(p => !CanAct(call, p)).ToList() : asked, now);
            if (newOwner && moves1)
            {
                toNewOwner.Add(record.Id);
            }

            moves.Add(move);
            if (!moves1)
            {
                call.AddReasons(new[] { new Reason(ReasonCodes.ApprovalNoOneElseToAsk, ReasonSeverity.Warning, "Nobody who was asked can answer this request, and nobody else can either, so it stays open. Propose a successor.", "Approval Record", record.Id) });
                continue;
            }

            if (preview)
            {
                continue;
            }

            GuardedWrite(call, new WriteSpec("approval-record", WriteOperation.Update)
            {
                RowId = record.Id,
                After = RuntimeJson.Object(("outcome", JsonTreeNode.FromString(DefaultStatus(call.Snapshot, "approval-record", "cancelled")))),
                Nested = true,
            });

            if (consultation)
            {
                consultations.Add((move, requirement, target));
            }
            else if (!newOwner)
            {
                string moveKey = MoveKey(key, false);
                if (!call.MovedFrom.TryGetValue(moveKey, out Queue<string>? queue))
                {
                    queue = new Queue<string>();
                    call.MovedFrom[moveKey] = queue;
                }

                queue.Enqueue(record.Id);
            }
        }

        if (preview || moves.All(m => !m.Moved))
        {
            return moves;
        }

        int before = call.Writes.Count;
        string pendingStatus = DefaultStatus(call.Snapshot, "approval-record", "pending");
        foreach ((ApprovalMove move, JsonTreeNode requirement, AskTarget target) in consultations)
        {
            string moveKey = MoveKey(move.RequirementKey, true);
            call.MovedFrom[moveKey] = new Queue<string>(new[] { move.ApprovalRecordId });
            OpenApprovalRecord(call, decisionId, requirement, target, pendingStatus, null);
        }

        // The recompute opens what the counting requirements still need, as after an expired request: the replacement of
        // each canceled request, asked as a first request is. A cancel is never a rejection, so the decision stays proposed.
        RecomputeApprovals(call, decisionId);
        call.MovedFrom.Clear();

        List<StoredRow> opened = call.Writes.Skip(before)
            .Where(w => w.Entity == "approval-record" && w.Operation == WriteOperation.Create)
            .Select(w => call.Tx.Get("approval-record", w.RowId))
            .Where(r => r != null)
            .Select(r => r!)
            .ToList();
        foreach (ApprovalMove move in moves.Where(m => m.Moved))
        {
            // A request moved to the role's new holder (W8-06-1) is asked again from the start, not as a request nobody can
            // answer: its replacement names no Moved From, and is the record the recompute opened for the same requirement.
            bool newOwner = toNewOwner.Contains(move.ApprovalRecordId);
            move.NewRecordIds = newOwner
                ? opened.Where(r => r.Text("movedFrom") == null && (r.Text("approvalRule") ?? r.Text("decisionRight")) == move.RequirementKey).Select(r => r.Id).ToList()
                : opened.Where(r => string.Equals(r.Text("movedFrom"), move.ApprovalRecordId, StringComparison.OrdinalIgnoreCase)).Select(r => r.Id).ToList();
            WriteAudit(call, call.Snapshot, "Approval Record", move.ApprovalRecordId, ApprovalMovedOperation, RuntimeJson.Object(
                ("decisionId", JsonTreeNode.FromString(decisionId)),
                ("requirementKey", JsonTreeNode.FromString(move.RequirementKey)),
                ("canceledRecordId", JsonTreeNode.FromString(move.ApprovalRecordId)),
                ("newRecordIds", RuntimeJson.Strings(move.NewRecordIds)),
                ("cannotAct", RuntimeJson.Strings(move.CannotAct)),
                ("askedNow", RuntimeJson.Strings(move.AskedNow)),
                ("trigger", JsonTreeNode.FromString(trigger))), ApprovalMovedKeyPrefix + move.ApprovalRecordId, null);
            call.AddReasons(new[] { new Reason(ReasonCodes.ApprovalMoved, ReasonSeverity.Info, newOwner
                ? "The owner role this request asks has a new holder who can answer it, so the engine canceled the request its deputy covered and asked the new holder."
                : "Nobody who was asked can answer this request any more, so the engine canceled it and asked someone who can.", "Approval Record", move.ApprovalRecordId) });
        }

        return moves;
    }

    // True when a pending request asked through an owner role waits on the role's deputies (or on people who cannot act),
    // while a main holder who can act now holds the role and was not asked (W8-06-1): the deputy covered for a holder who
    // could not act, and the successor took the role. Never a request that names its person, a consultation, a consent or
    // a product role request.
    private static bool CoveredByDeputy(RuntimeCall call, DecisionScope scope, StoredRow record, IReadOnlyList<string> asked)
    {
        string? role = record.Text("requiredOwnerRole");
        if (role == null || asked.Count == 0 || record.Text("askedPrincipal") != null || record.Flag("isConsultation"))
        {
            return false;
        }

        IEnumerable<StoredRow> holders = scope.Owners.Where(o => string.Equals(o.Text("ownerRole"), role, StringComparison.Ordinal) && o.Text("principal") != null);
        var deputies = new HashSet<string>(holders.Where(o => o.Flag("isDeputy")).Select(o => o.Text("principal")!), StringComparer.OrdinalIgnoreCase);
        List<string> mains = holders.Where(o => !o.Flag("isDeputy")).Select(o => o.Text("principal")!).Where(p => CanAct(call, p)).ToList();
        return mains.Count > 0
            && !asked.Any(p => mains.Contains(p, StringComparer.OrdinalIgnoreCase))
            && asked.Any(deputies.Contains)
            && asked.All(p => deputies.Contains(p) || !CanAct(call, p));
    }

    // The reason a request the role's deputy covered stays with the deputy (or the people it asks now) when the role has a
    // new holder, or null when it moves (wave 8 security review S8-03, W8-06-7). Each main holder who can act is judged by
    // the approval answer check (D-38), as if they answered it now: when the check would refuse every one of them (a
    // separation rule, such as no self-approval for the decision's proposer at tier 3, or an approval they already gave
    // under the requirement), the move would only stall the request, so it is not made.
    private Reason? NewHolderRefused(RuntimeCall call, DecisionScope scope, StoredRow record)
    {
        string role = record.Text("requiredOwnerRole")!;
        List<string> mains = scope.Owners
            .Where(o => string.Equals(o.Text("ownerRole"), role, StringComparison.Ordinal) && o.Text("principal") != null && !o.Flag("isDeputy"))
            .Select(o => o.Text("principal")!)
            .Where(p => CanAct(call, p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        CompiledSnapshot stamped = StampedSnapshot(call, scope.Decision);
        EvaluationContext context = call.Context(stamped);
        Reason? refusal = null;
        foreach (string holder in mains)
        {
            var asHolder = new EvaluationContext(context.ConfigurationVersion, context.SnapshotHash, context.AsOfUtc,
                new ActorInfo(holder, PrincipalKind.User, ActorKindMeaning.Person), context.CorrelationId, context.ClientApp);
            EvaluationResult<ApprovalAnswerResult?> check = ApprovalAnswerOperation.Evaluate(stamped.Snapshot, asHolder,
                AnswerCheckInput(call, scope, record, holder, approve: true, hasReason: true, cannotAct: false));
            if (check.Outcome == ApprovalAnswerOperation.Allowed)
            {
                return null;
            }

            refusal ??= check.Reasons.FirstOrDefault(r => r.Severity == ReasonSeverity.Error) ?? check.Reasons.FirstOrDefault();
        }

        if (mains.Count == 0)
        {
            return null;
        }

        string why = refusal?.Code == ReasonCodes.ApprovalAnswerSeparation
            ? "the separation rule " + SeparationLabel(stamped, refusal.Ref) + " keeps the new holder from answering it"
            : "the approval answer check would refuse the new holder's answer (" + (refusal?.Code ?? "refused") + ")";
        return new Reason(ReasonCodes.ApprovalKeptWithDeputy, ReasonSeverity.Info,
            "The owner role this request asks has a new holder, but " + why + ", so the request stays with the deputy who covered it rather than moving to a person whose answer would not count.",
            "Approval Record", record.Id);
    }

    // A separation rule's label as a person reads it, else its key.
    private static string SeparationLabel(CompiledSnapshot stamped, string? key)
    {
        if (key != null
            && stamped.Snapshot.TryGetEntity("separation-rule", out Core.Snapshots.SnapshotEntity? rules)
            && rules.Rows.FirstOrDefault(r => r.KeyPath == key) is Core.Snapshots.SnapshotRow row
            && row.TryGetColumn("label", out JsonTreeNode? label)
            && label.Kind == JsonTreeKind.String)
        {
            return label.GetString();
        }

        return key ?? "of the decision";
    }

    // When an ownership decision of an application is accepted, the open approvals of the application's other proposed
    // decisions are brought up to date in the same call (W8-06-1): a request nobody it asked can answer moves, as in the
    // daily refresh, and a request the role's deputy covered moves to the role's new holder. Moves inside a move's own
    // recompute, or inside this step, start nothing more.
    private void MoveForNewOwners(RuntimeCall call, string applicationId, string ownershipDecisionId)
    {
        if (call.MovingForNewOwners || call.MovedFrom.Count > 0)
        {
            return;
        }

        call.MovingForNewOwners = true;
        try
        {
            List<string> decisions = call.Tx.Query(RowQuery.For("decision").Where("statusMeaning", "proposed").Where("subjectApplication", applicationId))
                .Select(d => d.Id)
                .Where(id => !string.Equals(id, ownershipDecisionId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            foreach (string decisionId in decisions)
            {
                call.NewOwnerMoves.AddRange(MoveUnanswerableRequests(call, decisionId, "owner-change-accepted", preview: false, forNewOwner: true).Where(m => m.Moved));
            }
        }
        finally
        {
            call.MovingForNewOwners = false;
        }
    }

    // The proposed decisions that hold a pending request, in ID order. With principals given, only those where a pending
    // request asks one of them (by name, through Asked Principals Json, or through an owner role they hold).
    private List<string> DecisionsWithPendingRequests(RuntimeCall call, IReadOnlyCollection<string>? principals)
    {
        FactSet facts = FactSet.Run(call.Tx, f => new[] { FactPlan.Of(FactQuery.Where("pending", RowQuery.For("approval-record").Where("outcomeMeaning", "pending"))) });
        call.FactRounds += facts.Rounds;
        List<string> ids = facts.All("pending").Select(r => r.Text("decision")).Where(d => d != null).Select(d => d!).Distinct(StringComparer.Ordinal).OrderBy(d => d, StringComparer.Ordinal).ToList();
        if (principals == null)
        {
            return ids;
        }

        var wanted = new HashSet<string>(principals, StringComparer.OrdinalIgnoreCase);
        return ids.Where(id =>
        {
            StoredRow? decision = call.Tx.Get("decision", id);
            if (decision?.Text("statusMeaning") != "proposed")
            {
                return false;
            }

            DecisionScope scope = Scope(call, id);
            return facts.All("pending").Where(r => r.Text("decision") == id).Any(r => AskedOf(scope, r).Any(wanted.Contains));
        }).ToList();
    }

    // The moves for the decisions given, each judged and written in the call (or only judged, for a check).
    internal IReadOnlyList<ApprovalMove> ComposedMoveOpenApprovals(RuntimeCall call, IReadOnlyCollection<string>? principals, string trigger, bool preview)
    {
        var moves = new List<ApprovalMove>();
        foreach (string decisionId in DecisionsWithPendingRequests(call, principals))
        {
            moves.AddRange(MoveUnanswerableRequests(call, decisionId, trigger, preview));
        }

        return moves;
    }

    // True when somebody in the directory cannot act today: the cheap test before the moves are judged decision by decision.
    private static bool AnyoneCannotAct(RuntimeCall call)
    {
        string day = Day(call);
        return call.Tx.Query(RowQuery.For("principal-reference"))
            .Any(r => r.Text("entraObjectId") is string id && Core.Operations.PrincipalFacts.FromRow(id, r.Columns).CannotAct(day));
    }

    // True when a decision holds a pending request that nobody it asked can answer and someone else can (a read).
    private bool NeedsMove(RuntimeCall call, string decisionId)
    {
        int mark = call.Reasons.Count;
        try
        {
            return MoveUnanswerableRequests(call, decisionId, "check", preview: true).Any(m => m.Moved);
        }
        catch (CallFailure)
        {
            return false;
        }
        finally
        {
            if (call.Reasons.Count > mark)
            {
                call.Reasons.RemoveRange(mark, call.Reasons.Count - mark);
            }
        }
    }
}
