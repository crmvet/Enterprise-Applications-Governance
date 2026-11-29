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
    private IReadOnlyList<ApprovalMove> MoveUnanswerableRequests(RuntimeCall call, string decisionId, string trigger, bool preview)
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
        var stuck = new List<(StoredRow Record, IReadOnlyList<string> Asked)>();
        foreach (StoredRow record in pending)
        {
            if (record.Text("requiredRole") != null || record.Text("approvalRule") == "intake-business-owner-consent")
            {
                continue;
            }

            IReadOnlyList<string> asked = AskedOf(scope, record);
            if (asked.Count > 0 && asked.All(p => !CanAct(call, p)))
            {
                stuck.Add((record, asked));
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
        foreach ((StoredRow record, IReadOnlyList<string> asked) in stuck)
        {
            string key = record.Text("approvalRule") ?? record.Text("decisionRight") ?? string.Empty;
            bool consultation = record.Flag("isConsultation");
            JsonTreeNode? requirement = Items(op02, consultation ? "consultations" : "requirements").FirstOrDefault(r => RequirementKey(r) == key);
            if (requirement == null || IsConsent(record, requirement))
            {
                continue;
            }

            AskTarget target = RuntimeJson.Text(requirement, "ownerSubject") == "touched-data-domains"
                ? new AskTarget(null, RuntimeJson.Text(requirement, "approverOwnerRoleKey") ?? EngineKeys.DataOwnerRole, TouchedOwners(scope, RuntimeJson.Text(requirement, "approverOwnerRoleKey") ?? EngineKeys.DataOwnerRole).FirstOrDefault(p => !asked.Contains(p, StringComparer.OrdinalIgnoreCase)))
                : AskOf(scope, requirement);
            IReadOnlyList<string> now = AskedFor(call, decisionId, target).Where(p => CanAct(call, p)).ToList();
            bool moves1 = now.Count > 0 && now.Any(p => !asked.Contains(p, StringComparer.OrdinalIgnoreCase));
            var move = new ApprovalMove(decisionId, record.Id, key, moves1, asked, now);
            moves.Add(move);
            if (!moves1)
            {
                call.AddReasons(new[] { new Reason(ReasonCodes.ApprovalNoOneElseToAsk, ReasonSeverity.Warning, "Nobody approval request " + record.Id + " asked can answer it, and nobody else can either, so it stays open. Propose a successor.", "Approval Record", record.Id) });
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
            else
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
            move.NewRecordIds = opened.Where(r => string.Equals(r.Text("movedFrom"), move.ApprovalRecordId, StringComparison.OrdinalIgnoreCase)).Select(r => r.Id).ToList();
            WriteAudit(call, call.Snapshot, "Approval Record", move.ApprovalRecordId, ApprovalMovedOperation, RuntimeJson.Object(
                ("decisionId", JsonTreeNode.FromString(decisionId)),
                ("requirementKey", JsonTreeNode.FromString(move.RequirementKey)),
                ("canceledRecordId", JsonTreeNode.FromString(move.ApprovalRecordId)),
                ("newRecordIds", RuntimeJson.Strings(move.NewRecordIds)),
                ("cannotAct", RuntimeJson.Strings(move.CannotAct)),
                ("askedNow", RuntimeJson.Strings(move.AskedNow)),
                ("trigger", JsonTreeNode.FromString(trigger))), ApprovalMovedKeyPrefix + move.ApprovalRecordId, null);
            call.AddReasons(new[] { new Reason(ReasonCodes.ApprovalMoved, ReasonSeverity.Info, "Nobody approval request " + move.ApprovalRecordId + " asked can answer it any more, so the engine canceled it and asked someone who can.", "Approval Record", move.ApprovalRecordId) });
        }

        return moves;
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
