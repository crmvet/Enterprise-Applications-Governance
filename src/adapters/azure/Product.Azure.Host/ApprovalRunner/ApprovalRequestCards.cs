using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Product.Azure.Stores;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// Builds what the approval runner puts on one approval card, from the stored Approval Record, its Decision and the
/// configuration: a title and details the product writes (text a person or an AI client wrote is escaped, so it cannot
/// add links or formatting), the record link, who to ask, and the configuration keys the runner sends back with the
/// answer. It decides nothing about approvals: the engine already resolved the rules when it opened the record, and it
/// counts the answer when the runner posts it.
/// </summary>
internal sealed class ApprovalRequestCards
{
    private const int MaxTitle = 200;
    private const int MaxStatement = 1000;
    private const int MaxContext = 2000;

    private readonly IRecordReader _records;
    private readonly CompiledSnapshot _current;
    private readonly Func<int, CompiledSnapshot?> _version;
    private readonly string? _recordUrlBase;
    private readonly bool _linkOnly;

    // linkOnly: step-up sign-in is on (D-38; document 26, B26-17), so a person answers only on the product's decision
    // page. Every item then tells the runner to send a notification with the link (delivery link-only), never an
    // answerable card, and the outcome route refuses a relayed answer.
    public ApprovalRequestCards(IRecordReader records, CompiledSnapshot current, Func<int, CompiledSnapshot?> version, string recordUrlBase, bool linkOnly = false)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _version = version ?? throw new ArgumentNullException(nameof(version));
        _recordUrlBase = Uri.TryCreate(recordUrlBase, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? recordUrlBase.TrimEnd('/') : null;
        _linkOnly = linkOnly;
    }

    /// <summary>The delivery of an answerable approval card (the Approvals connector).</summary>
    public const string CardDelivery = "card";

    /// <summary>The delivery of a notification that only links to the decision page, with step-up sign-in on.</summary>
    public const string LinkOnlyDelivery = "link-only";

    /// <summary>
    /// The outbox state for a claim candidate that should get no card, or null when it gets one: the record holds an
    /// outcome (answered, expired, cancelled), it passed its Expires On (expired), or its decision is no longer proposed
    /// (cancelled). The engine writes expired and cancelled itself in its approval refresh, which the claim runs first;
    /// this check only keeps a card from going out for a record the refresh has not reached yet.
    /// </summary>
    public static string? SettledState(StoredRow? record, StoredRow? decision, DateTime nowUtc)
    {
        if (record == null)
        {
            return ApprovalOutboxStates.Cancelled;
        }

        string? settled = ApprovalOutboxStates.ForOutcomeMeaning(record.Text("outcomeMeaning"));
        if (settled != null)
        {
            return settled;
        }

        DateTime? expires = RecordEndpoints.Moment(record.Text("expiresOn"));
        if (expires.HasValue && nowUtc >= expires.Value)
        {
            return ApprovalOutboxStates.Expired;
        }

        return decision == null || decision.Text("statusMeaning") != "proposed" ? ApprovalOutboxStates.Cancelled : null;
    }

    /// <summary>
    /// One claimed item, as the claims route returns it. With <paramref name="demo"/> (a demo install with a presenter,
    /// wave 10), the card asks the presenter only, by one principal and no group, so the runner's flows take it as any
    /// card; its title begins "For &lt;persona&gt;: " and <c>demoPersona</c> names the persona it stands for.
    /// </summary>
    public JsonTreeNode Item(ApprovalOutboxItem claimed, StoredRow record, StoredRow decision, DateTime nowUtc, DemoPresenterCard? demo = null)
    {
        CompiledSnapshot stamped = Stamped(decision);
        string? ruleKey = record.Text("approvalRule");
        SnapshotRow? rule = ruleKey == null ? null : Row(stamped, "approval-rule", ruleKey);
        bool consultation = record.Flag("isConsultation");
        bool typedReason = rule != null && Flag(rule, "requiresTypedReason");
        string typeLabel = Label(stamped, "decision-type", decision.Text("decisionType")) ?? "Decision";
        string subject = SubjectLabel(decision) ?? decision.Text("recordNumber") ?? "a record";
        DateTime? requested = RecordEndpoints.Moment(record.Text("requestedOn"));
        DateTime? expires = RecordEndpoints.Moment(record.Text("expiresOn"));
        string title = Title(consultation ? "Consultation" : "Approval requested", typeLabel, subject);
        string details = Details(decision, typeLabel, subject, typedReason, consultation, requested, expires, _linkOnly, AskedAgain(record));
        JsonTreeNode ask = Ask(record, decision, nowUtc);
        if (demo != null)
        {
            string persona = Plain(demo.Persona.Label);
            title = Clip("For " + persona + ": " + title, MaxTitle);
            details = "**Demo:** this card is asked of " + Markdown(persona, 120) + ". Your answer counts as theirs.  \n" + details;
            ask = Js.Obj(
                ("kind", Js.Member(ask, "kind") ?? JsonTreeNode.Null),
                ("roleKey", Js.Member(ask, "roleKey") ?? JsonTreeNode.Null),
                ("principals", Js.Strs(new[] { demo.PresenterObjectId })),
                ("groups", Js.Strs(Array.Empty<string>())));
        }

        var members = new List<(string, JsonTreeNode?)>
        {
            ("approvalRecordId", JsonTreeNode.FromString(record.Id)),
            ("claimId", JsonTreeNode.FromString(claimed.ClaimId ?? string.Empty)),
            ("decisionId", JsonTreeNode.FromString(decision.Id)),
            ("title", JsonTreeNode.FromString(title)),
            ("delivery", JsonTreeNode.FromString(_linkOnly ? LinkOnlyDelivery : CardDelivery)),
            ("detailsMarkdown", JsonTreeNode.FromString(details)),
            ("recordUrl", _recordUrlBase == null ? JsonTreeNode.Null : JsonTreeNode.FromString(_recordUrlBase + "/decision/" + Uri.EscapeDataString(decision.Id))),
            ("requestedOn", requested.HasValue ? Js.Utc(requested.Value) : JsonTreeNode.Null),
            ("expiresOn", expires.HasValue ? Js.Utc(expires.Value) : JsonTreeNode.Null),
            ("requiresTypedReason", JsonTreeNode.FromBoolean(typedReason)),
            ("isConsultation", JsonTreeNode.FromBoolean(consultation)),
            ("channel", JsonTreeNode.FromString(Channel(record))),
            ("ask", ask),
            ("answerHints", AnswerHints()),
        };
        if (demo != null)
        {
            members.Add(("demoPersona", Js.Obj(
                ("name", JsonTreeNode.FromString(demo.Persona.Name)),
                ("label", JsonTreeNode.FromString(demo.Persona.Label)))));
        }

        return Js.Obj(members.ToArray());
    }

    // ---- Who to ask (document 26, AN-04) ----

    // A person asked by name (O10 Asked Principal: a proposed owner, or a portfolio's Accountable Principal; document 25,
    // B25-14): that person only, when they are an askable user who can still act.
    // An owner role: the people the engine recorded it asked (O10 Asked Principals Json), less anyone who can no longer
    // act (document 23, P08 step 2), users only (a Principal Reference that records another kind, or an erased one, is
    // left out), and not those whose approval already counts for the same requirement of this decision: the engine
    // counts one person once per requirement, so a rule that needs two answers asks the others for the second. A record
    // an earlier build made names no asked set, so its card asks the current holders in Owner Assignment for the
    // decision's application who can act, else its deputies who can act. A product role: the Entra groups bound to it in
    // the configuration in force; the runner lists their members and keeps users only.
    private JsonTreeNode Ask(StoredRow record, StoredRow decision, DateTime nowUtc)
    {
        string? ownerRole = record.Text("requiredOwnerRole");
        string? role = record.Text("requiredRole");
        string? asked = record.Text("askedPrincipal");
        var principals = new List<string>();
        var groups = new List<string>();
        if (asked != null)
        {
            if (IsAskableUser(asked) && (role != null || !CannotAct(_records, asked, nowUtc)))
            {
                principals.Add(asked);
            }

            return Js.Obj(
                ("kind", JsonTreeNode.FromString("person")),
                ("roleKey", Js.Str(ownerRole ?? role)),
                ("principals", Js.Strs(principals)),
                ("groups", Js.Strs(groups)));
        }

        // A product role request handed to a person (wave 9, W9-03-8; critique fix 9) asks the person it was handed to, from
        // its stored asked set, not the whole role. Who may answer does not change; the card goes to who is asked.
        if (ownerRole == null && role != null && record.Text("reassignedFrom") != null && StoredAsked(record).Count > 0)
        {
            foreach (string principal in StoredAsked(record).Where(p => IsAskableUser(p) && !CannotAct(_records, p, nowUtc)))
            {
                principals.Add(principal);
            }

            return Js.Obj(
                ("kind", JsonTreeNode.FromString("person")),
                ("roleKey", Js.Str(role)),
                ("principals", Js.Strs(principals)),
                ("groups", Js.Strs(groups)));
        }

        if (ownerRole != null)
        {
            foreach (string principal in OwnerRolePeople(record, decision, ownerRole, nowUtc))
            {
                if (IsAskableUser(principal) && !principals.Contains(principal, StringComparer.OrdinalIgnoreCase))
                {
                    principals.Add(principal);
                }
            }
        }
        else if (role != null && _current.Snapshot.TryGetEntity("role-group-binding", out SnapshotEntity? bindings))
        {
            foreach (SnapshotRow binding in bindings.ActiveRows.OrderBy(b => b.KeyPath, StringComparer.Ordinal))
            {
                string? group = Text(binding, "entraGroupObjectId");
                if (string.Equals(Text(binding, "roleKey"), role, StringComparison.Ordinal) && group != null && !groups.Contains(group, StringComparer.OrdinalIgnoreCase))
                {
                    groups.Add(group);
                }
            }
        }

        return Js.Obj(
            ("kind", JsonTreeNode.FromString(ownerRole != null ? "owner-role" : "role")),
            ("roleKey", Js.Str(ownerRole ?? role)),
            ("principals", Js.Strs(principals)),
            ("groups", Js.Strs(groups)));
    }

    // The responders whose approval already counts for the record's requirement (the same Approval Rule, or the same
    // Decision Right when the record names no rule) on the same decision.
    private HashSet<string> CountedResponders(StoredRow record, StoredRow decision)
    {
        string? rule = record.Text("approvalRule");
        string? right = record.Text("decisionRight");
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (StoredRow other in _records.Query(RowQuery.For("approval-record").Where("decision", decision.Id)))
        {
            bool sameRequirement = rule != null
                ? string.Equals(other.Text("approvalRule"), rule, StringComparison.Ordinal)
                : other.Text("approvalRule") == null && string.Equals(other.Text("decisionRight"), right, StringComparison.Ordinal);
            if (sameRequirement && other.Flag("countsTowardRequirement") && other.Text("approver") is string approver)
            {
                counted.Add(approver);
            }
        }

        return counted;
    }

    // The people an owner role card asks (document 23, P08 step 2; document 25, B25-26): the stored asked set less anyone
    // who can no longer act and anyone whose approval already counts. When everyone asked who can act already counts (a
    // rule that needs two answers from one holder, say), or the record names no asked set (an earlier build made it), the
    // card asks as before: the current holders who can act and do not count yet, else the deputies who can act. When
    // nobody it asked can act, the card asks nobody: the claim's refresh has the engine move such a request before any
    // card, and a request nobody else can answer stays open on the decision page.
    private IReadOnlyList<string> OwnerRolePeople(StoredRow record, StoredRow decision, string ownerRole, DateTime nowUtc)
    {
        HashSet<string> counted = CountedResponders(record, decision);
        IReadOnlyList<string> stored = StoredAsked(record);
        if (stored.Count > 0)
        {
            List<string> acting = stored.Where(p => !CannotAct(_records, p, nowUtc)).ToList();
            if (acting.Count == 0)
            {
                return acting;
            }

            List<string> open = acting.Where(p => !counted.Contains(p)).ToList();
            if (open.Count > 0)
            {
                return open;
            }
        }

        string? application = ApplicationOf(_records, decision);
        if (application == null)
        {
            return Array.Empty<string>();
        }

        List<StoredRow> current = CurrentAssignments(_records, application, ownerRole, nowUtc)
            .Where(a => a.Text("principal") is string principal && !counted.Contains(principal) && !CannotAct(_records, principal, nowUtc))
            .ToList();
        List<StoredRow> holders = current.Where(a => !a.Flag("isDeputy")).ToList();
        return (holders.Count > 0 ? holders : current).Select(a => a.Text("principal")!).ToList();
    }

    // O10 Asked Principals Json: the Entra object IDs the engine asked when it opened the record. Empty for a record an
    // earlier build made.
    internal static IReadOnlyList<string> StoredAsked(StoredRow record)
    {
        JsonTreeNode? stored = record.Column("askedPrincipalsJson");
        return stored == null || stored.Kind != JsonTreeKind.Array
            ? Array.Empty<string>()
            : stored.Items.Where(i => i.Kind == JsonTreeKind.String && i.GetString().Length > 0).Select(i => i.GetString()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// True when the person can no longer act on the day of <paramref name="onUtc"/> (document 23, P08 step 2; document 25,
    /// B25-26): erased, disabled or deleted in the directory, or on or after a confirmed leave date, as their Principal
    /// Reference records it. It is the engine's own rule (PrincipalFacts), so the card and the outcome route judge a person
    /// as the engine does. A leave that is only reported, not confirmed, counts for nothing, and a person with no Principal
    /// Reference can act.
    /// </summary>
    public static bool CannotAct(IRecordReader records, string objectId, DateTime onUtc)
    {
        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        if (string.IsNullOrEmpty(objectId))
        {
            return false;
        }

        StoredRow? reference = Reference(records, objectId);
        string day = onUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return reference != null && Product.Engine.Core.Operations.PrincipalFacts.FromRow(objectId, reference.Columns).CannotAct(day);
    }

    // The Principal Reference of an Entra object ID, as stored or in lower or upper case, as the engine reads it.
    private static StoredRow? Reference(IRecordReader records, string objectId)
    {
        foreach (string spelling in new[] { objectId, objectId.ToLowerInvariant(), objectId.ToUpperInvariant() }.Distinct(StringComparer.Ordinal))
        {
            StoredRow? row = records.Query(RowQuery.For("principal-reference").Where("entraObjectId", spelling)).FirstOrDefault();
            if (row != null)
            {
                return row;
            }
        }

        return null;
    }

    // How many people the request this one was asked again for had asked (O10 Moved From; document 23, P08 step 3): zero
    // when the record is not a move.
    private int AskedAgain(StoredRow record)
    {
        string? from = record.Text("movedFrom");
        if (from == null)
        {
            return 0;
        }

        StoredRow? earlier = _records.Get("approval-record", from);
        int asked = earlier == null ? 0 : earlier.Text("askedPrincipal") != null ? 1 : StoredAsked(earlier).Count;
        return Math.Max(1, asked);
    }

    /// <summary>
    /// The request a moved request was asked again as (O10 Moved From; document 23, P08 step 3), followed while that one
    /// moved too, so the answer is the request to answer now. Null when nobody moved it.
    /// </summary>
    public static string? MovedTo(IRecordReader records, StoredRow record)
    {
        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        if (record == null)
        {
            throw new ArgumentNullException(nameof(record));
        }

        string? decision = record.Text("decision");
        if (decision == null)
        {
            return null;
        }

        string? found = null;
        string current = record.Id;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };
        while (true)
        {
            // A request asked again (Moved From) or handed off (Reassigned From, wave 9) points to the one to answer now.
            StoredRow? next = records.Query(RowQuery.For("approval-record").Where("decision", decision).Where("movedFrom", current))
                .Concat(records.Query(RowQuery.For("approval-record").Where("decision", decision).Where("reassignedFrom", current)))
                .OrderBy(r => string.Equals(r.Text("outcomeMeaning"), "pending", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (next == null || !seen.Add(next.Id))
            {
                return found;
            }

            found = next.Id;
            current = next.Id;
            if (!string.Equals(next.Text("outcomeMeaning"), "cancelled", StringComparison.Ordinal))
            {
                return found;
            }
        }
    }

    private bool IsAskableUser(string objectId)
    {
        StoredRow? reference = _records.Query(RowQuery.For("principal-reference").Where("entraObjectId", objectId)).FirstOrDefault();
        if (reference == null)
        {
            // No reference: the outcome route checks the responder again when the answer comes back.
            return true;
        }

        return !reference.Flag("isErased") && string.Equals(reference.Text("principalKind"), "user", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the principal holds the owner role on the decision's application on the day of <paramref name="onUtc"/>:
    /// a current Owner Assignment for that role, as holder or deputy. The approval outcome route checks the runner's
    /// Approver Holds Required Role against it, because for an owner role the product itself knows the answer.
    /// </summary>
    public static bool HoldsOwnerRole(IRecordReader records, StoredRow decision, string ownerRole, string principal, DateTime onUtc)
    {
        string? application = ApplicationOf(records, decision);
        return application != null
            && CurrentAssignments(records, application, ownerRole, onUtc).Any(a => string.Equals(a.Text("principal"), principal, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The holders of the owner role on the decision's application on the day of <paramref name="onUtc"/>, else its
    /// deputies, in ID order, as the engine lists who a new request asks.
    /// </summary>
    internal static IReadOnlyList<string> OwnerHolders(IRecordReader records, StoredRow decision, string ownerRole, DateTime onUtc)
    {
        string? application = ApplicationOf(records, decision);
        if (application == null)
        {
            return Array.Empty<string>();
        }

        List<StoredRow> current = CurrentAssignments(records, application, ownerRole, onUtc).Where(a => a.Text("principal") != null).ToList();
        List<StoredRow> holders = current.Where(a => !a.Flag("isDeputy")).ToList();
        return (holders.Count > 0 ? holders : current).Select(a => a.Text("principal")!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    // The Owner Assignments of the role on the application that are current on the day of onUtc, holders and deputies
    // alike. The notice routes read them too (NoticeMessages), to tell the current owners of a notice's owner role.
    internal static List<StoredRow> CurrentAssignments(IRecordReader records, string application, string ownerRole, DateTime onUtc)
    {
        DateTime day = DateTime.SpecifyKind(onUtc.Date, DateTimeKind.Utc);
        return records.Query(RowQuery.For("owner-assignment").Where("businessApplication", application).Where("ownerRole", ownerRole))
            .Where(a => IsCurrent(a, day))
            .ToList();
    }

    private static bool IsCurrent(StoredRow assignment, DateTime today)
    {
        DateTime? start = RecordEndpoints.Moment(assignment.Text("startOn"));
        DateTime? end = RecordEndpoints.Moment(assignment.Text("endOn"));
        return (!start.HasValue || start.Value <= today) && (!end.HasValue || end.Value > today);
    }

    private static string? ApplicationOf(IRecordReader records, StoredRow decision)
    {
        string? application = decision.Text("subjectApplication");
        if (application != null)
        {
            return application;
        }

        foreach ((string column, string entity) in new[] { ("subjectChangeRequest", "change-request"), ("subjectIntakeRequest", "intake-request"), ("subjectDeploymentRecord", "deployment-record"), ("subjectComponent", "technical-component") })
        {
            string? id = decision.Text(column);
            string? found = id == null ? null : records.Get(entity, id)?.Text("businessApplication");
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    // ---- What the runner sends back ----

    // The configuration keys of the answer: the actor kind whose meaning is person, and the approval record statuses
    // whose meanings are approved and rejected. The runner never sends a meaning; the engine copies it from the key.
    private JsonTreeNode AnswerHints()
    {
        return Js.Obj(
            ("approverActorKind", Js.Str(KeyFor("actor-kind", "person", null))),
            ("approverPrincipalKind", JsonTreeNode.FromString("user")),
            ("approvedOutcome", Js.Str(KeyFor("status", "approved", "approval-record"))),
            ("rejectedOutcome", Js.Str(KeyFor("status", "rejected", "approval-record"))));
    }

    // The single active row of an entity with this engine meaning (for statuses, of this entity; the default one when
    // several), as the engine picks its own status keys.
    private string? KeyFor(string entity, string meaning, string? appliesTo)
    {
        if (!_current.Snapshot.TryGetEntity(entity, out SnapshotEntity? rows))
        {
            return null;
        }

        List<SnapshotRow> matches = rows.ActiveRows
            .Where(r => r.EngineMeaning == meaning && (appliesTo == null || Text(r, "appliesToEntity") == appliesTo))
            .ToList();
        List<SnapshotRow> defaults = matches.Where(r => Flag(r, "isDefaultForMeaning")).ToList();
        SnapshotRow? pick = defaults.Count == 1 ? defaults[0] : matches.Count >= 1 ? matches.OrderBy(r => r.KeyPath, StringComparer.Ordinal).First() : null;
        return pick?.KeyPath;
    }

    // The card's channel as the MCP tools report it when they open the record (submit_record's approvalsRequested): the
    // record's own channel, else the reminder-channel setting in force, else Teams.
    private string Channel(StoredRow record)
    {
        string? channel = record.Text("channel");
        if (channel == null)
        {
            SnapshotRow? setting = Row(_current, "setting", "reminder-channel");
            channel = setting != null && setting.IsActive ? Text(setting, "value") : null;
        }

        return channel ?? "teams";
    }

    // ---- The card's text ----

    private static string Title(string lead, string typeLabel, string subject)
    {
        string text = lead + ": " + Plain(typeLabel) + " for " + Plain(subject);
        return text.Length <= MaxTitle ? text : text.Substring(0, MaxTitle - 3) + "...";
    }

    // askedAgain: how many people the request this one replaces had asked, when the engine asked it again of someone who
    // can answer (zero for any other request). The card says so in fixed words, never the date or the cause (document
    // 24, B24-14).
    private static string Details(StoredRow decision, string typeLabel, string subject, bool typedReason, bool consultation, DateTime? requested, DateTime? expires, bool linkOnly = false, int askedAgain = 0)
    {
        var text = new StringBuilder();
        text.Append("**Decision type:** ").Append(Markdown(typeLabel, 200)).Append("  \n");
        text.Append("**Subject:** ").Append(Markdown(subject, 300)).Append("  \n");
        string? number = decision.Text("recordNumber");
        if (number != null)
        {
            text.Append("**Record:** ").Append(Markdown(number, 64)).Append("  \n");
        }

        string? statement = decision.Text("statement");
        if (statement != null)
        {
            text.Append("\n**Statement**\n\n").Append(Markdown(statement, MaxStatement)).Append('\n');
        }

        string? context = decision.Text("context");
        if (context != null)
        {
            text.Append("\n**Context**\n\n").Append(Markdown(context, MaxContext)).Append('\n');
        }

        text.Append('\n');
        if (decision.Flag("isAiCreated"))
        {
            text.Append("An AI client drafted this decision for a person. Read it before you answer.\n\n");
        }

        if (askedAgain > 0)
        {
            text.Append(askedAgain == 1
                ? "This request is asked again, because the person first asked can no longer answer it.\n\n"
                : "This request is asked again, because the people first asked can no longer answer it.\n\n");
        }

        if (consultation)
        {
            text.Append("This is a consultation: your answer is recorded as a recommendation and does not decide.\n\n");
        }

        if (typedReason)
        {
            text.Append("A reason is required: write it in the comments when you answer, or your answer does not count.\n\n");
        }

        if (requested.HasValue)
        {
            text.Append("Requested on ").Append(When(requested.Value)).Append(" UTC.");
        }

        if (expires.HasValue)
        {
            text.Append(requested.HasValue ? " " : string.Empty).Append("Expires on ").Append(When(expires.Value)).Append(" UTC.");
        }

        text.Append(linkOnly
            ? "\n\nThis message takes no answer. Open the decision page in the product, sign in again when it asks, and answer there. Only your own answer counts, and only while you hold the role this request asks for."
            : "\n\nOpen the record in the product for the full context. Only your own answer counts, and only while you hold the role this card asks for.");
        return text.ToString();
    }

    private static string When(DateTime value)
    {
        return value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Text a person or an AI client wrote, made safe for an approval's Markdown details: control characters dropped,
    /// clipped, and every character the Markdown syntax uses escaped with a backslash, so the text cannot add a link, an
    /// image, a heading or emphasis.
    /// </summary>
    internal static string Markdown(string text, int max)
    {
        string plain = text.Replace("\r\n", "\n").Replace('\r', '\n');
        bool clipped = plain.Length > max;
        if (clipped)
        {
            plain = plain.Substring(0, Math.Max(0, max - 3));
        }

        var result = new StringBuilder(plain.Length + 16);
        foreach (string line in plain.Split('\n'))
        {
            if (result.Length > 0)
            {
                result.Append("  \n");
            }

            foreach (char c in line)
            {
                if (char.IsControl(c))
                {
                    continue;
                }

                if ("\\`*_{}[]()#+-.!|<>~".IndexOf(c) >= 0)
                {
                    result.Append('\\');
                }

                result.Append(c);
            }
        }

        return clipped ? result.Append("...").ToString() : result.ToString();
    }

    // A one-line text: control characters become spaces, runs of spaces become one.
    internal static string Plain(string text)
    {
        var result = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            bool blank = char.IsControl(c) || char.IsWhiteSpace(c);
            if (blank)
            {
                if (!space && result.Length > 0)
                {
                    result.Append(' ');
                }

                space = true;
                continue;
            }

            result.Append(c);
            space = false;
        }

        return result.ToString().TrimEnd();
    }

    private static string Clip(string text, int max)
    {
        return text.Length <= max ? text : text.Substring(0, max - 3) + "...";
    }

    private string? SubjectLabel(StoredRow decision)
    {
        foreach ((string column, string entity) in new[]
        {
            ("subjectApplication", "business-application"), ("subjectIntakeRequest", "intake-request"), ("subjectChangeRequest", "change-request"),
            ("subjectConfigurationDraft", "configuration-draft"), ("subjectComponent", "technical-component"), ("subjectClaim", "claim"),
            ("subjectDeploymentRecord", "deployment-record"),
        })
        {
            string? id = decision.Text(column);
            StoredRow? subject = id == null ? null : _records.Get(entity, id);
            if (subject == null)
            {
                continue;
            }

            string? label = subject.Text("title") ?? subject.Text("name") ?? subject.Text("changeSummary") ?? subject.Text("labelAsSeen") ?? subject.Text("recordNumber");
            if (label != null)
            {
                return label;
            }
        }

        return null;
    }

    // ---- Configuration reads ----

    private CompiledSnapshot Stamped(StoredRow decision)
    {
        long? stamped = decision.Number("configurationSetVersion");
        if (!stamped.HasValue || stamped.Value == _current.VersionNumber || stamped.Value < 1 || stamped.Value > int.MaxValue)
        {
            return _current;
        }

        return _version((int)stamped.Value) ?? _current;
    }

    private static SnapshotRow? Row(CompiledSnapshot snapshot, string entity, string key)
    {
        return snapshot.Snapshot.TryGetRow(entity, key, out SnapshotRow? row) ? row : null;
    }

    private static string? Label(CompiledSnapshot snapshot, string entity, string? key)
    {
        SnapshotRow? row = key == null ? null : Row(snapshot, entity, key);
        return row == null ? key : Text(row, "label") ?? key;
    }

    private static string? Text(SnapshotRow row, string column)
    {
        return row.TryGetColumn(column, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String ? value.GetString() : null;
    }

    private static bool Flag(SnapshotRow row, string column)
    {
        return row.TryGetColumn(column, out JsonTreeNode? value) && value.Kind == JsonTreeKind.True;
    }
}
