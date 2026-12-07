using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Product.Engine.Configuration.Model;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Policy;

namespace Product.Mcp.Core.Backend.InProcess;

// Tool 105, get_health (wave 8, W8-05; the health board, D-51): is everything green, and if not, what to fix first. One
// read of nine signals for the estate, each portfolio (a parent with the portfolios below it) and each support team, every
// cell coloured by the health-thresholds setting and the measure targets (W8-05-7), never by a number in the code: a cell
// with no bound is grey and shows its count. Every role reads it, for the reason get_measures and get_reporting give: each
// count is a count of rows every role reads already. It applies the same visibility rules every read applies and nothing
// new (W8-05-2): an approval request on an intake the caller may not read, and a claim the caller may not read, are
// counted in the cell's hidden and never listed; a leave date is HR data, so only a platform admin's board counts
// confirmed leaves. It is a read handler, so the board adds no way to write: each item names the existing write tool that
// fixes it, which the engine checks as it always does (W8-05-10).
//
// One pass over the store, then grouping by row (W8-05-17): every signal's items are computed once for the estate with
// the helpers the measures use (OwnerGapsOf, PastDue, DocumentStatus, the gap check share, the flags get_reporting counts,
// Signals), then placed on the rows their application belongs to. So the reads stay the same at 50 or 2,000
// applications, and a portfolio row counts what get_reporting counts for that portfolio.
internal static partial class ToolHandlers
{
    private const int HealthWindowDays = 30;

    private const int HealthReddestShown = 5;

    // The nine signals in the board's column order (W8-05-5): the unit and healthy direction come from MeasureSettings, so
    // V38 and the board judge one shape.
    private static readonly HealthSpec[] HealthSpecs =
    {
        new("owner-coverage", "Owner coverage", false, "/app/owners?view=gaps", "owner-coverage", "application fully owned", "applications fully owned"),
        new("deputies", "Deputies", false, "/app/owners?view=gaps", null, "owner role with no deputy", "owner roles with no deputy"),
        new("reviews-overdue", "Overdue reviews", false, "/app/reviews?state=overdue", null, "overdue review", "overdue reviews"),
        new("approvals-expiring", "Approvals expiring", false, "/app/approvals?view=open", null, "approval request expiring or expired", "approval requests expiring or expired"),
        new("documents-current", "Documents current", false, "/app/documents?state=stale", "documents-current", "required document current", "required documents current"),
        new("share-registered", "Unregistered apps", true, "/app/gap-check?view=open", "share-registered", "open claim", "open claims"),
        new("flags-open", "Flags not followed up", false, "/app/deployments?view=flagged", null, "flagged deployment not followed up", "flagged deployments not followed up"),
        new("owners-leaving", "Owners leaving", false, "/app/owners?view=gaps", null, "owner role whose holder left", "owner roles whose holder left"),
        new("slide-back-signals", "Slide-back signals", true, "/app/measures", "slide-back-signals", "slide-back signal fires", "slide-back signals fire"),
    };

    private static readonly string[] HealthStatusOrder = { "red", "yellow", "green", "grey" };

    // ---- 105. get_health ----

    private static JsonTreeNode GetHealth(ToolScope s)
    {
        string? rowArg = s.Text("row");
        string? signalArg = s.Text("signal");
        if ((rowArg == null) != (signalArg == null))
        {
            throw s.Invalid(rowArg == null ? "row" : "signal", "The side panel names both row and signal.");
        }

        if (signalArg != null && HealthSpecs.All(h => h.Key != signalArg))
        {
            throw s.Invalid("signal", "signal \"" + signalArg + "\" is not one of: " + string.Join(", ", HealthSpecs.Select(h => h.Key)) + ".");
        }

        string? portfolioId = s.Text("portfolio");
        // A team lead's view (wave 9, W9-05-5): the estate and one team's row. One filter at a time.
        string? teamArg = s.Text("team");
        if (teamArg != null && portfolioId != null)
        {
            throw s.Invalid("team", "Filter the board by a portfolio or by a team, one filter at a time.");
        }

        HashSet<string>? scopeApps = PortfolioApplications(s, portfolioId, "portfolio");
        StoredRow? scopePortfolio = portfolioId == null ? null : s.Rows.Get("portfolio", portfolioId);

        bool callerDay = s.PersonDayCounts;
        (HealthWorld hw, List<HealthRowSpec> rows, StateFigures estate) = HealthBoard(s);
        MeasureWindows w = hw.C.W;
        bool admin = hw.Admin;
        DecorateForFix(hw, rows);
        Dictionary<string, (decimal? Green, decimal? Red, string? GreenSource, string? RedSource)> bounds = HealthBounds(s);
        foreach (HealthRowSpec row in rows)
        {
            foreach (HealthSpec spec in HealthSpecs)
            {
                row.Cells[spec.Key] = HealthCellOf(hw, row, spec, bounds[spec.Key], estate);
            }
        }

        // The estate's count cells are judged on the estate's own totals (W8-05-18, wave 8 review R1-06), not taken from its
        // worst child: one red portfolio is that portfolio's to fix, and the estate row says how the whole estate stands. A
        // count threshold is agreed for one portfolio, so the estate's bounds are that threshold times the number of
        // top-level rows (each top-level portfolio, and No portfolio when it shows): the line the estate reaches when its
        // top-level portfolios sit at the threshold on average. Applied unscaled, a count agreed for a portfolio would make
        // the estate red by size alone (critique fix 4).
        HealthRowSpec estateRow = rows[0];
        int topLevelRows = Math.Max(1, rows.Count(r => (r.Kind == "portfolio" && r.Depth == 0) || r.Kind == "no-portfolio"));
        foreach (HealthSpec spec in HealthSpecs.Where(h => h.Unit == "count" && !h.EstateOnly))
        {
            HealthCell cell = estateRow.Cells[spec.Key];
            (decimal? Green, decimal? Red, string? GreenSource, string? RedSource) b = bounds[spec.Key];
            (string status, string words) = Judge(spec, cell.Value ?? 0, (ScaledBound(b.Green, topLevelRows), ScaledBound(b.Red, topLevelRows), b.GreenSource, b.RedSource));
            cell.Status = status;
            cell.Reason = status == "grey"
                ? HealthValueWords(spec, cell) + " across the estate; no threshold is configured, so no colour."
                : HealthValueWords(spec, cell) + " across the estate; " + words + ", each the threshold for one portfolio times the "
                    + topLevelRows + " top-level " + (topLevelRows == 1 ? "row" : "rows") + ".";
        }

        HealthChanges(hw, rows);
        foreach (HealthRowSpec row in rows)
        {
            row.Status = WorstOf(row.Cells.Values.Select(v => v.Status));
        }

        // The rows the caller asked for: every row, or under a portfolio the estate, that portfolio with those below it, and
        // the teams that hold an application in it, their cells narrowed to it.
        List<HealthRowSpec> shown = rows;
        if (portfolioId != null)
        {
            var inScope = new HashSet<string>(hw.PortfolioScope(portfolioId), StringComparer.OrdinalIgnoreCase);
            var narrowedTeams = new List<HealthRowSpec>();
            foreach (HealthRowSpec team in rows.Where(r => r.Kind == "team" && r.Apps.Overlaps(scopeApps!)))
            {
                var narrowed = new HealthRowSpec(team.Id, "team", team.RefId, team.Name, null, 0, new HashSet<string>(team.Apps.Where(scopeApps!.Contains), StringComparer.OrdinalIgnoreCase));
                narrowed.Registered = narrowed.Apps.Count(hw.Registered.ContainsKey);
                foreach (HealthSpec spec in HealthSpecs)
                {
                    narrowed.Cells[spec.Key] = HealthCellOf(hw, narrowed, spec, bounds[spec.Key], estate);
                }

                narrowed.Status = WorstOf(narrowed.Cells.Values.Select(v => v.Status));
                narrowedTeams.Add(narrowed);
            }

            shown = rows.Where(r => r.Kind == "estate" || (r.Kind == "portfolio" && inScope.Contains(r.RefId!))).Concat(narrowedTeams).ToList();
        }

        HealthRowSpec? teamRow = null;
        if (teamArg != null)
        {
            teamRow = rows.FirstOrDefault(r => r.Kind == "team" && Same(r.RefId, teamArg));
            if (teamRow == null)
            {
                // A team the install knows that holds no application: its row is grey and says so (W9-05-5).
                TeamFacts facts = TeamWorld.Read(s).Teams.FirstOrDefault(t => Same(t.ObjectId, teamArg))
                    ?? throw s.Invalid("team", "team \"" + teamArg + "\" is not a team this install knows.");
                teamRow = new HealthRowSpec("team:" + facts.ObjectId, "team", facts.ObjectId, facts.Label, null, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                foreach (HealthSpec spec in HealthSpecs)
                {
                    HealthCell cell = HealthCellOf(hw, teamRow, spec, bounds[spec.Key], estate);
                    if (cell.Status != "estate-only")
                    {
                        cell.Status = "grey";
                        cell.Reason = facts.Label + " holds no application, so there is nothing to count.";
                    }

                    teamRow.Cells[spec.Key] = cell;
                }

                teamRow.Status = "grey";
            }

            shown = rows.Where(r => r.Kind == "estate").Append(teamRow).ToList();
        }

        var portfolioCounts = HealthCounts(shown.Where(r => r.Kind == "portfolio"));
        var teamCounts = HealthCounts(shown.Where(r => r.Kind == "team"));
        string sentence = VerdictSentence(estateRow.Status, portfolioCounts, teamCounts, shown.Any(r => r.Kind == "team"));

        // The reddest five: the items of every red or yellow cell of the portfolio and No portfolio rows (teams and the estate
        // repeat them), each once, on its most specific worst row (W8-05-9).
        var candidates = new Dictionary<string, (HealthItem Item, HealthRowSpec Row, string Status)>(StringComparer.Ordinal);
        foreach (HealthRowSpec row in shown.Where(r => r.Kind is "portfolio" or "no-portfolio" || (teamRow != null && r.Kind == "team")))
        {
            foreach (HealthCell cell in row.Cells.Values.Where(v => v.Status is "red" or "yellow"))
            {
                foreach (HealthItem item in cell.Items)
                {
                    string key = item.Signal + "|" + item.Entity + "|" + item.Id;
                    if (!candidates.TryGetValue(key, out var known)
                        || Array.IndexOf(HealthStatusOrder, cell.Status) < Array.IndexOf(HealthStatusOrder, known.Status)
                        || (cell.Status == known.Status && row.Depth > known.Row.Depth))
                    {
                        candidates[key] = (item, row, cell.Status);
                    }
                }
            }
        }

        var reddest = candidates.Values
            .OrderBy(x => Array.IndexOf(HealthStatusOrder, x.Status))
            .ThenBy(x => x.Item.AgeHours.HasValue ? 0 : 1)
            .ThenByDescending(x => x.Item.AgeHours ?? 0)
            .ThenByDescending(x => x.Item.TierRank)
            .ThenBy(x => x.Item.Id, StringComparer.Ordinal)
            .Take(HealthReddestShown)
            .ToList();

        JsonTreeNode items = JsonTreeNode.Null;
        if (rowArg != null)
        {
            // The panel opens only a row the board shows: under a portfolio, the portfolio filter narrows the panel as it
            // narrows the grid (wave 8 security review S8-06, W8-05-20).
            HealthRowSpec row = shown.FirstOrDefault(r => r.Id == rowArg)
                ?? throw s.Invalid("row", "row \"" + rowArg + "\" is not a row of the board. The rows are: " + string.Join(", ", shown.Select(r => r.Id).Take(40)) + ".");
            HealthCell cell = row.Cells[signalArg!];
            List<HealthItem> ordered = cell.Items
                .OrderBy(i => i.AgeHours.HasValue ? 0 : 1).ThenByDescending(i => i.AgeHours ?? 0).ThenByDescending(i => i.TierRank)
                .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id, StringComparer.Ordinal).ToList();
            List<HealthItem> page = s.Page(ordered, out string? next);
            items = Js.Obj(
                ("row", JsonTreeNode.FromString(row.Id)),
                ("signal", JsonTreeNode.FromString(signalArg!)),
                ("items", Arr(page.Select(i => i.Json(s)))),
                ("totalCount", JsonTreeNode.FromInt64(ordered.Count)),
                ("skipToken", Js.OptStr(next)),
                ("note", Js.Str(cell.PanelNote)));
        }

        int hiddenApprovals = hw.Items["approvals-expiring"].Count(i => i.Hidden);
        int hiddenClaims = hw.Items["share-registered"].Count(i => i.Hidden);
        s.HideFromCaller("approval-record", hiddenApprovals);
        s.HideFromCaller("claim", hiddenClaims);
        var scopeNotes = new List<string>
        {
            admin
                ? "Owners leaving counts holders Entra reports disabled or deleted, and, for a platform admin, confirmed leaves with no successor proposed and leaves reported but not confirmed."
                : "Owners leaving counts holders Entra reports disabled or deleted. A leave date is personal (HR) data, so only a platform admin's board counts confirmed leaves.",
        };
        if (hiddenApprovals > 0)
        {
            scopeNotes.Add(Count(hiddenApprovals, "approval request is", "approval requests are") + " about an intake request this reader may not read (intake-visibility): counted in its cell, not listed.");
        }

        if (hiddenClaims > 0)
        {
            scopeNotes.Add(Count(hiddenClaims, "open claim is", "open claims are") + " one this reader may not read (claim-visibility): counted, not listed.");
        }

        JsonTreeNode signals = Arr(HealthSpecs.Select(h =>
        {
            var b = bounds[h.Key];
            return Js.Obj(
                ("key", JsonTreeNode.FromString(h.Key)),
                ("label", JsonTreeNode.FromString(h.Label)),
                ("unit", JsonTreeNode.FromString(h.Unit)),
                ("healthyDirection", JsonTreeNode.FromString(h.Healthy)),
                ("scope", JsonTreeNode.FromString(h.EstateOnly ? "estate" : "all")),
                ("thresholds", Js.Obj(("green", Num(b.Green)), ("red", Num(b.Red)), ("greenSource", Js.Str(b.GreenSource)), ("redSource", Js.Str(b.RedSource)))),
                ("link", JsonTreeNode.FromString(h.Link)));
        }));

        JsonTreeNode data = Js.Obj(
            ("asOf", Js.Date(w.End)),
            ("dayBasis", JsonTreeNode.FromString(callerDay ? "caller" : "utc")),
            ("windowDays", JsonTreeNode.FromInt64(HealthWindowDays)),
            ("configurationVersion", JsonTreeNode.FromInt64(s.Session.ConfigurationSetVersion)),
            ("portfolio", portfolioId == null ? JsonTreeNode.Null : Js.Obj(("portfolioId", JsonTreeNode.FromString(portfolioId)), ("name", JsonTreeNode.FromString(scopePortfolio?.Text("name") ?? portfolioId)))),
            ("team", teamRow == null ? JsonTreeNode.Null : Js.Obj(("objectId", JsonTreeNode.FromString(teamRow.RefId!)), ("name", JsonTreeNode.FromString(teamRow.Name)), ("holdsApplications", JsonTreeNode.FromBoolean(teamRow.Apps.Count > 0)))),
            ("scopeNotes", Js.Strs(scopeNotes)),
            ("signals", signals),
            ("rows", Arr(shown.Select(r => r.Json()))),
            ("verdict", Js.Obj(
                ("estate", JsonTreeNode.FromString(estateRow.Status)),
                ("portfolios", CountsJson(portfolioCounts)),
                ("teams", CountsJson(teamCounts)),
                ("sentence", JsonTreeNode.FromString(sentence)))),
            ("reddest", Arr(reddest.Select(x => Js.With(x.Item.Json(s),
                ("row", JsonTreeNode.FromString(x.Row.Id)),
                ("rowName", JsonTreeNode.FromString(x.Row.Name)),
                ("signal", JsonTreeNode.FromString(x.Item.Signal)),
                ("signalLabel", JsonTreeNode.FromString(HealthSpecs.Single(h => h.Key == x.Item.Signal).Label)),
                ("status", JsonTreeNode.FromString(x.Status)))))),
            ("items", items));
        string summary = sentence + (reddest.Count == 0
            ? " Nothing red or yellow to fix first."
            : " Reddest: " + reddest[0].Item.Label + (reddest[0].Item.AgeWords is string age ? ", " + age : string.Empty) + ".");
        return s.Answer(data, summary);
    }

    // The board's items and rows, computed once for the estate (get_health, and the fix request tools of wave 9, which
    // judge an item by the same builder the board uses: W9-04-2, W9-04-5).
    private static (HealthWorld Hw, List<HealthRowSpec> Rows, StateFigures Estate) HealthBoard(ToolScope s)
    {
        DateTime end = DateTime.ParseExact(s.PersonToday, "yyyy'-'MM'-'dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        var w = new MeasureWindows(end, s.Now.Date, HealthWindowDays, DefaultWindows);
        var c = new MeasureContext(s, w);
        s.Call.PrefetchAll("owner-assignment");
        s.Call.PrefetchAll("document-link");
        s.Call.PrefetchAll("principal-reference");
        s.Call.PrefetchAll("approval-record");
        s.Call.PrefetchAll("decision");
        s.Call.PrefetchAll("portfolio");
        s.Call.PrefetchIds("intake-request", c.Rows("decision").Select(d => d.Text("subjectIntakeRequest")));
        s.Call.PrefetchIds("change-request", c.Rows("decision").Select(d => d.Text("subjectChangeRequest")));

        // The engine's own read (the daily check's clear step) sees what a platform admin sees, so an ask on a leave item is
        // not taken for gone.
        var hw = new HealthWorld(s, c, s.HoldsRole("platform-admin") || s.IsEngine);
        StateFigures estate = StateFigures.Count(c, w.End);
        hw.Collect(estate);
        return (hw, HealthRows(hw), estate);
    }

    // Why the caller may ask someone to fix an item of this application (W9-04-3), or null: a platform admin or a PMO for
    // any item; the accountable person of the item's portfolio or one above it; the lead of a team that holds the item's
    // application (W9-05-6). A person only: the AI entry is never served ask_for_fix.
    private static string? AskerBasis(ToolScope s, HealthWorld hw, List<HealthRowSpec> rows, string? appId)
    {
        if (s.IsAiCaller)
        {
            return null;
        }

        if (s.HoldsRole("platform-admin"))
        {
            return "platform-admin";
        }

        if (s.HoldsRole("pmo"))
        {
            return "pmo";
        }

        if (appId == null)
        {
            return null;
        }

        HashSet<string> accountable = hw.AccountablePortfolios();
        if (hw.PathOf(appId).Any(accountable.Contains))
        {
            return "accountable";
        }

        HashSet<string> led = hw.LedTeams();
        return rows.Any(r => r.Kind == "team" && r.RefId != null && led.Contains(r.RefId) && r.Apps.Contains(appId)) ? "team-lead" : null;
    }

    // The fix request facts each item shows (W9-04-8): the open ask on it, else the newest done or declined in the last 30
    // days, and the "Ask someone to fix" action for a caller who may ask, beside the item's own fix, never instead of it.
    private static void DecorateForFix(HealthWorld hw, List<HealthRowSpec> rows)
    {
        ToolScope s = hw.S;
        Dictionary<string, StoredRow> asks = FixRequestsOnBoard(s);
        foreach (HealthItem item in hw.Items.Values.SelectMany(i => i))
        {
            if (asks.TryGetValue(FixItemKey(item.Signal, item.Entity, item.Id), out StoredRow? ask))
            {
                item.Asked = FixAskedJson(s, ask);
            }

            if (AskerBasis(s, hw, rows, item.AppId) != null && ask?.Text("state") != "open")
            {
                item.Actions.Add(hw.AskAction(item));
            }
        }
    }

    private static string FixItemKey(string signal, string entity, string id)
    {
        return signal + "|" + entity + "|" + id;
    }

    // By item: the open ask, else the newest closed as done or declined in the last 30 days.
    private static Dictionary<string, StoredRow> FixRequestsOnBoard(ToolScope s)
    {
        var map = new Dictionary<string, StoredRow>(StringComparer.Ordinal);
        DateTime since = s.Now.AddDays(-HealthWindowDays);
        foreach (StoredRow row in s.Rows.Query(RowQuery.For("fix-request"))
            .Where(r => r.Text("state") == "open" || (r.Text("closeReason") is "done" or "declined" && Js.ParseMoment(r.Text("closedOn")) is DateTime closed && closed >= since))
            .OrderBy(r => r.Text("state") == "open" ? 0 : 1)
            .ThenByDescending(r => r.Text("closedOn") ?? string.Empty, StringComparer.Ordinal))
        {
            map.TryAdd(FixItemKey(row.Text("signalKey") ?? string.Empty, row.Text("itemEntity") ?? string.Empty, row.Text("itemId") ?? string.Empty), row);
        }

        return map;
    }

    // The board's "asked" line facts: who was asked, by whom and when, and its state (open, done or declined).
    private static JsonTreeNode FixAskedJson(ToolScope s, StoredRow ask)
    {
        string state = ask.Text("state") == "open" ? "open" : ask.Text("closeReason") ?? "closed";
        return Js.Obj(
            ("fixRequestId", JsonTreeNode.FromString(ask.Id)),
            ("recordNumber", Js.Str(ask.Text("recordNumber"))),
            ("askedPerson", s.PrincipalRef(ask.Text("askedPrincipal"))),
            ("askedBy", s.PrincipalRef(ask.Text("askedBy"))),
            ("askedOn", ToolScope.MomentOrNull(ask.Text("askedOn"))),
            ("closedOn", ToolScope.MomentOrNull(ask.Text("closedOn"))),
            ("state", JsonTreeNode.FromString(state)),
            ("closeNote", Js.Str(ask.Text("closeNote"))),
            ("mayWithdraw", JsonTreeNode.FromBoolean(state == "open" && !s.IsAiCaller && (Same(ask.Text("askedBy"), s.PersonId) || s.HoldsRole("platform-admin")))));
    }

    // ---- Thresholds (W8-05-7) ----

    // A count bound times the number of top-level rows, saturating at decimal's largest value instead of overflowing (wave 8
    // security review S8-01). V38 caps a health-thresholds count at MeasureSettings.HealthCountBoundMax, but green can also
    // come from measure-targets, which has no upper bound, and a configuration published before the cap is not re-checked.
    internal static decimal? ScaledBound(decimal? bound, int rows)
    {
        if (!bound.HasValue || rows <= 1)
        {
            return bound;
        }

        return bound.Value > decimal.MaxValue / rows ? decimal.MaxValue : bound.Value * rows;
    }

    // Each signal's green and red bound and where each comes from: health-thresholds, else for green the measure's target
    // from measure-targets where the signal is a measure, else none. Never a number of the code's own.
    private static Dictionary<string, (decimal? Green, decimal? Red, string? GreenSource, string? RedSource)> HealthBounds(ToolScope s)
    {
        JsonTreeNode? configured = s.SettingJson(MeasureSettings.HealthThresholdsSetting);
        JsonTreeNode? targets = s.SettingJson(MeasureSettings.TargetsSetting);
        var bounds = new Dictionary<string, (decimal?, decimal?, string?, string?)>(StringComparer.Ordinal);
        foreach (HealthSpec spec in HealthSpecs)
        {
            JsonTreeNode? own = Js.Member(configured, spec.Key);
            decimal? green = TargetOf(own, "green");
            decimal? red = TargetOf(own, "red");
            string? greenSource = green.HasValue ? MeasureSettings.HealthThresholdsSetting : null;
            if (!green.HasValue && spec.MeasureKey != null && TargetOf(targets, spec.MeasureKey) is decimal target)
            {
                green = target;
                greenSource = MeasureSettings.TargetsSetting;
            }

            bounds[spec.Key] = (green, red, greenSource, red.HasValue ? MeasureSettings.HealthThresholdsSetting : null);
        }

        return bounds;
    }

    // A cell's status from its value: an "up" signal is green at or above green and red below red; a "down" signal is green
    // at or below green and red at or above red; yellow between. Only one bound known: that bound's colour or yellow, never
    // the other colour (critique fix 11). Neither: grey (D-51).
    private static (string Status, string Bounds) Judge(HealthSpec spec, decimal value, (decimal? Green, decimal? Red, string? GreenSource, string? RedSource) b)
    {
        string unit = spec.Unit == "percent" ? "%" : string.Empty;
        string From(string? source) => source == MeasureSettings.TargetsSetting ? "the measure target (measure-targets setting)" : "the health-thresholds setting";
        var words = new List<string>();
        if (b.Green.HasValue)
        {
            words.Add("green at " + Plain(b.Green.Value) + unit + (spec.Healthy == "up" ? " or more" : " or less") + ", from " + From(b.GreenSource));
        }
        else if (b.Red.HasValue)
        {
            words.Add("no green threshold is configured");
        }

        if (b.Red.HasValue)
        {
            words.Add("red " + (spec.Healthy == "up" ? "below " : "from ") + Plain(b.Red.Value) + unit + ", from " + From(b.RedSource));
        }
        else if (b.Green.HasValue)
        {
            words.Add("no red threshold is configured");
        }

        if (!b.Green.HasValue && !b.Red.HasValue)
        {
            return ("grey", "no threshold is configured");
        }

        bool up = spec.Healthy == "up";
        string status;
        if (b.Green.HasValue && (up ? value >= b.Green.Value : value <= b.Green.Value))
        {
            status = "green";
        }
        else if (b.Red.HasValue && (up ? value < b.Red.Value : value >= b.Red.Value))
        {
            status = "red";
        }
        else
        {
            status = "yellow";
        }

        return (status, string.Join("; ", words));
    }

    // ---- The cells ----

    private static HealthCell HealthCellOf(HealthWorld hw, HealthRowSpec row, HealthSpec spec, (decimal? Green, decimal? Red, string? GreenSource, string? RedSource) b, StateFigures estate)
    {
        ToolScope s = hw.S;
        bool isEstate = row.Kind == "estate";
        List<HealthItem> all = hw.Items[spec.Key].Where(i => isEstate || (i.AppId != null && row.Apps.Contains(i.AppId))).ToList();
        var cell = new HealthCell(spec)
        {
            Items = all.Where(i => !i.Hidden).ToList(),
            Hidden = all.Count(i => i.Hidden),
        };

        if (spec.EstateOnly && !isEstate)
        {
            cell.Status = "estate-only";
            cell.Reason = spec.Label + " belongs to no application, so it is judged for the estate only.";
            cell.Items = new List<HealthItem>();
            cell.Hidden = 0;
            return cell;
        }

        int registered = row.Registered > 0 ? row.Registered : row.Apps.Count(hw.Registered.ContainsKey);
        switch (spec.Key)
        {
            case "owner-coverage":
                if (isEstate)
                {
                    cell.Numerator = estate.OwnerCovered;
                    cell.Denominator = estate.OwnerAll;
                }
                else
                {
                    int gapApps = cell.Items.Select(i => i.AppId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                    cell.Numerator = registered - gapApps;
                    cell.Denominator = registered;
                }

                break;
            case "documents-current":
                if (isEstate)
                {
                    cell.Numerator = estate.DocumentsCurrentCount;
                    cell.Denominator = estate.DocumentsAll;
                }
                else
                {
                    cell.Numerator = row.Apps.Sum(id => hw.Documents.TryGetValue(id, out (int Current, int All) d) ? d.Current : 0);
                    cell.Denominator = row.Apps.Sum(id => hw.Documents.TryGetValue(id, out (int Current, int All) d) ? d.All : 0);
                }

                break;
            case "share-registered":
                if (estate.Share.HasValue)
                {
                    cell.Numerator = estate.Share.Value.Registered;
                    cell.Denominator = estate.Share.Value.Seen;
                }

                break;
        }

        if (spec.Key == "flags-open")
        {
            int flagged = hw.FlaggedInWindow.Count(f => isEstate || (f.AppId != null && row.Apps.Contains(f.AppId)));
            int followed = hw.FlaggedInWindow.Count(f => f.FollowedUp && (isEstate || (f.AppId != null && row.Apps.Contains(f.AppId))));
            cell.PanelNote = Count(flagged, "deployment", "deployments") + " flagged in the last " + HealthWindowDays + " days, " + followed + " followed up.";
        }
        else if (spec.Key == "slide-back-signals")
        {
            cell.PanelNote = "Two signals are read outside the product (environment requests by ticket, a tool rebuilt) and are not counted.";
        }
        else if (spec.Key == "owners-leaving")
        {
            cell.PanelNote = hw.Admin ? null : "A leave date is personal (HR) data: this board counts holders Entra reports disabled or deleted.";
        }

        if (spec.Unit == "percent")
        {
            cell.Value = cell.Denominator is long den && den > 0 ? Share(cell.Numerator ?? 0, den) : null;
            if (!cell.Value.HasValue)
            {
                cell.Status = "grey";
                cell.Reason = spec.Key == "share-registered" && !estate.Share.HasValue
                    ? "No gap check has finished, so there is no share to judge: nothing to count."
                    : "Nothing to count: " + (spec.Key == "documents-current" ? "no required document" : "no registered application") + " in this row.";
                return cell;
            }
        }
        else
        {
            cell.Value = cell.Items.Count + cell.Hidden;
        }

        (string status, string boundsWords) = Judge(spec, cell.Value!.Value, b);
        cell.Status = status;
        cell.Reason = HealthValueWords(spec, cell) + "; " + boundsWords + ".";
        return cell;
    }

    // The value of a cell in words: "88% (26 of 30 applications fully owned)", "2 overdue reviews".
    private static string HealthValueWords(HealthSpec spec, HealthCell cell)
    {
        if (spec.Unit == "percent")
        {
            string what = spec.Key switch
            {
                "owner-coverage" => "applications fully owned",
                "documents-current" => "required documents current",
                _ => "items the last gap check saw registered, claimed or dismissed",
            };
            string value = cell.Value.HasValue ? Plain(cell.Value.Value) + "%" : "no value";
            return value + " (" + (cell.Numerator ?? 0) + " of " + (cell.Denominator ?? 0) + " " + what + ")";
        }

        long count = (long)(cell.Value ?? cell.Items.Count + cell.Hidden);
        return count + " " + (count == 1 ? spec.One : spec.Many) + (cell.Hidden > 0 ? " (" + cell.Hidden + " not shown to this reader)" : string.Empty);
    }

    // The direction since the window before, only where the daily snapshot holds the figure (W8-05-14): on the estate row
    // owner coverage, documents current, share registered and overdue reviews; on a portfolio row owner coverage only
    // (byPortfolio). Teams and the other figures show none, never a guess.
    private static void HealthChanges(HealthWorld hw, List<HealthRowSpec> rows)
    {
        MeasureContext c = hw.C;
        StoredRow? before = c.SnapshotOf(c.W.Count - 2);
        if (before == null)
        {
            return;
        }

        foreach (HealthRowSpec row in rows)
        {
            if (row.Kind == "estate")
            {
                Points(row.Cells["owner-coverage"], StateFigures.CoveredOf(c, before));
                Points(row.Cells["documents-current"], StateFigures.CurrentOf(c, before));
                JsonTreeNode? share = before.Column("shareRegistered");
                long? registered = Js.Number(share, "registered");
                long? seen = Js.Number(share, "seen");
                Points(row.Cells["share-registered"], registered.HasValue && seen.HasValue ? (registered.Value, seen.Value) : null);
                if (before.Number("reviewsOverdue") is long overdue && row.Cells["reviews-overdue"].Value is decimal now)
                {
                    HealthCell cell = row.Cells["reviews-overdue"];
                    cell.Change = ChangeOf(cell.Spec, now - overdue, "count");
                }
            }
            else if (row.Kind == "portfolio")
            {
                var ids = new HashSet<string>(hw.PortfolioScope(row.RefId!), StringComparer.OrdinalIgnoreCase);
                JsonTreeNode? byPortfolio = before.Column("byPortfolio");
                if (byPortfolio == null || byPortfolio.Kind != JsonTreeKind.Array)
                {
                    continue;
                }

                long count = 0;
                long gaps = 0;
                foreach (JsonTreeNode item in byPortfolio.Items.Where(p => Js.Text(p, "portfolio") is string id && ids.Contains(id)))
                {
                    count += Js.Number(item, "count") ?? 0;
                    gaps += Js.Number(item, "ownerGaps") ?? 0;
                }

                Points(row.Cells["owner-coverage"], count > 0 ? (Math.Max(0, count - gaps), count) : null);
            }
        }

        static void Points(HealthCell cell, (long Numerator, long Denominator)? then)
        {
            if (cell.Status == "estate-only" || !cell.Value.HasValue || !then.HasValue || Share(then.Value.Numerator, then.Value.Denominator) is not decimal old)
            {
                return;
            }

            cell.Change = ChangeOf(cell.Spec, cell.Value.Value - old, "points");
        }
    }

    private static JsonTreeNode ChangeOf(HealthSpec spec, decimal shift, string unit)
    {
        string direction = shift > 0 ? "up" : shift < 0 ? "down" : "same";
        decimal amount = Math.Abs(shift);
        string words = direction == "same"
            ? "no change since the window before"
            : direction + " " + Plain(amount) + (unit == "points" ? (amount == 1 ? " point" : " points") : string.Empty) + " since the window before";
        JsonTreeNode better = direction == "same" ? JsonTreeNode.Null : JsonTreeNode.FromBoolean((direction == "up") == (spec.Healthy == "up"));
        return Js.Obj(
            ("direction", JsonTreeNode.FromString(direction)),
            ("amount", JsonTreeNode.FromDecimal(amount)),
            ("unit", JsonTreeNode.FromString(unit)),
            ("better", better),
            ("words", JsonTreeNode.FromString(words)));
    }

    // A row's status is the worst of its cells, grey and estate only aside; a row of grey cells is grey (W8-05-8).
    private static string WorstOf(IEnumerable<string> statuses)
    {
        var judged = statuses.Where(st => st is "red" or "yellow" or "green").ToList();
        return judged.Count == 0 ? "grey" : judged.OrderBy(st => Array.IndexOf(HealthStatusOrder, st)).First();
    }

    private static Dictionary<string, int> HealthCounts(IEnumerable<HealthRowSpec> rows)
    {
        var counts = HealthStatusOrder.ToDictionary(st => st, _ => 0, StringComparer.Ordinal);
        foreach (HealthRowSpec row in rows)
        {
            counts[row.Status]++;
        }

        return counts;
    }

    private static JsonTreeNode CountsJson(Dictionary<string, int> counts)
    {
        return Js.Obj(("green", JsonTreeNode.FromInt64(counts["green"])), ("yellow", JsonTreeNode.FromInt64(counts["yellow"])), ("red", JsonTreeNode.FromInt64(counts["red"])), ("grey", JsonTreeNode.FromInt64(counts["grey"])));
    }

    // "Estate yellow. Portfolios: 1 green, 4 yellow, 1 red. Teams: 2 green, 2 yellow."
    private static string VerdictSentence(string estate, Dictionary<string, int> portfolios, Dictionary<string, int> teams, bool hasTeams)
    {
        static string Parts(Dictionary<string, int> counts)
        {
            var parts = new List<string>();
            foreach (string status in new[] { "green", "yellow", "red" })
            {
                if (counts[status] > 0)
                {
                    parts.Add(counts[status] + " " + status);
                }
            }

            if (counts["grey"] > 0)
            {
                parts.Add(counts["grey"] + " with no threshold");
            }

            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }

        string head = estate == "grey" ? "Estate: no threshold is configured." : "Estate " + estate + ".";
        // A board narrowed to one team (wave 9, W9-05-5) shows no portfolio row, so it names none.
        bool anyPortfolio = portfolios.Values.Sum() > 0;
        return head + (anyPortfolio || !hasTeams ? " Portfolios: " + Parts(portfolios) + "." : string.Empty) + (hasTeams ? " Teams: " + Parts(teams) + "." : string.Empty);
    }

    // ---- The rows (W8-05-4) ----

    // The estate, each portfolio in tree order (a child under its parent), No portfolio when a registered application has
    // none, then each support team: a group holding a current support or technical owner role, with the applications it
    // holds (not those it deputises: critique fix 6).
    private static List<HealthRowSpec> HealthRows(HealthWorld hw)
    {
        ToolScope s = hw.S;
        var rows = new List<HealthRowSpec>
        {
            new("estate", "estate", null, "Estate", null, 0, new HashSet<string>(hw.AllApps.Keys, StringComparer.OrdinalIgnoreCase)),
        };

        List<StoredRow> portfolios = hw.Portfolios.Where(p => !(p.Column("isActive") is JsonTreeNode active && active.Kind == JsonTreeKind.False)).ToList();
        var known = new HashSet<string>(portfolios.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        var children = portfolios.GroupBy(p => p.Text("parentPortfolio") is string parent && known.Contains(parent) ? parent : string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Text("name") ?? p.Id, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string parentKey, int depth)
        {
            if (!children.TryGetValue(parentKey, out List<StoredRow>? list))
            {
                return;
            }

            foreach (StoredRow p in list.Where(p => visited.Add(p.Id)))
            {
                var apps = new HashSet<string>(hw.AllApps.Where(a => hw.PathOf(a.Key).Contains(p.Id, StringComparer.OrdinalIgnoreCase)).Select(a => a.Key), StringComparer.OrdinalIgnoreCase);
                rows.Add(new HealthRowSpec("portfolio:" + p.Id, "portfolio", p.Id, p.Text("name") ?? p.Id, parentKey.Length == 0 ? null : parentKey, depth, apps));
                Add(p.Id, depth + 1);
            }
        }

        Add(string.Empty, 0);
        var orphans = hw.Registered.Keys.Where(id => hw.AllApps[id].Text("portfolio") == null).ToList();
        if (orphans.Count > 0)
        {
            rows.Add(new HealthRowSpec("no-portfolio", "no-portfolio", null, "No portfolio", null, 0,
                new HashSet<string>(hw.AllApps.Where(a => a.Value.Text("portfolio") == null).Select(a => a.Key), StringComparer.OrdinalIgnoreCase)));
        }

        foreach (TeamFacts team in TeamWorld.Read(s).Teams.Where(t => t.Kinds.Contains("support-team")).OrderBy(t => t.Label, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.ObjectId, StringComparer.Ordinal))
        {
            var apps = new HashSet<string>(
                team.Assignments.Where(a => !a.Flag("isDeputy") && SupportOwnerRoleKeys.Contains(a.Text("ownerRole") ?? string.Empty, StringComparer.Ordinal))
                    .Select(a => a.Text("businessApplication")).Where(id => id != null && hw.AllApps.ContainsKey(id)).Select(id => id!),
                StringComparer.OrdinalIgnoreCase);
            if (apps.Count > 0)
            {
                rows.Add(new HealthRowSpec("team:" + team.ObjectId, "team", team.ObjectId, team.Label, null, 0, apps));
            }
        }

        foreach (HealthRowSpec row in rows)
        {
            row.Registered = row.Apps.Count(hw.Registered.ContainsKey);
        }

        return rows;
    }

    // ---- The items of each signal, computed once for the estate ----

    private sealed class HealthWorld
    {
        private readonly Dictionary<string, List<string>> _paths = new(StringComparer.OrdinalIgnoreCase);

        public HealthWorld(ToolScope s, MeasureContext c, bool admin)
        {
            S = s;
            C = c;
            Admin = admin;
            AllApps = c.Rows("business-application").ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
            Registered = AllApps.Values.Where(a => a.Text("statusMeaning") == "registered").ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
            Portfolios = s.Rows.Query(RowQuery.For("portfolio"));
            foreach (HealthSpec spec in HealthSpecs)
            {
                Items[spec.Key] = new List<HealthItem>();
            }
        }

        public ToolScope S { get; }

        public MeasureContext C { get; }

        public bool Admin { get; }

        public Dictionary<string, StoredRow> AllApps { get; }

        public Dictionary<string, StoredRow> Registered { get; }

        // Every portfolio, read once.
        public IReadOnlyList<StoredRow> Portfolios { get; }

        public Dictionary<string, List<HealthItem>> Items { get; } = new(StringComparer.Ordinal);

        // Each registered application's required documents: how many are current, how many there are.
        public Dictionary<string, (int Current, int All)> Documents { get; } = new(StringComparer.OrdinalIgnoreCase);

        // Flagged production deployments of the newest window that are the latest record, and whether a decision about each
        // was accepted (the panel's "N flagged, M followed up").
        public List<(string? AppId, bool FollowedUp)> FlaggedInWindow { get; } = new();

        public List<string> PathOf(string appId)
        {
            if (!_paths.TryGetValue(appId, out List<string>? path))
            {
                path = PortfolioPath(S, AllApps.TryGetValue(appId, out StoredRow? app) ? app.Text("portfolio") : null);
                _paths[appId] = path;
            }

            return path;
        }

        // A portfolio and every portfolio below it.
        public IEnumerable<string> PortfolioScope(string portfolioId)
        {
            return Portfolios.Where(p => PortfolioPath(S, p.Id).Contains(portfolioId, StringComparer.OrdinalIgnoreCase)).Select(p => p.Id);
        }

        private HashSet<string>? _accountable;
        private HashSet<string>? _led;

        // The portfolios the caller is the accountable person of.
        public HashSet<string> AccountablePortfolios()
        {
            return _accountable ??= new HashSet<string>(Portfolios.Where(p => Same(p.Text("accountablePrincipal"), S.PersonId)).Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        }

        // The groups whose reference names the caller as Team Lead (wave 9, W9-05); an erased group leads nothing (S9-13, W9-SEC-12).
        public HashSet<string> LedTeams()
        {
            return _led ??= new HashSet<string>(S.Rows.Query(RowQuery.For("principal-reference").Where("teamLead", S.PersonId))
                .Where(r => r.Text("principalKind") == "group" && !r.Flag("isErased") && r.Text("entraObjectId") != null).Select(r => r.Text("entraObjectId")!), StringComparer.OrdinalIgnoreCase);
        }

        // "Ask someone to fix" (wave 9, W9-04-8): ask_for_fix with the item's keys.
        public JsonTreeNode AskAction(HealthItem item)
        {
            return Js.Obj(
                ("key", JsonTreeNode.FromString("ask-for-fix")),
                ("tool", JsonTreeNode.FromString("ask_for_fix")),
                ("label", JsonTreeNode.FromString("Ask someone to fix")),
                ("route", JsonTreeNode.Null),
                ("whoCan", JsonTreeNode.FromString("A platform admin, a PMO, the portfolio's accountable person or the team's lead asks someone to fix an item.")),
                ("args", Js.Obj(
                    ("signal", JsonTreeNode.FromString(item.Signal)),
                    ("itemEntity", JsonTreeNode.FromString(item.Entity)),
                    ("itemId", JsonTreeNode.FromString(item.Id)),
                    ("itemLabel", JsonTreeNode.FromString(item.Label)),
                    ("applicationId", Js.Str(item.AppId)))));
        }

        public long TierRankOf(string? appId)
        {
            return appId != null && AllApps.TryGetValue(appId, out StoredRow? app) ? TierRank(S, app.Text("tier")) : long.MinValue;
        }

        public void Collect(StateFigures estate)
        {
            Dictionary<string, StoredRow> pendingOwners = PendingOwnerChanges();
            Owners(pendingOwners);
            Reviews();
            Approvals();
            DocumentsCurrent();
            Share(estate);
            Flags();
            SlideBack();
        }

        private HealthItem Item(string signal, string? appId, string entity, string id, string label, string? note)
        {
            var item = new HealthItem(signal, appId, entity, id, label, note) { TierRank = TierRankOf(appId) };
            Items[signal].Add(item);
            return item;
        }

        // Proposed owner changes by application and owner role: the decision a person proposed, waiting for approval, so an
        // item shows it in place of its fix (critique fix 13).
        private Dictionary<string, StoredRow> PendingOwnerChanges()
        {
            var pending = new Dictionary<string, StoredRow>(StringComparer.OrdinalIgnoreCase);
            foreach (StoredRow decision in C.Rows("decision").Where(d => d.Text("decisionType") == "ownership" && d.Text("statusMeaning") == "proposed" && d.Text("subjectApplication") != null)
                .OrderBy(d => d.Text("recordNumber") ?? d.Id, StringComparer.Ordinal))
            {
                foreach (JsonTreeNode change in Js.Items(decision.Column("proposedChangesJson"), "owners"))
                {
                    if (Js.Text(change, "ownerRoleKey") is string role)
                    {
                        pending.TryAdd(decision.Text("subjectApplication") + "|" + role, decision);
                    }
                }
            }

            return pending;
        }

        private JsonTreeNode? PendingOf(StoredRow? decision)
        {
            if (decision == null)
            {
                return null;
            }

            string? number = decision.Text("recordNumber");
            return Js.Obj(
                ("decisionId", JsonTreeNode.FromString(decision.Id)),
                ("decisionNumber", Js.Str(number)),
                ("words", JsonTreeNode.FromString((number ?? "A decision") + " proposed, waiting for approval")));
        }

        // Owner coverage, deputies and owners leaving: the one owner gap count (OwnerGapsOf), read three ways.
        private void Owners(Dictionary<string, StoredRow> pending)
        {
            ToolScope s = S;
            List<OwnerGapItem> gaps = OwnerGapsOf(s, Registered.Values);
            string RoleLabel(string role) => s.Label("owner-role", role).ToLowerInvariant();
            foreach (IGrouping<string, OwnerGapItem> app in gaps.GroupBy(g => g.App.Id, StringComparer.OrdinalIgnoreCase).OrderBy(g => AppName(g.First().App), StringComparer.OrdinalIgnoreCase))
            {
                StoredRow row = app.First().App;
                IReadOnlyList<StoredRow> owners = s.CurrentOwners(row.Id);
                var words = app.Select(g => GapWords(g, owners, RoleLabel)).ToList();
                HealthItem item = Item("owner-coverage", row.Id, "business-application", row.Id, AppName(row) + ": " + string.Join("; ", words), s.Label("tier", row.Text("tier")));
                item.RecordEntity = "business-application";
                item.Actions.AddRange(app.Take(3).Select(g => OwnerAction(g, owners)));
                item.Pending = PendingOf(app.Select(g => pending.TryGetValue(row.Id + "|" + g.Role, out StoredRow? d) ? d : null).FirstOrDefault(d => d != null));
            }

            foreach (OwnerGapItem gap in gaps.Where(g => g.Missing == "deputy"))
            {
                HealthItem item = Item("deputies", gap.App.Id, "business-application", gap.App.Id + "|" + gap.Role, AppName(gap.App) + ": no deputy for the " + RoleLabel(gap.Role), s.Label("tier", gap.App.Text("tier")));
                item.RecordEntity = "business-application";
                item.RecordId = gap.App.Id;
                item.Actions.Add(OwnerAction(gap, s.CurrentOwners(gap.App.Id), forceDeputy: true));
                item.Pending = PendingOf(pending.TryGetValue(gap.App.Id + "|" + gap.Role, out StoredRow? d) ? d : null);
            }

            // Owners leaving: every gap whose holder Entra reports disabled or deleted, listed or not (critique fix 15).
            var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (OwnerGapItem gap in gaps.Where(g => g.HolderDirectoryState is "disabled" or "deleted"))
            {
                IReadOnlyList<StoredRow> owners = s.CurrentOwners(gap.App.Id);
                StoredRow? holder = owners.FirstOrDefault(o => o.Text("ownerRole") == gap.Role && !o.Flag("isDeputy"));
                StoredRow? person = holder == null ? null : s.Principal(holder.Text("principal"));
                if (holder == null || !counted.Add(gap.App.Id + "|" + gap.Role))
                {
                    continue;
                }

                DateTime? since = Js.ParseMoment(person?.Text("directoryStateOn"));
                string state = gap.HolderDirectoryState == "deleted" ? "deleted from Entra" : "disabled in Entra";
                HealthItem item = Item("owners-leaving", gap.App.Id, "owner-assignment", holder.Id,
                    AppName(gap.App) + ": " + RoleLabel(gap.Role) + " " + s.DisplayLabel(holder.Text("principal") ?? string.Empty) + " is " + state,
                    since.HasValue ? "since " + MeasureContext.Day(since.Value) : null);
                item.RecordEntity = "business-application";
                item.RecordId = gap.App.Id;
                item.AgeHours = since.HasValue ? C.W.AgeOf(since.Value) * 24d : null;
                item.Actions.Add(SuccessorAction(gap.App, gap.Role, holder, owners));
                item.Pending = PendingOf(pending.TryGetValue(gap.App.Id + "|" + gap.Role, out StoredRow? d) ? d : null);
            }

            if (!Admin)
            {
                return;
            }

            // A platform admin also sees leaves (HR data, W8-05-2): a confirmed leave with no successor proposed, and a leave
            // reported but not confirmed, whose fix is to confirm it.
            foreach (StoredRow app in Registered.Values.OrderBy(a => AppName(a), StringComparer.OrdinalIgnoreCase))
            {
                IReadOnlyList<StoredRow> owners = s.CurrentOwners(app.Id);
                foreach (StoredRow holder in owners.Where(o => !o.Flag("isDeputy") && o.Text("ownerRole") != null))
                {
                    string role = holder.Text("ownerRole")!;
                    StoredRow? person = s.Principal(holder.Text("principal"));
                    string? leavesOn = person?.Text("leavesOn");
                    if (person == null || leavesOn == null || person.Text("directoryState") is "disabled" or "deleted" || counted.Contains(app.Id + "|" + role))
                    {
                        continue;
                    }

                    bool confirmed = s.Call.LeaveConfirmed(person.Id);
                    if (confirmed && pending.ContainsKey(app.Id + "|" + role))
                    {
                        continue;
                    }

                    counted.Add(app.Id + "|" + role);
                    string name = s.DisplayLabel(holder.Text("principal") ?? string.Empty);
                    DateTime? leaves = Js.ParseMoment(leavesOn);
                    bool past = leaves.HasValue && leaves.Value.Date <= C.W.End;
                    HealthItem item = Item("owners-leaving", app.Id, "owner-assignment", holder.Id,
                        AppName(app) + ": " + RoleLabel(role) + " " + name + (confirmed ? (past ? " left on " : " leaves on ") + leavesOn : " reported a leave on " + leavesOn + ", not confirmed"),
                        confirmed ? "confirmed leave" : "leave reported, not confirmed");
                    item.RecordEntity = "business-application";
                    item.RecordId = app.Id;
                    item.AgeHours = past ? C.W.AgeOf(leaves!.Value) * 24d : 0;
                    item.Actions.Add(confirmed
                        ? SuccessorAction(app, role, holder, owners)
                        : Action("confirm-leave", "record_owner_leave", "Confirm the leave", null,
                            ("leavingPrincipal", s.PrincipalRef(holder.Text("principal"))), ("leavesOn", JsonTreeNode.FromString(leavesOn))));
                }
            }
        }

        private string GapWords(OwnerGapItem gap, IReadOnlyList<StoredRow> owners, Func<string, string> roleLabel)
        {
            if (gap.HolderDirectoryState is "disabled" or "deleted")
            {
                StoredRow? holder = owners.FirstOrDefault(o => o.Text("ownerRole") == gap.Role && !o.Flag("isDeputy"));
                string who = holder == null ? string.Empty : " " + S.DisplayLabel(holder.Text("principal") ?? string.Empty);
                return roleLabel(gap.Role) + who + " is " + (gap.HolderDirectoryState == "deleted" ? "deleted from Entra" : "disabled in Entra") + (gap.Missing == "deputy" && gap.Listed ? ", and no deputy" : string.Empty);
            }

            return gap.Missing == "deputy" ? "no deputy for the " + roleLabel(gap.Role) : "no " + roleLabel(gap.Role);
        }

        // The fix of one owner gap: name the successor of a holder who left, else name a deputy, else assign a holder.
        private JsonTreeNode OwnerAction(OwnerGapItem gap, IReadOnlyList<StoredRow> owners, bool forceDeputy = false)
        {
            StoredRow? holder = owners.FirstOrDefault(o => o.Text("ownerRole") == gap.Role && !o.Flag("isDeputy"));
            if (!forceDeputy && holder != null && gap.HolderDirectoryState is "disabled" or "deleted")
            {
                return SuccessorAction(gap.App, gap.Role, holder, owners);
            }

            bool deputy = forceDeputy || gap.Missing == "deputy";
            return Action(deputy ? "name-deputy" : "assign-holder", "propose_owner_change", deputy ? "Name a deputy" : "Assign the " + S.Label("owner-role", gap.Role).ToLowerInvariant(), null,
                ("businessApplicationId", JsonTreeNode.FromString(gap.App.Id)),
                ("applicationName", JsonTreeNode.FromString(AppName(gap.App))),
                ("ownerRoleKey", JsonTreeNode.FromString(gap.Role)),
                ("isDeputy", JsonTreeNode.FromBoolean(deputy)),
                ("mode", JsonTreeNode.FromString("add")));
        }

        private JsonTreeNode SuccessorAction(StoredRow app, string role, StoredRow holder, IReadOnlyList<StoredRow> owners)
        {
            StoredRow? deputy = owners.FirstOrDefault(o => o.Text("ownerRole") == role && o.Flag("isDeputy"));
            return Action("name-successor", "propose_owner_change", "Name the successor", null,
                ("businessApplicationId", JsonTreeNode.FromString(app.Id)),
                ("applicationName", JsonTreeNode.FromString(AppName(app))),
                ("ownerRoleKey", JsonTreeNode.FromString(role)),
                ("isDeputy", JsonTreeNode.False),
                ("mode", JsonTreeNode.FromString("replace")),
                ("endingAssignmentId", JsonTreeNode.FromString(holder.Id)),
                ("endingPrincipal", S.PrincipalRef(holder.Text("principal"))),
                ("suggestedPrincipal", deputy == null ? null : S.PrincipalRef(deputy.Text("principal"))));
        }

        // Overdue reviews: due with Due On before the reader's day (PastDue), as StateFigures counts them.
        private void Reviews()
        {
            ToolScope s = S;
            foreach (StoredRow review in C.Rows("review").Where(r => r.Text("statusMeaning") == "due" && PastDue(s, r.Text("dueOn"))))
            {
                string? appId = review.Text("businessApplication");
                string type = s.Label("review-type", review.Text("reviewType"));
                string? appName = appId != null && AllApps.TryGetValue(appId, out StoredRow? app) ? AppName(app) : null;
                DateTime due = Js.ParseMoment(review.Text("dueOn"))!.Value;
                HealthItem item = Item("reviews-overdue", appId, "review", review.Id, ((review.Text("recordNumber") ?? string.Empty) + " " + type + (appName == null ? string.Empty : ", " + appName)).Trim(), "due " + MeasureContext.Day(due));
                item.AgeHours = C.W.AgeOf(due) * 24d;
                string? produces = Js.Text(s.ConfigRow("review-type", review.Text("reviewType"))?.Columns, "producesDecisionTypeKey");
                StoredRow? outcome = review.Text("outcomeDecision") is string outcomeId ? s.Rows.Get("decision", outcomeId) : null;
                if (outcome?.Text("statusMeaning") == "proposed")
                {
                    item.Pending = PendingOf(outcome);
                }

                if (produces != null && outcome?.Text("statusMeaning") != "accepted")
                {
                    item.Actions.Add(Action("propose-outcome", "save_decision_proposal", "Propose its outcome", null,
                        ("reviewId", JsonTreeNode.FromString(review.Id)),
                        ("reviewTypeLabel", JsonTreeNode.FromString(type)),
                        ("applicationName", Js.Str(appName)),
                        ("decisionType", s.LabelledKey("decision-type", produces))));
                }

                item.Actions.Add(Action("complete-review", "complete_review", "Complete the review", null,
                    ("reviewId", JsonTreeNode.FromString(review.Id)),
                    ("reviewTypeLabel", JsonTreeNode.FromString(type)),
                    ("applicationName", Js.Str(appName))));
            }
        }

        // Approvals expiring: requests on an open decision that are pending with Expires On within the engine's ask again
        // window, or past it (pending, or marked expired by the daily refresh), with no newer request for the same ask
        // (critique fix 2). The 48 hours are when the engine lets a person ask again, not a threshold.
        private void Approvals()
        {
            ToolScope s = S;
            TimeSpan window = Product.Engine.Runtime.EngineRuntime.RenewWindow;
            foreach (IGrouping<string, StoredRow> group in C.Rows("approval-record").Where(r => r.Text("decision") != null).GroupBy(r => r.Text("decision")!, StringComparer.OrdinalIgnoreCase))
            {
                StoredRow? decision = s.Rows.Get("decision", group.Key);
                if (decision == null || decision.Text("statusMeaning") != "proposed")
                {
                    continue;
                }

                List<StoredRow> records = group.ToList();
                foreach (StoredRow record in records)
                {
                    string? outcome = record.Text("outcomeMeaning");
                    DateTime? expires = Js.ParseMoment(record.Text("expiresOn"));
                    bool lapsed = outcome == "expired" || (outcome == "pending" && expires.HasValue && s.Now >= expires.Value);
                    bool early = outcome == "pending" && !lapsed && expires.HasValue && expires.Value - s.Now <= window;
                    if ((!lapsed && !early) || AskedAgain(record, records))
                    {
                        continue;
                    }

                    string? appId = ApplicationOf(s, decision);
                    string number = decision.Text("recordNumber") ?? decision.Id;
                    string asked = AskedWords(record);
                    double hours = expires.HasValue ? (s.Now - expires.Value).TotalHours : 0;
                    string timeWords = !expires.HasValue ? "expired" : lapsed ? "expired " + HoursWords(hours) + " ago" : "expires in " + HoursWords(-hours);
                    // A handed-off request keeps its Expires On, so it stays on the board and says so (W9-03-11).
                    string? handed = record.Text("reassignedFrom") != null && AskedPrincipals(record).FirstOrDefault() is string to
                        ? "handed to " + s.DisplayLabel(to) + " on " + BoardDayWords(record.Text("requestedOn")) + "; " + (lapsed ? "expired" : "still " + timeWords)
                        : null;
                    HealthItem item = Item("approvals-expiring", appId, "approval-record", record.Id, number + ": request to " + asked, handed ?? timeWords);
                    item.Hidden = HidesIntake(s, decision);
                    item.RecordEntity = "decision";
                    item.RecordId = decision.Id;
                    item.AgeHours = Math.Max(0, Math.Floor(hours));
                    item.AgeUnit = "hours";
                    item.Actions.Add(Action("ask-again", "renew_approval_request", "Ask again", null,
                        ("approvalRecordId", JsonTreeNode.FromString(record.Id)),
                        ("renewState", JsonTreeNode.FromString(lapsed ? "expired" : "early")),
                        ("asked", JsonTreeNode.FromString(asked)),
                        ("expiresOn", expires.HasValue ? Js.Utc(expires.Value) : JsonTreeNode.Null),
                        ("decisionNumber", Js.Str(decision.Text("recordNumber"))),
                        ("decisionStatement", JsonTreeNode.FromString(decision.Text("statement") ?? number))));
                    if (!lapsed)
                    {
                        // The second fix (W9-03-11): hand it to someone else, shown only where the engine would take it from
                        // the caller; the panel names who can when the caller cannot.
                        bool reassignable = !s.IsAiCaller && s.Call.ReassignBlock(record.Id) == null;
                        item.Actions.Add(Action("hand-off", "reassign_approval_request", "Hand to someone else", null,
                            ("approvalRecordId", JsonTreeNode.FromString(record.Id)),
                            ("reassignable", JsonTreeNode.FromBoolean(reassignable)),
                            ("asked", JsonTreeNode.FromString(asked)),
                            ("expiresOn", expires.HasValue ? Js.Utc(expires.Value) : JsonTreeNode.Null),
                            ("decisionNumber", Js.Str(decision.Text("recordNumber"))),
                            ("decisionStatement", JsonTreeNode.FromString(decision.Text("statement") ?? number))));
                    }
                }
            }
        }

        // The engine's rule (ComposedRenewApprovalRequest): a request of the same ask asked after this one, requested later,
        // or at the same moment while this one is closed and that one pending.
        private static bool AskedAgain(StoredRow record, List<StoredRow> records)
        {
            string requestedOn = record.Text("requestedOn") ?? string.Empty;
            bool pending = record.Text("outcomeMeaning") == "pending";
            return records.Any(r => r.Id != record.Id
                && string.Equals(r.Text("approvalRule"), record.Text("approvalRule"), StringComparison.Ordinal)
                && string.Equals(r.Text("decisionRight"), record.Text("decisionRight"), StringComparison.Ordinal)
                && r.Flag("isConsultation") == record.Flag("isConsultation")
                && string.Equals(r.Text("requiredRole"), record.Text("requiredRole"), StringComparison.Ordinal)
                && string.Equals(r.Text("requiredOwnerRole"), record.Text("requiredOwnerRole"), StringComparison.Ordinal)
                && (string.CompareOrdinal(r.Text("requestedOn") ?? string.Empty, requestedOn) > 0
                    || (string.CompareOrdinal(r.Text("requestedOn") ?? string.Empty, requestedOn) == 0 && !pending && r.Text("outcomeMeaning") == "pending")));
        }

        // Who a request asks, in words: the person by name, else the role, else the owner role.
        private string AskedWords(StoredRow record)
        {
            if (record.Text("askedPrincipal") is string person)
            {
                return S.DisplayLabel(person);
            }

            if (record.Text("requiredRole") is string role)
            {
                return "the " + S.Label("role", role).ToLowerInvariant();
            }

            return record.Text("requiredOwnerRole") is string ownerRole ? "the " + S.Label("owner-role", ownerRole).ToLowerInvariant() : "the approvers";
        }

        // Documents current: the required documents of each registered application (DocumentStatus, the documents current
        // measure), and the missing and stale ones as items.
        private void DocumentsCurrent()
        {
            ToolScope s = S;
            foreach (StoredRow app in Registered.Values.OrderBy(a => AppName(a), StringComparer.OrdinalIgnoreCase))
            {
                int current = 0;
                int all = 0;
                foreach (DocumentRow doc in DocumentStatus(s, app))
                {
                    all++;
                    if (doc.Meaning == "current")
                    {
                        current++;
                        continue;
                    }

                    if (doc.Meaning is not ("missing" or "stale"))
                    {
                        continue;
                    }

                    string typeLabel = s.Label("document-type", doc.DocumentTypeKey);
                    StoredRow? link = doc.DocumentLinkId == null ? null : s.Rows.Get("document-link", doc.DocumentLinkId);
                    DateTime? since = doc.Meaning == "stale" ? Js.ParseMoment(doc.StaleOn) : Js.ParseMoment(app.Text("createdOn") ?? app.Text("stageSince"));
                    HealthItem item = Item("documents-current", app.Id, doc.DocumentLinkId != null ? "document-link" : "business-application", doc.DocumentLinkId ?? app.Id + "|" + doc.DocumentTypeKey,
                        AppName(app) + ", " + typeLabel, doc.Meaning == "stale" ? "stale" + (since.HasValue ? " since " + MeasureContext.Day(since.Value) : string.Empty) : "missing");
                    item.RecordEntity = doc.DocumentLinkId != null ? "document-link" : "business-application";
                    item.RecordId = doc.DocumentLinkId ?? app.Id;
                    item.AgeHours = since.HasValue ? C.W.AgeOf(since.Value) * 24d : null;
                    if (doc.Meaning == "stale" && doc.DocumentLinkId != null)
                    {
                        string? url = link?.Text("url");
                        item.Actions.Add(Action("confirm-document", "confirm_document_checked", "Confirm it checked", null,
                            ("documentLinkId", JsonTreeNode.FromString(doc.DocumentLinkId)),
                            ("documentTypeKey", JsonTreeNode.FromString(doc.DocumentTypeKey)),
                            ("documentTypeLabel", JsonTreeNode.FromString(typeLabel)),
                            ("applicationName", JsonTreeNode.FromString(AppName(app))),
                            ("documentState", JsonTreeNode.FromString(link?.Text("statusMeaning") ?? doc.Meaning)),
                            ("url", url != null && url.StartsWith("https://", StringComparison.Ordinal) ? JsonTreeNode.FromString(url) : JsonTreeNode.Null)));
                    }

                    item.Actions.Add(Action("link-document", "record_document_link", doc.Meaning == "missing" ? "Link the document" : "Link the new one", null,
                        ("businessApplicationId", JsonTreeNode.FromString(app.Id)),
                        ("applicationName", JsonTreeNode.FromString(AppName(app))),
                        ("documentTypeKey", JsonTreeNode.FromString(doc.DocumentTypeKey)),
                        ("documentTypeLabel", JsonTreeNode.FromString(typeLabel))));
                }

                Documents[app.Id] = (current, all);
            }
        }

        // Unregistered apps: the open claims of the latest finished gap check run (the share's own count), and no gap check
        // within the gap-check-stale days of signal 3. A claim the caller may not read is counted and not listed.
        private void Share(StateFigures estate)
        {
            ToolScope s = S;
            if (estate.Share.HasValue)
            {
                string runId = estate.Share.Value.RunId;
                foreach (StoredRow claim in C.Rows("claim").Where(cl => cl.Text("statusMeaning") == "open" && (cl.Text("lastSeenRun") == runId || cl.Text("gapCheckRun") == runId))
                    .OrderBy(cl => cl.Text("labelAsSeen") ?? cl.Id, StringComparer.OrdinalIgnoreCase))
                {
                    DateTime? since = Js.ParseMoment(claim.Text("createdOn")) ?? Js.ParseMoment(claim.Text("lastSeenOn"));
                    HealthItem item = Item("share-registered", null, "claim", claim.Id, claim.Text("labelAsSeen") ?? claim.Text("externalId") ?? claim.Id, "open since the gap check found it");
                    item.Hidden = !CanReadClaim(s, claim);
                    item.RecordEntity = "claim";
                    item.AgeHours = since.HasValue ? C.W.AgeOf(since.Value) * 24d : null;
                    item.Actions.Add(Action("claim", "claim_resource", "Claim it", "/app/gap-check?view=open", ("claimId", JsonTreeNode.FromString(claim.Id))));
                    item.Actions.Add(Action("dismiss", "dismiss_claim", "Dismiss it", "/app/gap-check?view=open", ("claimId", JsonTreeNode.FromString(claim.Id))));
                }
            }

            decimal staleDays = Thresholds(s, "gap-check-stale", out _)["days"];
            DateTime? lastRun = C.Rows("gap-check-run").Select(r => Js.ParseMoment(r.Text("finishedOn"))).Where(d => d.HasValue).Select(d => d.GetValueOrDefault()).OrderByDescending(d => d).Cast<DateTime?>().FirstOrDefault();
            int age = lastRun.HasValue ? C.W.AgeOf(lastRun.Value) : -1;
            if (!lastRun.HasValue || age > staleDays)
            {
                HealthItem item = Item("share-registered", null, "gap-check-run", "gap-check", lastRun.HasValue ? "No gap check in " + Plain(staleDays) + " days" : "No gap check has run",
                    lastRun.HasValue ? "the last finished " + MeasureContext.Day(lastRun.Value) : null);
                item.AgeHours = lastRun.HasValue ? age * 24d : null;
                item.Actions.Add(Action("run-gap-check", "run_gap_check", "Run the gap check", null));
            }
        }

        // Flags not followed up: production deployments flagged in the newest window (the flags get_reporting counts) that
        // are the latest record (not corrected) and have no accepted decision about them (critique fix 7). A proposed one is
        // shown as waiting for approval, and the flag still counts until it is accepted (critique fix 13).
        private void Flags()
        {
            ToolScope s = S;
            int last = C.W.Count - 1;
            var corrected = new HashSet<string>(C.Rows("deployment-record").Select(r => r.Text("correctsRecord")).Where(id => id != null).Select(id => id!), StringComparer.OrdinalIgnoreCase);
            var decisions = C.Rows("decision").Where(d => d.Text("subjectKind") == "deployment-record" && d.Text("subjectDeploymentRecord") != null)
                .GroupBy(d => d.Text("subjectDeploymentRecord")!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (StoredRow record in C.ProductionDeployments())
            {
                DateTime? finished = Js.ParseMoment(record.Text("finishedOn"));
                if (C.W.IndexOf(finished) != last || !IsFlagged(record) || corrected.Contains(record.Id))
                {
                    continue;
                }

                string? appId = record.Text("businessApplication");
                List<StoredRow> about = decisions.TryGetValue(record.Id, out List<StoredRow>? found) ? found : new List<StoredRow>();
                bool followed = about.Any(d => d.Text("statusMeaning") == "accepted");
                FlaggedInWindow.Add((appId, followed));
                if (followed)
                {
                    continue;
                }

                string flags = string.Join(", ", DeploymentFlags.Where(f => record.Flag(f.Column)).Select(f => f.Label.ToLowerInvariant().Replace("ai-only", "AI-only")));
                string appName = appId != null && AllApps.TryGetValue(appId, out StoredRow? app) ? AppName(app) : "An application";
                HealthItem item = Item("flags-open", appId, "deployment-record", record.Id, appName + ", " + (finished.HasValue ? MeasureContext.Day(finished.Value) : string.Empty), flags);
                item.RecordEntity = "deployment-record";
                item.AgeHours = finished.HasValue ? C.W.AgeOf(finished.Value) * 24d : null;
                item.Pending = PendingOf(about.Where(d => d.Text("statusMeaning") == "proposed").OrderBy(d => d.Text("recordNumber") ?? d.Id, StringComparer.Ordinal).FirstOrDefault());
                item.Actions.Add(Action("correct-deployment", "record_deployment_correction", "Record a correction", null,
                    ("deploymentRecordId", JsonTreeNode.FromString(record.Id)),
                    ("businessApplicationId", Js.Str(appId)),
                    ("applicationName", JsonTreeNode.FromString(appName)),
                    ("finishedOn", finished.HasValue ? Js.Utc(finished.Value) : JsonTreeNode.Null)));
                item.Actions.Add(Action("propose-exception", "save_decision_proposal", "Propose an exception", null,
                    ("deploymentRecordId", JsonTreeNode.FromString(record.Id)),
                    ("businessApplicationId", Js.Str(appId)),
                    ("applicationName", JsonTreeNode.FromString(appName))));
            }
        }

        // Slide-back signals: the signals of get_measures that fire now; the two read outside the product are not counted.
        private void SlideBack()
        {
            ToolScope s = S;
            foreach (Signal signal in Signals(C).Where(g => g.Firing == true))
            {
                HealthItem item = Item("slide-back-signals", null, "signal", signal.Key, signal.Number + ". " + signal.Label, signal.Threshold);
                item.Pending = PendingOf(signal.Decisions.FirstOrDefault(d => d.Text("statusMeaning") == "proposed"));
                item.Actions.Add(Action("record-signal-decision", "save_decision_proposal", "Record a decision about it", "/app/measures", ("signalKey", JsonTreeNode.FromString(signal.Key))));
            }
        }

        // A fix: the tool, its label, the page where it sits when the panel opens no sheet, who may call the tool (the Tool
        // Policy in force), and the facts its sheet opens with.
        private JsonTreeNode Action(string key, string tool, string label, string? route, params (string Name, JsonTreeNode? Value)[] args)
        {
            return Js.Obj(
                ("key", JsonTreeNode.FromString(key)),
                ("tool", JsonTreeNode.FromString(tool)),
                ("label", JsonTreeNode.FromString(label)),
                ("route", Js.Str(route)),
                ("whoCan", JsonTreeNode.FromString(WhoCan(S, tool))),
                ("args", Js.Obj(args)));
        }
    }

    // Who may call a tool, in words, from the Tool Policy in force (critique fix 9): "An application owner, AI lead or
    // platform admin can do this." The engine still checks each write; ask again adds the engine's own rule.
    private static string WhoCan(ToolScope s, string tool)
    {
        if (!s.Session.ToolPolicy.TryGet(tool, out ToolPolicyRow row) || row.AllowedRoleKeys.Count == 0)
        {
            return "No role may use this action in the configuration in force.";
        }

        List<string> roles = row.AllowedRoleKeys.Select(r => Regex.Replace(s.Label("role", r).ToLowerInvariant(), @"\bai\b", "AI").Replace("pmo", "PMO")).ToList();
        string list = roles.Count == 1 ? roles[0] : string.Join(", ", roles.Take(roles.Count - 1)) + " or " + roles[roles.Count - 1];
        string article = "aeiou".IndexOf(char.ToLowerInvariant(list[0])) >= 0 ? "An " : "A ";
        string text = article + list + " can do this.";
        return tool == "renew_approval_request" ? text + " The engine accepts it only from the person who proposed the decision or a platform admin."
            : tool == "reassign_approval_request" ? "A person the request asks, its proposer or a platform admin hands it off."
            : text;
    }

    // "6 Dec": the day of a moment, as the board's lines write it.
    private static string BoardDayWords(string? moment)
    {
        return Js.ParseMoment(moment) is DateTime day ? day.ToString("d MMM", CultureInfo.InvariantCulture) : "an earlier day";
    }

    private static string HoursWords(double hours)
    {
        int whole = (int)Math.Max(0, Math.Floor(hours));
        return whole >= 48 ? Count(whole / 24, "day", "days") : Count(whole, "hour", "hours");
    }

    // ---- Shapes ----

    private sealed class HealthSpec
    {
        public HealthSpec(string key, string label, bool estateOnly, string link, string? measureKey, string one, string many)
        {
            Key = key;
            Label = label;
            EstateOnly = estateOnly;
            Link = link;
            MeasureKey = measureKey;
            One = one;
            Many = many;
            (Unit, Healthy) = MeasureSettings.HealthSignalShapes[key];
        }

        public string Key { get; }

        public string Label { get; }

        public bool EstateOnly { get; }

        public string Link { get; }

        // The measure whose target stands in for green, or null.
        public string? MeasureKey { get; }

        public string One { get; }

        public string Many { get; }

        public string Unit { get; }

        public string Healthy { get; }
    }

    private sealed class HealthItem
    {
        public HealthItem(string signal, string? appId, string entity, string id, string label, string? note)
        {
            Signal = signal;
            AppId = appId;
            Entity = entity;
            Id = id;
            Label = label;
            Note = note;
        }

        public string Signal { get; }

        public string? AppId { get; }

        public string Entity { get; }

        public string Id { get; }

        public string Label { get; }

        public string? Note { get; }

        // How long it has been wrong, in hours, or null when the store holds no start date (owner gaps).
        public double? AgeHours { get; set; }

        public string AgeUnit { get; set; } = "days";

        public string? RecordEntity { get; set; }

        public string? RecordId { get; set; }

        public bool Hidden { get; set; }

        public long TierRank { get; set; }

        public JsonTreeNode? Pending { get; set; }

        // The fix request on the item (wave 9, W9-04-8), or null.
        public JsonTreeNode? Asked { get; set; }

        public List<JsonTreeNode> Actions { get; } = new();

        public string? AgeWords => !AgeHours.HasValue ? null
            : AgeUnit == "hours" ? (AgeHours.Value <= 0 ? "expiring" : HoursWords(AgeHours.Value) + " past its time")
            : Count((int)(AgeHours.Value / 24), "day", "days");

        public JsonTreeNode Json(ToolScope s)
        {
            long? age = !AgeHours.HasValue ? null : AgeUnit == "hours" ? (long)AgeHours.Value : (long)(AgeHours.Value / 24);
            return Js.Obj(
                ("entity", JsonTreeNode.FromString(Entity)),
                ("id", JsonTreeNode.FromString(Id)),
                ("label", JsonTreeNode.FromString(Label)),
                ("note", Js.Str(Note)),
                ("ageDays", age.HasValue ? JsonTreeNode.FromInt64(age.Value) : JsonTreeNode.Null),
                ("ageUnit", JsonTreeNode.FromString(AgeUnit)),
                ("recordUrl", RecordEntity == null ? JsonTreeNode.Null : JsonTreeNode.FromString(s.RecordUrl(RecordEntity, RecordId ?? Id))),
                ("applicationId", Js.Str(AppId)),
                ("pending", Pending ?? JsonTreeNode.Null),
                ("asked", Asked ?? JsonTreeNode.Null),
                ("fix", Actions.Count == 0 ? JsonTreeNode.Null : Js.Obj(("actions", Arr(Actions)))));
        }
    }

    private sealed class HealthCell
    {
        public HealthCell(HealthSpec spec)
        {
            Spec = spec;
        }

        public HealthSpec Spec { get; }

        public decimal? Value { get; set; }

        public long? Numerator { get; set; }

        public long? Denominator { get; set; }

        public List<HealthItem> Items { get; set; } = new();

        public int Hidden { get; set; }

        public string Status { get; set; } = "grey";

        public string Reason { get; set; } = string.Empty;

        public JsonTreeNode? Change { get; set; }

        // A sentence the side panel shows above the items, such as "3 deployments flagged in the last 30 days, 1 followed up."
        public string? PanelNote { get; set; }

        public JsonTreeNode Json()
        {
            bool percent = Spec.Unit == "percent";
            return Js.Obj(
                ("signal", JsonTreeNode.FromString(Spec.Key)),
                ("value", Status == "estate-only" ? JsonTreeNode.Null : Num(Value)),
                ("numerator", percent && Numerator.HasValue && Status != "estate-only" ? JsonTreeNode.FromInt64(Numerator.Value) : JsonTreeNode.Null),
                ("denominator", percent && Denominator.HasValue && Status != "estate-only" ? JsonTreeNode.FromInt64(Denominator.Value) : JsonTreeNode.Null),
                ("count", JsonTreeNode.FromInt64(Items.Count)),
                ("hidden", JsonTreeNode.FromInt64(Hidden)),
                ("status", JsonTreeNode.FromString(Status)),
                ("statusReason", JsonTreeNode.FromString(Reason)),
                ("change", Change ?? JsonTreeNode.Null),
                ("link", JsonTreeNode.FromString(Spec.Link)));
        }
    }

    private sealed class HealthRowSpec
    {
        public HealthRowSpec(string id, string kind, string? refId, string name, string? parentPortfolioId, int depth, HashSet<string> apps)
        {
            Id = id;
            Kind = kind;
            RefId = refId;
            Name = name;
            ParentPortfolioId = parentPortfolioId;
            Depth = depth;
            Apps = apps;
        }

        public string Id { get; }

        public string Kind { get; }

        public string? RefId { get; }

        public string Name { get; }

        public string? ParentPortfolioId { get; }

        public int Depth { get; }

        // Every application of the row, in any status: an item belongs to the row by its application. The percent signals
        // count the registered ones.
        public HashSet<string> Apps { get; }

        public Dictionary<string, HealthCell> Cells { get; } = new(StringComparer.Ordinal);

        public string Status { get; set; } = "grey";

        // The registered applications of the row: the count the board shows beside its name.
        public int Registered { get; set; }

        public JsonTreeNode Json()
        {
            return Js.Obj(
                ("id", JsonTreeNode.FromString(Id)),
                ("kind", JsonTreeNode.FromString(Kind)),
                ("refId", Js.Str(RefId)),
                ("name", JsonTreeNode.FromString(Name)),
                ("parentPortfolioId", Js.Str(ParentPortfolioId)),
                ("depth", JsonTreeNode.FromInt64(Depth)),
                ("applications", JsonTreeNode.FromInt64(Registered)),
                ("status", JsonTreeNode.FromString(Status)),
                ("cells", Arr(HealthSpecs.Select(h => Cells[h.Key].Json()))));
        }
    }
}
