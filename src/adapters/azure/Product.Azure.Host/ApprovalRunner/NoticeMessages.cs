using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using Product.Azure.Stores;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// Builds what the approval runner's notice flow sends for one notice outbox row (wave 10, W10-03; claim C-094): the
/// channel, a subject line, a short plain-text body and a minimal HTML body the product writes, the record link, and who
/// gets it, from the notice's Audit Entry, the record it is about and the configuration in force. It decides nothing about
/// notices: the daily due-state refresh already chose each one, its people and its channel (document 23, S2), and recorded
/// it with IDs and keys only. Text a person or an AI client wrote (an application's name, a document's title) is made one
/// line for the subject and the plain body, and HTML-encoded for the HTML body, so it cannot add a link or markup.
/// </summary>
internal sealed class NoticeMessages
{
    /// <summary>The channel of an Outlook email.</summary>
    public const string OutlookChannel = "outlook";

    /// <summary>The channel of a Teams chat message; every channel key but outlook reads as Teams.</summary>
    public const string TeamsChannel = "teams";

    private const int MaxSubject = 200;
    private const int MaxLabel = 120;

    private readonly IRecordReader _records;
    private readonly CompiledSnapshot _current;
    private readonly string? _recordUrlBase;

    public NoticeMessages(IRecordReader records, CompiledSnapshot current, string recordUrlBase)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _recordUrlBase = Uri.TryCreate(recordUrlBase, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps ? recordUrlBase.TrimEnd('/') : null;
    }

    /// <summary>
    /// The message of one notice row, or null with the skip reason: <c>no-subject</c> when its Audit Entry or the record it
    /// is about no longer exists, <c>no-recipient</c> when it tells no person who can still act and no Entra group is bound
    /// to the roles it names.
    /// </summary>
    public NoticeMessage? Read(NoticeOutboxItem item, DateTime nowUtc, out string? skipReason)
    {
        if (item == null)
        {
            throw new ArgumentNullException(nameof(item));
        }

        skipReason = null;
        StoredRow? entry = _records.Get(NoticeOutboxHook.AuditEntryEntity, item.AuditEntryId);
        JsonTreeNode? notice = entry?.Column("changedValuesJson");
        string? entity = Js.Text(notice, "entity");
        string? rowId = Js.Text(notice, "rowId");
        StoredRow? subject = entity == null || rowId == null ? null : _records.Get(entity, rowId);
        StoredRow? decision = entity == "approval-record" && subject?.Text("decision") is string decisionId ? _records.Get("decision", decisionId) : null;
        if (entry == null || notice == null || subject == null || (entity == "approval-record" && decision == null) || !NoticeOutboxHook.NoticeOperations.Contains(entry.Text("operation") ?? string.Empty))
        {
            skipReason = NoticeSkipReasons.NoSubject;
            return null;
        }

        JsonTreeNode to = Js.Member(notice, "to") ?? Js.EmptyObject;
        string? application = Js.Text(notice, "businessApplicationId");
        bool toDeputies = Js.Flag(to, "toDeputies") == true;
        IReadOnlyList<string> principals = Principals(to, application, toDeputies, nowUtc);
        IReadOnlyList<string> groups = Groups(Js.Strings(to, "roleKeys"));
        if (principals.Count == 0 && groups.Count == 0)
        {
            skipReason = NoticeSkipReasons.NoRecipient;
            return null;
        }

        string kind = Js.Text(notice, "notice") ?? "remind";
        bool escalated = Js.Flag(notice, "escalated") == true || kind == "escalate" || kind == "expired";
        DateTime? dueOn = Js.ParseMoment(Js.Text(notice, "dueOn"));
        decision ??= kind == "decided" && subject.Text("triageDecision") is string triage ? _records.Get("decision", triage) : null;
        string sentence = Sentence(kind, Js.Text(notice, "subjectKind") ?? string.Empty, entity!, subject, decision, application, dueOn, nowUtc);
        string ask = escalated ? (toDeputies ? "; as the deputy, please act." : "; please act.") : ".";
        string? url = _recordUrlBase == null ? null : entity == "approval-record"
            ? _recordUrlBase + "/decision/" + Uri.EscapeDataString(decision!.Id)
            : _recordUrlBase + "/" + entity + "/" + Uri.EscapeDataString(rowId!);
        return new NoticeMessage(item.AuditEntryId, kind, Js.Text(notice, "subjectKind") ?? string.Empty, Channel(Js.Text(notice, "channelKey")), Lead(kind) + ": " + sentence + ask, url, dueOn, escalated, toDeputies, principals, groups);
    }

    /// <summary>The runner's channel for a notice's channel key: Outlook for outlook, Teams for any other key or none.</summary>
    public static string Channel(string? channelKey)
    {
        return string.Equals(channelKey, OutlookChannel, StringComparison.Ordinal) ? OutlookChannel : TeamsChannel;
    }

    // ---- Who gets it ----

    // The notice's people (the engine resolved them when it recorded the notice), then, when it names an owner role, the
    // current holders of that role on the application, and its current deputies when it tells the deputies. Only users
    // who can still act on the day: an erased Principal Reference, one of another kind, or a person who can no longer act
    // (ApprovalRequestCards.CannotAct, the engine's own rule) is left out. In order, each person once.
    private IReadOnlyList<string> Principals(JsonTreeNode to, string? application, bool toDeputies, DateTime nowUtc)
    {
        var people = new List<string>(Js.Strings(to, "principalIds"));
        string? ownerRole = Js.Text(to, "ownerRoleKey");
        if (ownerRole != null && application != null)
        {
            List<StoredRow> current = ApprovalRequestCards.CurrentAssignments(_records, application, ownerRole, nowUtc);
            people.AddRange(current.Where(a => !a.Flag("isDeputy")).OrderBy(a => a.Id, StringComparer.Ordinal).Select(a => a.Text("principal")).Where(p => p != null).Select(p => p!));
            if (toDeputies)
            {
                people.AddRange(current.Where(a => a.Flag("isDeputy")).OrderBy(a => a.Id, StringComparer.Ordinal).Select(a => a.Text("principal")).Where(p => p != null).Select(p => p!));
            }
        }

        var kept = new List<string>();
        foreach (string person in people.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()))
        {
            if (!kept.Contains(person, StringComparer.OrdinalIgnoreCase) && IsUser(person) && !ApprovalRequestCards.CannotAct(_records, person, nowUtc))
            {
                kept.Add(person);
            }
        }

        return kept;
    }

    private bool IsUser(string objectId)
    {
        StoredRow? reference = _records.Query(RowQuery.For("principal-reference").Where("entraObjectId", objectId)).FirstOrDefault();
        return reference == null || (!reference.Flag("isErased") && string.Equals(reference.Text("principalKind"), "user", StringComparison.Ordinal));
    }

    // The Entra groups the configuration in force binds to the roles, in the bindings' key order, each once. The runner
    // lists their members and keeps users only, as it does for an approval card.
    private IReadOnlyList<string> Groups(IReadOnlyList<string> roleKeys)
    {
        var groups = new List<string>();
        if (roleKeys.Count == 0 || !_current.Snapshot.TryGetEntity("role-group-binding", out SnapshotEntity? bindings))
        {
            return groups;
        }

        foreach (SnapshotRow binding in bindings.ActiveRows.OrderBy(b => b.KeyPath, StringComparer.Ordinal))
        {
            string? role = Text(binding, "roleKey");
            string? group = Text(binding, "entraGroupObjectId");
            if (role != null && group != null && roleKeys.Contains(role, StringComparer.Ordinal) && !groups.Contains(group, StringComparer.OrdinalIgnoreCase))
            {
                groups.Add(group);
            }
        }

        return groups;
    }

    // ---- The words ----

    // Reminder for a reminder or a repeat, Escalation for an escalation or an expired approval request, Overdue for a
    // review past its date, Flag for a flagged deployment, Sent back for work a rejection returned to its person, and
    // Decided for the intake request they asked for.
    private static string Lead(string kind)
    {
        switch (kind)
        {
            case "remind":
            case "repeat":
                return "Reminder";
            case "escalate":
            case "expired":
                return "Escalation";
            case "overdue":
                return "Overdue";
            case "flag":
                return "Flag";
            case "returned":
                return "Sent back";
            case "decided":
                return "Decided";
            default:
                return "Notice";
        }
    }

    // What the notice is about, in fixed words around the record's own labels, such as "review REV-0042 for Depot keys is
    // due on 2026-12-14". Never a statement, a comment or anything else a person wrote beyond a name or a title.
    private string Sentence(string kind, string subjectKind, string entity, StoredRow subject, StoredRow? decision, string? application, DateTime? dueOn, DateTime nowUtc)
    {
        string app = ApplicationName(application ?? subject.Text("businessApplication"));
        string of = app.Length == 0 ? string.Empty : " for " + app;
        string day = dueOn.HasValue ? Day(dueOn.Value) : string.Empty;
        bool past = dueOn.HasValue && dueOn.Value.Date < nowUtc.Date;
        switch (entity)
        {
            case "review":
            {
                string review = "review " + Label(subject.Text("recordNumber") ?? string.Empty) + of;
                return kind == "overdue" || past ? review.Replace("  ", " ") + (day.Length == 0 ? " is overdue" : " was due on " + day) : review.Replace("  ", " ") + (day.Length == 0 ? " is due" : " is due on " + day);
            }

            case "approval-record":
            {
                string about = Label(decision?.Text("recordNumber") ?? "a decision");
                string label = DecisionSubject(decision!);
                string request = "the approval request for " + about + (label.Length == 0 ? string.Empty : " (" + label + ")");
                if (kind == "expired")
                {
                    return request + (day.Length == 0 ? " expired" : " expired on " + day);
                }

                return request + " waits for an answer" + (day.Length == 0 ? string.Empty : " since " + day);
            }

            case "document-link":
            {
                string title = Label(subject.Text("title") ?? ConfigurationLabel("document-type", subject.Text("documentType")) ?? "a document");
                return "the document " + title + of + (day.Length == 0 ? " needs a check" : " is stale since " + day);
            }

            case "claim":
            {
                string claim = Label(subject.Text("recordNumber") ?? subject.Text("labelAsSeen") ?? "a claim");
                return "claim " + claim + " waits for a claimant" + (day.Length == 0 ? string.Empty : " since " + day);
            }

            case "intake-request":
            case "change-request":
            {
                string title = Label(subject.Text("title") ?? subject.Text("recordNumber") ?? string.Empty);
                string record = ((entity == "intake-request" ? "the intake request " : "the change request ") + title).TrimEnd();
                if (kind == "returned")
                {
                    return record + " went back to its draft; open it to see why, change it and submit it again";
                }

                string? outcome = decision?.Text("outcome") is string key && decision.Text("decisionType") is string type ? ConfigurationLabel("decision-outcome", type + "/" + key) : null;
                return record + " is decided" + (outcome == null ? string.Empty : ": " + Label(outcome));
            }

            case "configuration-draft":
                return ("the configuration draft " + Label(subject.Text("changeSummary") ?? subject.Text("recordNumber") ?? string.Empty)).TrimEnd() + " was discarded by a rejection; open it to see why, and revise it as a new draft";

            case "deployment-record":
            {
                string number = Label(subject.Text("recordNumber") ?? string.Empty);
                string deployment = ("deployment " + number).TrimEnd() + of;
                return deployment + (day.Length == 0 ? string.Empty : " on " + day) + " was flagged";
            }

            default:
                return "the " + (subjectKind.Length == 0 ? "record" : subjectKind) + (day.Length == 0 ? " needs a look" : " is due on " + day);
        }
    }

    private string ApplicationName(string? applicationId)
    {
        StoredRow? app = applicationId == null ? null : _records.Get("business-application", applicationId);
        return app == null ? string.Empty : Label(app.Text("name") ?? app.Text("recordNumber") ?? string.Empty);
    }

    // The subject of a decision as the approval card names it: the first subject record's title, name or label.
    private string DecisionSubject(StoredRow decision)
    {
        foreach ((string column, string entity) in new[]
        {
            ("subjectApplication", "business-application"), ("subjectIntakeRequest", "intake-request"), ("subjectChangeRequest", "change-request"),
            ("subjectConfigurationDraft", "configuration-draft"), ("subjectComponent", "technical-component"), ("subjectClaim", "claim"),
            ("subjectDeploymentRecord", "deployment-record"),
        })
        {
            StoredRow? row = decision.Text(column) is string id ? _records.Get(entity, id) : null;
            string? label = row == null ? null : row.Text("title") ?? row.Text("name") ?? row.Text("changeSummary") ?? row.Text("labelAsSeen") ?? row.Text("recordNumber");
            if (label != null)
            {
                return Label(label);
            }
        }

        return string.Empty;
    }

    private string? ConfigurationLabel(string entity, string? key)
    {
        return key != null && _current.Snapshot.TryGetRow(entity, key, out SnapshotRow? row) ? Text(row, "label") ?? key : key;
    }

    // One line of at most MaxLabel characters.
    private static string Label(string text)
    {
        string plain = ApprovalRequestCards.Plain(text);
        return plain.Length <= MaxLabel ? plain : plain.Substring(0, MaxLabel - 3) + "...";
    }

    private static string Day(DateTime value)
    {
        return value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static string? Text(SnapshotRow row, string column)
    {
        return row.TryGetColumn(column, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String && value.GetString().Length > 0 ? value.GetString() : null;
    }

    /// <summary>Clips a subject line to the length the runner sends.</summary>
    internal static string Clip(string text)
    {
        return text.Length <= MaxSubject ? text : text.Substring(0, MaxSubject - 3) + "...";
    }
}

/// <summary>One notice as the runner sends it, before it is claimed.</summary>
internal sealed class NoticeMessage
{
    public NoticeMessage(string auditEntryId, string notice, string subjectKind, string channel, string sentence, string? recordUrl, DateTime? dueOn, bool escalated, bool toDeputies, IReadOnlyList<string> principalIds, IReadOnlyList<string> groupIds)
    {
        AuditEntryId = auditEntryId;
        Notice = notice;
        SubjectKind = subjectKind;
        Channel = channel;
        Sentence = sentence;
        RecordUrl = recordUrl;
        DueOn = dueOn;
        Escalated = escalated;
        ToDeputies = toDeputies;
        PrincipalIds = principalIds;
        GroupIds = groupIds;
    }

    public string AuditEntryId { get; }

    public string Notice { get; }

    public string SubjectKind { get; }

    public string Channel { get; }

    // The one sentence the subject line and both bodies carry, such as "Reminder: review REV-0042 for Depot keys is due on
    // 2026-12-14.".
    public string Sentence { get; }

    public string? RecordUrl { get; }

    public DateTime? DueOn { get; }

    public bool Escalated { get; }

    public bool ToDeputies { get; }

    public IReadOnlyList<string> PrincipalIds { get; }

    public IReadOnlyList<string> GroupIds { get; }

    /// <summary>
    /// The claimed item, as the claims route returns it. With <paramref name="demo"/> (a demo install with a presenter),
    /// the message goes to the presenter only, by one principal and no group, so the flow sends it as any other; its
    /// subject begins "For &lt;persona&gt;: " and <c>demoPersona</c> names the persona it stands for.
    /// </summary>
    public JsonTreeNode Item(NoticeOutboxItem claimed, DemoPresenterCard? demo = null)
    {
        string subject = Sentence.TrimEnd('.');
        string text = Sentence;
        string intro = string.Empty;
        IReadOnlyList<string> principals = PrincipalIds;
        IReadOnlyList<string> groups = GroupIds;
        if (demo != null)
        {
            string persona = ApprovalRequestCards.Plain(demo.Persona.Label);
            subject = "For " + persona + ": " + subject;
            intro = "Demo: this message is for " + persona + ".";
            principals = new[] { demo.PresenterObjectId };
            groups = Array.Empty<string>();
        }

        var plain = new StringBuilder();
        var html = new StringBuilder();
        if (intro.Length > 0)
        {
            plain.Append(intro).Append("\n\n");
            html.Append("<p>").Append(WebUtility.HtmlEncode(intro)).Append("</p>");
        }

        plain.Append(text);
        html.Append("<p>").Append(WebUtility.HtmlEncode(text)).Append("</p>");
        if (RecordUrl != null)
        {
            plain.Append("\n\nOpen the record: ").Append(RecordUrl);
            html.Append("<p><a href=\"").Append(WebUtility.HtmlEncode(RecordUrl)).Append("\">Open the record</a></p>");
        }

        string from = Notice == "returned" || Notice == "decided" ? "This message comes from the product and takes no answer." : "This message comes from the product's daily check and takes no answer.";
        plain.Append("\n\n").Append(from);
        html.Append("<p>").Append(WebUtility.HtmlEncode(from)).Append("</p>");

        var members = new List<(string, JsonTreeNode?)>
        {
            ("auditEntryId", JsonTreeNode.FromString(AuditEntryId)),
            ("claimId", JsonTreeNode.FromString(claimed.ClaimId ?? string.Empty)),
            ("notice", JsonTreeNode.FromString(Notice)),
            ("subjectKind", JsonTreeNode.FromString(SubjectKind)),
            ("channel", JsonTreeNode.FromString(Channel)),
            ("subject", JsonTreeNode.FromString(NoticeMessages.Clip(subject))),
            ("bodyText", JsonTreeNode.FromString(plain.ToString())),
            ("bodyHtml", JsonTreeNode.FromString(html.ToString())),
            ("recordUrl", RecordUrl == null ? JsonTreeNode.Null : JsonTreeNode.FromString(RecordUrl)),
            ("dueOn", DueOn.HasValue ? Js.Date(DueOn.Value) : JsonTreeNode.Null),
            ("escalated", JsonTreeNode.FromBoolean(Escalated)),
            ("toDeputies", JsonTreeNode.FromBoolean(ToDeputies)),
            ("recipients", Js.Obj(
                ("principalIds", Js.Strs(principals)),
                ("groupIds", Js.Strs(groups)))),
        };
        if (demo != null)
        {
            members.Add(("demoPersona", Js.Obj(
                ("name", JsonTreeNode.FromString(demo.Persona.Name)),
                ("label", JsonTreeNode.FromString(demo.Persona.Label)))));
        }

        return Js.Obj(members.ToArray());
    }
}
