using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Policy;

namespace Product.Mcp.Core.Backend.InProcess;

// Tools 107 to 109 (wave 9, W9-04; gap G-2): asking a named person to fix one health board item.
// - 107 ask_for_fix: a platform admin, a PMO, the item's portfolio's accountable person or the lead of the team that holds
//   its application asks a person who can fix it. Served only on the person entry. The board's own item builder judges
//   that the item stands; the fix tool's policy, the application's owners and the portfolio path say who can fix it.
// - 108 answer_fix_request: the asked person answers done or declined (a decline needs a note); the asker or a platform
//   admin withdraws it. Served only on the person entry.
// - 109 list_fix_requests: every role, AI clients may read. The record keeps keys, never words about the item: each
//   reader's label is computed when read by the board's builder, so the board's read rules hold (W9-04-2).
// A fix request never changes the item: only the existing write tools do, and the engine checks them as it always does.
internal static partial class ToolHandlers
{
    private static readonly string[] OwnerRelations = { "owner-of-application", "technical-owner-of-application", "owner-of-subject-application" };

    // ---- 107. ask_for_fix ----

    private static JsonTreeNode AskForFix(ToolScope s)
    {
        string signal = s.RequireText("signal");
        string itemEntity = s.RequireText("itemEntity");
        string itemId = s.RequireText("itemId");
        if (HealthSpecs.All(h => h.Key != signal))
        {
            throw s.Invalid("signal", "signal \"" + signal + "\" is not one of: " + string.Join(", ", HealthSpecs.Select(h => h.Key)) + ".");
        }

        (HealthWorld hw, List<HealthRowSpec> rows, _) = HealthBoard(s);
        HealthItem? item = hw.Items[signal].FirstOrDefault(i => i.Entity == itemEntity && i.Id == itemId);
        if (item != null && item.Hidden)
        {
            throw s.NotFound("Health item", itemId, "itemId");
        }

        string? basis = AskerBasis(s, hw, rows, item?.AppId);
        string? person = s.Text("askedPrincipalId");
        string subject = item == null ? "this item" : FixSubjectWords(s, item);
        if (person == null)
        {
            if (!s.Call.IsDryRun)
            {
                throw s.Invalid("askedPrincipalId", "Name the person to ask, or ask with validateOnly for the people who can fix it.");
            }

            if (basis == null)
            {
                throw s.Call.Fail(Engine.Core.Operations.OperationOutcomes.Refused, Engine.Core.Reasons.ReasonCodes.FixAskNotAllowed, "Only a platform admin or a PMO, the accountable person of the item's portfolio, or the lead of the team that holds its application asks someone to fix it.", "Fix Request", null);
            }

            if (item == null)
            {
                throw s.Call.Fail(Engine.Core.Operations.OperationOutcomes.Refused, Engine.Core.Reasons.ReasonCodes.FixItemNotOpen, "The health board does not list this item now, so there is nothing to ask a fix for.", "Fix Request", itemId);
            }

            List<JsonTreeNode> suggested = FixSuggestions(s, hw, item);
            JsonTreeNode list = Js.Obj(
                ("fixRequest", JsonTreeNode.Null),
                ("item", FixItemJson(s, item, signal)),
                ("suggested", Arr(suggested)),
                ("directoryRead", JsonTreeNode.FromBoolean(s.Options.Directory != null)),
                ("performedBy", s.CallerPerformedBy()),
                ("dryRun", JsonTreeNode.True));
            int can = suggested.Count(x => Js.Flag(x, "canBeAsked") == true);
            return s.Answer(list, "A dry run: " + Count(can, "person", "people") + " of " + suggested.Count + " suggested can be asked to fix " + subject + ". Nothing was written.");
        }

        ReassignTarget target = TargetOf(s, person);
        string? askedBasis = item == null ? null : AskedBasis(s, hw, item, target, out _);
        bool canRead = item == null || AskedCanRead(s, item, target);
        StoredRow? open = s.Rows.Query(RowQuery.For("fix-request").Where("state", "open"))
            .FirstOrDefault(r => r.Text("signalKey") == signal && r.Text("itemEntity") == itemEntity && r.Text("itemId") == itemId);
        if (open != null)
        {
            throw s.Call.Fail(Engine.Core.Operations.OperationOutcomes.Refused, Engine.Core.Reasons.ReasonCodes.FixAlreadyAsked,
                (open.Text("recordNumber") ?? open.Id) + " already asks " + s.DisplayLabel(open.Text("askedPrincipal") ?? string.Empty) + " to fix " + subject + ". Withdraw it first, or wait for the answer.", "Fix Request", open.Id);
        }

        JsonTreeNode payload = s.Call.AskForFix(new FixAsk
        {
            Signal = signal,
            ItemEntity = itemEntity,
            ItemId = itemId,
            SubjectApplicationId = item?.AppId,
            AskedPrincipalId = person,
            Note = s.Text("note"),
            DueOn = s.Text("dueOn"),
            AskerBasis = basis,
            AskedBasis = askedBasis,
            AskedPrincipalKind = target.PrincipalKind,
            ItemStands = item != null,
            AskedCanRead = canRead,
        });
        string? id = Js.Text(payload, "fixRequestId");
        StoredRow? row = id == null ? null : s.Rows.Get("fix-request", id);
        string number = Js.Text(payload, "recordNumber") ?? "The ask";
        JsonTreeNode data = Js.Obj(
            ("fixRequest", row == null ? JsonTreeNode.Null : FixRequestJson(s, row, item)),
            ("item", FixItemJson(s, item!, signal)),
            ("suggested", JsonTreeNode.Null),
            ("directoryRead", JsonTreeNode.FromBoolean(s.Options.Directory != null)),
            ("performedBy", s.CallerPerformedBy()),
            ("dryRun", JsonTreeNode.FromBoolean(s.Call.IsDryRun)));
        string who = s.DisplayLabel(person);
        string summary = s.Call.IsDryRun
            ? "A dry run: " + who + " would be asked to fix " + subject + ". Nothing was written."
            : number + ": " + who + " is asked to fix " + subject + ".";
        return s.Answer(data, summary, id == null ? null : s.RecordUrl("fix-request", id));
    }

    // ---- 108. answer_fix_request ----

    private static JsonTreeNode AnswerFixRequest(ToolScope s)
    {
        string id = s.RequireText("fixRequestId");
        string action = s.RequireText("action");
        StoredRow row = s.RequireRow("fix-request", id, "fixRequestId");
        JsonTreeNode payload = s.Call.AnswerFixRequest(id, action, s.Text("note"));
        StoredRow after = s.Rows.Get("fix-request", id) ?? row;
        string number = row.Text("recordNumber") ?? id;
        string reason = Js.Text(payload, "closeReason") ?? action;
        JsonTreeNode data = Js.Obj(
            ("fixRequest", FixRequestJson(s, after, null)),
            ("closeReason", JsonTreeNode.FromString(reason)),
            ("performedBy", s.CallerPerformedBy()),
            ("dryRun", JsonTreeNode.FromBoolean(s.Call.IsDryRun)));
        string asker = s.DisplayLabel(row.Text("askedBy") ?? string.Empty);
        string words = reason switch
        {
            "done" => number + " is closed as done. " + asker + " sees it on the board; the item leaves the board when its own fix is in.",
            "declined" => number + " is closed: you can't fix it. " + asker + " reads your note on the board.",
            _ => number + " is withdrawn. The item can be asked of someone else.",
        };
        return s.Answer(data, (s.Call.IsDryRun ? "A dry run: nothing was written. " : string.Empty) + words, s.RecordUrl("fix-request", id));
    }

    // ---- 109. list_fix_requests ----

    private static JsonTreeNode ListFixRequests(ToolScope s)
    {
        string? one = s.Text("fixRequestId");
        bool askedOfMe = s.Flag("askedOfMe") == true;
        bool askedByMe = s.Flag("askedByMe") == true;
        string state = s.Text("state") ?? "all";
        string? appId = s.Text("applicationId");
        HashSet<string>? portfolioApps = PortfolioApplications(s, s.Text("portfolioId"), "portfolioId");
        IEnumerable<StoredRow> query = one != null ? new[] { s.RequireRow("fix-request", one, "fixRequestId") }
            : askedOfMe ? s.Rows.Query(RowQuery.For("fix-request").Where("askedPrincipal", s.PersonId))
            : s.Rows.Query(RowQuery.For("fix-request"));
        List<StoredRow> matches = query
            .Where(r => !askedByMe || Same(r.Text("askedBy"), s.PersonId))
            .Where(r => state == "all" || (state == "open" ? r.Text("state") == "open" : r.Text("state") == "closed"))
            .Where(r => appId == null || Same(r.Text("subjectApplication"), appId))
            .Where(r => portfolioApps == null || (r.Text("subjectApplication") is string a && portfolioApps.Contains(a)))
            .OrderBy(r => r.Text("state") == "open" ? 0 : 1)
            .ThenByDescending(r => r.Text("askedOn") ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
        List<StoredRow> page = s.Page(matches, out string? next);
        Dictionary<string, HealthItem> onBoard = page.Count == 0 ? new Dictionary<string, HealthItem>(StringComparer.Ordinal) : BoardItems(s);
        JsonTreeNode data = Js.Obj(
            ("items", Arr(page.Select(r => FixRequestJson(s, r, onBoard.TryGetValue(FixItemKey(r.Text("signalKey") ?? string.Empty, r.Text("itemEntity") ?? string.Empty, r.Text("itemId") ?? string.Empty), out HealthItem? i) ? i : null, checkedBoard: true)))),
            ("totalCount", JsonTreeNode.FromInt64(matches.Count)),
            ("skipToken", Js.OptStr(next)));
        int open = matches.Count(r => r.Text("state") == "open");
        return s.Answer(data, Count(matches.Count, "fix request", "fix requests") + ", " + open + " open.");
    }

    // ---- Shared ----

    // Every item the board lists now, by its key (one board computation for the call).
    private static Dictionary<string, HealthItem> BoardItems(ToolScope s)
    {
        (HealthWorld hw, _, _) = HealthBoard(s);
        var map = new Dictionary<string, HealthItem>(StringComparer.Ordinal);
        foreach (HealthItem item in hw.Items.Values.SelectMany(i => i))
        {
            map.TryAdd(FixItemKey(item.Signal, item.Entity, item.Id), item);
        }

        return map;
    }

    // The open fix requests whose item the board no longer lists (the daily check's clear step, W9-04-6), each with how it
    // closes. An item that changed identity (an approval request asked again or handed off) counts as gone (critique fix
    // 15); an ask whose approval request was handed to someone else closes as handed-off, not cleared (W9-SEC-7): nothing was
    // fixed.
    internal static IReadOnlyDictionary<string, string> ClearedFixRequests(ToolScope s)
    {
        var cleared = new SortedDictionary<string, string>(StringComparer.Ordinal);
        List<StoredRow> open = s.Rows.Query(RowQuery.For("fix-request").Where("state", "open")).ToList();
        if (open.Count == 0)
        {
            return cleared;
        }

        Dictionary<string, HealthItem> onBoard = BoardItems(s);
        foreach (StoredRow r in open.Where(r => !onBoard.ContainsKey(FixItemKey(r.Text("signalKey") ?? string.Empty, r.Text("itemEntity") ?? string.Empty, r.Text("itemId") ?? string.Empty))))
        {
            cleared[r.Id] = HandedOff(s, r) ? Engine.Runtime.EngineRuntime.FixHandedOffReason : Engine.Runtime.EngineRuntime.FixClearedReason;
        }

        return cleared;
    }

    // True when the ask was about an approval request that has since been handed to someone else (its decision holds a
    // request whose Reassigned From names it).
    private static bool HandedOff(ToolScope s, StoredRow ask)
    {
        if (ask.Text("itemEntity") != "approval-record" || ask.Text("itemId") is not string recordId || s.Rows.Get("approval-record", recordId)?.Text("decision") is not string decisionId)
        {
            return false;
        }

        return s.Rows.Query(RowQuery.For("approval-record").Where("decision", decisionId)).Any(r => Same(r.Text("reassignedFrom"), recordId));
    }

    // The open asks of the person, for My work (W9-04-7): the board is computed only when the person has one.
    private static List<(StoredRow Row, HealthItem? Item)> MyFixRequests(ToolScope s)
    {
        List<StoredRow> mine = s.Rows.Query(RowQuery.For("fix-request").Where("askedPrincipal", s.PersonId)).Where(r => r.Text("state") == "open").ToList();
        if (mine.Count == 0)
        {
            return new List<(StoredRow, HealthItem?)>();
        }

        Dictionary<string, HealthItem> onBoard = BoardItems(s);
        return mine.Select(r => (r, onBoard.TryGetValue(FixItemKey(r.Text("signalKey") ?? string.Empty, r.Text("itemEntity") ?? string.Empty, r.Text("itemId") ?? string.Empty), out HealthItem? i) ? i : null)).ToList();
    }

    // One fix request as the reads show it, with the item's label computed for this reader (W9-04-2).
    private static JsonTreeNode FixRequestJson(ToolScope s, StoredRow row, HealthItem? item, bool checkedBoard = false)
    {
        string? appId = row.Text("subjectApplication");
        StoredRow? app = appId == null ? null : s.Rows.Get("business-application", appId);
        bool hidden = FixItemHidden(s, row, item);

        // The words about the item (the note, the decline note, the application) only for the asker, the asked person, a
        // platform admin, or a reader who may see the item (security review S9-01, W9-SEC-1).
        bool words = !hidden || Same(row.Text("askedBy"), s.PersonId) || Same(row.Text("askedPrincipal"), s.PersonId) || s.HoldsRole("platform-admin");
        string signal = row.Text("signalKey") ?? string.Empty;
        string? fixTool = item == null ? null : FixToolOf(item);
        return Js.Obj(
            ("fixRequestId", JsonTreeNode.FromString(row.Id)),
            ("recordNumber", Js.Str(row.Text("recordNumber"))),
            ("signal", JsonTreeNode.FromString(signal)),
            ("signalLabel", JsonTreeNode.FromString(HealthSpecs.FirstOrDefault(h => h.Key == signal)?.Label ?? signal)),
            ("itemEntity", JsonTreeNode.FromString(row.Text("itemEntity") ?? string.Empty)),
            ("itemId", JsonTreeNode.FromString(row.Text("itemId") ?? string.Empty)),
            ("itemLabel", item == null || hidden ? JsonTreeNode.Null : JsonTreeNode.FromString(FixSubjectWords(s, item))),
            ("itemUrl", item == null || hidden || item.RecordEntity == null ? JsonTreeNode.Null : JsonTreeNode.FromString(s.RecordUrl(item.RecordEntity, item.RecordId ?? item.Id))),
            ("application", app == null || !words ? JsonTreeNode.Null : Js.Obj(("businessApplicationId", JsonTreeNode.FromString(app.Id)), ("name", JsonTreeNode.FromString(AppName(app))))),
            ("askedPerson", s.PrincipalRef(row.Text("askedPrincipal"))),
            ("askedBy", s.PrincipalRef(row.Text("askedBy"))),
            ("askedOn", ToolScope.MomentOrNull(row.Text("askedOn"))),
            ("note", words ? Js.Str(row.Text("note")) : JsonTreeNode.Null),
            ("dueOn", ToolScope.DateOrNull(row.Text("dueOn"))),
            ("state", JsonTreeNode.FromString(row.Text("state") ?? "open")),
            ("closeReason", Js.Str(row.Text("closeReason"))),
            ("closedOn", ToolScope.MomentOrNull(row.Text("closedOn"))),
            ("closedBy", s.PrincipalRef(row.Text("closedBy"))),
            ("closeNote", words ? Js.Str(row.Text("closeNote")) : JsonTreeNode.Null),
            ("stillOnBoard", checkedBoard || item != null ? JsonTreeNode.FromBoolean(item != null) : JsonTreeNode.Null),
            ("nextTool", Js.Str(fixTool)),
            ("mayAnswer", JsonTreeNode.FromBoolean(!s.IsAiCaller && row.Text("state") == "open" && Same(row.Text("askedPrincipal"), s.PersonId))),
            ("mayWithdraw", JsonTreeNode.FromBoolean(!s.IsAiCaller && row.Text("state") == "open" && (Same(row.Text("askedBy"), s.PersonId) || s.HoldsRole("platform-admin")))),
            ("recordUrl", JsonTreeNode.FromString(s.RecordUrl("fix-request", row.Id))));
    }

    // Whether the item an ask is about is hidden from the reader: as the board judged it for them when it lists the item;
    // else as the read rules judge its row now (an approval request's decision on a hidden intake, a claim).
    private static bool FixItemHidden(ToolScope s, StoredRow row, HealthItem? item)
    {
        if (item != null)
        {
            return item.Hidden;
        }

        string? entity = row.Text("itemEntity");
        string? id = row.Text("itemId");
        if (id == null)
        {
            return false;
        }

        if (entity == "approval-record")
        {
            return s.Rows.Get("approval-record", id)?.Text("decision") is string decisionId && HiddenRow(s, s.Rows.Get("decision", decisionId));
        }

        return entity is "claim" or "intake-request" or "decision" && HiddenRow(s, s.Rows.Get(entity, id));
    }

    // The board item an ask is about, as the sheet shows it.
    private static JsonTreeNode FixItemJson(ToolScope s, HealthItem item, string signal)
    {
        return Js.Obj(
            ("signal", JsonTreeNode.FromString(signal)),
            ("entity", JsonTreeNode.FromString(item.Entity)),
            ("id", JsonTreeNode.FromString(item.Id)),
            ("label", JsonTreeNode.FromString(item.Label)),
            ("subject", JsonTreeNode.FromString(FixSubjectWords(s, item))),
            ("applicationId", Js.Str(item.AppId)),
            ("fixTool", Js.Str(FixToolOf(item))));
    }

    // "Quote Builder's architecture review" for a review, else the item's own label.
    private static string FixSubjectWords(ToolScope s, HealthItem item)
    {
        if (item.Entity == "review" && s.Rows.Get("review", item.Id) is StoredRow review)
        {
            string type = LowerFirst(s.Label("review-type", review.Text("reviewType")));
            string? appId = review.Text("businessApplication");
            StoredRow? app = appId == null ? null : s.Rows.Get("business-application", appId);
            return app == null ? type : AppName(app) + "'s " + type;
        }

        return item.Label;
    }

    // The item's own fix tool: its first action that is not an ask or a hand-off.
    private static string? FixToolOf(HealthItem item)
    {
        return item.Actions.Select(a => Js.Text(a, "tool")).FirstOrDefault(t => t != null && t != "ask_for_fix" && t != "reassign_approval_request");
    }

    // Why the person can fix the item (W9-04-4, as security review S9-04 and W9-SEC-4 narrow it), or null with whyNot:
    // - role: a product role the fix tool names itself (its contract's own roles, plus the per-tool rule: a platform admin
    //   asks a request again), that its policy row allows, as the directory reads them. Never through a tool every role may
    //   call (the any-role relation), and never the reader role: a plain reader is never asked;
    // - owner: an owner role on the item's application when the fix tool's relation is an owner relation;
    // - proposer: the decision's proposer, for an approval request (renew_approval_request's own rule);
    // - reviewer: the review is theirs to do (ReviewRoleOf: the lead owner role, the decision right, the approval rule);
    // - accountable: the accountable person of the item's portfolio or one above it.
    private static string? AskedBasis(ToolScope s, HealthWorld hw, HealthItem item, ReassignTarget target, out string whyNot)
    {
        string person = target.PrincipalId;
        whyNot = string.Empty;
        string? tool = FixToolOf(item);
        Contracts.ToolContract? contract = tool != null && s.Contracts.TryGetTool(tool, out Contracts.ToolContract c) ? c : null;
        if (tool != null && contract != null && target.RolesKnown && s.Session.ToolPolicy.TryGet(tool, out ToolPolicyRow row)
            && FixRoles(contract).Any(r => r != "reader" && row.AllowedRoleKeys.Contains(r, StringComparer.Ordinal) && target.RoleKeys.Contains(r, StringComparer.Ordinal)))
        {
            return "role";
        }

        if (contract != null && item.AppId != null && contract.Relations.Any(r => OwnerRelations.Contains(r, StringComparer.Ordinal))
            && s.CurrentOwners(item.AppId).Any(o => Same(o.Text("principal"), person)))
        {
            return "owner";
        }

        if (tool == "renew_approval_request" && item.RecordEntity == "decision" && item.RecordId != null && s.Rows.Get("decision", item.RecordId) is StoredRow decision
            && Same(ProposerOfDecision(s, decision), person))
        {
            return "proposer";
        }

        if (item.Entity == "review" && s.Rows.Get("review", item.Id) is StoredRow review)
        {
            StoredRow? app = review.Text("businessApplication") is string reviewApp ? s.Rows.Get("business-application", reviewApp) : null;
            if (ReviewRoleFor(s, review, app, new Dictionary<string, string?>(StringComparer.Ordinal), person, target.RoleKeys) != null)
            {
                return "reviewer";
            }
        }

        if (item.AppId != null && hw.PathOf(item.AppId).Any(p => hw.Portfolios.Any(x => Same(x.Id, p) && Same(x.Text("accountablePrincipal"), person))))
        {
            return "accountable";
        }

        whyNot = !target.RolesKnown
            ? "The directory reads are off, so only an owner of the application or the portfolio's accountable person can be asked."
            : "They hold no role, owner role or portfolio that may fix it.";
        return null;
    }

    // The roles a fix tool names itself: its contract's own role list (empty for a tool every role may call), and the
    // per-tool rule of renew_approval_request (the proposer or a platform admin).
    private static IEnumerable<string> FixRoles(Contracts.ToolContract contract)
    {
        return contract.Name == "renew_approval_request" ? contract.DefaultRoleKeys.Concat(new[] { "platform-admin" }) : contract.DefaultRoleKeys;
    }

    // The decision's proposer, as the engine's renew and hand-off rules name them: the admin who instructed a configuration
    // draft, else the person an AI client drafted for, else the creator.
    private static string? ProposerOfDecision(ToolScope s, StoredRow decision)
    {
        string? proposer = decision.Text("subjectConfigurationDraft") is string draftId ? s.Rows.Get("configuration-draft", draftId)?.Text("instructedBy") : null;
        return proposer ?? decision.Text("draftedForPrincipal") ?? decision.Text("createdByPrincipal");
    }

    // A role label in running text: "architect", but "AI lead" and "PMO" keep their capitals.
    private static string RoleWords(string label)
    {
        return label.Length > 1 && char.IsUpper(label[1]) ? label : LowerFirst(label);
    }

    // Whether the person may read the item (critique fix 14): an approval request on an intake the person may not read,
    // and a claim behind claim-visibility, are not sent to them.
    private static bool AskedCanRead(ToolScope s, HealthItem item, ReassignTarget target)
    {
        string person = target.PrincipalId;
        if (item.Signal == "approvals-expiring" && item.RecordEntity == "decision" && item.RecordId != null && s.Setting("intake-visibility") == "own"
            && s.Rows.Get("decision", item.RecordId) is StoredRow decision && decision.Text("subjectIntakeRequest") is string intakeId
            && s.Rows.Get("intake-request", intakeId) is StoredRow intake)
        {
            IReadOnlyList<string> roles = target.RoleKeys;
            return Same(intake.Text("requester"), person) || Same(intake.Text("createdByPrincipal"), person) || Same(intake.Text("businessOwner"), person)
                || roles.Any(r => r is "pmo" or "platform-admin" or "architect" or "auditor")
                || (intake.Text("businessApplication") is string app && s.CurrentOwners(app).Any(o => Same(o.Text("principal"), person)));
        }

        if (item.Signal == "share-registered" && s.Setting("claim-visibility") == "admins-and-claimant" && s.Rows.Get("claim", item.Id) is StoredRow claim)
        {
            IReadOnlyList<string> roles = target.RoleKeys;
            return roles.Any(r => r is "platform-admin" or "ai-lead") || Same(claim.Text("suggestedClaimant"), person) || Same(claim.Text("claimedBy"), person);
        }

        return true;
    }

    // Who to ask (the dry run's list, W9-04-9): the application's owners, the portfolio's accountable people, and the holders
    // of the fix tool's roles the directory can read, each with whether they can be asked and why not.
    private static List<JsonTreeNode> FixSuggestions(ToolScope s, HealthWorld hw, HealthItem item)
    {
        var people = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (item.AppId != null)
        {
            foreach (StoredRow owner in s.CurrentOwners(item.AppId).Where(o => o.Text("principal") != null))
            {
                people.TryAdd(owner.Text("principal")!, (owner.Flag("isDeputy") ? "deputy " : string.Empty) + LowerFirst(s.Label("owner-role", owner.Text("ownerRole"))));
            }

            foreach (string portfolioId in hw.PathOf(item.AppId))
            {
                if (hw.Portfolios.FirstOrDefault(p => Same(p.Id, portfolioId))?.Text("accountablePrincipal") is string accountable)
                {
                    people.TryAdd(accountable, "accountable for the portfolio");
                }
            }
        }

        string? tool = FixToolOf(item);
        if (tool != null && s.Options.Directory is IDirectoryReader directory && s.Session.ToolPolicy.TryGet(tool, out ToolPolicyRow row))
        {
            foreach (Engine.Core.Snapshots.SnapshotRow binding in s.ActiveRows("role-group-binding").Where(b => row.AllowedRoleKeys.Contains(Js.Text(b.Columns, "roleKey") ?? string.Empty, StringComparer.Ordinal)))
            {
                DirectoryAnswer<IReadOnlyList<DirectoryObject>> members = directory.GroupMembers(s.Session.Caller, Js.Text(binding.Columns, "entraGroupObjectId")!);
                if (!members.Answered)
                {
                    continue;
                }

                foreach (DirectoryObject member in members.Value.Where(m => m.PrincipalKind == "user"))
                {
                    people.TryAdd(member.ObjectId, RoleWords(s.Label("role", Js.Text(binding.Columns, "roleKey"))));
                    kinds[member.ObjectId] = member.PrincipalKind;
                }
            }
        }

        var list = new List<JsonTreeNode>();
        foreach (KeyValuePair<string, string> person in people.Where(p => !Same(p.Key, s.PersonId)).OrderBy(p => s.DisplayLabel(p.Key), StringComparer.OrdinalIgnoreCase).Take(CandidateLimit))
        {
            ReassignTarget target = TargetOf(s, person.Key, kinds.TryGetValue(person.Key, out string? known) ? known : null);
            string? basis = AskedBasis(s, hw, item, target, out string whyNot);
            bool canAct = s.Call.CanAct(person.Key);
            bool canRead = AskedCanRead(s, item, target);
            string? why = target.PrincipalKind != "user" ? "Only a person signed in as a user is asked." : !canAct ? "They can no longer act." : !canRead ? "They may not read this item." : basis == null ? whyNot : null;
            list.Add(Js.Obj(
                ("person", s.PrincipalRef(person.Key)),
                ("relation", JsonTreeNode.FromString(person.Value)),
                ("canBeAsked", JsonTreeNode.FromBoolean(why == null)),
                ("whyNot", Js.Str(why))));
        }

        return list;
    }
}
