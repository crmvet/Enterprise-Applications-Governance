using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;

namespace Product.Azure.Stores;

// The notice outbox (wave 10, W10-03; claim C-094): one row per notice the daily due-state refresh records, so the
// approval runner's third flow can pull it and deliver it by Outlook email or a Teams chat message (document 23, S2 step
// 5). The refresh records each reminder, repeat, escalation, overdue, expired and flag notice as an Audit Entry with the
// operation reminder-sent or flag-notice-sent; until this table nothing delivered them. A row holds IDs, states and times
// only: never a name, a subject line or any other text a person wrote. The row store writes it in the same database
// transaction as the Audit Entry (the commit hook in RowStore), so a committed notice always has its row and a rolled back
// refresh leaves none.
//
// It mirrors the approval outbox (ApprovalOutbox.cs): the same lease, attempts, compare and set on the row version, and
// failed after the last attempt. It differs in its ends: a notice is settled once it is sent (the runner reported the
// message out) or skipped (the host found nobody to tell, no subject, or a demo rule held it back), and a settled row
// never changes again. The engine knows nothing of it: it is a host table (host.NoticeOutbox on Azure SQL, NoticeOutbox
// in SQLite) outside the entity catalog, so engine dumps and the parity tests with the in-memory store leave it out.

// The states of a notice outbox row.
public static class NoticeOutboxStates
{
    // Waiting for the runner to claim it.
    public const string Pending = "pending";

    // Leased to one runner call until Claimed Until. A lease that runs out makes the row claimable again.
    public const string Claimed = "claimed";

    // The runner reported the message out (Message Ref). Settled.
    public const string Sent = "sent";

    // The runner gave the row back as many times as the host allows, so it stopped trying. An admin looks at it.
    public const string Failed = "failed";

    // The host found no message to send (Skip Reason). Settled.
    public const string Skipped = "skipped";

    public static readonly IReadOnlyList<string> All = new ReadOnlyCollection<string>(new[] { Pending, Claimed, Sent, Failed, Skipped });

    // True when the row is settled: sent or skipped. A settled row never changes again.
    public static bool IsSettled(string state)
    {
        return state == Sent || state == Skipped;
    }
}

// Why the host settled a notice with no message. A closed list, so nothing a person wrote reaches the table or the log.
public static class NoticeSkipReasons
{
    // The notice names no person, and no Entra group is bound to the roles it names.
    public const string NoRecipient = "no-recipient";

    // The Audit Entry or the record the notice is about no longer exists.
    public const string NoSubject = "no-subject";

    // A demo install with a presenter: no demo persona is among the people the notice tells.
    public const string NoPersona = "no-persona";

    // A demo install with a presenter: the notice was recorded before the presenter's start.
    public const string BeforePresenter = "before-presenter";

    // A demo install with a presenter: the day's notices for the presenter are used up.
    public const string DemoCap = "demo-cap";

    public static readonly IReadOnlyList<string> All = new ReadOnlyCollection<string>(new[] { NoRecipient, NoSubject, NoPersona, BeforePresenter, DemoCap });
}

// One notice outbox row. Immutable: a change is a new item with the next row version, written with a compare and set on
// the version it was read with.
public sealed class NoticeOutboxItem
{
    public NoticeOutboxItem(
        string auditEntryId,
        DateTime enqueuedOnUtc,
        string state,
        string? claimId,
        DateTime? claimedUntilUtc,
        int attempts,
        string? messageRef,
        string? runnerRunUrl,
        string? skipReason,
        DateTime updatedOnUtc,
        long rowVersion)
    {
        if (string.IsNullOrEmpty(auditEntryId))
        {
            throw new ArgumentException("A notice outbox row names its Audit Entry.", nameof(auditEntryId));
        }

        if (state == null || !NoticeOutboxStates.All.Contains(state))
        {
            throw new ArgumentException("The notice outbox state \"" + state + "\" is not one of " + string.Join(", ", NoticeOutboxStates.All) + ".", nameof(state));
        }

        if (!string.IsNullOrEmpty(skipReason) && !NoticeSkipReasons.All.Contains(skipReason))
        {
            throw new ArgumentException("The skip reason \"" + skipReason + "\" is not one of " + string.Join(", ", NoticeSkipReasons.All) + ".", nameof(skipReason));
        }

        AuditEntryId = auditEntryId;
        EnqueuedOnUtc = Utc(enqueuedOnUtc);
        State = state;
        ClaimId = string.IsNullOrEmpty(claimId) ? null : claimId;
        ClaimedUntilUtc = claimedUntilUtc.HasValue ? Utc(claimedUntilUtc.Value) : null;
        Attempts = attempts;
        MessageRef = string.IsNullOrEmpty(messageRef) ? null : messageRef;
        RunnerRunUrl = string.IsNullOrEmpty(runnerRunUrl) ? null : runnerRunUrl;
        SkipReason = string.IsNullOrEmpty(skipReason) ? null : skipReason;
        UpdatedOnUtc = Utc(updatedOnUtc);
        RowVersion = rowVersion;
    }

    public string AuditEntryId { get; }

    // When the refresh recorded the notice (the Audit Entry's Occurred On): the claim order.
    public DateTime EnqueuedOnUtc { get; }

    public string State { get; }

    // The lease of the runner call that claimed the row last.
    public string? ClaimId { get; }

    public DateTime? ClaimedUntilUtc { get; }

    // How many times a runner gave the row back (release, or a lease that ran out).
    public int Attempts { get; }

    // The runner's reference of the message it sent: its run name and the item's place in the run.
    public string? MessageRef { get; }

    // An https link to the runner's run that sent the message.
    public string? RunnerRunUrl { get; }

    // Why the host skipped the row (NoticeSkipReasons), only when it is skipped.
    public string? SkipReason { get; }

    public DateTime UpdatedOnUtc { get; }

    // Starts at 1 and grows by 1 on every change.
    public long RowVersion { get; }

    // The same row with these values and the next row version.
    public NoticeOutboxItem Next(string state, DateTime updatedOnUtc, string? claimId, DateTime? claimedUntilUtc, int attempts, string? messageRef, string? runnerRunUrl, string? skipReason = null)
    {
        return new NoticeOutboxItem(AuditEntryId, EnqueuedOnUtc, state, claimId, claimedUntilUtc, attempts, messageRef, runnerRunUrl, skipReason, updatedOnUtc, RowVersion + 1);
    }

    public override string ToString()
    {
        return "notice outbox " + AuditEntryId + " " + State + " (version " + RowVersion.ToString(CultureInfo.InvariantCulture) + ")";
    }

    private static DateTime Utc(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}

// A notice outbox write that goes into an engine commit: a new pending row for a notice Audit Entry. Idempotent: a row
// is never opened twice.
public sealed class NoticeOutboxWrite
{
    private NoticeOutboxWrite(string auditEntryId, DateTime enqueuedOnUtc)
    {
        AuditEntryId = auditEntryId;
        EnqueuedOnUtc = enqueuedOnUtc.Kind == DateTimeKind.Utc ? enqueuedOnUtc : DateTime.SpecifyKind(enqueuedOnUtc, DateTimeKind.Utc);
    }

    public string AuditEntryId { get; }

    public DateTime EnqueuedOnUtc { get; }

    public static NoticeOutboxWrite Enqueue(string auditEntryId, DateTime occurredOnUtc)
    {
        if (string.IsNullOrEmpty(auditEntryId))
        {
            throw new ArgumentException("A notice outbox row names its Audit Entry.", nameof(auditEntryId));
        }

        return new NoticeOutboxWrite(auditEntryId, occurredOnUtc);
    }

    public override string ToString()
    {
        return "enqueue notice " + AuditEntryId;
    }
}

// The commit hook: the notice outbox rows an engine commit implies. It reads only the Audit Entry inserts of the commit
// and decides nothing about notices: the engine already chose them, their people and their channel.
public static class NoticeOutboxHook
{
    public const string AuditEntryEntity = "audit-entry";

    // The Audit Entry operations of a notice (EngineRuntime.ReminderSentOperation, FlagNoticeSentOperation and
    // OutcomeNoticeSentOperation).
    public static readonly IReadOnlyList<string> NoticeOperations = new ReadOnlyCollection<string>(new[] { "reminder-sent", "flag-notice-sent", "outcome-notice-sent" });

    public static IReadOnlyList<NoticeOutboxWrite> Plan(IReadOnlyList<RowChange> changes, DateTime nowUtc)
    {
        if (changes == null)
        {
            throw new ArgumentNullException(nameof(changes));
        }

        var writes = new List<NoticeOutboxWrite>();
        foreach (RowChange change in changes)
        {
            if (change.Kind != RowChangeKind.Insert || change.Columns == null || !string.Equals(change.Entity.Key, AuditEntryEntity, StringComparison.Ordinal))
            {
                continue;
            }

            string? operation = Text(change.Columns, "operation");
            if (operation != null && NoticeOperations.Contains(operation))
            {
                writes.Add(NoticeOutboxWrite.Enqueue(change.Id, Moment(change.Columns, "occurredOn") ?? nowUtc));
            }
        }

        return writes;
    }

    private static string? Text(JsonTreeNode columns, string name)
    {
        return columns.TryGetMember(name, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String ? value.GetString() : null;
    }

    private static DateTime? Moment(JsonTreeNode columns, string name)
    {
        string? text = Text(columns, name);
        return text != null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime value)
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : null;
    }
}

// The notice outbox rows a store keeps, read and changed outside engine transactions. Every change is a compare and set
// on the row version, so two runner calls never both win the same row.
public interface INoticeOutboxStore
{
    // One row, or null.
    NoticeOutboxItem? GetNoticeItem(string auditEntryId);

    // Rows a runner may claim now: pending, or claimed with a lease that ran out, oldest Enqueued On first.
    IReadOnlyList<NoticeOutboxItem> ClaimableNoticeItems(DateTime nowUtc, int limit);

    // Every row, oldest Enqueued On first, up to the limit. For admins and tests.
    IReadOnlyList<NoticeOutboxItem> NoticeItems(int limit);

    // The earliest Claimed Until of a claimed row, or null when no row is claimed (the work signal's wake time).
    DateTime? EarliestNoticeLeaseEnd();

    // How many rows are in each state, counted by the store over every row (the Admin page's delivery counts). A state
    // with no row is left out.
    IReadOnlyDictionary<string, int> NoticeCounts();

    // Writes next when the stored row still has the version next was made from (next.RowVersion - 1). False when
    // another call changed the row first, the row does not exist, or the row is settled: a settled row never changes
    // again, and the store refuses it whatever the caller checked.
    bool TrySetNoticeItem(NoticeOutboxItem next);
}

// What a notice outbox change did: the approval outbox's kinds (Done, Repeated, NotFound, StaleClaim), so the runner's
// routes answer both outboxes alike.
public sealed class NoticeOutboxResult
{
    public NoticeOutboxResult(ApprovalOutboxResultKind kind, NoticeOutboxItem? item)
    {
        Kind = kind;
        Item = item;
    }

    public ApprovalOutboxResultKind Kind { get; }

    // The row after the call, or null when it does not exist.
    public NoticeOutboxItem? Item { get; }
}

// The notice outbox's state changes for the runner's notice routes. The host decides which rows to offer and which to
// skip (it reads the Audit Entries and the records they name); this class only makes the leases and states safe under
// concurrent runner calls.
public sealed class NoticeOutbox
{
    private const int Retries = 5;

    private readonly INoticeOutboxStore _store;

    public NoticeOutbox(INoticeOutboxStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public NoticeOutboxItem? Get(string auditEntryId)
    {
        return string.IsNullOrEmpty(auditEntryId) ? null : _store.GetNoticeItem(auditEntryId);
    }

    public IReadOnlyList<NoticeOutboxItem> Candidates(DateTime nowUtc, int limit)
    {
        return _store.ClaimableNoticeItems(nowUtc, Math.Max(1, limit));
    }

    // The earliest lease end of a claimed row, or null (the work signal's wake time).
    public DateTime? EarliestLeaseEnd()
    {
        return _store.EarliestNoticeLeaseEnd();
    }

    // Leases a candidate to a new claim, as the approval outbox does: a row whose earlier lease ran out counts that as one
    // attempt, and a row that has used its attempts becomes failed instead. Null when another call changed the row first
    // or it is not claimable.
    public NoticeOutboxItem? TryClaim(NoticeOutboxItem candidate, string claimId, DateTime nowUtc, TimeSpan lease, int maxAttempts)
    {
        if (candidate == null)
        {
            throw new ArgumentNullException(nameof(candidate));
        }

        if (string.IsNullOrEmpty(claimId))
        {
            throw new ArgumentException("A claim has an ID.", nameof(claimId));
        }

        bool lapsed = candidate.State == NoticeOutboxStates.Claimed;
        if (!(candidate.State == NoticeOutboxStates.Pending || (lapsed && candidate.ClaimedUntilUtc.HasValue && candidate.ClaimedUntilUtc.Value <= nowUtc)))
        {
            return null;
        }

        int attempts = candidate.Attempts + (lapsed ? 1 : 0);
        if (attempts >= maxAttempts)
        {
            _store.TrySetNoticeItem(candidate.Next(NoticeOutboxStates.Failed, nowUtc, null, null, attempts, candidate.MessageRef, candidate.RunnerRunUrl));
            return null;
        }

        NoticeOutboxItem next = candidate.Next(NoticeOutboxStates.Claimed, nowUtc, claimId, nowUtc.Add(lease), attempts, null, null);
        return _store.TrySetNoticeItem(next) ? next : null;
    }

    // The runner sent the message for its claim. The same call again is a no-op; another claim, another message for the
    // same claim, or a row that moved on is a stale claim.
    public NoticeOutboxResult MarkSent(string auditEntryId, string claimId, string messageRef, string runnerRunUrl, DateTime nowUtc)
    {
        for (int i = 0; i < Retries; i++)
        {
            NoticeOutboxItem? item = Get(auditEntryId);
            if (item == null)
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.NotFound, null);
            }

            if (!string.Equals(item.ClaimId, claimId, StringComparison.Ordinal))
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.StaleClaim, item);
            }

            if (item.State == NoticeOutboxStates.Sent)
            {
                bool same = string.Equals(item.MessageRef, messageRef, StringComparison.Ordinal) && string.Equals(item.RunnerRunUrl, runnerRunUrl, StringComparison.Ordinal);
                return new NoticeOutboxResult(same ? ApprovalOutboxResultKind.Repeated : ApprovalOutboxResultKind.StaleClaim, item);
            }

            if (item.State != NoticeOutboxStates.Claimed)
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.StaleClaim, item);
            }

            NoticeOutboxItem next = item.Next(NoticeOutboxStates.Sent, nowUtc, item.ClaimId, item.ClaimedUntilUtc, item.Attempts, messageRef, runnerRunUrl);
            if (_store.TrySetNoticeItem(next))
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.Done, next);
            }
        }

        return new NoticeOutboxResult(ApprovalOutboxResultKind.StaleClaim, Get(auditEntryId));
    }

    // The runner gives its claim back (it could not send, or found no address): the row is pending again with one more
    // attempt, or failed once it has used its attempts. A sent row is settled, so a release of it is a stale claim.
    public NoticeOutboxResult Release(string auditEntryId, string claimId, DateTime nowUtc, int maxAttempts)
    {
        for (int i = 0; i < Retries; i++)
        {
            NoticeOutboxItem? item = Get(auditEntryId);
            if (item == null)
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.NotFound, null);
            }

            if (!string.Equals(item.ClaimId, claimId, StringComparison.Ordinal) || item.State != NoticeOutboxStates.Claimed)
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.StaleClaim, item);
            }

            int attempts = item.Attempts + 1;
            string state = attempts >= maxAttempts ? NoticeOutboxStates.Failed : NoticeOutboxStates.Pending;
            NoticeOutboxItem next = item.Next(state, nowUtc, null, null, attempts, item.MessageRef, item.RunnerRunUrl);
            if (_store.TrySetNoticeItem(next))
            {
                return new NoticeOutboxResult(ApprovalOutboxResultKind.Done, next);
            }
        }

        return new NoticeOutboxResult(ApprovalOutboxResultKind.StaleClaim, Get(auditEntryId));
    }

    // Settles the candidate a claim read and found no message for, with a reason from the closed list, as one compare and
    // set on the version it was read with: when another call changed the row first (another claim leased it), the row is
    // left as that call made it. False then, and for a settled candidate.
    public bool Skip(NoticeOutboxItem candidate, string reason, DateTime nowUtc)
    {
        if (candidate == null)
        {
            throw new ArgumentNullException(nameof(candidate));
        }

        if (!NoticeSkipReasons.All.Contains(reason))
        {
            throw new ArgumentException("A skip names one of " + string.Join(", ", NoticeSkipReasons.All) + ".", nameof(reason));
        }

        return !NoticeOutboxStates.IsSettled(candidate.State)
            && _store.TrySetNoticeItem(candidate.Next(NoticeOutboxStates.Skipped, nowUtc, null, null, candidate.Attempts, null, null, reason));
    }

    // Settles a row the host found no message for, with a reason from the closed list. A row that is settled already stays
    // as it is. False when the row does not exist, is settled already, or another call kept changing it.
    public bool Skip(string auditEntryId, string reason, DateTime nowUtc)
    {
        if (!NoticeSkipReasons.All.Contains(reason))
        {
            throw new ArgumentException("A skip names one of " + string.Join(", ", NoticeSkipReasons.All) + ".", nameof(reason));
        }

        for (int i = 0; i < Retries; i++)
        {
            NoticeOutboxItem? item = Get(auditEntryId);
            if (item == null || NoticeOutboxStates.IsSettled(item.State))
            {
                return false;
            }

            if (_store.TrySetNoticeItem(item.Next(NoticeOutboxStates.Skipped, nowUtc, null, null, item.Attempts, null, null, reason)))
            {
                return true;
            }
        }

        return false;
    }
}
