using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;

namespace Product.Mcp.Core.Backend.InProcess;

// Tools 100 to 102 (document 24, B24-22): keeping approval requests alive.
// - 100 renew_approval_request: "Ask again" on an expired request, or one in the last 48 hours of its time. The proposer of
//   the decision or a platform admin, as a person in the web app; the engine's own writes (ComposedCall.RenewApprovalRequest).
//   An older request that was asked again already is refused (approval.already-renewed), naming the newer request.
// - 101 retry_approval_card: the platform admin sends a stuck approval card again, from the Admin page: a failed outbox row,
//   or one sent more than two days ago with no answer, goes back to pending, and the call's Audit Entry records it.
// - 106 reassign_approval_request (wave 9, W9-03): hand a pending request to another holder of the same role who may
//   answer it; it changes who is asked, never who may answer. A person, in the web app; the engine checks it.
// - 102 get_demo_freshness: on a demo install, which of the story's approval requests expired or expire soon, so the Demo
//   guide can say "run demo refresh" before a demo meets an expired request.
internal static partial class ToolHandlers
{
    // The Demo guide's default look ahead: the demo kit's refresh renews what lapses within two days.
    private const int DemoFreshnessHours = 48;

    // The reason code of the refusal of "Ask again" on an older request that was asked again already.
    internal const string ApprovalAlreadyRenewed = "approval.already-renewed";

    // ---- 100. renew_approval_request ----

    private static JsonTreeNode RenewApprovalRequest(ToolScope s)
    {
        string id = s.RequireText("approvalRecordId");
        StoredRow record = s.RequireRow("approval-record", id, "approvalRecordId");
        StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;
        if (decision == null || HidesIntake(s, decision))
        {
            throw s.NotFound("Approval Record", id, "approvalRecordId");
        }

        JsonTreeNode payload = s.Call.RenewApprovalRequest(id);
        bool renewed = Js.Flag(payload, "renewed") == true;
        IReadOnlyList<string> opened = Js.Strings(payload, "openedRecordIds");
        StoredRow? open = opened.Count == 0 ? null : s.Rows.Get("approval-record", opened[0]);
        StoredRow decided = s.Rows.Get("decision", decision.Id) ?? decision;
        string number = decided.Text("recordNumber") ?? decided.Id;
        string who = open == null ? "the same role" : AskedWords(s, open);
        DateTime? expiresOn = Js.ParseMoment(open?.Text("expiresOn"));
        // How long the request runs, never its UTC date: a date in words would be tomorrow's for a person in New York after
        // 7 pm (wave 4b QA walk). The request in data carries the moment, which a page shows in the person's own zone.
        string until = expiresOn.HasValue ? ExpiresIn(expiresOn.Value - s.Now) : string.Empty;
        if (!renewed)
        {
            // An older request that was asked again already, by a person or by the daily refresh, is refused and names the
            // newer request, which is the one to answer (document 24, B24-26). The engine wrote nothing.
            string newer = open?.Id ?? (opened.Count == 0 ? "a newer request" : opened[0]);
            throw s.Call.Fail(
                OperationOutcomes.Refused,
                ApprovalAlreadyRenewed,
                "Approval request " + id + " of decision " + number + " was asked again already, as request " + newer + ". That request asks " + who
                    + (until.Length == 0 ? " and does not expire." : " and expires " + until + ".") + " Answer that one, or ask that one again when its time runs short. Nothing changed.",
                "Approval Record",
                newer);
        }
        JsonTreeNode data = Js.Obj(
            ("approvalRecordId", JsonTreeNode.FromString(id)),
            ("renewed", JsonTreeNode.FromBoolean(renewed)),
            ("previousOutcome", Js.Str(Js.Text(payload, "previousOutcome"))),
            ("decision", Js.Obj(
                ("decisionId", JsonTreeNode.FromString(decided.Id)),
                ("recordNumber", Js.Str(decided.Text("recordNumber"))),
                ("statement", JsonTreeNode.FromString(decided.Text("statement") ?? string.Empty)),
                ("decisionType", s.LabelledKey("decision-type", decided.Text("decisionType") ?? "unknown")),
                ("status", s.StatusValue(decided)),
                ("recordUrl", JsonTreeNode.FromString(s.RecordUrl("decision", decided.Id))))),
            ("request", open == null ? JsonTreeNode.Null : RequestItem(s, open)),
            ("openedRecordIds", Js.Strs(s.Call.IsDryRun ? Array.Empty<string>() : opened)),
            ("status", open == null ? JsonTreeNode.Null : s.StatusValue(open, "outcome", "outcomeMeaning")),
            ("performedBy", s.CallerPerformedBy()),
            ("dryRun", JsonTreeNode.FromBoolean(s.Call.IsDryRun)));
        string summary = s.Call.IsDryRun
                ? "A dry run: decision " + number + " would ask " + who + " again. Nothing was written."
                : "Decision " + number + " asks " + who + " again." + (until.Length == 0 ? " The request does not expire." : " The new request expires " + until + ".");
        return s.Answer(data, summary, s.RecordUrl("decision", decided.Id));
    }

    // "in 2 days", "in 5 hours": the time left, in the words of any time zone.
    private static string ExpiresIn(TimeSpan left)
    {
        double hours = Math.Max(0, left.TotalHours);
        if (hours < 24)
        {
            int h = Math.Max(1, (int)Math.Round(hours));
            return "in " + h + (h == 1 ? " hour" : " hours");
        }

        int days = (int)Math.Round(hours / 24);
        return "in " + days + (days == 1 ? " day" : " days");
    }

    // One approval request: who it asks and its times.
    private static JsonTreeNode RequestItem(ToolScope s, StoredRow request)
    {
        return Js.Obj(
            ("approvalRecordId", JsonTreeNode.FromString(request.Id)),
            ("askedRole", request.Text("requiredRole") is string role ? s.LabelledKey("role", role) : JsonTreeNode.Null),
            ("askedOwnerRole", request.Text("requiredOwnerRole") is string ownerRole ? s.LabelledKey("owner-role", ownerRole) : JsonTreeNode.Null),
            ("askedPerson", s.PrincipalRef(request.Text("askedPrincipal"))),
            ("isConsultation", JsonTreeNode.FromBoolean(request.Flag("isConsultation"))),
            ("requestedOn", ToolScope.MomentOrNull(request.Text("requestedOn"))),
            ("expiresOn", ToolScope.MomentOrNull(request.Text("expiresOn"))));
    }

    // Who a request asks, in words: the person by name, else the role or owner role.
    private static string AskedWords(ToolScope s, StoredRow request)
    {
        if (request.Text("askedPrincipal") is string person)
        {
            return s.DisplayLabel(person);
        }

        return request.Text("requiredRole") is string role ? "the " + s.Label("role", role).ToLowerInvariant()
            : request.Text("requiredOwnerRole") is string owner ? "the " + s.Label("owner-role", owner).ToLowerInvariant()
            : "the same role";
    }

    // ---- 106. reassign_approval_request (wave 9, W9-03) ----

    // A person the request asks, the decision's proposer or a platform admin hands a pending request to another holder of
    // the same role who may answer it. It changes who is asked, never who may answer: the engine cancels the request and
    // opens a new one for the same requirement and Expires On, asking that one person (ComposedCall.ReassignApprovalRequest).
    // Served only on the person entry. With validateOnly and no toPrincipalId it lists who it may be handed to, each with
    // whether the engine would take them and why not.
    private static JsonTreeNode ReassignApprovalRequest(ToolScope s)
    {
        string id = s.RequireText("approvalRecordId");
        StoredRow record = s.RequireRow("approval-record", id, "approvalRecordId");
        StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;
        if (decision == null || HidesIntake(s, decision))
        {
            throw s.NotFound("Approval Record", id, "approvalRecordId");
        }

        string? to = s.Text("toPrincipalId");
        string reason = s.Text("reason") ?? string.Empty;
        string number = decision.Text("recordNumber") ?? decision.Id;
        string asked = AskedWords(s, record);
        DateTime? expiresOn = Js.ParseMoment(record.Text("expiresOn"));
        string until = expiresOn.HasValue ? ExpiresIn(expiresOn.Value - s.Now) : string.Empty;
        JsonTreeNode decisionJson = Js.Obj(
            ("decisionId", JsonTreeNode.FromString(decision.Id)),
            ("recordNumber", Js.Str(decision.Text("recordNumber"))),
            ("statement", JsonTreeNode.FromString(decision.Text("statement") ?? string.Empty)),
            ("decisionType", s.LabelledKey("decision-type", decision.Text("decisionType") ?? "unknown")),
            ("status", s.StatusValue(decision)),
            ("recordUrl", JsonTreeNode.FromString(s.RecordUrl("decision", decision.Id))));
        if (to == null)
        {
            if (!s.Call.IsDryRun)
            {
                throw s.Invalid("toPrincipalId", "Name the person to hand the request to, or ask with validateOnly for the people it may be handed to.");
            }

            if (s.Call.ReassignBlock(id) is (string code, string message))
            {
                throw s.Call.Fail(OperationOutcomes.Refused, code, message, "Approval Record", id);
            }

            List<JsonTreeNode> candidates = ReassignCandidates(s, record, decision);
            int may = candidates.Count(c => Js.Flag(c, "mayAnswer") == true);
            JsonTreeNode list = Js.Obj(
                ("request", Js.With(RequestItem(s, record), ("handedTo", JsonTreeNode.Null), ("handedBy", JsonTreeNode.Null), ("reason", JsonTreeNode.Null))),
                ("decision", decisionJson),
                ("canceledRecordId", JsonTreeNode.Null),
                ("expiresOn", ToolScope.MomentOrNull(record.Text("expiresOn"))),
                ("candidates", Arr(candidates)),
                ("performedBy", s.CallerPerformedBy()),
                ("dryRun", JsonTreeNode.True));
            return s.Answer(list, "A dry run: decision " + number + "'s request to " + asked + " may be handed to " + Count(may, "person", "people") + " of " + candidates.Count + " listed. Nothing was written.", s.RecordUrl("decision", decision.Id));
        }

        ReassignTarget target = TargetOf(s, to);
        JsonTreeNode payload = s.Call.ReassignApprovalRequest(id, target, reason, preview: s.Call.IsDryRun);
        string handedTo = s.DisplayLabel(to);
        string? newId = Js.Text(payload, "newRecordId");
        StoredRow? fresh = newId == null ? null : s.Rows.Get("approval-record", newId);
        JsonTreeNode request = Js.With(RequestItem(s, fresh ?? record),
            ("handedTo", s.PrincipalRef(to)),
            ("handedBy", s.PrincipalRef(s.PersonId)),
            ("reason", JsonTreeNode.FromString(reason.Trim())));
        JsonTreeNode data = Js.Obj(
            ("request", request),
            ("decision", decisionJson),
            ("canceledRecordId", s.Call.IsDryRun ? JsonTreeNode.Null : JsonTreeNode.FromString(id)),
            ("expiresOn", ToolScope.MomentOrNull(record.Text("expiresOn"))),
            ("candidates", JsonTreeNode.Null),
            ("performedBy", s.CallerPerformedBy()),
            ("dryRun", JsonTreeNode.FromBoolean(s.Call.IsDryRun)));
        string still = until.Length == 0 ? "It does not expire" : "It still expires " + until;
        string summary = s.Call.IsDryRun
            ? "A dry run: decision " + number + "'s request to " + asked + " would be handed to " + handedTo + ". " + still + "; anyone who holds the role may still answer. Nothing was written."
            : "Decision " + number + "'s request to " + asked + " is handed to " + handedTo + ". " + still + "; anyone who holds the role may still answer.";
        return s.Answer(data, summary, s.RecordUrl("decision", decision.Id));
    }

    // The product roles a person holds through the groups bound to them, as the install's directory reader answers (the
    // engine has no directory: critique fix 7). known is false when the install cannot read the directory. The object's
    // kind comes from the directory too (security review S9-02, W9-SEC-2): knownKind when the caller read it already (a
    // group member's kind), else KindOf.
    private static ReassignTarget TargetOf(ToolScope s, string principalId, string? knownKind = null)
    {
        IDirectoryReader? directory = s.Options.Directory;
        string? kind = knownKind ?? KindOf(s, principalId);
        var bindings = s.ActiveRows("role-group-binding")
            .Select(b => (Role: Js.Text(b.Columns, "roleKey"), Group: Js.Text(b.Columns, "entraGroupObjectId")))
            .Where(b => b.Role != null && b.Group != null)
            .ToList();
        if (directory == null || bindings.Count == 0)
        {
            return new ReassignTarget(principalId, Array.Empty<string>(), rolesKnown: directory != null, kind);
        }

        DirectoryAnswer<IReadOnlyList<string>> groups = directory.MemberGroups(s.Session.Caller, principalId, bindings.Select(b => b.Group!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), out _);
        if (!groups.Answered)
        {
            return new ReassignTarget(principalId, Array.Empty<string>(), rolesKnown: false, kind);
        }

        var held = new HashSet<string>(groups.Value, StringComparer.OrdinalIgnoreCase);
        return new ReassignTarget(principalId, bindings.Where(b => held.Contains(b.Group!)).Select(b => b.Role!), rolesKnown: true, kind);
    }

    // The directory's kind of an object (S9-02, W9-SEC-2): a stored reference that says it is not a user (a group, a service
    // principal or an agent, as its sign-in or the estate recorded it); else a group when the directory reads it as a group;
    // else a user when the directory reads a user account (enabled or disabled); else the stored reference's kind; else
    // null, which the engine refuses: an object nobody can say is a user is never handed a request, asked a fix or made a lead.
    internal static string? KindOf(ToolScope s, string principalId)
    {
        string? stored = s.Principal(principalId)?.Text("principalKind");
        if (stored != null && !string.Equals(stored, "user", StringComparison.Ordinal))
        {
            return stored;
        }

        if (s.Options.Directory is IDirectoryReader directory)
        {
            DirectoryAnswer<DirectoryObject?> group = directory.Group(s.Session.Caller, principalId);
            if (group.Answered && group.Value != null)
            {
                return "group";
            }

            DirectoryAnswer<DirectoryUserState> user = directory.UserState(s.Session.Caller, principalId);
            if (user.Answered && (user.Value.State == "enabled" || user.Value.State == "disabled"))
            {
                return "user";
            }
        }

        return stored;
    }

    // Who a request may be handed to (the dry run's list): for an owner role, its current holders and deputies on the
    // decision's application; for a product role, the people in the groups bound to it, as the directory reads them. Each
    // with whether the engine would take them now and, when not, why.
    private static List<JsonTreeNode> ReassignCandidates(ToolScope s, StoredRow record, StoredRow decision)
    {
        var people = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (record.Text("requiredOwnerRole") is string ownerRole && record.Text("requiredRole") == null)
        {
            string? appId = ApplicationOf(s, decision);
            if (appId != null)
            {
                foreach (StoredRow owner in s.CurrentOwners(appId).Where(o => o.Text("ownerRole") == ownerRole && o.Text("principal") != null))
                {
                    people[owner.Text("principal")!] = owner.Flag("isDeputy") ? "deputy" : "holder";
                }
            }
        }
        else if (record.Text("requiredRole") is string role && s.Options.Directory is IDirectoryReader directory)
        {
            foreach (SnapshotRow binding in s.ActiveRows("role-group-binding").Where(b => Js.Text(b.Columns, "roleKey") == role))
            {
                DirectoryAnswer<IReadOnlyList<DirectoryObject>> members = directory.GroupMembers(s.Session.Caller, Js.Text(binding.Columns, "entraGroupObjectId")!);
                if (!members.Answered)
                {
                    continue;
                }

                foreach (DirectoryObject member in members.Value.Where(m => m.PrincipalKind == "user"))
                {
                    people[member.ObjectId] = "holder";
                    kinds[member.ObjectId] = member.PrincipalKind;
                }
            }
        }

        // At most 40 candidates, as FixSuggestions lists (security review S9-08, W9-SEC-11): one dry run never reads the directory
        // for every member of a large group.
        var list = new List<JsonTreeNode>();
        foreach (KeyValuePair<string, string> person in people.Where(p => !Same(p.Key, s.PersonId)).OrderBy(p => s.DisplayLabel(p.Key), StringComparer.OrdinalIgnoreCase).Take(CandidateLimit))
        {
            (string Code, string Message)? block = s.Call.ReassignTargetBlock(record.Id, TargetOf(s, person.Key, kinds.TryGetValue(person.Key, out string? known) ? known : null));
            list.Add(Js.Obj(
                ("person", s.PrincipalRef(person.Key)),
                ("holds", JsonTreeNode.FromString(person.Value)),
                ("mayAnswer", JsonTreeNode.FromBoolean(block == null)),
                ("whyNot", block == null ? JsonTreeNode.Null : JsonTreeNode.FromString(block.Value.Message))));
        }

        return list;
    }

    // The most candidates a hand-off's dry run lists, and the most people a fix ask's dry run suggests.
    private const int CandidateLimit = 40;

    // ---- 101. retry_approval_card ----

    private static JsonTreeNode RetryApprovalCard(ToolScope s)
    {
        if (!s.HoldsRole("platform-admin"))
        {
            throw s.Refused(McpErrorCodes.NotAuthorized, "Only a platform admin sends an approval card again.");
        }

        IApprovalOutboxPort port = s.Options.ApprovalOutbox
            ?? throw s.Upstream("The approval outbox", "this host keeps no approval outbox, so there is no card to send again");
        string id = s.RequireText("approvalRecordId");
        StoredRow record = s.RequireRow("approval-record", id, "approvalRecordId");
        OutboxAttention row = port.Get(id) ?? throw s.NotFound("Approval card", id, "approvalRecordId");
        StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;

        // A request whose answer is in, or whose decision moved on, needs no card: the row closes instead.
        string? outcome = record.Text("outcomeMeaning");
        DateTime? expiresOn = Js.ParseMoment(record.Text("expiresOn"));
        string? settled = outcome is "approved" or "rejected" or "recommendation-only" ? "answered"
            : outcome == "expired" ? "expired"
            : outcome == "cancelled" ? "cancelled"
            : decision != null && decision.Text("statusMeaning") != "proposed" ? "cancelled"
            : expiresOn.HasValue && s.Now >= expiresOn.Value ? "expired"
            : null;
        bool closedRow = row.State is "answered" or "expired" or "cancelled";
        string action;
        string after;
        if (closedRow)
        {
            throw s.Invalid("approvalRecordId", "The card of approval request " + id + " is closed (" + CardStateWords(row.State) + "), so there is nothing to send again.");
        }

        // The outbox row changes only once the engine has committed the Audit Entry of who asked (security review,
        // wave 4: the port commits at once, so a later failed commit left a changed card with no record of the ask).
        // A row that changed in between is reported as a warning; the audit entry then records an ask that found it moved.
        DateTime now = s.Now;
        Product.Engine.Runtime.ComposedCall call = s.Call;
        if (settled != null)
        {
            action = "closed";
            after = settled;
            call.AfterCommit(() =>
            {
                if (!port.Settle(id, settled, now))
                {
                    call.Warn("outbox.row-changed", "The card of approval request " + id + " changed while it was being closed, so it was left as it is. Read the Admin page again.", "Approval Outbox", id);
                }
            });
        }
        else if (row.State == "failed" || (row.State == "sent" && s.Now - row.UpdatedOnUtc > port.LongSent))
        {
            action = "sent-again";
            after = "pending";
            call.AfterCommit(() =>
            {
                if (!port.Retry(id, now))
                {
                    call.Warn("outbox.row-changed", "The card of approval request " + id + " changed while it was being sent again, so it was left as it is. Read the Admin page again.", "Approval Outbox", id);
                }
            });
        }
        else
        {
            throw s.Invalid("approvalRecordId", "The card of approval request " + id + " is " + CardStateWords(row.State) + ". Only a card that failed, or one sent more than " + (int)port.LongSent.TotalDays + " days ago with no answer, is sent again.");
        }

        s.Call.RecordHostChange("approval-outbox", id, after);
        JsonTreeNode data = Js.Obj(
            ("approvalRecordId", JsonTreeNode.FromString(id)),
            ("decision", decision == null ? JsonTreeNode.Null : Js.Obj(
                ("decisionId", JsonTreeNode.FromString(decision.Id)),
                ("recordNumber", Js.Str(decision.Text("recordNumber"))),
                ("statement", JsonTreeNode.FromString(decision.Text("statement") ?? string.Empty)),
                ("recordUrl", JsonTreeNode.FromString(s.RecordUrl("decision", decision.Id))))),
            ("action", JsonTreeNode.FromString(action)),
            ("stateBefore", JsonTreeNode.FromString(row.State)),
            ("stateAfter", JsonTreeNode.FromString(after)),
            ("attemptsBefore", JsonTreeNode.FromInt64(row.Attempts)),
            ("performedBy", s.CallerPerformedBy()),
            ("dryRun", JsonTreeNode.FromBoolean(s.Call.IsDryRun)));
        string head = s.Call.IsDryRun ? "A dry run: nothing changed. " : string.Empty;
        string summary = head + (action == "closed"
            ? "The request needs no card any more (" + CardStateWords(after) + "), so its outbox row is closed."
            : "The card goes back to the approval runner, which sends it again on its next pull. The audit trail records who asked.");
        return s.Answer(data, summary, decision == null ? null : s.RecordUrl("decision", decision.Id));
    }

    private static string CardStateWords(string state)
    {
        return state switch
        {
            "pending" => "waiting for the approval runner",
            "claimed" => "being sent now",
            "sent" => "sent and waiting for its answer",
            "answered" => "answered",
            "expired" => "expired",
            "cancelled" => "canceled",
            "failed" => "failed",
            _ => state,
        };
    }

    // ---- 102. get_demo_freshness ----

    private static JsonTreeNode GetDemoFreshness(ToolScope s)
    {
        HostFacts? host = s.Options.HostFacts?.Invoke();
        bool demo = host != null && host.HoldsDemoEstate && (host.IsDemo || string.Equals(host.EnvironmentName, "Development", StringComparison.OrdinalIgnoreCase));
        if (!demo)
        {
            // Outside a demo install the read does not exist, as the approval runner's routes answer when they are off.
            throw s.Refused(McpErrorCodes.NotFound, "get_demo_freshness is served only on a demo install: the Demo environment, or a local run that holds the demo estate.");
        }

        int hours = (int)(Js.Number(s.Args, "withinHours") ?? DemoFreshnessHours);
        DateTime horizon = s.Now.AddHours(hours);
        List<StoredRow> requests = s.Query("approval-record").Where(r => r.Text("outcomeMeaning") is "pending" or "expired").ToList();
        var decisions = new Dictionary<string, StoredRow?>(StringComparer.OrdinalIgnoreCase);
        StoredRow? DecisionOf(StoredRow r)
        {
            string id = r.Text("decision") ?? string.Empty;
            if (!decisions.TryGetValue(id, out StoredRow? d))
            {
                decisions[id] = d = s.Rows.Get("decision", id);
            }

            return d;
        }

        var items = new List<(DateTime Expires, JsonTreeNode Item)>();
        int expired = 0;
        int soon = 0;
        foreach (StoredRow request in requests)
        {
            StoredRow? decision = DecisionOf(request);
            DateTime? expiresOn = Js.ParseMoment(request.Text("expiresOn"));
            if (decision == null || decision.Text("statusMeaning") != "proposed" || HidesIntake(s, decision) || !expiresOn.HasValue)
            {
                continue;
            }

            bool lapsed = request.Text("outcomeMeaning") == "expired" || s.Now >= expiresOn.Value;
            if (lapsed && requests.Any(r => r.Id != request.Id && Js.ParseMoment(r.Text("expiresOn")) is DateTime e && e > expiresOn.Value
                && Same(r.Text("decision"), request.Text("decision")) && SameAsk(r, request)))
            {
                // Asked again already (the daily refresh's restart, or a person's): the newest request of the ask stands
                // for it, so an ask asked again whose new request lapsed too is listed once (QA, fix round 1: 19 counted
                // for 18 asks, and refresh printed one ask twice).
                continue;
            }

            if (!lapsed && expiresOn.Value > horizon)
            {
                continue;
            }

            if (lapsed)
            {
                expired++;
            }
            else
            {
                soon++;
            }

            string? appId = ApplicationOf(s, decision);
            items.Add((expiresOn.Value, Js.Obj(
                ("approvalRecordId", JsonTreeNode.FromString(request.Id)),
                ("state", JsonTreeNode.FromString(lapsed ? "expired" : "expires-soon")),
                ("hoursLeft", JsonTreeNode.FromInt64((long)Math.Floor((expiresOn.Value - s.Now).TotalHours))),
                ("decision", Js.Obj(
                    ("decisionId", JsonTreeNode.FromString(decision.Id)),
                    ("recordNumber", Js.Str(decision.Text("recordNumber"))),
                    ("statement", JsonTreeNode.FromString(decision.Text("statement") ?? string.Empty)),
                    ("decisionType", s.LabelledKey("decision-type", decision.Text("decisionType") ?? "unknown")),
                    ("recordUrl", JsonTreeNode.FromString(s.RecordUrl("decision", decision.Id))))),
                ("application", appId != null && s.Rows.Get("business-application", appId) is StoredRow app
                    ? Js.Obj(("businessApplicationId", JsonTreeNode.FromString(app.Id)), ("name", JsonTreeNode.FromString(AppName(app))))
                    : JsonTreeNode.Null),
                ("request", RequestItem(s, request)))));
        }

        JsonTreeNode data = Js.Obj(
            ("withinHours", JsonTreeNode.FromInt64(hours)),
            ("counts", Js.Obj(("expired", JsonTreeNode.FromInt64(expired)), ("expiresSoon", JsonTreeNode.FromInt64(soon)))),
            ("needsRefresh", JsonTreeNode.FromBoolean(expired + soon > 0)),
            ("items", Arr(items.OrderBy(i => i.Expires).Select(i => i.Item))),
            ("refreshWith", JsonTreeNode.FromString("demo refresh")),
            ("renewTool", JsonTreeNode.FromString("renew_approval_request")));
        string summary = expired + soon == 0
            ? "Every story approval request has more than " + hours + " hours left. The demo is fresh."
            : Count(expired, "story request has expired", "story requests have expired") + " and " + Count(soon, "expires", "expire") + " within " + hours + " hours. Run demo refresh before the demo.";
        return s.Answer(data, summary);
    }

    // The same ask: rule or decision right, consultation flag, role and owner role (an empty value matches an empty one).
    private static bool SameAsk(StoredRow a, StoredRow b)
    {
        static bool Equal(string? x, string? y) => string.Equals(x ?? string.Empty, y ?? string.Empty, StringComparison.Ordinal);
        return Equal(a.Text("approvalRule"), b.Text("approvalRule")) && Equal(a.Text("decisionRight"), b.Text("decisionRight"))
            && a.Flag("isConsultation") == b.Flag("isConsultation")
            && Equal(a.Text("requiredRole"), b.Text("requiredRole")) && Equal(a.Text("requiredOwnerRole"), b.Text("requiredOwnerRole"));
    }
}
