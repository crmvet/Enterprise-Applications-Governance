using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The demo presenter (wave 10, W10-02). On a demo install only (the Demo environment, <c>Product:WebApp:Demo</c> true,
/// and the fictional demo personas named), <c>Product:WebApp:DemoPresenterObjectId</c> names one real account, and
/// <c>Product:WebApp:DemoPresenterFrom</c> when it starts:
/// <list type="bullet">
/// <item>A claim gives the runner a card that asks the presenter instead of the fictional people, titled for the persona
/// it stands for. The runner's flows need no change: the item names one principal and no group.</item>
/// <item>Only the requests of a decision a demo operator asked live get a card: its first approval request was opened
/// through the persona switch (its Client App label ends with ", demo operator") at or after the start, or another
/// request of the same decision already went to the presenter. Every other claim candidate is settled as cancelled in
/// the outbox with no card: the story's requests, the keeper's renewals and anything asked before the start. They stay
/// open on the decision page, where the persona switch answers them.</item>
/// <item>The presenter's answer counts as the answer of the persona the card stood for, so the engine checks it as it
/// checks that persona's answer on the decision page. The audit entry reads "approval runner, demo presenter".</item>
/// </list>
/// Who a card stands for depends only on what the request stored when it was opened, the configuration's role bindings
/// and the persona list, so the claim and the answer name the same persona.
/// <para>
/// The notices of the daily check (wave 10, W10-03) follow the same rule: every claimed notice goes to the presenter only,
/// titled for the persona it stands for (<see cref="StandsForNotice"/>), and only notices recorded at or after the start.
/// <c>Product:WebApp:DemoPresenterNoticesPerDay</c> caps how many go out in one UTC day (<see cref="NoticesPerDay"/>).
/// </para>
/// </summary>
internal sealed class DemoPresenter
{
    private DemoPresenter(string objectId, DateTime fromUtc, IReadOnlyList<ProductDemoPersona> personas, int noticesPerDay)
    {
        ObjectId = objectId;
        FromUtc = fromUtc;
        Personas = personas;
        NoticesPerDay = noticesPerDay;
    }

    /// <summary>The presenter's object ID, in lower case.</summary>
    public string ObjectId { get; }

    /// <summary>When the presenter starts to get cards.</summary>
    public DateTime FromUtc { get; }

    /// <summary>The demo personas a card may stand for, in the order the install lists them.</summary>
    public IReadOnlyList<ProductDemoPersona> Personas { get; }

    /// <summary>How many notices the presenter may get in one UTC day; 0 delivers none.</summary>
    public int NoticesPerDay { get; }

    /// <summary>The presenter of this host, or null when the host is not a demo install with a presenter.</summary>
    public static DemoPresenter? Of(IServiceProvider services)
    {
        ProductWebAppOptions? options = services.GetService<IOptions<ProductWebAppOptions>>()?.Value;
        return options == null ? null : Of(options, services.GetService<IHostEnvironment>());
    }

    /// <summary>The presenter the settings name, or null: outside the Demo environment, on an install that is not a demo install, or with no presenter.</summary>
    public static DemoPresenter? Of(ProductWebAppOptions options, IHostEnvironment? environment)
    {
        if (options == null || !ProductDemo.IsDemo(environment) || !options.Demo || string.IsNullOrWhiteSpace(options.DemoPresenterObjectId))
        {
            return null;
        }

        string id = options.DemoPresenterObjectId.Trim();
        if (id.Length != 36 || !Guid.TryParseExact(id, "D", out _) || ProductDemo.IsFictionalId(id) || !ProductDemo.TryParsePresenterFrom(options.DemoPresenterFrom, out DateTime from))
        {
            // The options validator refuses these at startup; a host that got this far serves no presenter.
            return null;
        }

        List<ProductDemoPersona> personas = options.AllDemoPersonas.Where(p => ProductDemo.IsFictionalId(p.ObjectId)).ToList();
        int noticesPerDay = Math.Max(0, Math.Min(options.DemoPresenterNoticesPerDay, ProductWebAppOptions.MaxDemoPresenterNoticesPerDay));
        return personas.Count == 0 ? null : new DemoPresenter(id.ToLowerInvariant(), from, personas, noticesPerDay);
    }

    /// <summary>True when the object ID is the presenter's.</summary>
    public bool Is(string? objectId)
    {
        return !string.IsNullOrWhiteSpace(objectId) && string.Equals(objectId!.Trim(), ObjectId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the request gets a card for the presenter: it was asked at or after the start, and either it is among the
    /// first requests of its decision and a demo operator opened it through the persona switch, or another request of the
    /// same decision already went to the presenter (a card was sent for it). A pending request still carries the Client
    /// App label of the write that opened it.
    /// </summary>
    public bool AsksPresenter(IRecordReader records, ApprovalOutbox outbox, StoredRow record)
    {
        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        if (outbox == null)
        {
            throw new ArgumentNullException(nameof(outbox));
        }

        DateTime? requested = RecordEndpoints.Moment(record.Text("requestedOn"));
        string? decisionId = record.Text("decision");
        if (!requested.HasValue || requested.Value < FromUtc || decisionId == null)
        {
            return false;
        }

        List<StoredRow> others = records.Query(RowQuery.For("approval-record").Where("decision", decisionId)).Where(r => r.Id != record.Id).ToList();
        bool first = !others.Any(r => RecordEndpoints.Moment(r.Text("requestedOn")) is DateTime other && other < requested.Value);
        if (first && IsOperatorLabel(record.Text("clientApp")))
        {
            return true;
        }

        return others.Any(r => outbox.Get(r.Id)?.CardRef != null);
    }

    /// <summary>True when a Client App label is a demo operator's: the web app or an AI client through the persona switch.</summary>
    public static bool IsOperatorLabel(string? clientApp)
    {
        return clientApp != null && clientApp.EndsWith(ProductDemo.OperatorLabelSuffix, StringComparison.Ordinal);
    }

    /// <summary>
    /// The demo persona a card for the request stands for, or null when no persona is among the people it asks. The
    /// people come from the request as the engine stored it: the person asked by name; the stored asked set of an owner
    /// role (or of a product role request handed to a person), less anyone whose answer counted for the same requirement
    /// before this request was asked; else, for an owner role request an earlier build made, the role's holders on the
    /// day it was asked; for a product role, the personas whose groups the configuration binds to the role. When several
    /// requests of one requirement were asked at the same moment (a rule that needs two answers), each stands for the next
    /// persona in turn, so two cards do not stand for one person.
    /// </summary>
    public ProductDemoPersona? StandsFor(IRecordReader records, ConfigurationSnapshot snapshot, StoredRow record)
    {
        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        var personas = new List<ProductDemoPersona>();
        foreach (string id in Asked(records, snapshot, record))
        {
            ProductDemoPersona? persona = Personas.FirstOrDefault(p => string.Equals(p.ObjectId?.Trim(), id, StringComparison.OrdinalIgnoreCase));
            if (persona != null && !personas.Contains(persona))
            {
                personas.Add(persona);
            }
        }

        if (personas.Count == 0)
        {
            return null;
        }

        return personas[Turn(records, record) % personas.Count];
    }

    /// <summary>
    /// The demo persona a notice stands for, or null when none is among the people it tells (wave 10, W10-03): the first of
    /// the notice's people, in the order the notice gives them, that a demo persona is; else the first persona, in the
    /// order the install lists them, who is in one of the Entra groups the notice tells (the groups bound to the roles it
    /// names), as a card for a product role stands for the persona of the role.
    /// </summary>
    public ProductDemoPersona? StandsForNotice(IReadOnlyList<string> principalIds, IReadOnlyList<string> groupIds)
    {
        if (principalIds == null)
        {
            throw new ArgumentNullException(nameof(principalIds));
        }

        if (groupIds == null)
        {
            throw new ArgumentNullException(nameof(groupIds));
        }

        foreach (string id in principalIds)
        {
            ProductDemoPersona? persona = Personas.FirstOrDefault(p => string.Equals(p.ObjectId?.Trim(), id?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (persona != null)
            {
                return persona;
            }
        }

        var groups = new HashSet<string>(groupIds.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()), StringComparer.OrdinalIgnoreCase);
        return Personas.FirstOrDefault(p => p.Groups.Any(g => g != null && groups.Contains(g.Trim())));
    }

    /// <summary>
    /// The presenter's answer as the persona's: the approver becomes the persona, and for a product role whether the
    /// persona holds it is read from the persona's groups and the configuration's bindings, as the persona switch sees
    /// it. An owner role and a request by name are checked by the outcome route itself, as for any answer.
    /// </summary>
    public static JsonTreeNode AsPersona(JsonTreeNode body, ProductDemoPersona persona, StoredRow record, ConfigurationSnapshot snapshot)
    {
        var members = body.Members.ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal);
        members["approver"] = JsonTreeNode.FromString(persona.ObjectId.Trim().ToLowerInvariant());
        string? role = record.Text("requiredRole");
        if (record.Text("requiredOwnerRole") == null && record.Text("askedPrincipal") == null && role != null && members.ContainsKey("approverHoldsRequiredRole"))
        {
            members["approverHoldsRequiredRole"] = JsonTreeNode.FromBoolean(HoldsRole(persona, role, snapshot));
        }

        return Js.Obj(body.Members.Select(m => new KeyValuePair<string, JsonTreeNode>(m.Key, members[m.Key])));
    }

    /// <summary>
    /// The Idempotency-Key of the presenter's answer once it is the persona's: <c>&lt;recordId&gt;:&lt;persona&gt;:&lt;respondedOn&gt;</c>,
    /// so the store keeps no ID of the presenter, and the same answer sent again maps to the same key.
    /// </summary>
    public static string KeyFor(string recordId, ProductDemoPersona persona, string respondedOn)
    {
        return recordId + ":" + persona.ObjectId.Trim().ToLowerInvariant() + ":" + respondedOn;
    }

    // The people the request asks, from what it stored, in order (see StandsFor).
    private IReadOnlyList<string> Asked(IRecordReader records, ConfigurationSnapshot snapshot, StoredRow record)
    {
        string? asked = record.Text("askedPrincipal");
        if (asked != null)
        {
            return new[] { asked };
        }

        string? ownerRole = record.Text("requiredOwnerRole");
        string? role = record.Text("requiredRole");
        IReadOnlyList<string> stored = ApprovalRequestCards.StoredAsked(record);
        if (ownerRole == null && role != null && record.Text("reassignedFrom") != null && stored.Count > 0)
        {
            return stored;
        }

        if (ownerRole != null)
        {
            IReadOnlyList<string> people = stored;
            if (people.Count == 0)
            {
                StoredRow? decision = record.Text("decision") is string decisionId ? records.Get("decision", decisionId) : null;
                DateTime on = RecordEndpoints.Moment(record.Text("requestedOn")) ?? DateTime.MinValue;
                people = decision == null ? Array.Empty<string>() : ApprovalRequestCards.OwnerHolders(records, decision, ownerRole, on);
            }

            HashSet<string> counted = CountedBefore(records, record);
            return people.Where(p => !counted.Contains(p)).ToList();
        }

        if (role != null)
        {
            HashSet<string> groups = RoleGroups(snapshot, role);
            return Personas.Where(p => p.Groups.Any(g => groups.Contains(g.Trim()))).Select(p => p.ObjectId.Trim()).ToList();
        }

        return Array.Empty<string>();
    }

    // The responders whose answer counted for the same requirement of the same decision before this request was asked
    // (the engine counts one person once per requirement). Answers given later never change who an earlier card stood for.
    private static HashSet<string> CountedBefore(IRecordReader records, StoredRow record)
    {
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime? requested = RecordEndpoints.Moment(record.Text("requestedOn"));
        string? decisionId = record.Text("decision");
        if (!requested.HasValue || decisionId == null)
        {
            return counted;
        }

        foreach (StoredRow other in records.Query(RowQuery.For("approval-record").Where("decision", decisionId)))
        {
            if (other.Id != record.Id && SameRequirement(other, record) && other.Flag("countsTowardRequirement") && other.Text("approver") is string approver
                && RecordEndpoints.Moment(other.Text("respondedOn")) is DateTime responded && responded < requested.Value)
            {
                counted.Add(approver);
            }
        }

        return counted;
    }

    // The request's place among the requests of the same requirement asked at the same moment, in ID order: 0 for a
    // request asked alone.
    private static int Turn(IRecordReader records, StoredRow record)
    {
        string? decisionId = record.Text("decision");
        string requestedOn = record.Text("requestedOn") ?? string.Empty;
        if (decisionId == null)
        {
            return 0;
        }

        List<string> together = records.Query(RowQuery.For("approval-record").Where("decision", decisionId))
            .Where(r => string.Equals(r.Text("requestedOn") ?? string.Empty, requestedOn, StringComparison.Ordinal) && SameRequirement(r, record) && r.Flag("isConsultation") == record.Flag("isConsultation"))
            .Select(r => r.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        int turn = together.IndexOf(record.Id);
        return turn < 0 ? 0 : turn;
    }

    // The same requirement: the same Approval Rule, or the same Decision Right when the request names no rule, and the
    // same role or owner role.
    private static bool SameRequirement(StoredRow a, StoredRow b)
    {
        string? rule = b.Text("approvalRule");
        bool same = rule != null
            ? string.Equals(a.Text("approvalRule"), rule, StringComparison.Ordinal)
            : a.Text("approvalRule") == null && string.Equals(a.Text("decisionRight"), b.Text("decisionRight"), StringComparison.Ordinal);
        return same
            && string.Equals(a.Text("requiredRole"), b.Text("requiredRole"), StringComparison.Ordinal)
            && string.Equals(a.Text("requiredOwnerRole"), b.Text("requiredOwnerRole"), StringComparison.Ordinal);
    }

    // The Entra groups the configuration binds to a product role.
    private static HashSet<string> RoleGroups(ConfigurationSnapshot snapshot, string role)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (snapshot.TryGetEntity("role-group-binding", out SnapshotEntity? bindings))
        {
            foreach (SnapshotRow binding in bindings.ActiveRows)
            {
                if (binding.TryGetColumn("roleKey", out JsonTreeNode? key) && key.Kind == JsonTreeKind.String && string.Equals(key.GetString(), role, StringComparison.Ordinal)
                    && binding.TryGetColumn("entraGroupObjectId", out JsonTreeNode? group) && group.Kind == JsonTreeKind.String)
                {
                    groups.Add(group.GetString().Trim());
                }
            }
        }

        return groups;
    }

    private static bool HoldsRole(ProductDemoPersona persona, string role, ConfigurationSnapshot snapshot)
    {
        HashSet<string> groups = RoleGroups(snapshot, role);
        return persona.Groups.Any(g => groups.Contains(g.Trim()));
    }
}

/// <summary>What a claim puts on a card for the demo presenter: who gets it, and the persona it stands for.</summary>
internal sealed class DemoPresenterCard
{
    public DemoPresenterCard(string presenterObjectId, ProductDemoPersona persona)
    {
        PresenterObjectId = presenterObjectId ?? throw new ArgumentNullException(nameof(presenterObjectId));
        Persona = persona ?? throw new ArgumentNullException(nameof(persona));
    }

    public string PresenterObjectId { get; }

    public ProductDemoPersona Persona { get; }
}
