using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Core.Snapshots;

namespace Product.Engine.Core.Operations;

// What the change authorization step read about a linked change and its caller, for the write of an authorization fact
// (document 25, OP-14 and B25-26; document 23, P03 linked mode). The adapter fetches it, as it fetches the approval answer
// check for a person's own answer: the change's mode and external change number as the store holds them, the number the
// report names, the roles allowed to attest in the change's scope, and whether the caller holds one of them now. A
// proposal of this build.
public sealed class ChangeAuthorizationFact
{
    internal static readonly string[] WireMembers =
    {
        "changeRequestId", "changeManagementMode", "changeExternalNumber", "reportedExternalNumber", "attesterRoleKeys", "attesterHoldsRole",
        "attesterCannotAct", "proposerPrincipalIds", "tierKey", "targetStageKey",
    };

    public ChangeAuthorizationFact(
        string changeRequestId,
        ChangeManagementMode changeManagementMode,
        string? changeExternalNumber = null,
        string? reportedExternalNumber = null,
        IEnumerable<string>? attesterRoleKeys = null,
        bool attesterHoldsRole = false,
        bool attesterCannotAct = false,
        IEnumerable<string>? proposerPrincipalIds = null,
        string? tierKey = null,
        string? targetStageKey = null)
    {
        if (string.IsNullOrEmpty(changeRequestId))
        {
            throw new ArgumentException("The fact names its change request.", nameof(changeRequestId));
        }

        string[] roles = (attesterRoleKeys ?? Enumerable.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal).ToArray();
        if (roles.Any(key => !ConfigurationKey.IsValid(key)))
        {
            throw new ArgumentException("Role keys must use the configuration key format.", nameof(attesterRoleKeys));
        }

        if ((tierKey != null && !ConfigurationKey.IsValid(tierKey)) || (targetStageKey != null && !ConfigurationKey.IsValid(targetStageKey)))
        {
            throw new ArgumentException("The tier and target stage keys must use the configuration key format.", nameof(tierKey));
        }

        ChangeRequestId = changeRequestId;
        ChangeManagementMode = changeManagementMode;
        AttesterCannotAct = attesterCannotAct;
        ProposerPrincipalIds = new ReadOnlyCollection<string>((proposerPrincipalIds ?? Enumerable.Empty<string>())
            .Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        TierKey = tierKey;
        TargetStageKey = targetStageKey;
        ChangeExternalNumber = string.IsNullOrWhiteSpace(changeExternalNumber) ? null : changeExternalNumber;
        ReportedExternalNumber = string.IsNullOrWhiteSpace(reportedExternalNumber) ? null : reportedExternalNumber;
        AttesterRoleKeys = new ReadOnlyCollection<string>(roles);
        AttesterHoldsRole = attesterHoldsRole;
    }

    // The change request the fact is about (O11).
    public string ChangeRequestId { get; }

    // The mode the change was created with (O11 Mode). A fact is written only in linked mode.
    public ChangeManagementMode ChangeManagementMode { get; }

    // The change tool's number the change request records (O11 External Change Number).
    public string? ChangeExternalNumber { get; }

    // The number the report names, when it names one. It must be the change's own.
    public string? ReportedExternalNumber { get; }

    // The roles allowed to attest in the change's scope: the holder of the accountable letter for change authorization
    // (C31) and the change manager (28 Q22). A C29 role or a C28 owner role.
    public IReadOnlyList<string> AttesterRoleKeys { get; }

    // For an attestation: the caller holds one of the attester roles now (a C29 role through a group binding, or a current
    // owner assignment of a C28 owner role on the change's application).
    public bool AttesterHoldsRole { get; }

    // For an attestation: the caller holds an attester owner role on the change's application, but can no longer act (a
    // confirmed leave has begun, or the account is disabled, deleted or erased; PrincipalFacts). Such a holder is not
    // counted in AttesterHoldsRole (security review of wave 5), and the refusal says why without the date (B24-14).
    public bool AttesterCannotAct { get; }

    // The people the change is the work of: its creator and the person an AI client drafted it for. The separation rules in
    // force for change authorization compare the attester with each, as OP-03 compares an approver with the proposer
    // (security review of wave 5).
    public IReadOnlyList<string> ProposerPrincipalIds { get; }

    // The change's scope for the separation rules: its application's tier and its planned target's stage.
    public string? TierKey { get; }

    public string? TargetStageKey { get; }

    internal static ChangeAuthorizationFact? FromJson(WireObject? wire)
    {
        if (wire == null)
        {
            return null;
        }

        try
        {
            return new ChangeAuthorizationFact(
                wire.RequiredString("changeRequestId"),
                wire.Contract("changeManagementMode", EngineContract.ChangeManagementModes),
                wire.OptionalString("changeExternalNumber"),
                wire.OptionalString("reportedExternalNumber"),
                wire.Keys("attesterRoleKeys"),
                wire.Bool("attesterHoldsRole", false),
                wire.Bool("attesterCannotAct", false),
                wire.Strings("proposerPrincipalIds"),
                wire.OptionalString("tierKey"),
                wire.OptionalString("targetStageKey"));
        }
        catch (ArgumentException e)
        {
            throw OperationStop.Input(ReasonCodes.InputMalformed, wire.Where + ": " + e.Message);
        }
    }
}

// The rules of linked change mode the runtime and the guard share (document 25, OP-14 and B25-26; 28 Q2 and Q22).
public static class LinkedChanges
{
    // The three O20 columns of an authorization fact. Only the change authorization step writes them.
    public static readonly IReadOnlyList<string> FactColumns = new ReadOnlyCollection<string>(new[] { "authorizationSourceKind", "authorizationState", "reportedOn" });

    // The mode a change of an application is created with: the most specific change-management-mode row on the portfolio
    // path (28 Q2), the application's own portfolio first, else the setting without a portfolio. portfolioPath runs from
    // the application's portfolio up to the top. A row that narrows the setting names its portfolio by ID (V38).
    public static ChangeManagementMode ModeFor(ConfigurationSnapshot snapshot, IReadOnlyList<string>? portfolioPath)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        SnapshotRow[] narrowing = SnapshotRead.ActiveRows(snapshot, "setting")
            .Where(r => string.Equals(SnapshotRead.Text(r, "narrowsSettingKey"), EngineKeys.ChangeManagementModeSetting, StringComparison.Ordinal) && SnapshotRead.Text(r, "portfolioId") != null)
            .OrderBy(r => r.KeyPath, StringComparer.Ordinal)
            .ToArray();
        foreach (string portfolio in portfolioPath ?? Array.Empty<string>())
        {
            SnapshotRow? row = narrowing.FirstOrDefault(r => string.Equals(SnapshotRead.Text(r, "portfolioId"), portfolio, StringComparison.OrdinalIgnoreCase));
            if (row != null && EngineContract.ChangeManagementModes.TryParse(SnapshotRead.Text(row, "value"), out ChangeManagementMode narrowed))
            {
                return narrowed;
            }
        }

        SnapshotRow? plain = SnapshotRead.ActiveRows(snapshot, "setting")
            .FirstOrDefault(r => string.Equals(r.KeyPath, EngineKeys.ChangeManagementModeSetting, StringComparison.Ordinal) && SnapshotRead.Text(r, "portfolioId") == null);
        return plain != null && EngineContract.ChangeManagementModes.TryParse(SnapshotRead.Text(plain, "value"), out ChangeManagementMode mode) ? mode : ChangeManagementMode.BuiltIn;
    }

    // The roles allowed to attest a linked change's authorization (document 25, OP-14, attesterRoleKeys): the holder of the
    // accountable letter for change authorization in the change's scope, resolved as OP-02 resolves rule 7 (C31), and the
    // change manager, who attests where no change tool step reports (28 Q22). Only active rows: a C29 role or a C28 owner
    // role. Sorted. With no accountable row in scope, only the change manager.
    public static IReadOnlyList<string> AttesterRoleKeys(ConfigurationSnapshot snapshot, ApprovalScopeRequest scope)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        if (scope == null)
        {
            throw new ArgumentNullException(nameof(scope));
        }

        var keys = new SortedSet<string>(StringComparer.Ordinal);
        RequiredApproval? accountable = RequiredApprovalsOperation.AccountableHolder(snapshot, scope);
        string? held = accountable?.ApproverRoleKey ?? accountable?.ApproverOwnerRoleKey;
        if (held != null && (SnapshotRead.FindActive(snapshot, "role", held) != null || SnapshotRead.FindActive(snapshot, "owner-role", held) != null))
        {
            keys.Add(held);
        }

        if (SnapshotRead.FindActive(snapshot, "role", EngineKeys.ChangeManagerRole) != null)
        {
            keys.Add(EngineKeys.ChangeManagerRole);
        }

        return keys.ToArray();
    }

    // The separation rules in force for change authorization that keep this attester from attesting the change: the keys
    // of the rows that refuse, sorted, or none (security review of wave 5). An attestation stands where the change
    // authorization decision's approval would (28 Q22), so the rules at the change's tier and target stage judge the
    // attester as OP-03 judges an approver, compared with the change's creator and the person it was drafted for. A
    // refusing row, or an exception row (no exception decision applies to an attestation), refuses; a flagging row does
    // not. Without a known creator the proposer rows cannot compare, so they do not refuse. The write guard refuses an
    // attestation with these (change.attester-separation), and the change page's read (canAttest) asks the same, so the
    // page never offers an attestation the engine then refuses.
    public static IReadOnlyList<string> AttesterSeparationRuleKeys(ConfigurationSnapshot snapshot, ChangeAuthorizationFact fact, string attesterPrincipalId)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        if (fact == null)
        {
            throw new ArgumentNullException(nameof(fact));
        }

        if (string.IsNullOrEmpty(attesterPrincipalId))
        {
            throw new ArgumentException("The attester is named by their principal ID.", nameof(attesterPrincipalId));
        }

        var refusing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string proposer in fact.ProposerPrincipalIds)
        {
            var request = new ApprovalStatusRequest(
                Array.Empty<RequiredApproval>(),
                Array.Empty<ApprovalFact>(),
                EngineKeys.ChangeAuthorizationDecisionType,
                fact.TierKey,
                fact.TargetStageKey,
                new SeparationFacts(proposerPrincipalId: proposer));
            SeparationVerdict verdict = ApprovalStatusOperation.Separation(snapshot, request, attesterPrincipalId, new List<RuleTrace>());
            refusing.UnionWith(verdict.RuleKeys);
        }

        return refusing.ToArray();
    }

    // One stored Evidence Link of a change as OP-14 reads it, or null when the row is not an authorization fact (it does
    // not set the three columns). The recorder is the row's own stamp: a class A row is written once, so Performed By is
    // who wrote it. The principal kind follows from the actor kind, as the caller resolution makes it: a pipeline or the
    // approval runner is a workload principal, a person or an AI client for a person a user, an agent identity an agent.
    // The attester's role and the person's own entry were checked when the engine wrote the fact (the guard refuses the
    // write otherwise), so a fact the engine stamped carries them; a row the engine never stamped carries neither.
    public static AuthorizationFact? FactFromRow(string rowId, JsonTreeNode columns)
    {
        if (string.IsNullOrEmpty(rowId))
        {
            throw new ArgumentException("A fact names its Evidence Link row.", nameof(rowId));
        }

        if (columns == null || columns.Kind != JsonTreeKind.Object)
        {
            throw new ArgumentException("The row is a JSON object of its columns.", nameof(columns));
        }

        if (!EngineContract.AuthorizationFactSourceKinds.TryParse(Text(columns, "authorizationSourceKind"), out AuthorizationFactSourceKind source)
            || !EngineContract.AuthorizationStates.TryParse(Text(columns, "authorizationState"), out AuthorizationState state)
            || Utc(Text(columns, "reportedOn")) is not DateTime reportedOn)
        {
            return null;
        }

        bool stamped = Text(columns, "engineCheckedOn") != null;
        ActorKindMeaning actor = EngineContract.ActorKindMeanings.TryParse(Text(columns, "performedByActorKind"), out ActorKindMeaning parsed) ? parsed : ActorKindMeaning.Engine;
        PrincipalKind principal = actor switch
        {
            ActorKindMeaning.Person or ActorKindMeaning.AiClientForPerson => PrincipalKind.User,
            ActorKindMeaning.AgentIdentity => PrincipalKind.AgentIdentity,
            _ => PrincipalKind.ServicePrincipal,
        };
        bool byThePerson = stamped && actor == ActorKindMeaning.Person
            && string.Equals(Text(columns, "createdByPrincipal"), Text(columns, "performedByPrincipal"), StringComparison.OrdinalIgnoreCase);
        string? url = Text(columns, "url");
        return new AuthorizationFact(
            rowId,
            source,
            state,
            url != null && url.StartsWith("https://", StringComparison.Ordinal),
            reportedOn,
            actor,
            principal,
            attesterHoldsRole: source == AuthorizationFactSourceKind.Attestation && stamped,
            attestedByThePerson: source == AuthorizationFactSourceKind.Attestation && byThePerson);
    }

    private static string? Text(JsonTreeNode columns, string name)
    {
        return columns.TryGetMember(name, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String && value.GetString().Length > 0 ? value.GetString() : null;
    }

    private static DateTime? Utc(string? text)
    {
        return text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime value)
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : null;
    }
}

public static partial class WriteGuardOperation
{
    private sealed partial class GuardRun
    {
        // ---- O20 Evidence Link: a linked change's authorization fact (document 25, OP-14 and B25-26) ----

        // An authorization fact is an Evidence Link on a change request with link kind itsm-authorization and the three
        // Authorization columns. Only the change authorization step writes one, with the facts it read
        // (facts.changeAuthorization); the link kind and the columns are refused on any other write. Class A keeps every
        // fact: a later report is a new row. The step's caller is judged as OP-14 judges a fact, so a fact the guard lets
        // through always counts:
        // - an AI client or an agent never reports or attests a change's authorization (AI never attests);
        // - itsm-step comes only from a pipeline workload (a service principal or managed identity) holding the
        //   authorization reporter role through a current workload grant;
        // - attestation comes only from a person signed in as a user, on their own entry, who holds an attester role for the
        //   change now (change.attester-not-in-role).
        // And the change: in linked mode only (change.not-linked), and a number the report names must be the change's own
        // (change.external-number-mismatch). An engine write never authorizes a change.
        private void AuthorizationFact()
        {
            bool columns = LinkedChanges.FactColumns.Any(c => _after.TryGetMember(c, out _));
            string? kind = Text(Column("linkKind"), null);
            bool reservedKind = string.Equals(kind, EngineKeys.ItsmAuthorizationLinkKind, StringComparison.Ordinal);
            if (!columns && !reservedKind)
            {
                return;
            }

            foreach (string column in LinkedChanges.FactColumns)
            {
                _handled.Add(column);
            }

            ChangeAuthorizationFact? fact = _request.ChangeAuthorization;
            if (Nested || fact == null)
            {
                Refuse(
                    ReasonCodes.EngineEffectOnly,
                    "An authorization fact (link kind " + Quote(EngineKeys.ItsmAuthorizationLinkKind) + " with its Authorization columns) is written only by the change authorization step, never from another write.",
                    kind ?? LinkedChanges.FactColumns[0]);
                return;
            }

            string[] missing = LinkedChanges.FactColumns.Where(c => Text(_after, c) == null).ToArray();
            if (!reservedKind || missing.Length > 0)
            {
                throw OperationStop.Input(
                    ReasonCodes.InputRequired,
                    "An authorization fact has link kind " + Quote(EngineKeys.ItsmAuthorizationLinkKind) + " and sets authorizationSourceKind, authorizationState and reportedOn"
                    + (missing.Length > 0 ? "; this write leaves " + string.Join(", ", missing) + " empty." : "; this write names link kind " + Quote(kind ?? "none") + "."),
                    missing.FirstOrDefault() ?? "linkKind");
            }

            string? subject = Text(Column("subjectChangeRequest"), null);
            if (!string.Equals(Text(Column("subjectKind"), null), "change-request", StringComparison.Ordinal) || subject == null
                || !string.Equals(subject, fact.ChangeRequestId, StringComparison.OrdinalIgnoreCase))
            {
                throw OperationStop.Input(
                    ReasonCodes.InputMalformed,
                    "An authorization fact is about a change request: subjectKind change-request and subjectChangeRequest " + fact.ChangeRequestId + ", the change facts.changeAuthorization names.",
                    "subjectChangeRequest");
            }

            AuthorizationFactSourceKind source = ContractValue(EngineContract.AuthorizationFactSourceKinds, "authorizationSourceKind");
            ContractValue(EngineContract.AuthorizationStates, "authorizationState");
            if (Utc(_after, "reportedOn") == null)
            {
                throw OperationStop.Input(ReasonCodes.InputMalformed, "input.after.reportedOn must be a UTC date-time such as 2026-11-27T09:00:00Z.", "reportedOn");
            }

            Reporter(source, fact);
            if (fact.ChangeManagementMode != ChangeManagementMode.Linked)
            {
                Refuse(
                    ReasonCodes.ChangeNotLinked,
                    "The change request is in built-in mode: its approvals run in the product, so no change tool or attester reports its authorization.",
                    fact.ChangeRequestId);
            }

            // The change tool's report always names the change's number (security review of wave 5): a workload grant
            // is not scoped to a portfolio, so a report that names no number, or another one, is never this change's.
            if (source == AuthorizationFactSourceKind.ItsmStep && fact.ChangeManagementMode == ChangeManagementMode.Linked && fact.ReportedExternalNumber == null)
            {
                Refuse(
                    ReasonCodes.ChangeExternalNumberMismatch,
                    "The change tool's report names no change number, and this change request records "
                    + (fact.ChangeExternalNumber == null ? "none" : Quote(fact.ChangeExternalNumber.Trim())) + ", so the report cannot be matched to it.",
                    fact.ChangeRequestId);
            }
            else if (fact.ReportedExternalNumber != null && !string.Equals(fact.ReportedExternalNumber.Trim(), fact.ChangeExternalNumber?.Trim(), StringComparison.Ordinal))
            {
                Refuse(
                    ReasonCodes.ChangeExternalNumberMismatch,
                    "The report names change number " + Quote(fact.ReportedExternalNumber.Trim()) + ", and this change request records "
                    + (fact.ChangeExternalNumber == null ? "none" : Quote(fact.ChangeExternalNumber.Trim())) + ", so it is not this change's report.",
                    fact.ChangeRequestId);
            }
        }

        // Who may write an authorization fact of this source kind (OP-14 rules 3 and 4; RA-07 for the workload).
        private void Reporter(AuthorizationFactSourceKind source, ChangeAuthorizationFact fact)
        {
            if (ContractFacts.IsAiActor(_actor.ActorKind) || _actor.PrincipalKind == PrincipalKind.AgentIdentity || _actor.PrincipalKind == PrincipalKind.AgentUser)
            {
                Refuse(ReasonCodes.ChangeAuthorizationSource, "An AI client or an agent never reports or attests a change's authorization: AI never attests.", null);
                return;
            }

            if (source == AuthorizationFactSourceKind.ItsmStep)
            {
                bool workload = _actor.PrincipalKind == PrincipalKind.ServicePrincipal || _actor.PrincipalKind == PrincipalKind.ManagedIdentity;
                if (_actor.ActorKind != ActorKindMeaning.Pipeline || !workload)
                {
                    Refuse(ReasonCodes.ChangeAuthorizationSource, "An ITSM step fact comes only from the change tool's step, an app-only workload caller; a person attests instead.", null);
                }
                else if (!_actor.HoldsRole(EngineKeys.AuthorizationReporterRole))
                {
                    Refuse(
                        ReasonCodes.ActorWorkloadGrantMissing,
                        "The app-only caller holds no current workload grant of " + EngineKeys.AuthorizationReporterRole + ", so it cannot report a change's authorization.",
                        EngineKeys.AuthorizationReporterRole);
                }
                else
                {
                    _trace.Add(new RuleTrace("Role", EngineKeys.AuthorizationReporterRole, RuleTraceRole.Matched));
                }

                return;
            }

            if (_actor.ActorKind != ActorKindMeaning.Person || !ContractFacts.CanApprove(_actor.PrincipalKind))
            {
                Refuse(ReasonCodes.ChangeAuthorizationSource, "An attestation comes only from a person signed in as a user, on their own entry.", null);
                return;
            }

            if (!fact.AttesterHoldsRole || fact.AttesterRoleKeys.Count == 0)
            {
                Refuse(
                    ReasonCodes.ChangeAttesterNotInRole,
                    fact.AttesterCannotAct && fact.AttesterRoleKeys.Count > 0
                        ? "The person holds an owner role that attests this change, but can no longer act on it (their confirmed leave has begun, or their account is disabled or deleted), so the attestation is refused."
                        : "The person does not hold an attester role for this change now ("
                          + (fact.AttesterRoleKeys.Count == 0 ? "none is named in its scope" : string.Join(" or ", fact.AttesterRoleKeys.Select(Quote))) + "), so the attestation is refused.",
                    fact.ChangeRequestId);
                return;
            }

            foreach (string role in fact.AttesterRoleKeys)
            {
                _trace.Add(new RuleTrace(SnapshotRead.FindActive(_snapshot, "role", role) != null ? "Role" : "Owner Role", role, RuleTraceRole.Matched));
            }

            AttesterSeparation(fact);
        }

        // An attestation stands where the change authorization decision's approval would (28 Q22), so the separation rules
        // in force for change authorization judge the attester (LinkedChanges.AttesterSeparationRuleKeys, the helper the
        // change page's read also asks).
        private void AttesterSeparation(ChangeAuthorizationFact fact)
        {
            IReadOnlyList<string> refusing = LinkedChanges.AttesterSeparationRuleKeys(_snapshot, fact, _actor.PrincipalId);
            if (refusing.Count == 0)
            {
                return;
            }

            foreach (string key in refusing)
            {
                _trace.Add(new RuleTrace("Separation Rule", key, RuleTraceRole.Won));
            }

            string[] labels = refusing.Select(key => SnapshotRead.Find(_snapshot, "separation-rule", key) is SnapshotRow rule && SnapshotRead.Text(rule, "label") is string label ? label : key).ToArray();
            Refuse(
                ReasonCodes.ChangeAttesterSeparation,
                "The person created this change, or it was drafted for them, and the separation rule " + string.Join(" and ", labels.Select(Quote)) + " keeps them from authorizing it. Another attester attests it.",
                fact.ChangeRequestId);
        }

        private T ContractValue<T>(ContractList<T> list, string column)
            where T : struct, Enum
        {
            string? text = Text(_after, column);
            if (!list.TryParse(text, out T value))
            {
                throw OperationStop.Input(
                    ReasonCodes.InputContractValueUnknown,
                    "input.after." + column + " is " + Quote(text ?? "empty") + ", which is not one of " + string.Join(", ", list.WireValues) + ".",
                    column);
            }

            return value;
        }

        // ---- O11 Change Request: the mode (document 25, B25-26; 28 Q2) ----

        // A change keeps the change management mode it was created with: the most specific row on its portfolio path when
        // it was created. A later narrowing row, or any writer, never moves it, so a linked change never starts approvals
        // in the product and a built-in change never loses them.
        //
        // The engine sets the mode (security review of wave 5; document 25, B25-26): a create takes the mode the
        // application's portfolio path gives (facts.applicationChangeMode, built-in when it is not known), and a mode
        // the caller names must be that one. An update that moves the change to another application is refused when that
        // application's path gives another mode, so a change drafted on a linked portfolio's application never reaches a
        // built-in application without its approvals.
        private void ChangeModeFixed()
        {
            string builtIn = EngineContract.ChangeManagementModes.ToWire(ChangeManagementMode.BuiltIn);
            string pathMode = _request.ApplicationChangeMode.HasValue ? EngineContract.ChangeManagementModes.ToWire(_request.ApplicationChangeMode.Value) : builtIn;
            bool named = _after.TryGetMember("mode", out JsonTreeNode? mode);
            string? given = named && mode!.Kind == JsonTreeKind.String ? mode.GetString() : null;
            if (Op == WriteOperation.Create)
            {
                if (Nested)
                {
                    return;
                }

                if (named && !string.Equals(given, pathMode, StringComparison.Ordinal))
                {
                    Refuse(
                        ReasonCodes.ChangeModeFixed,
                        "A new " + EntityName + " takes the change management mode of its application's portfolio, " + pathMode.Replace('-', ' ') + " mode; this write names "
                            + (given == null ? "no mode" : given.Replace('-', ' ') + " mode") + ".",
                        null);
                    return;
                }

                if (!named && _request.ApplicationChangeMode.HasValue)
                {
                    Set("mode", JsonTreeNode.FromString(pathMode));
                }

                return;
            }

            if (Op != WriteOperation.Update)
            {
                return;
            }

            string? was = Text(_before, "mode");
            if (named && was != null && !string.Equals(given, was, StringComparison.Ordinal))
            {
                Refuse(ReasonCodes.ChangeModeFixed, "This " + EntityName + " was created in " + was.Replace('-', ' ') + " mode, and a change request keeps that mode.", _request.RowId);
                return;
            }

            string? app = Text(_after, "businessApplication");
            if (Nested || app == null || string.Equals(app, Text(_before, "businessApplication"), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string kept = was ?? builtIn;
            if (!string.Equals(kept, pathMode, StringComparison.Ordinal))
            {
                Refuse(
                    ReasonCodes.ChangeModeFixed,
                    "This " + EntityName + " is in " + kept.Replace('-', ' ') + " mode, and Business Application " + app + " is in a portfolio with " + pathMode.Replace('-', ' ')
                        + " mode, so the change cannot move to it. Start a new change for that application.",
                    _request.RowId);
            }
        }

        // The change request is in linked mode, as the store holds it.
        private bool LinkedChange()
        {
            return string.Equals(Text(_before, "mode"), EngineContract.ChangeManagementModes.ToWire(ChangeManagementMode.Linked), StringComparison.Ordinal);
        }
    }
}
