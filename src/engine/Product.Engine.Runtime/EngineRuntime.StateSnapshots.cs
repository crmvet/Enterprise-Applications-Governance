using System;
using System.Globalization;
using System.Linq;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;

namespace Product.Engine.Runtime;

public sealed partial class EngineRuntime
{
    // The entity of the daily state figures (O28; wave 8, W8-01).
    public const string StateSnapshotEntity = "state-snapshot";

    // The operation of the Audit Entry a new State Snapshot leaves (W8-01-3).
    public const string StateSnapshotTakenOperation = "state-snapshot-taken";

    // The key a day's State Snapshot carries, as the row's key and its Key column: "state-snapshot:2026-12-05".
    public static string StateSnapshotKey(string snapshotDay)
    {
        return StateSnapshotEntity + ":" + snapshotDay;
    }

    // Writes the day's State Snapshot (O28; wave 8, W8-01-3) as the engine's own nested write of the state-snapshot
    // operation, with an Audit Entry. The figures are the MCP core's (StateFigures): the counts the live measures make,
    // with snapshotDay, takenOn, trigger and figuresVersion. The runtime adds the key and the configuration version in
    // force. Only the engine itself records one (snapshot.engine-only); the host's timer, a platform admin's run and the
    // local server's command all record as the engine.
    //
    // Once a day: a second run on the same UTC day finds the day's row and writes nothing (the SQLite store refuses to
    // change a class A row, so it reads before it writes, never upserts; critique fix 7). Two runs racing on one day both
    // find none and both write; the unique Snapshot Day refuses the second at commit, the call's one retry then finds the
    // first one's row, and a conflict that outlives the retry reads as already taken too, never as a failure (critique fix
    // 1). The payload says { snapshotDay, taken, rowId }: taken is true only for the run that wrote the row.
    public RuntimeOutcome RecordStateSnapshot(CallerIdentity caller, JsonTreeNode figures, string? correlationId = null)
    {
        if (caller == null)
        {
            throw new ArgumentNullException(nameof(caller));
        }

        if (figures == null || figures.Kind != JsonTreeKind.Object)
        {
            throw new ArgumentException("The figures are a JSON object of the snapshot's columns.", nameof(figures));
        }

        string day = RuntimeJson.Text(figures, "snapshotDay") ?? throw new ArgumentException("The figures name their snapshotDay.", nameof(figures));
        if (day.Length != 10 || !DateTime.TryParseExact(day, "yyyy'-'MM'-'dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new ArgumentException("snapshotDay is a day, yyyy-mm-dd.", nameof(figures));
        }

        try
        {
            return Run(caller, SnapshotPurpose.Write, call =>
            {
                RequireSnapshotActor(call);
                StoredRow? taken = TakenOn(call.Tx, day);
                if (taken != null)
                {
                    return new CallAnswer(RuntimeOutcome.Allowed, taken.Id, false, SnapshotPayload(day, taken.Id, false));
                }

                string key = StateSnapshotKey(day);
                JsonTreeNode columns = RuntimeJson.Merge(figures, RuntimeJson.Object(
                    ("key", JsonTreeNode.FromString(key)),
                    ("configurationVersion", JsonTreeNode.FromInt64(call.Snapshot.VersionNumber))));
                WriteStep step = GuardedWrite(call, new WriteSpec(StateSnapshotEntity, WriteOperation.Create)
                {
                    Key = key,
                    After = columns,
                    Nested = true,
                    EngineOperation = EngineKeys.StateSnapshotOperation,
                })!;

                // Counts only, like the row: the day and what started it.
                WriteAudit(call, call.Snapshot, "State Snapshot", step.RowId, StateSnapshotTakenOperation, RuntimeJson.Object(
                    ("snapshotDay", JsonTreeNode.FromString(day)),
                    ("trigger", RuntimeJson.Text(RuntimeJson.Text(figures, "trigger")))), null, null);
                return new CallAnswer(RuntimeOutcome.Allowed, step.RowId, true, SnapshotPayload(day, step.RowId, true));
            }, correlationId);
        }
        catch (StoreConflictException)
        {
            // The second of two racing runs, after its retry: the day's row is the first one's.
            return new RuntimeOutcome(RuntimeOutcome.Allowed, Array.Empty<Reason>(), null, null, payload: SnapshotPayload(day, null, false));
        }
    }

    // The day's State Snapshot, read by its Snapshot Day: the promoted unique column (an index on Azure SQL, an expression
    // index on SQLite; EntityCatalog.IndexedReads).
    private static StoredRow? TakenOn(IRecordReader reader, string day)
    {
        return reader.QueryIn("state-snapshot", "snapshotDay", new[] { day }).FirstOrDefault();
    }

    // Only the engine's own scheduled work records the day's figures: the caller is the engine itself, on the engine's
    // entry. The guard holds the same rule for the row (snapshot.engine-only); this answers before any read.
    private static void RequireSnapshotActor(RuntimeCall call)
    {
        if (call.Actor.ActorKind == ActorKindMeaning.Engine && call.Caller.Entry == CallerEntry.Engine)
        {
            return;
        }

        throw CallFailure.Of(
            OperationOutcomes.Refused,
            ReasonCodes.SnapshotEngineOnly,
            "Only the engine's daily check records a State Snapshot. The caller is " + EngineContract.ActorKindMeanings.ToWire(call.Actor.ActorKind) + ".",
            "State Snapshot",
            null);
    }

    private static JsonTreeNode SnapshotPayload(string day, string? rowId, bool taken)
    {
        return RuntimeJson.Object(
            ("snapshotDay", JsonTreeNode.FromString(day)),
            ("taken", JsonTreeNode.FromBoolean(taken)),
            ("rowId", RuntimeJson.Text(rowId)));
    }
}
