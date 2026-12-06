using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Mcp.Core.Backend.InProcess;

// The state figures of the estate on one day (wave 8, W8-01-3): what the daily State Snapshot (O28) stores, what the
// newest window of get_measures and get_reporting reads live, and what an earlier window reads back from a snapshot. One
// place counts them, with the helpers the live measures use (OwnerGapsOf, MeasureContext.Documents, the gap check share,
// MeasureContext.AiDrafts), so a stored figure and a live one never differ in how they count. Counts only: no names, no
// people, and no record ID other than the gap check run.
internal static partial class ToolHandlers
{
    // The figures a snapshot of this build holds (O28 Figures Version). A later build that adds a figure raises it; a
    // reader treats a figure a snapshot lacks as no value.
    internal const int StateFiguresVersion = 1;

    // The State Snapshot columns of today, counted as the engine (InProcessBackend.TakeStateSnapshot): the figures with
    // snapshotDay (the UTC day), takenOn, trigger and figuresVersion. The runtime adds the key and the configuration
    // version (EngineRuntime.RecordStateSnapshot).
    internal static JsonTreeNode StateSnapshotColumns(ToolScope s, string trigger)
    {
        DateTime today = s.Now.Date;
        var c = new MeasureContext(s, new MeasureWindows(today, today, 1, 1));
        s.Call.PrefetchAll("owner-assignment");
        s.Call.PrefetchAll("document-link");
        s.Call.PrefetchAll("principal-reference");
        s.Call.PrefetchAll("approval-record");
        StateFigures figures = StateFigures.Count(c, today);
        var members = new List<KeyValuePair<string, JsonTreeNode>>
        {
            new("snapshotDay", JsonTreeNode.FromString(MeasureContext.Day(today))),
            new("takenOn", Js.Utc(s.Now)),
            new("trigger", JsonTreeNode.FromString(trigger)),
            new("figuresVersion", JsonTreeNode.FromInt64(StateFiguresVersion)),
        };
        members.AddRange(figures.Json().Members);
        return Js.Obj(members);
    }

    private sealed class StateFigures
    {
        public int RegisteredApplications { get; private set; }

        public long OwnerCovered { get; private set; }

        public long OwnerAll { get; private set; }

        public long DocumentsCurrentCount { get; private set; }

        public long DocumentsAll { get; private set; }

        // The latest finished gap check run's share: items registered, claimed or dismissed, of the items it saw. Null when
        // no run has finished.
        public (long Registered, long Seen, string RunId)? Share { get; private set; }

        public int ReviewsOpen { get; private set; }

        public int ReviewsOverdue { get; private set; }

        public int ApprovalsOpen { get; private set; }

        public int ApprovalsOverdue { get; private set; }

        public int AiDraftsWaiting { get; private set; }

        public List<(string? Tier, string? Stage, int Count)> ByTierStage { get; } = new();

        public List<(string? Portfolio, int Count, int OwnerGaps)> ByPortfolio { get; } = new();

        // The figures of the context's scope (the whole estate, or get_reporting's portfolio) on a day: what is open on it,
        // and what is past due before it (a review due today is not overdue; PastDue's rule on the day given).
        public static StateFigures Count(MeasureContext c, DateTime day)
        {
            var f = new StateFigures();
            ToolScope s = c.S;
            string today = MeasureContext.Day(day);
            List<StoredRow> apps = c.Rows("business-application").Where(a => a.Text("statusMeaning") == "registered").ToList();
            var gapApps = new HashSet<string>(OwnerGapsOf(s, apps).Select(g => g.App.Id), StringComparer.Ordinal);
            f.RegisteredApplications = apps.Count;
            f.OwnerAll = apps.Count;
            f.OwnerCovered = apps.Count - gapApps.Count;
            (int current, int all, _) = c.Documents();
            f.DocumentsCurrentCount = current;
            f.DocumentsAll = all;

            StoredRow? run = c.Rows("gap-check-run").Where(r => r.Text("finishedOn") != null).OrderBy(r => r.Text("finishedOn"), StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).LastOrDefault();
            if (run != null)
            {
                long seen = run.Number("itemsSeen") ?? 0;
                int open = c.Rows("claim").Count(cl => cl.Text("statusMeaning") == "open" && (cl.Text("lastSeenRun") == run.Id || cl.Text("gapCheckRun") == run.Id));
                f.Share = (Math.Max(0, seen - open), seen, run.Id);
            }

            foreach (StoredRow review in c.Rows("review").Where(r => r.Text("statusMeaning") == "due" && c.InScope(r.Text("businessApplication"))))
            {
                f.ReviewsOpen++;
                if (Js.ParseMoment(review.Text("dueOn")) is DateTime due && string.CompareOrdinal(MeasureContext.Day(due), today) < 0)
                {
                    f.ReviewsOverdue++;
                }
            }

            foreach (StoredRow record in c.Rows("approval-record").Where(r => r.Text("outcomeMeaning") == "pending" && c.InScope(ApprovalApp(c, r))))
            {
                f.ApprovalsOpen++;
                if (Js.ParseMoment(record.Text("expiresOn")) is DateTime expires && string.CompareOrdinal(MeasureContext.Day(expires), today) < 0)
                {
                    f.ApprovalsOverdue++;
                }
            }

            f.AiDraftsWaiting = c.AiDrafts().Count(d => d.Waiting && (c.Apps == null || c.InScope(d.Row.Entity == "business-application" ? d.Row.Id : ApplicationOf(s, d.Row))));

            foreach (IGrouping<(string?, string?), StoredRow> cell in apps.GroupBy(a => (a.Text("tier"), a.Text("lifecycleStage")))
                .OrderBy(g => TierRank(s, g.Key.Item1)).ThenBy(g => g.Key.Item1, StringComparer.Ordinal)
                .ThenBy(g => StageRank(s, g.Key.Item2)).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
            {
                f.ByTierStage.Add((cell.Key.Item1, cell.Key.Item2, cell.Count()));
            }

            foreach (IGrouping<string, StoredRow> portfolio in apps.GroupBy(a => a.Text("portfolio") ?? string.Empty, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                f.ByPortfolio.Add((portfolio.Key.Length == 0 ? null : portfolio.Key, portfolio.Count(), portfolio.Count(a => gapApps.Contains(a.Id))));
            }

            return f;
        }

        // The application an approval record is about: its decision's subject.
        public static string? ApprovalApp(MeasureContext c, StoredRow record)
        {
            if (c.Apps == null)
            {
                return null;
            }

            string? decisionId = record.Text("decision");
            StoredRow? decision = decisionId == null ? null : c.S.Rows.Get("decision", decisionId);
            return decision == null ? null : ApplicationOf(c.S, decision);
        }

        // The snapshot columns of these figures (O28, figures version 1).
        public JsonTreeNode Json()
        {
            return Js.Obj(
                ("registeredApplications", JsonTreeNode.FromInt64(RegisteredApplications)),
                ("ownerCoverage", Js.Obj(("covered", JsonTreeNode.FromInt64(OwnerCovered)), ("all", JsonTreeNode.FromInt64(OwnerAll)))),
                ("documentsCurrent", Js.Obj(("current", JsonTreeNode.FromInt64(DocumentsCurrentCount)), ("all", JsonTreeNode.FromInt64(DocumentsAll)))),
                ("shareRegistered", Share.HasValue
                    ? Js.Obj(("registered", JsonTreeNode.FromInt64(Share.Value.Registered)), ("seen", JsonTreeNode.FromInt64(Share.Value.Seen)), ("gapCheckRun", JsonTreeNode.FromString(Share.Value.RunId)))
                    : JsonTreeNode.Null),
                ("reviewsOpen", JsonTreeNode.FromInt64(ReviewsOpen)),
                ("reviewsOverdue", JsonTreeNode.FromInt64(ReviewsOverdue)),
                ("approvalsOpen", JsonTreeNode.FromInt64(ApprovalsOpen)),
                ("approvalsOverdue", JsonTreeNode.FromInt64(ApprovalsOverdue)),
                ("aiDraftsWaiting", JsonTreeNode.FromInt64(AiDraftsWaiting)),
                ("byTierStage", Arr(ByTierStage.Select(t => Js.Obj(("tier", Js.Str(t.Tier)), ("stage", Js.Str(t.Stage)), ("count", JsonTreeNode.FromInt64(t.Count)))))),
                ("byPortfolio", Arr(ByPortfolio.Select(p => Js.Obj(("portfolio", Js.Str(p.Portfolio)), ("count", JsonTreeNode.FromInt64(p.Count)), ("ownerGaps", JsonTreeNode.FromInt64(p.OwnerGaps)))))));
        }

        // ---- Reading a stored snapshot back, for an earlier window ----

        // Owner coverage of the context's scope on the snapshot's day: the whole estate's count, or the sum over the
        // portfolios in scope of byPortfolio (an application with an owner gap is not covered). Null when the snapshot holds
        // none.
        public static (long Numerator, long Denominator)? CoveredOf(MeasureContext c, StoredRow snapshot)
        {
            if (c.PortfolioIds == null)
            {
                JsonTreeNode? coverage = snapshot.Column("ownerCoverage");
                long? covered = Js.Number(coverage, "covered");
                long? all = Js.Number(coverage, "all");
                return covered.HasValue && all.HasValue ? (covered.Value, all.Value) : null;
            }

            JsonTreeNode? byPortfolio = snapshot.Column("byPortfolio");
            if (byPortfolio == null || byPortfolio.Kind != JsonTreeKind.Array)
            {
                return null;
            }

            long count = 0;
            long gaps = 0;
            foreach (JsonTreeNode item in byPortfolio.Items.Where(p => Js.Text(p, "portfolio") is string id && c.PortfolioIds.Contains(id)))
            {
                count += Js.Number(item, "count") ?? 0;
                gaps += Js.Number(item, "ownerGaps") ?? 0;
            }

            return (Math.Max(0, count - gaps), count);
        }

        // Documents current on the snapshot's day: the whole estate's count only. A snapshot holds no per-portfolio count of
        // documents, so a portfolio's earlier windows hold none.
        public static (long Numerator, long Denominator)? CurrentOf(MeasureContext c, StoredRow snapshot)
        {
            if (c.PortfolioIds != null)
            {
                return null;
            }

            JsonTreeNode? documents = snapshot.Column("documentsCurrent");
            long? current = Js.Number(documents, "current");
            long? all = Js.Number(documents, "all");
            return current.HasValue && all.HasValue ? (current.Value, all.Value) : null;
        }

        // Share registered on the snapshot's day: the registered and seen counts of the latest finished gap check run then,
        // the estate's (a gap check belongs to no application). Null when the snapshot kept none, or a run that saw nothing.
        public static (long Registered, long Seen)? ShareOf(MeasureContext c, StoredRow snapshot)
        {
            JsonTreeNode? share = snapshot.Column("shareRegistered");
            long? registered = Js.Number(share, "registered");
            long? seen = Js.Number(share, "seen");
            return registered.HasValue && seen.HasValue && seen.Value > 0 ? (Math.Min(registered.Value, seen.Value), seen.Value) : null;
        }

        // A count of the whole estate on the snapshot's day, such as reviewsOverdue; null for a portfolio (a snapshot holds
        // these for the estate only) or when the snapshot lacks it.
        public static long? EstateCountOf(MeasureContext c, StoredRow? snapshot, string figure)
        {
            return snapshot == null || c.PortfolioIds != null ? null : snapshot.Number(figure);
        }
    }
}
