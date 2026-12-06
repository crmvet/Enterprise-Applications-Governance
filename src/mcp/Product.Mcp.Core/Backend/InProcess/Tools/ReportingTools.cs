using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Configuration.Model;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Mcp.Core.Backend.InProcess;

// Tool 104, get_reporting (wave 8, W8-02-1; the Reporting page): one read of the figures a governance board asks about,
// at one moment, so the page's charts agree with each other and an AI client reads the same figures. Any role reads it,
// for the reason get_measures gives: every figure is a count of rows every role reads already, a snapshot holds counts
// only, and an intake the caller may not read is left out of the drill rows and counted (hiddenIntakes, and the
// envelope's couldNotRead, as HideFromCaller does).
//
// Six windows of 7, 30 or 90 days end on the reader's day (dayBasis, as get_measures). Flow figures count the events of
// each window from the records; state figures read the newest window live (StateFigures) and each earlier window from
// the daily State Snapshot of its last day (W8-01-6), and every point names its source. A portfolio narrows every figure
// to its applications and those of the portfolios below it; a figure a snapshot holds for the whole estate only (documents
// current, overdue approvals and reviews) has no earlier value for a portfolio, and a figure that belongs to no application
// (share registered, refused AI calls) stays the estate's and says so in its scope. Every bucket carries a link: the web
// app route of the records behind it, on routes and filters the lists honour today. A drill (figure and bucket) lists
// those records, paged like get_measures' rows.
internal static partial class ToolHandlers
{
    private static readonly int[] ReportingWindowDays = { 7, 30, 90 };

    private static readonly string[] ReportingFigures = { "composition", "coverage", "approvalFlow", "aiWork", "flags", "reviews", "dependencies" };

    // The four flags of a production deployment (O14), with the key the Deployments list filters by.
    private static readonly (string Key, string Column, string Label)[] DeploymentFlags =
    {
        ("missing-approval", "isMissingApproval", "Missing approval"),
        ("outside-window", "isOutsideWindow", "Outside the window"),
        ("other-path", "isOtherPath", "Came another way"),
        ("ai-only-code-approval", "isAiOnlyCodeApproval", "AI-only code approval"),
    };

    // ---- 104. get_reporting ----

    private static JsonTreeNode GetReporting(ToolScope s)
    {
        int windowDays = (int)(Js.Number(s.Args, "windowDays") ?? DefaultWindowDays);
        if (Array.IndexOf(ReportingWindowDays, windowDays) < 0)
        {
            throw s.Invalid("windowDays", "windowDays is 7, 30 or 90.");
        }

        string? figure = s.Text("figure");
        string? bucket = s.Text("bucket");
        if (figure != null && Array.IndexOf(ReportingFigures, figure) < 0)
        {
            throw s.Invalid("figure", "figure \"" + figure + "\" is not one of: " + string.Join(", ", ReportingFigures) + ".");
        }

        if ((figure == null) != (bucket == null))
        {
            throw s.Invalid(figure == null ? "figure" : "bucket", "A drill names both figure and bucket.");
        }

        string? portfolioId = s.Text("portfolio");
        HashSet<string>? apps = PortfolioApplications(s, portfolioId, "portfolio");
        StoredRow? portfolio = portfolioId == null ? null : s.Rows.Get("portfolio", portfolioId);

        bool callerDay = s.PersonDayCounts;
        DateTime end = DateTime.ParseExact(s.PersonToday, "yyyy'-'MM'-'dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        var w = new MeasureWindows(end, s.Now.Date, windowDays, DefaultWindows);
        var c = new MeasureContext(s, w, apps);
        if (portfolioId != null)
        {
            c.PortfolioIds = new HashSet<string>(s.Rows.Query(RowQuery.For("portfolio")).Where(p => PortfolioPath(s, p.Id).Contains(portfolioId, StringComparer.OrdinalIgnoreCase)).Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        }

        s.Call.PrefetchAll("owner-assignment");
        s.Call.PrefetchAll("document-link");
        s.Call.PrefetchAll("principal-reference");
        s.Call.PrefetchAll("approval-record");
        s.Call.PrefetchAll("decision");
        s.Call.PrefetchAll("portfolio");

        // The state of the newest window, counted as a snapshot counts it (StateFigures), on the reader's day.
        StateFigures live = StateFigures.Count(c, w.End);
        int hidden = c.Rows("intake-request").Count(i => c.InScope(i.Text("businessApplication")) && !CanReadIntake(s, i));
        var drill = new Dictionary<string, List<DrillRow>>(StringComparer.Ordinal);

        JsonTreeNode composition = Composition(c, drill);
        JsonTreeNode coverage = Coverage(c, live, drill, out List<(string Label, decimal? Change, string Unit)> coverageMoves);
        JsonTreeNode approvalFlow = ApprovalFlow(c, live, drill, out (long Before, long Now) overdueApprovals);
        JsonTreeNode aiWork = AiWork(c, drill);
        JsonTreeNode flags = Flags(c, drill, out (long Before, long Now) flagged);
        JsonTreeNode reviews = Reviews(c, live, drill, out (long? Before, long Now) overdueReviews);
        JsonTreeNode dependencies = Dependencies(c, drill);

        JsonTreeNode rows = JsonTreeNode.Null;
        if (figure != null)
        {
            if (!drill.TryGetValue(figure + "|" + bucket, out List<DrillRow>? items))
            {
                throw s.Invalid("bucket", "bucket \"" + bucket + "\" is not a bucket of " + figure + ". Each bucket's link names it, and each figure lists its buckets.");
            }

            List<DrillRow> page = s.Page(items, out string? next);
            rows = Js.Obj(
                ("figure", JsonTreeNode.FromString(figure)),
                ("bucket", JsonTreeNode.FromString(bucket!)),
                ("items", Arr(page.Select(r => r.Json(s)))),
                ("totalCount", JsonTreeNode.FromInt64(items.Count)),
                ("skipToken", Js.OptStr(next)));
        }

        s.HideFromCaller("intake-request", hidden);
        JsonTreeNode data = Js.Obj(
            ("asOf", Js.Date(w.End)),
            ("dayBasis", JsonTreeNode.FromString(callerDay ? "caller" : "utc")),
            ("windowDays", JsonTreeNode.FromInt64(windowDays)),
            ("windows", Arr(Enumerable.Range(0, w.Count).Select(i => Js.Obj(("index", JsonTreeNode.FromInt64(i)), ("from", Js.Date(w.From(i))), ("to", Js.Date(w.To(i))))))),
            ("portfolio", portfolioId == null ? JsonTreeNode.Null : Js.Obj(("portfolioId", JsonTreeNode.FromString(portfolioId)), ("name", JsonTreeNode.FromString(portfolio?.Text("name") ?? portfolioId)))),
            ("hiddenIntakes", JsonTreeNode.FromInt64(hidden)),
            ("composition", composition),
            ("coverage", coverage),
            ("approvalFlow", approvalFlow),
            ("aiWork", aiWork),
            ("flags", flags),
            ("reviews", reviews),
            ("dependencies", dependencies),
            ("rows", rows));
        return s.Answer(data, ReportingSummary(live, windowDays, portfolio?.Text("name"), coverageMoves, overdueApprovals, flagged, overdueReviews));
    }

    // The sentence every tool answers: what the estate holds, and the figures that moved most since the window before.
    private static string ReportingSummary(StateFigures live, int windowDays, string? portfolioName, List<(string Label, decimal? Change, string Unit)> coverageMoves, (long Before, long Now) overdueApprovals, (long Before, long Now) flagged, (long? Before, long Now) overdueReviews)
    {
        var moves = new List<(decimal Size, string Words)>();
        foreach ((string label, decimal? change, string _) in coverageMoves.Where(m => m.Change.HasValue && m.Change.Value != 0))
        {
            moves.Add((Math.Abs(change!.Value), label + " " + (change.Value > 0 ? "up " : "down ") + Math.Abs(change.Value).ToString("0.#", CultureInfo.InvariantCulture) + " points"));
        }

        void Count(string label, long? before, long now)
        {
            if (before.HasValue && before.Value != now)
            {
                moves.Add((Math.Abs(now - before.Value), label + " " + before.Value + " to " + now));
            }
        }

        Count("overdue approvals", overdueApprovals.Before, overdueApprovals.Now);
        Count("flagged deployments", flagged.Before, flagged.Now);
        Count("overdue reviews", overdueReviews.Before, overdueReviews.Now);
        string scope = portfolioName == null ? "The estate" : portfolioName;
        string head = scope + " holds " + ToolHandlers.Count(live.RegisteredApplications, "registered application", "registered applications") + " over six windows of " + windowDays + " days.";
        string moved = moves.Count == 0
            ? " Nothing moved since the window before."
            : " Moved most since the window before: " + string.Join("; ", moves.OrderByDescending(m => m.Size).ThenBy(m => m.Words, StringComparer.Ordinal).Take(3).Select(m => m.Words)) + ".";
        return head + moved + " AI approvals: 0; AI drafts, people decide.";
    }

    // ---- composition: registered applications by tier and stage ----

    private static JsonTreeNode Composition(MeasureContext c, Dictionary<string, List<DrillRow>> drill)
    {
        ToolScope s = c.S;
        List<StoredRow> apps = c.Rows("business-application").Where(a => a.Text("statusMeaning") == "registered").ToList();
        var cells = new List<JsonTreeNode>();
        foreach (IGrouping<(string?, string?), StoredRow> cell in apps.GroupBy(a => (a.Text("tier"), a.Text("lifecycleStage")))
            .OrderBy(g => TierRank(s, g.Key.Item1)).ThenBy(g => g.Key.Item1, StringComparer.Ordinal)
            .ThenBy(g => StageRank(s, g.Key.Item2)).ThenBy(g => g.Key.Item2, StringComparer.Ordinal))
        {
            string bucket = (cell.Key.Item1 ?? "none") + "/" + (cell.Key.Item2 ?? "none");
            drill["composition|" + bucket] = cell.OrderBy(a => AppName(a), StringComparer.OrdinalIgnoreCase).Select(a => AppRow(s, a, null)).ToList();
            cells.Add(Js.Obj(
                ("bucket", JsonTreeNode.FromString(bucket)),
                ("tier", s.LabelledKey("tier", cell.Key.Item1)),
                ("stage", s.LabelledKey("lifecycle-stage", cell.Key.Item2)),
                ("count", JsonTreeNode.FromInt64(cell.Count())),
                ("link", JsonTreeNode.FromString(Route("/app/applications", ("tier", cell.Key.Item1), ("stage", cell.Key.Item2))))));
        }

        var byTier = apps.GroupBy(a => a.Text("tier")).OrderBy(g => TierRank(s, g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Js.Obj(("tier", s.LabelledKey("tier", g.Key)), ("count", JsonTreeNode.FromInt64(g.Count())), ("link", JsonTreeNode.FromString(Route("/app/applications", ("tier", g.Key))))));
        var byStage = apps.GroupBy(a => a.Text("lifecycleStage")).OrderBy(g => StageRank(s, g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Js.Obj(("stage", s.LabelledKey("lifecycle-stage", g.Key)), ("count", JsonTreeNode.FromInt64(g.Count())), ("link", JsonTreeNode.FromString(Route("/app/applications", ("stage", g.Key))))));
        return Js.Obj(
            ("total", JsonTreeNode.FromInt64(apps.Count)),
            ("cells", Arr(cells)),
            ("byTier", Arr(byTier)),
            ("byStage", Arr(byStage)),
            ("link", JsonTreeNode.FromString("/app/applications")));
    }

    // ---- coverage: owner coverage, documents current, share registered over six windows ----

    private static JsonTreeNode Coverage(MeasureContext c, StateFigures live, Dictionary<string, List<DrillRow>> drill, out List<(string Label, decimal? Change, string Unit)> moves)
    {
        ToolScope s = c.S;
        JsonTreeNode? targets = s.SettingJson(MeasureSettings.TargetsSetting);
        Measure owners = OwnerCoverage(c);
        Measure documents = DocumentsCurrent(c);
        Measure share = ShareRegistered(c);
        drill["coverage|owner-coverage"] = owners.Rows;
        drill["coverage|documents-current"] = documents.Rows;
        drill["coverage|share-registered"] = share.Rows;
        moves = new List<(string, decimal?, string)>();
        var series = new List<JsonTreeNode>();
        foreach ((Measure m, string link, string scope) in new[]
        {
            (owners, "/app/owners?view=gaps", c.Apps == null ? "estate" : "portfolio"),
            (documents, "/app/documents?state=stale", c.Apps == null ? "estate" : "portfolio"),
            (share, "/app/gap-check?view=open", "estate"),
        })
        {
            int last = c.W.Count - 1;
            decimal? target = TargetOf(targets, m.Key);
            decimal? now = m.At(last, last).Value;
            decimal? before = m.At(last - 1, last).Value;
            moves.Add((m.Label.ToLowerInvariant(), now.HasValue && before.HasValue ? now.Value - before.Value : null, m.Unit));
            series.Add(Js.Obj(
                ("key", JsonTreeNode.FromString(m.Key)),
                ("label", JsonTreeNode.FromString(m.Label)),
                ("unit", JsonTreeNode.FromString(m.Unit)),
                ("healthyDirection", JsonTreeNode.FromString(m.Healthy)),
                ("scope", JsonTreeNode.FromString(scope)),
                ("target", Num(target)),
                ("targetSource", JsonTreeNode.FromString(target.HasValue ? "configuration" : "not-set")),
                ("targetBand", target.HasValue ? Js.Obj(("from", Num(m.Healthy == "down" ? 0m : target)), ("to", Num(m.Healthy == "down" ? target : 100m))) : JsonTreeNode.Null),
                ("points", Arr(Enumerable.Range(0, c.W.Count).Select(i =>
                {
                    (decimal? value, long? numerator, long? denominator) = m.At(i, last);
                    return Js.Obj(
                        ("index", JsonTreeNode.FromInt64(i)),
                        ("value", Num(value)),
                        ("numerator", Int(numerator)),
                        ("denominator", Int(denominator)),
                        ("source", Js.Str(value.HasValue || i == last ? m.SourceAt(i, last) : null)));
                }))),
                ("bucket", JsonTreeNode.FromString(m.Key)),
                ("link", JsonTreeNode.FromString(link))));
        }

        return Js.Obj(("series", Arr(series)), ("registeredApplications", JsonTreeNode.FromInt64(live.RegisteredApplications)));
    }

    // ---- approvalFlow: asked, answered, answered on time, overdue at each window's end ----

    private static JsonTreeNode ApprovalFlow(MeasureContext c, StateFigures live, Dictionary<string, List<DrillRow>> drill, out (long Before, long Now) overdue)
    {
        ToolScope s = c.S;
        int last = c.W.Count - 1;
        var asked = new long[c.W.Count];
        var answered = new long[c.W.Count];
        var onTime = new long[c.W.Count];
        var answeredRows = new List<DrillRow>();
        foreach (StoredRow record in c.Rows("approval-record").Where(r => !r.Flag("isConsultation")))
        {
            StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;
            if (c.Apps != null && !c.InScope(decision == null ? null : ApplicationOf(s, decision)))
            {
                continue;
            }

            DateTime? requested = Js.ParseMoment(record.Text("requestedOn"));
            int askedAt = c.W.IndexOf(requested);
            if (askedAt >= 0)
            {
                asked[askedAt]++;
            }

            if (record.Text("outcomeMeaning") is not ("approved" or "rejected"))
            {
                continue;
            }

            DateTime? responded = Js.ParseMoment(record.Text("respondedOn"));
            int at = c.W.IndexOf(responded);
            if (at < 0)
            {
                continue;
            }

            answered[at]++;
            long? timeout = Js.Number(s.ConfigRow("approval-rule", record.Text("approvalRule"))?.Columns, "timeoutDays");
            DateTime? due = requested.HasValue && timeout.HasValue ? requested.Value.Date.AddDays(timeout.Value) : Js.ParseMoment(record.Text("expiresOn"));
            if (!due.HasValue || responded!.Value.Date <= due.Value.Date)
            {
                onTime[at]++;
            }

            if (at == last && decision != null && !HidesIntake(s, decision))
            {
                answeredRows.Add(new DrillRow("approval-record", record.Id, NumberedLabel(s, decision), "decision", null, "answered " + Js.Date(responded!.Value).GetString()) { UrlEntityId = decision.Id });
            }
        }

        // Open requests past their Expires On on the reader's day: the newest window's drill.
        var overdueRows = new List<DrillRow>();
        string today = MeasureContext.Day(c.W.End);
        foreach (StoredRow record in c.Rows("approval-record").Where(r => r.Text("outcomeMeaning") == "pending"))
        {
            StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;
            if ((c.Apps != null && !c.InScope(decision == null ? null : ApplicationOf(s, decision))) || decision == null || HidesIntake(s, decision))
            {
                continue;
            }

            if (Js.ParseMoment(record.Text("expiresOn")) is DateTime expires && string.CompareOrdinal(MeasureContext.Day(expires), today) < 0)
            {
                overdueRows.Add(new DrillRow("approval-record", record.Id, NumberedLabel(s, decision), "decision", null, "expired " + MeasureContext.Day(expires)) { UrlEntityId = decision.Id });
            }
        }

        drill["approvalFlow|answered"] = answeredRows;
        drill["approvalFlow|overdue"] = overdueRows;
        long? before = StateFigures.EstateCountOf(c, c.SnapshotOf(last - 1), "approvalsOverdue");
        overdue = (before ?? live.ApprovalsOverdue, live.ApprovalsOverdue);
        return Js.Obj(
            ("points", Arr(Enumerable.Range(0, c.W.Count).Select(i =>
            {
                long? overdueAt = i == last ? live.ApprovalsOverdue : StateFigures.EstateCountOf(c, c.SnapshotOf(i), "approvalsOverdue");
                return Js.Obj(
                    ("index", JsonTreeNode.FromInt64(i)),
                    ("asked", JsonTreeNode.FromInt64(asked[i])),
                    ("answered", JsonTreeNode.FromInt64(answered[i])),
                    ("answeredOnTime", JsonTreeNode.FromInt64(onTime[i])),
                    ("overdue", Int(overdueAt)),
                    ("overdueSource", Js.Str(i == last ? "records" : overdueAt.HasValue ? "snapshot" : null)));
            }))),
            ("open", JsonTreeNode.FromInt64(live.ApprovalsOpen)),
            ("answeredLink", JsonTreeNode.FromString("/app/approvals?view=answered")),
            ("openLink", JsonTreeNode.FromString("/app/approvals?view=open")));
    }

    // ---- aiWork: AI drafts against person decisions; AI approvals, always 0 ----

    private static JsonTreeNode AiWork(MeasureContext c, Dictionary<string, List<DrillRow>> drill)
    {
        ToolScope s = c.S;
        int last = c.W.Count - 1;
        var drafts = new long[c.W.Count];
        var forward = new long[c.W.Count];
        var decided = new long[c.W.Count];
        var aiApprovals = new long[c.W.Count];
        var refused = new long[c.W.Count];
        var draftRows = new List<DrillRow>();
        foreach (AiDraft draft in c.AiDrafts())
        {
            if (c.Apps != null && !c.InScope(draft.Row.Entity == "business-application" ? draft.Row.Id : ApplicationOf(s, draft.Row)))
            {
                continue;
            }

            int at = c.W.IndexOf(draft.DraftedOn);
            if (at < 0)
            {
                continue;
            }

            drafts[at]++;
            if (draft.ByPerson)
            {
                forward[at]++;
            }

            if (at == last)
            {
                draftRows.Add(new DrillRow(draft.Row.Entity, draft.Row.Id, RecordLabel(s, draft.Row), draft.Row.Entity, null, draft.Waiting ? "waiting for a person" : draft.ByPerson ? "taken forward by a person" : "drafted"));
            }
        }

        // People's answers and the AI's: an approval answered by an AI actor kind is counted, never written. The write guard
        // refuses it (G-06, the approver kind rule), so the count is 0; it reads the stored actor kind, so a row that got in
        // any other way would show. An AI answer the engine kept as a recommendation only (outcome recommendation-only,
        // never counted toward the requirement, as the demo estate's Finance Approvals Agent gave on Invoice Matching 1.12)
        // is not an approval, so it is not counted here (wave 8, W8-03: the newest window read 1 on the demo estate).
        var aiRows = new List<DrillRow>();
        int aiHidden = 0;
        foreach (StoredRow record in c.Rows("approval-record").Where(r => r.Text("respondedOn") != null))
        {
            StoredRow? decision = record.Text("decision") is string decisionId ? s.Rows.Get("decision", decisionId) : null;
            if (c.Apps != null && !c.InScope(decision == null ? null : ApplicationOf(s, decision)))
            {
                continue;
            }

            int at = c.W.IndexOf(Js.ParseMoment(record.Text("respondedOn")));
            if (at < 0)
            {
                continue;
            }

            string kind = record.Text("approverActorMeaning") ?? record.Text("approverActorKind") ?? string.Empty;
            if (AiActorKinds.Contains(kind, StringComparer.Ordinal) && record.Text("outcomeMeaning") is "approved" or "rejected")
            {
                aiApprovals[at]++;

                // The count stays; the drill row is the approvalFlow drills' rule: an answer on an intake the reader may not
                // read is left out and counted in couldNotRead (wave 8 security review S8-02).
                if (decision != null && HidesIntake(s, decision))
                {
                    aiHidden++;
                    continue;
                }

                aiRows.Add(new DrillRow("approval-record", record.Id, "AI answer on an approval request", "decision", null, "never counted") { UrlEntityId = record.Text("decision") });
            }
            else if (kind == "person" && record.Text("outcomeMeaning") is "approved" or "rejected")
            {
                decided[at]++;
            }
        }

        foreach (StoredRow entry in c.Audit.Where(e => e.Text("operation") == "call-refused" && AiActorKinds.Contains(e.Text("actorKind") ?? string.Empty, StringComparer.Ordinal)))
        {
            int at = c.W.IndexOf(Js.ParseMoment(entry.Text("occurredOn")));
            if (at >= 0)
            {
                refused[at]++;
            }
        }

        drill["aiWork|ai-drafts"] = draftRows;
        drill["aiWork|ai-approvals"] = aiRows;
        s.HideFromCaller("approval-record", aiHidden);
        return Js.Obj(
            ("points", Arr(Enumerable.Range(0, c.W.Count).Select(i => Js.Obj(
                ("index", JsonTreeNode.FromInt64(i)),
                ("aiDrafts", JsonTreeNode.FromInt64(drafts[i])),
                ("takenForwardByPerson", JsonTreeNode.FromInt64(forward[i])),
                ("decidedByPerson", JsonTreeNode.FromInt64(decided[i])),
                ("aiApprovals", JsonTreeNode.FromInt64(aiApprovals[i])),
                ("aiCallsRefused", JsonTreeNode.FromInt64(refused[i])))))),
            ("aiApprovalsTotal", JsonTreeNode.FromInt64(aiApprovals.Sum())),
            ("refusedCallsScope", JsonTreeNode.FromString("estate")),
            ("link", JsonTreeNode.FromString("/app/ai-activity")));
    }

    // ---- flags: flagged production deployments by flag type ----

    private static JsonTreeNode Flags(MeasureContext c, Dictionary<string, List<DrillRow>> drill, out (long Before, long Now) flagged)
    {
        ToolScope s = c.S;
        int last = c.W.Count - 1;
        var counts = DeploymentFlags.ToDictionary(f => f.Key, f => new long[c.W.Count], StringComparer.Ordinal);
        var any = new long[c.W.Count];
        foreach ((string key, _, _) in DeploymentFlags)
        {
            drill["flags|" + key] = new List<DrillRow>();
        }

        foreach (StoredRow record in c.ProductionDeployments().Where(r => c.InScope(r.Text("businessApplication"))))
        {
            DateTime? finished = Js.ParseMoment(record.Text("finishedOn"));
            int at = c.W.IndexOf(finished);
            if (at < 0 || !IsFlagged(record))
            {
                continue;
            }

            any[at]++;
            foreach ((string key, string column, string label) in DeploymentFlags.Where(f => record.Flag(f.Column)))
            {
                counts[key][at]++;
                if (at == last)
                {
                    drill["flags|" + key].Add(new DrillRow("deployment-record", record.Id, AppNameOf(s, record.Text("businessApplication")) + ", " + (finished.HasValue ? Js.Date(finished.Value).GetString() : string.Empty), "deployment-record", null, label));
                }
            }
        }

        flagged = (any[Math.Max(0, last - 1)], any[last]);
        return Js.Obj(
            ("newest", Arr(DeploymentFlags.Select(f => Js.Obj(
                ("flag", Js.Obj(("key", JsonTreeNode.FromString(f.Key)), ("label", JsonTreeNode.FromString(f.Label)))),
                ("count", JsonTreeNode.FromInt64(counts[f.Key][last])),
                ("bucket", JsonTreeNode.FromString(f.Key)),
                ("link", JsonTreeNode.FromString(Route("/app/deployments", ("view", "flagged"), ("flag", f.Key)))))))),
            ("points", Arr(Enumerable.Range(0, c.W.Count).Select(i =>
            {
                var members = new List<KeyValuePair<string, JsonTreeNode>> { new("index", JsonTreeNode.FromInt64(i)), new("flagged", JsonTreeNode.FromInt64(any[i])) };
                members.AddRange(DeploymentFlags.Select(f => new KeyValuePair<string, JsonTreeNode>(f.Key, JsonTreeNode.FromInt64(counts[f.Key][i]))));
                return Js.Obj(members);
            }))),
            ("link", JsonTreeNode.FromString(Route("/app/deployments", ("view", "flagged")))));
    }

    // ---- reviews: overdue at each window's end, opened and done per window ----

    private static JsonTreeNode Reviews(MeasureContext c, StateFigures live, Dictionary<string, List<DrillRow>> drill, out (long? Before, long Now) overdue)
    {
        ToolScope s = c.S;
        int last = c.W.Count - 1;
        var opened = new long[c.W.Count];
        var done = new long[c.W.Count];
        var overdueRows = new List<DrillRow>();
        string today = MeasureContext.Day(c.W.End);
        foreach (StoredRow review in c.Rows("review").Where(r => c.InScope(r.Text("businessApplication"))))
        {
            int openedAt = c.W.IndexOf(Js.ParseMoment(review.Text("createdOn")) ?? Js.ParseMoment(review.Text("engineCheckedOn")));
            if (openedAt >= 0)
            {
                opened[openedAt]++;
            }

            int doneAt = review.Text("statusMeaning") == "done" ? c.W.IndexOf(Js.ParseMoment(review.Text("doneOn"))) : -1;
            if (doneAt >= 0)
            {
                done[doneAt]++;
            }

            if (review.Text("statusMeaning") == "due" && Js.ParseMoment(review.Text("dueOn")) is DateTime due && string.CompareOrdinal(MeasureContext.Day(due), today) < 0)
            {
                overdueRows.Add(new DrillRow("review", review.Id, (review.Text("recordNumber") ?? string.Empty) + " " + s.Label("review-type", review.Text("reviewType")) + ", " + AppNameOf(s, review.Text("businessApplication")), "review", null, "due " + MeasureContext.Day(due)));
            }
        }

        drill["reviews|overdue"] = overdueRows;
        overdue = (StateFigures.EstateCountOf(c, c.SnapshotOf(last - 1), "reviewsOverdue"), live.ReviewsOverdue);
        return Js.Obj(
            ("points", Arr(Enumerable.Range(0, c.W.Count).Select(i =>
            {
                long? overdueAt = i == last ? live.ReviewsOverdue : StateFigures.EstateCountOf(c, c.SnapshotOf(i), "reviewsOverdue");
                return Js.Obj(
                    ("index", JsonTreeNode.FromInt64(i)),
                    ("overdue", Int(overdueAt)),
                    ("overdueSource", Js.Str(i == last ? "records" : overdueAt.HasValue ? "snapshot" : null)),
                    ("opened", JsonTreeNode.FromInt64(opened[i])),
                    ("done", JsonTreeNode.FromInt64(done[i])));
            }))),
            ("open", JsonTreeNode.FromInt64(live.ReviewsOpen)),
            ("link", JsonTreeNode.FromString(Route("/app/reviews", ("state", "overdue")))));
    }

    // ---- dependencies: the estate's dependency network ----

    private static JsonTreeNode Dependencies(MeasureContext c, Dictionary<string, List<DrillRow>> drill)
    {
        ToolScope s = c.S;
        var apps = c.Rows("business-application").Where(a => a.Text("statusMeaning") != "archived").ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
        DateTime today = c.W.End;
        var links = c.Rows("dependency")
            .Where(d => d.Text("fromApplication") is string from && d.Text("toApplication") is string to && apps.ContainsKey(from) && apps.ContainsKey(to) && !Same(from, to))
            .Where(d => !(Js.ParseMoment(d.Text("endedOn")) is DateTime ended) || ended.Date > today)
            .OrderBy(d => d.Text("fromApplication"), StringComparer.Ordinal).ThenBy(d => d.Text("toApplication"), StringComparer.Ordinal).ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToList();
        var dependants = links.GroupBy(d => d.Text("toApplication")!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var dependencies = links.GroupBy(d => d.Text("fromApplication")!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        string PortfolioName(string? id) => id == null ? string.Empty : s.Rows.Get("portfolio", id)?.Text("name") ?? id;
        var nodes = apps.Values
            .OrderBy(a => PortfolioName(a.Text("portfolio")), StringComparer.OrdinalIgnoreCase).ThenBy(a => AppName(a), StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id, StringComparer.Ordinal)
            .Select(a =>
            {
                List<StoredRow> mine = dependencies.TryGetValue(a.Id, out List<StoredRow>? outgoing) ? outgoing : new List<StoredRow>();
                drill["dependencies|" + a.Id] = mine.Select(d => AppRow(s, apps[d.Text("toApplication")!], s.Label("dependency-type", d.Text("dependencyType")))).ToList();
                string? portfolioId = a.Text("portfolio");
                return Js.Obj(
                    ("id", JsonTreeNode.FromString(a.Id)),
                    ("name", JsonTreeNode.FromString(AppName(a))),
                    ("portfolio", portfolioId == null ? JsonTreeNode.Null : Js.Obj(("portfolioId", JsonTreeNode.FromString(portfolioId)), ("name", JsonTreeNode.FromString(PortfolioName(portfolioId))))),
                    ("dependants", JsonTreeNode.FromInt64(dependants.TryGetValue(a.Id, out List<StoredRow>? incoming) ? incoming.Count : 0)),
                    ("dependencies", JsonTreeNode.FromInt64(mine.Count)),
                    ("bucket", JsonTreeNode.FromString(a.Id)),
                    ("link", JsonTreeNode.FromString("/app/records/business-application/" + a.Id + "/map")));
            }).ToList();
        var between = links
            .GroupBy(d => (From: apps[d.Text("fromApplication")!].Text("portfolio") ?? string.Empty, To: apps[d.Text("toApplication")!].Text("portfolio") ?? string.Empty))
            .OrderBy(g => g.Key.From, StringComparer.Ordinal).ThenBy(g => g.Key.To, StringComparer.Ordinal)
            .Select(g => Js.Obj(
                ("fromPortfolio", g.Key.From.Length == 0 ? JsonTreeNode.Null : JsonTreeNode.FromString(g.Key.From)),
                ("toPortfolio", g.Key.To.Length == 0 ? JsonTreeNode.Null : JsonTreeNode.FromString(g.Key.To)),
                ("count", JsonTreeNode.FromInt64(g.Count()))));
        return Js.Obj(
            ("applications", Arr(nodes)),
            ("links", Arr(links.Select(d => Js.Obj(
                ("from", JsonTreeNode.FromString(d.Text("fromApplication")!)),
                ("to", JsonTreeNode.FromString(d.Text("toApplication")!)),
                ("type", s.LabelledKey("dependency-type", d.Text("dependencyType"))))))),
            ("betweenPortfolios", Arr(between)),
            ("link", JsonTreeNode.FromString("/app/applications")));
    }

    // ---- Shapes ----

    // A drill row for an application.
    private static DrillRow AppRow(ToolScope s, StoredRow app, string? note)
    {
        return new DrillRow("business-application", app.Id, AppName(app), "business-application", null, note ?? (s.Label("tier", app.Text("tier")) + ", " + s.Label("lifecycle-stage", app.Text("lifecycleStage"))));
    }

    // A web app route with its query, the values escaped; a null value leaves its name out.
    private static string Route(string path, params (string Name, string? Value)[] query)
    {
        string[] parts = query.Where(q => q.Value != null).Select(q => q.Name + "=" + Uri.EscapeDataString(q.Value!)).ToArray();
        return parts.Length == 0 ? path : path + "?" + string.Join("&", parts);
    }

    private static JsonTreeNode Int(long? value)
    {
        return value.HasValue ? JsonTreeNode.FromInt64(value.Value) : JsonTreeNode.Null;
    }
}
