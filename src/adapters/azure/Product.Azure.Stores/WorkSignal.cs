using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Product.Azure.Stores;

// The work signals (demo idle cost, 2026-12-11): one flag per outbox, kept outside the database, that says whether the
// approval runner's next poll may find work. The runner's flows poll both claims routes every five minutes, and nearly
// every poll finds nothing; with a signal an idle poll answers from the flag alone, so it never opens the database and a
// serverless Azure SQL database can pause while nobody uses the install.
//
// The rules, which keep work from ever being lost:
// - Raised (work waiting) after every commit that adds an outbox row, after every change that puts a row back to
//   pending (a release, an admin's retry), after an activation (a new configuration may change who the runner is), and
//   by the daily check after it runs. A raise always changes the signal's tag.
// - Cleared (idle) only by a claim that ran on the database, found nothing to lease and saw every claimable row, and
//   only with a conditional write on the tag that claim read before it read the outbox: a raise in between changes the
//   tag, so the clear fails and the signal stays raised.
// - Idle carries a wake time: the earliest lease end of a claimed row, for the approval outbox also the earliest Expires
//   On of a pending Approval Record, and never later than the longest idle time the host allows. From the wake time on,
//   a poll runs on the database again.
// - A signal that cannot be read, or that was never written, counts as work waiting. A failed raise is logged; the wake
//   time cap and the daily check's raise bound how long its work can wait.
//
// The signal holds no ID, no name and no text a person wrote: a state, times, the configuration version number and a
// salted hash of the runner's object ID.

// The outboxes a runner polls.
public enum WorkSignalKind
{
    // The approval outbox (ApprovalOutbox.cs): approval cards.
    Approval,

    // The notice outbox (NoticeOutbox.cs): reminder, escalation and flag notices.
    Notice,
}

public static class WorkSignalKinds
{
    public static readonly IReadOnlyList<WorkSignalKind> All = new[] { WorkSignalKind.Approval, WorkSignalKind.Notice };

    // The signal's name: the blob name without its extension, and the word in logs.
    public static string Name(WorkSignalKind kind)
    {
        return kind == WorkSignalKind.Approval ? "approval-outbox" : "notice-outbox";
    }
}

// What a claim that found nothing writes when it clears a signal.
public sealed class WorkSignalIdle
{
    public WorkSignalIdle(DateTime clearedOnUtc, DateTime? wakeAtUtc, int configurationVersion, string runnerHash)
    {
        if (string.IsNullOrEmpty(runnerHash))
        {
            throw new ArgumentException("An idle signal names the runner it was cleared for, by its hash.", nameof(runnerHash));
        }

        ClearedOnUtc = Utc(clearedOnUtc);
        WakeAtUtc = wakeAtUtc.HasValue ? Utc(wakeAtUtc.Value) : null;
        ConfigurationVersion = configurationVersion;
        RunnerHash = runnerHash;
    }

    public DateTime ClearedOnUtc { get; }

    // From this moment a poll runs on the database again (a lease ends, a request expires, or the idle cap). Null: no
    // moment; only a raise wakes it.
    public DateTime? WakeAtUtc { get; }

    // The configuration version the clearing claim ran under, which an idle answer carries in its envelope. An activation
    // raises every signal, so an idle signal never names a version that is no longer in force.
    public int ConfigurationVersion { get; }

    // The salted hash of the object ID the clearing claim resolved as the approval runner. An idle answer goes only to
    // that caller; any other caller's poll runs on the database, where the configuration in force decides.
    public string RunnerHash { get; }

    // True when a poll at nowUtc may be answered from this signal.
    public bool HoldsAt(DateTime nowUtc)
    {
        return !WakeAtUtc.HasValue || Utc(nowUtc) < WakeAtUtc.Value;
    }

    public override string ToString()
    {
        return "idle until " + (WakeAtUtc.HasValue ? WakeAtUtc.Value.ToString("O", CultureInfo.InvariantCulture) : "raised") + " (version " + ConfigurationVersion.ToString(CultureInfo.InvariantCulture) + ")";
    }

    private static DateTime Utc(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}

// One read of a signal.
public sealed class WorkSignalState
{
    // The tag of a signal never written: a clear with it creates the signal only if nothing wrote it meanwhile.
    public const string AbsentTag = "absent";

    private WorkSignalState(string? tag, WorkSignalIdle? idle, bool readable)
    {
        Tag = tag;
        Idle = idle;
        Readable = readable;
    }

    // The version of the signal this read saw, for a conditional clear; null when the signal could not be read.
    public string? Tag { get; }

    // The idle record, or null when work may be waiting.
    public WorkSignalIdle? Idle { get; }

    // False when the signal could not be read: work may be waiting, and no clear is made.
    public bool Readable { get; }

    public static WorkSignalState Unreadable { get; } = new(null, null, false);

    public static WorkSignalState Absent { get; } = new(AbsentTag, null, true);

    public static WorkSignalState Waiting(string tag)
    {
        return new WorkSignalState(tag ?? throw new ArgumentNullException(nameof(tag)), null, true);
    }

    public static WorkSignalState IdleSince(string tag, WorkSignalIdle idle)
    {
        return new WorkSignalState(tag ?? throw new ArgumentNullException(nameof(tag)), idle ?? throw new ArgumentNullException(nameof(idle)), true);
    }

    public override string ToString()
    {
        return !Readable ? "unreadable" : Idle == null ? "waiting (" + Tag + ")" : Idle + " (" + Tag + ")";
    }
}

// A store of the signals. Implementations never throw from Raise: a failure is logged and the rules above bound its cost.
public interface IWorkSignal
{
    // False for the default store, which keeps no signal: every poll then runs on the database, as before.
    bool Enabled { get; }

    // Work may be waiting. Called after the commit or change that made it, never inside a database transaction.
    void Raise(WorkSignalKind kind);

    // The signal as it is now. Never throws: an error is WorkSignalState.Unreadable.
    Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken);

    // Writes the idle record only when the signal still has the tag read before (AbsentTag: when it still does not
    // exist). False when it changed, or the write failed. Never throws.
    Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken);
}

// No signal (the default, and a local run's): every poll counts as work waiting, and nothing is ever cleared.
public sealed class NoWorkSignal : IWorkSignal
{
    public static readonly NoWorkSignal Instance = new();

    private NoWorkSignal()
    {
    }

    public bool Enabled => false;

    public void Raise(WorkSignalKind kind)
    {
    }

    public Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
    {
        return Task.FromResult(WorkSignalState.Unreadable);
    }

    public Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }
}

// The signals in this process's memory: for tests, and for a single process that is the only writer of its store. Not
// for the Functions app, whose instances share nothing in memory (BlobWorkSignal there).
public sealed class MemoryWorkSignal : IWorkSignal
{
    private readonly object _gate = new();
    private readonly Dictionary<WorkSignalKind, Entry> _entries = new();
    private long _next;

    public bool Enabled => true;

    // How many raises each signal has had, for tests.
    public int Raises(WorkSignalKind kind)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(kind, out Entry? entry) ? entry.Raises : 0;
        }
    }

    public void Raise(WorkSignalKind kind)
    {
        lock (_gate)
        {
            Entry entry = Get(kind);
            entry.Tag = NextTag();
            entry.Idle = null;
            entry.Raises++;
        }
    }

    public Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(kind, out Entry? entry) || entry.Tag == null)
            {
                return Task.FromResult(WorkSignalState.Absent);
            }

            return Task.FromResult(entry.Idle == null ? WorkSignalState.Waiting(entry.Tag) : WorkSignalState.IdleSince(entry.Tag, entry.Idle));
        }
    }

    public Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(tag) || idle == null)
        {
            return Task.FromResult(false);
        }

        lock (_gate)
        {
            Entry entry = Get(kind);
            string current = entry.Tag ?? WorkSignalState.AbsentTag;
            if (!string.Equals(current, tag, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            entry.Tag = NextTag();
            entry.Idle = idle;
            return Task.FromResult(true);
        }
    }

    private Entry Get(WorkSignalKind kind)
    {
        if (!_entries.TryGetValue(kind, out Entry? entry))
        {
            entry = new Entry();
            _entries.Add(kind, entry);
        }

        return entry;
    }

    private string NextTag()
    {
        return "m" + (++_next).ToString(CultureInfo.InvariantCulture);
    }

    private sealed class Entry
    {
        public string? Tag { get; set; }

        public WorkSignalIdle? Idle { get; set; }

        public int Raises { get; set; }
    }
}
