using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Wave 8, W8-05: tool 105, get_health (the health board, D-51), the health-thresholds setting V38 checks, and whoami's
// accountablePortfolioIds. The harness day is 2026-11-22 (UTC); the flags window is the 30 days that end on it. Every row
// seeded here is fictional and patterned (IDs 00000000-0000-4000-8000-0000000009xx).
public sealed class HealthTests
{
    private const string Reader = McpHarness.TokenReader;
    private const string Admin = McpHarness.TokenAdmin;
    private static readonly string FinanceRow = "portfolio:" + McpHarness.Portfolio;

    private static string Thresholds(string healthJson, string targetsJson = "{}")
    {
        return "[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"health-thresholds\",\"values\":{\"value\":" + healthJson + "}},"
            + "{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"measure-targets\",\"values\":{\"value\":" + targetsJson + "}}]";
    }

    private static JsonTreeNode Board(McpHarness h, string token = Reader, string arguments = "{}")
    {
        return McpHarness.Data(h.Ok(token, "get_health", arguments));
    }

    private static JsonTreeNode Row(JsonTreeNode data, string rowId)
    {
        return Js.Items(data, "rows").Single(r => Js.Text(r, "id") == rowId);
    }

    private static JsonTreeNode Cell(JsonTreeNode data, string rowId, string signal)
    {
        return Js.Items(Row(data, rowId), "cells").Single(c => Js.Text(c, "signal") == signal);
    }

    private static IReadOnlyList<JsonTreeNode> Items(McpHarness h, string rowId, string signal, string token = Reader)
    {
        return Js.Items(Js.Member(Board(h, token, "{\"row\":\"" + rowId + "\",\"signal\":\"" + signal + "\",\"top\":100}"), "items"), "items");
    }

    private static string Iso(DateTime moment)
    {
        return moment.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void SeedReview(McpHarness h, string id, string dueOn, string app = McpHarness.Expense)
    {
        h.Store.Seed("review", "{\"businessApplication\":\"" + app + "\",\"reviewType\":\"architecture\",\"status\":\"review-due\",\"statusMeaning\":\"due\",\"trigger\":\"request\",\"dueOn\":\"" + dueOn
            + "\",\"recordNumber\":\"REV-" + id.Substring(id.Length - 4) + "\"}", id: id);
    }

    private static void SeedFlag(McpHarness h, string id, string finishedOn, string? corrects = null, bool flagged = true)
    {
        h.Store.Seed("deployment-record", "{\"businessApplication\":\"" + McpHarness.Expense + "\",\"deploymentTarget\":\"" + McpHarness.Production + "\",\"finishedOn\":\"" + finishedOn
            + "\",\"result\":\"deployment-succeeded\",\"resultMeaning\":\"succeeded\",\"isMissingApproval\":" + (flagged ? "true" : "false")
            + (corrects == null ? string.Empty : ",\"correctsRecord\":\"" + corrects + "\"") + "}", id: id);
    }

    private static void SeedDecisionAbout(McpHarness h, string id, string deployment, string meaning)
    {
        h.Store.Seed("decision", "{\"decisionType\":\"exception\",\"subjectKind\":\"deployment-record\",\"subjectDeploymentRecord\":\"" + deployment + "\",\"statement\":\"Fixture exception\","
            + "\"status\":\"decision-" + meaning + "\",\"statusMeaning\":\"" + meaning + "\",\"recordNumber\":\"DEC-" + id.Substring(id.Length - 4) + "\"}", id: id);
    }

    // ---- The estate and the portfolios count what Reporting and Measures count (W8-05-17) ----

    [Fact]
    public void TheEstateAndEachPortfolioRowCountWhatReportingCounts()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.Deployment(h);
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-01");

        JsonTreeNode board = Board(h);
        foreach ((string row, string query) in new[] { ("estate", "{}"), (FinanceRow, "{\"portfolio\":\"" + McpHarness.Portfolio + "\"}") })
        {
            JsonTreeNode report = McpHarness.Data(h.Ok(Reader, "get_reporting", query));
            IReadOnlyList<JsonTreeNode> series = Js.Items(Js.Member(report, "coverage"), "series");
            JsonTreeNode owners = Js.Items(series[0], "points")[5];
            JsonTreeNode documents = Js.Items(series[1], "points")[5];
            Assert.Equal(McpHarness.Text(owners, "numerator"), McpHarness.Text(Cell(board, row, "owner-coverage"), "numerator"));
            Assert.Equal(McpHarness.Text(owners, "denominator"), McpHarness.Text(Cell(board, row, "owner-coverage"), "denominator"));
            Assert.Equal(McpHarness.Text(owners, "value"), McpHarness.Text(Cell(board, row, "owner-coverage"), "value"));
            Assert.Equal(McpHarness.Text(documents, "numerator"), McpHarness.Text(Cell(board, row, "documents-current"), "numerator"));
            Assert.Equal(McpHarness.Text(documents, "denominator"), McpHarness.Text(Cell(board, row, "documents-current"), "denominator"));
            Assert.Equal(McpHarness.Text(Js.Items(Js.Member(report, "reviews"), "points")[5], "overdue"), McpHarness.Text(Cell(board, row, "reviews-overdue"), "value"));
        }

        Assert.Equal("1", McpHarness.Text(Cell(board, "estate", "reviews-overdue"), "value"));
        Assert.Equal(new[] { "estate", FinanceRow }, Js.Items(board, "rows").Select(r => Js.Text(r, "id")));
        Assert.Equal(9, Js.Items(board, "signals").Count);
        Assert.Equal("2026-11-22", McpHarness.Text(board, "asOf"));
    }

    // ---- Thresholds (W8-05-7) ----

    // The presets ship health-thresholds as {} and no targets: every cell is grey or estate only, never a colour (D-51).
    [Fact]
    public void WithNoThresholdEveryCellIsGreyNeverAColour()
    {
        McpHarness h = McpHarness.Create();
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-01");
        JsonTreeNode board = Board(h);
        Assert.All(Js.Items(board, "signals"), s => Assert.Equal("null", McpHarness.Text(s, "thresholds.green")));
        Assert.All(Js.Items(board, "signals"), s => Assert.Equal("null", McpHarness.Text(s, "thresholds.red")));
        Assert.All(Js.Items(board, "rows").SelectMany(r => Js.Items(r, "cells")), c => Assert.Contains(McpHarness.Text(c, "status"), new[] { "grey", "estate-only" }));
        Assert.Contains("no threshold is configured", McpHarness.Text(Cell(board, FinanceRow, "reviews-overdue"), "statusReason"), StringComparison.Ordinal);
        Assert.Equal("1", McpHarness.Text(Cell(board, FinanceRow, "reviews-overdue"), "value"));
        Assert.Equal("estate-only", McpHarness.Text(Cell(board, FinanceRow, "share-registered"), "status"));
        Assert.Equal("estate-only", McpHarness.Text(Cell(board, FinanceRow, "slide-back-signals"), "status"));
        Assert.Equal("grey", McpHarness.Text(board, "verdict.estate"));
        Assert.StartsWith("Estate: no threshold is configured.", McpHarness.Text(board, "verdict.sentence"), StringComparison.Ordinal);
    }

    // Both bounds: red from the red bound, with its source in the reason; a target alone gives green or yellow, never red
    // (critique fix 11); the estate's count cell is judged on the estate's own total against the portfolio threshold times
    // the top-level rows (W8-05-18, wave 8 review R1-06), so one red portfolio does not make the estate red; a portfolio
    // with no application has nothing to count.
    [Fact]
    public void EachStatusFollowsTheConfiguredBounds()
    {
        McpHarness h = McpHarness.Create(Thresholds("{\"reviews-overdue\":{\"green\":0,\"red\":1},\"deputies\":{\"green\":0,\"red\":50}}", "{\"owner-coverage\":100,\"documents-current\":100}"));
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-01");
        h.Store.Seed("portfolio", "{\"name\":\"Fixture empty portfolio\",\"level\":\"portfolio\",\"isActive\":true}", id: "00000000-0000-4000-8000-000000000902");

        JsonTreeNode board = Board(h);
        JsonTreeNode reviews = Cell(board, FinanceRow, "reviews-overdue");
        Assert.Equal("red", McpHarness.Text(reviews, "status"));
        Assert.Contains("red from 1, from the health-thresholds setting", McpHarness.Text(reviews, "statusReason"), StringComparison.Ordinal);

        JsonTreeNode owners = Cell(board, FinanceRow, "owner-coverage");
        Assert.Contains(McpHarness.Text(owners, "status"), new[] { "green", "yellow" });
        Assert.Contains("no red threshold is configured", McpHarness.Text(owners, "statusReason"), StringComparison.Ordinal);
        JsonTreeNode signal = Js.Items(board, "signals").Single(s => Js.Text(s, "key") == "owner-coverage");
        Assert.Equal("measure-targets", McpHarness.Text(signal, "thresholds.greenSource"));
        Assert.Equal("null", McpHarness.Text(signal, "thresholds.redSource"));

        // The estate's count cell: its own total (1 overdue review) against red from 1 times the top-level rows, so yellow
        // while Fixture finance is red (W8-05-18). The reason names the scaled bound and why.
        int topLevel = Js.Items(board, "rows").Count(r => (Js.Text(r, "kind") == "portfolio" && Js.Number(r, "depth") == 0) || Js.Text(r, "kind") == "no-portfolio");
        Assert.True(topLevel >= 2, "the fixture has " + topLevel + " top-level rows");
        JsonTreeNode estateReviews = Cell(board, "estate", "reviews-overdue");
        Assert.Equal("yellow", McpHarness.Text(estateReviews, "status"));
        Assert.Contains("1 overdue review across the estate; green at 0 or less, from the health-thresholds setting; red from " + topLevel + ", from the health-thresholds setting, each the threshold for one portfolio times the " + topLevel + " top-level rows.", McpHarness.Text(estateReviews, "statusReason"), StringComparison.Ordinal);
        Assert.Equal("red", McpHarness.Text(Row(board, FinanceRow), "status"));
        Assert.Equal("yellow", McpHarness.Text(board, "verdict.estate"));

        // At the scaled bound the estate's own total turns it red.
        for (int n = 1; n < topLevel; n++)
        {
            SeedReview(h, "00000000-0000-4000-8000-00000000091" + n, "2026-11-0" + n);
        }

        JsonTreeNode later = Board(h);
        Assert.Equal(topLevel, Js.Number(Cell(later, "estate", "reviews-overdue"), "value"));
        Assert.Equal("red", McpHarness.Text(Cell(later, "estate", "reviews-overdue"), "status"));
        Assert.Equal("red", McpHarness.Text(later, "verdict.estate"));

        // Nothing to count: grey, never green.
        string empty = "portfolio:00000000-0000-4000-8000-000000000902";
        Assert.Equal("grey", McpHarness.Text(Cell(board, empty, "owner-coverage"), "status"));
        Assert.Contains("Nothing to count", McpHarness.Text(Cell(board, empty, "owner-coverage"), "statusReason"), StringComparison.Ordinal);
        Assert.Equal("green", McpHarness.Text(Cell(board, empty, "reviews-overdue"), "status"));
        Assert.Equal("0", McpHarness.Text(Row(board, empty), "applications"));
    }

    // V38 checks the setting as it checks the other two: a known key, numbers of zero or more, percents at most 100, and
    // red on the unhealthy side of green.
    [Fact]
    public void TheHealthThresholdsSettingIsChecked()
    {
        McpHarness h = McpHarness.Create();
        string Validate(string value) => "{\"baseVersionNumber\":1,\"proposalRationale\":\"Agree the health bounds\",\"validateOnly\":true,"
            + "\"operations\":[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"health-thresholds\",\"values\":{\"value\":" + value + "}}]}";
        JsonTreeNode bad = McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change",
            Validate("{\"reviews-overdu\":{\"red\":3},\"deputies\":{\"green\":-1},\"owner-coverage\":{\"red\":120},\"flags-open\":{\"green\":3,\"red\":1},\"documents-current\":{\"green\":80,\"red\":90},\"owners-leaving\":{\"amber\":1}}")));
        Assert.Equal("false", McpHarness.Text(bad, "valid"));
        List<string> messages = Js.Items(bad, "errors").Where(e => McpHarness.Text(e, "ruleKey") == "V38").Select(e => McpHarness.Text(e, "message")).ToList();
        Assert.Contains(messages, m => m.Contains("reviews-overdu", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("deputies.green", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("A percent is at most 100", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("red 1 at or below green 3", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("red 90 above green 80", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("amber", StringComparison.Ordinal));

        JsonTreeNode good = McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change",
            Validate("{\"owner-coverage\":{\"red\":75},\"reviews-overdue\":{\"green\":0,\"red\":3},\"documents-current\":{\"green\":90,\"red\":75}}")));
        Assert.DoesNotContain(Js.Items(good, "errors"), e => McpHarness.Text(e, "ruleKey") == "V38");
    }

    // A count bound is at most 1,000,000 (wave 8 security review S8-01, W8-05-19): a decimal-sized bound passed V38 before and
    // made every get_health call overflow when the estate row scaled it by the top-level rows. The cap itself is accepted,
    // and the scaling saturates instead of throwing for a bound that reaches it by another road.
    [Fact]
    public void AnOversizedCountBoundIsRefusedAndTheEstateScalingSaturates()
    {
        McpHarness h = McpHarness.Create();
        string Validate(string value) => "{\"baseVersionNumber\":1,\"proposalRationale\":\"Agree the health bounds\",\"validateOnly\":true,"
            + "\"operations\":[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"health-thresholds\",\"values\":{\"value\":" + value + "}}]}";
        JsonTreeNode bad = McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change",
            Validate("{\"deputies\":{\"green\":70000000000000000000000000000,\"red\":79228162514264337593543950335},\"flags-open\":{\"green\":0,\"red\":1000001}}")));
        Assert.Equal("false", McpHarness.Text(bad, "valid"));
        List<string> messages = Js.Items(bad, "errors").Where(e => McpHarness.Text(e, "ruleKey") == "V38").Select(e => McpHarness.Text(e, "message")).ToList();
        Assert.Contains(messages, m => m.Contains("deputies.green", StringComparison.Ordinal) && m.Contains("at most 1,000,000", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("deputies.red", StringComparison.Ordinal) && m.Contains("at most 1,000,000", StringComparison.Ordinal));
        Assert.Contains(messages, m => m.Contains("flags-open.red", StringComparison.Ordinal) && m.Contains("at most 1,000,000", StringComparison.Ordinal));

        JsonTreeNode atCap = McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change",
            Validate("{\"deputies\":{\"green\":999999,\"red\":1000000}}")));
        Assert.DoesNotContain(Js.Items(atCap, "errors"), e => McpHarness.Text(e, "ruleKey") == "V38");

        Assert.Equal(3_000_000m, Product.Mcp.Core.Backend.InProcess.ToolHandlers.ScaledBound(1_000_000m, 3));
        Assert.Equal(7m, Product.Mcp.Core.Backend.InProcess.ToolHandlers.ScaledBound(7m, 1));
        Assert.Null(Product.Mcp.Core.Backend.InProcess.ToolHandlers.ScaledBound(null, 5));
        Assert.Equal(decimal.MaxValue, Product.Mcp.Core.Backend.InProcess.ToolHandlers.ScaledBound(70000000000000000000000000000m, 2));
        Assert.Equal(decimal.MaxValue, Product.Mcp.Core.Backend.InProcess.ToolHandlers.ScaledBound(decimal.MaxValue, int.MaxValue));
    }

    // ---- Approvals expiring (signal 4, critique fix 2) ----

    [Fact]
    public void ApprovalsExpiringCountTheRequestsAPersonCanAskAgain()
    {
        McpHarness h = McpHarness.Create();
        string early = Scenarios.ExpiringRetirementApproval(h, 0);
        StoredRow first = h.Store.Get("approval-record", early)!;
        string decision = first.Text("decision")!;
        h.Store.Tamper("approval-record", early, Js.With(first.Columns, ("expiresOn", JsonTreeNode.FromString(Iso(McpHarness.AsOf.AddHours(10))))));
        void Record(string id, string rule, string meaning, string requestedOn, DateTime expiresOn)
        {
            h.Store.Seed("approval-record", "{\"decision\":\"" + decision + "\",\"approvalRule\":\"" + rule + "\",\"requiredRole\":\"platform-admin\",\"outcome\":\"approval-" + meaning + "\",\"outcomeMeaning\":\"" + meaning
                + "\",\"requestedOn\":\"" + requestedOn + "\",\"expiresOn\":\"" + Iso(expiresOn) + "\"}", id: id);
        }

        Record("00000000-0000-4000-8000-000000000911", "fixture-rule-2", "pending", "2026-11-10T09:00:00Z", McpHarness.AsOf.AddHours(-5)); // past Expires On: counted
        Record("00000000-0000-4000-8000-000000000912", "fixture-rule-3", "expired", "2026-11-01T09:00:00Z", McpHarness.AsOf.AddDays(-10)); // marked expired: counted
        Record("00000000-0000-4000-8000-000000000913", "fixture-rule-4", "expired", "2026-11-01T09:00:00Z", McpHarness.AsOf.AddDays(-10)); // asked again below: not counted
        Record("00000000-0000-4000-8000-000000000914", "fixture-rule-4", "pending", "2026-11-12T09:00:00Z", McpHarness.AsOf.AddDays(10)); // far from expiring
        Record("00000000-0000-4000-8000-000000000915", "fixture-rule-6", "pending", "2026-11-12T09:00:00Z", McpHarness.AsOf.AddDays(5)); // far from expiring

        IReadOnlyList<JsonTreeNode> items = Items(h, "estate", "approvals-expiring");
        Assert.Equal(new[] { early, "00000000-0000-4000-8000-000000000911", "00000000-0000-4000-8000-000000000912" }.OrderBy(i => i, StringComparer.Ordinal), items.Select(i => Js.Text(i, "id")!).OrderBy(i => i, StringComparer.Ordinal));
        JsonTreeNode soon = items.Single(i => Js.Text(i, "id") == early);
        Assert.Equal("early", McpHarness.Text(Js.Items(Js.Member(soon, "fix"), "actions")[0], "args.renewState"));
        Assert.Equal("renew_approval_request", McpHarness.Text(Js.Items(Js.Member(soon, "fix"), "actions")[0], "tool"));
        Assert.Equal("hours", McpHarness.Text(soon, "ageUnit"));
        Assert.Contains("expires in 10 hours", McpHarness.Text(soon, "note"), StringComparison.Ordinal);
        Assert.Contains("the person who proposed the decision or a platform admin", McpHarness.Text(Js.Items(Js.Member(soon, "fix"), "actions")[0], "whoCan"), StringComparison.Ordinal);
        JsonTreeNode lapsed = items.Single(i => Js.Text(i, "id") == "00000000-0000-4000-8000-000000000911");
        Assert.Equal("expired", McpHarness.Text(Js.Items(Js.Member(lapsed, "fix"), "actions")[0], "args.renewState"));
        Assert.Equal("5", McpHarness.Text(lapsed, "ageDays"));
        Assert.Equal("3", McpHarness.Text(Cell(Board(h), "estate", "approvals-expiring"), "value"));
    }

    // An approval request on an intake the reader may not read is counted in hidden, never listed; the platform admin reads
    // it (intake-visibility own in Balanced).
    [Fact]
    public void AHiddenIntakesApprovalIsCountedAndNotListed()
    {
        McpHarness h = McpHarness.Create();
        string intake = Scenarios.SubmittedIntake(h);
        var decisions = h.Store.Rows("decision").Where(d => d.Text("subjectIntakeRequest") == intake).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        foreach (StoredRow record in h.Store.Rows("approval-record").Where(r => decisions.Contains(r.Text("decision") ?? string.Empty) && r.Text("outcomeMeaning") == "pending").ToList())
        {
            h.Store.Tamper("approval-record", record.Id, Js.With(record.Columns, ("expiresOn", JsonTreeNode.FromString(Iso(McpHarness.AsOf.AddDays(-1))))));
        }

        JsonTreeNode readerEnvelope = h.Ok(Reader, "get_health", "{}");
        JsonTreeNode reader = Cell(McpHarness.Data(readerEnvelope), "estate", "approvals-expiring");
        long hidden = Js.Number(reader, "hidden") ?? 0;
        Assert.True(hidden > 0, "the reader may not read the owner's intake");
        Assert.Equal("0", McpHarness.Text(reader, "count"));
        Assert.Equal(hidden.ToString(System.Globalization.CultureInfo.InvariantCulture), McpHarness.Text(reader, "value"));
        Assert.Contains(Js.Items(readerEnvelope, "couldNotRead"), c => Js.Text(c, "kind") == "approval-record" && Js.Number(c, "count") == hidden);
        Assert.Empty(Items(h, "estate", "approvals-expiring"));

        JsonTreeNode admin = Cell(Board(h, Admin), "estate", "approvals-expiring");
        Assert.Equal("0", McpHarness.Text(admin, "hidden"));
        Assert.Equal(hidden, Js.Number(admin, "count"));
    }

    // ---- Unregistered apps: a claim the caller may not read (claim-visibility) ----

    [Fact]
    public void AClaimTheCallerMayNotReadIsCountedAndNotListed()
    {
        McpHarness h = McpHarness.Create("[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"claim-visibility\",\"values\":{\"value\":\"admins-and-claimant\"}}]");
        const string run = "00000000-0000-4000-8000-000000000921";
        h.Store.Seed("gap-check-run", "{\"finishedOn\":\"2026-11-20T10:00:00Z\",\"itemsSeen\":10}", id: run);
        h.Store.Seed("claim", "{\"status\":\"claim-open\",\"statusMeaning\":\"open\",\"gapCheckRun\":\"" + run + "\",\"lastSeenRun\":\"" + run + "\",\"labelAsSeen\":\"Fixture orphan flow\",\"externalId\":\"fixture-flow-9\",\"createdOn\":\"2026-11-20T10:00:00Z\"}", id: "00000000-0000-4000-8000-000000000922");

        JsonTreeNode reader = Cell(Board(h), "estate", "share-registered");
        Assert.Equal("90", McpHarness.Text(reader, "value"));
        Assert.Equal("1", McpHarness.Text(reader, "hidden"));
        Assert.Empty(Items(h, "estate", "share-registered"));

        JsonTreeNode admin = Cell(Board(h, Admin), "estate", "share-registered");
        Assert.Equal("0", McpHarness.Text(admin, "hidden"));
        JsonTreeNode claim = Assert.Single(Items(h, "estate", "share-registered", Admin));
        Assert.Equal("/app/gap-check?view=open", McpHarness.Text(Js.Items(Js.Member(claim, "fix"), "actions")[0], "route"));
    }

    // ---- Flags not followed up (signal 7, critique fix 7) ----

    [Fact]
    public void FlagsCountOnlyTheFlaggedDeploymentsNobodyFollowedUp()
    {
        McpHarness h = McpHarness.Create();
        SeedFlag(h, "00000000-0000-4000-8000-000000000931", "2026-11-15T10:00:00Z"); // plain: counted
        SeedFlag(h, "00000000-0000-4000-8000-000000000932", "2026-11-15T11:00:00Z"); // corrected below: not counted
        SeedFlag(h, "00000000-0000-4000-8000-000000000933", "2026-11-16T10:00:00Z", corrects: "00000000-0000-4000-8000-000000000932", flagged: false);
        SeedFlag(h, "00000000-0000-4000-8000-000000000934", "2026-11-15T12:00:00Z"); // accepted exception: followed up
        SeedDecisionAbout(h, "00000000-0000-4000-8000-000000000944", "00000000-0000-4000-8000-000000000934", "accepted");
        SeedFlag(h, "00000000-0000-4000-8000-000000000935", "2026-11-15T13:00:00Z"); // rejected exception: still counted
        SeedDecisionAbout(h, "00000000-0000-4000-8000-000000000945", "00000000-0000-4000-8000-000000000935", "rejected");
        SeedFlag(h, "00000000-0000-4000-8000-000000000936", "2026-11-15T14:00:00Z"); // proposed exception: counted, waiting
        SeedDecisionAbout(h, "00000000-0000-4000-8000-000000000946", "00000000-0000-4000-8000-000000000936", "proposed");
        SeedFlag(h, "00000000-0000-4000-8000-000000000937", "2026-09-01T10:00:00Z"); // outside the window

        JsonTreeNode panel = Js.Member(Board(h, Reader, "{\"row\":\"estate\",\"signal\":\"flags-open\"}"), "items")!;
        Assert.Equal(new[] { "00000000-0000-4000-8000-000000000931", "00000000-0000-4000-8000-000000000935", "00000000-0000-4000-8000-000000000936" }, Js.Items(panel, "items").Select(i => Js.Text(i, "id")!).OrderBy(i => i, StringComparer.Ordinal));
        Assert.Equal("4 deployments flagged in the last 30 days, 1 followed up.", McpHarness.Text(panel, "note"));
        JsonTreeNode waiting = Js.Items(panel, "items").Single(i => Js.Text(i, "id") == "00000000-0000-4000-8000-000000000936");
        Assert.Equal("DEC-0946", McpHarness.Text(waiting, "pending.decisionNumber"));
        Assert.Equal(new[] { "record_deployment_correction", "save_decision_proposal" }, Js.Items(Js.Member(waiting, "fix"), "actions").Select(a => Js.Text(a, "tool")));
        Assert.Equal("null", McpHarness.Text(Js.Items(panel, "items").Single(i => Js.Text(i, "id") == "00000000-0000-4000-8000-000000000931"), "pending"));
    }

    // ---- Owners leaving (signal 8, critique fixes 3 and 15) ----

    // Every role counts the holders Entra reports disabled; a leave date is HR data, so only a platform admin's board
    // counts confirmed leaves and leaves waiting for confirmation, and scopeNotes says which rule applied.
    [Fact]
    public void OwnersLeavingDiffersForAPlatformAdminAndSaysWhy()
    {
        McpHarness h = McpHarness.Create();
        const string disabled = "00000000-0000-4000-8000-0000000009a1";
        const string reported = "00000000-0000-4000-8000-0000000009a2";
        const string confirmed = "00000000-0000-4000-8000-0000000009a3";
        h.Store.Seed("principal-reference", "{\"principalKind\":\"user\",\"entraObjectId\":\"" + disabled + "\",\"displayLabel\":\"Natalie Brooks\",\"isErased\":false,\"directoryState\":\"disabled\",\"directoryStateOn\":\"2026-11-02T06:00:00Z\"}", id: "00000000-0000-4000-8000-0000000009b1");
        h.Store.Seed("principal-reference", "{\"principalKind\":\"user\",\"entraObjectId\":\"" + reported + "\",\"displayLabel\":\"Frank Miller\",\"isErased\":false,\"leavesOn\":\"2026-12-15\",\"leaveReportedBy\":\"" + McpHarness.Owner + "\"}", id: "00000000-0000-4000-8000-0000000009b2");
        h.Store.Seed("principal-reference", "{\"principalKind\":\"user\",\"entraObjectId\":\"" + confirmed + "\",\"displayLabel\":\"Diane Lewis\",\"isErased\":false,\"leavesOn\":\"2026-11-10\",\"leaveReportedBy\":\"" + McpHarness.Owner + "\",\"leaveConfirmedBy\":\"" + McpHarness.Admin + "\"}", id: "00000000-0000-4000-8000-0000000009b3");
        const string app = "00000000-0000-4000-8000-0000000009c1";
        h.Store.Seed("business-application", "{\"name\":\"Fixture travel requests\",\"recordNumber\":\"APP-0901\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + McpHarness.Portfolio
            + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-2\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}", id: app);
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + app + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + disabled + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009d1");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + app + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + McpHarness.Deputy + "\",\"isDeputy\":true,\"deputyFor\":\"00000000-0000-4000-8000-0000000009d1\",\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009d2");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + app + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + reported + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009d3");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Travel + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + confirmed + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009d4");

        JsonTreeNode readerBoard = Board(h);
        IReadOnlyList<JsonTreeNode> readerItems = Items(h, "estate", "owners-leaving");
        JsonTreeNode leaver = Assert.Single(readerItems);
        Assert.Equal("Fixture travel requests: business owner Natalie Brooks is disabled in Entra", McpHarness.Text(leaver, "label"));
        Assert.Equal("20", McpHarness.Text(leaver, "ageDays"));
        JsonTreeNode successor = Js.Items(Js.Member(leaver, "fix"), "actions")[0];
        Assert.Equal("name-successor", McpHarness.Text(successor, "key"));
        Assert.Equal("replace", McpHarness.Text(successor, "args.mode"));
        Assert.Equal("00000000-0000-4000-8000-0000000009d1", McpHarness.Text(successor, "args.endingAssignmentId"));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(successor, "args.suggestedPrincipal.objectId"));
        Assert.DoesNotContain(readerItems, i => McpHarness.Text(i, "label").Contains("leave", StringComparison.Ordinal));
        Assert.Contains("only a platform admin's board counts confirmed leaves", Js.Strings(readerBoard, "scopeNotes")[0], StringComparison.Ordinal);

        IReadOnlyList<JsonTreeNode> adminItems = Items(h, "estate", "owners-leaving", Admin);
        Assert.Equal(3, adminItems.Count);
        Assert.Contains(adminItems, i => McpHarness.Text(Js.Items(Js.Member(i, "fix"), "actions")[0], "key") == "confirm-leave" && McpHarness.Text(i, "label").Contains("Frank Miller", StringComparison.Ordinal));
        Assert.Contains(adminItems, i => McpHarness.Text(i, "label") == "Fixture travel planner: technical owner Diane Lewis left on 2026-11-10");
        Assert.Contains("for a platform admin, confirmed leaves", Js.Strings(Board(h, Admin), "scopeNotes")[0], StringComparison.Ordinal);
        Assert.Equal("1", McpHarness.Text(Cell(readerBoard, "estate", "owners-leaving"), "value"));
    }

    // ---- Teams (W8-05-4, critique fix 6) ----

    [Fact]
    public void ATeamRowCountsOnlyTheApplicationsItHolds()
    {
        McpHarness h = McpHarness.Create();
        const string team = "00000000-0000-4000-8000-0000000009e1";
        h.Store.Seed("principal-reference", "{\"principalKind\":\"group\",\"entraObjectId\":\"" + team + "\",\"displayLabel\":\"Fixture support team\",\"isErased\":false}", id: "00000000-0000-4000-8000-0000000009e2");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Expense + "\",\"ownerRole\":\"support-owner\",\"principal\":\"" + team + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009e3");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Travel + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + team + "\",\"isDeputy\":true,\"startOn\":\"2026-01-05\"}", id: "00000000-0000-4000-8000-0000000009e4");
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-01", McpHarness.Travel);
        SeedReview(h, "00000000-0000-4000-8000-000000000903", "2026-11-02", McpHarness.Expense);

        JsonTreeNode board = Board(h);
        JsonTreeNode row = Row(board, "team:" + team);
        Assert.Equal("Fixture support team", McpHarness.Text(row, "name"));
        Assert.Equal("1", McpHarness.Text(row, "applications"));
        Assert.Equal("1", McpHarness.Text(Cell(board, "team:" + team, "reviews-overdue"), "value"));
        Assert.Equal("2", McpHarness.Text(Cell(board, FinanceRow, "reviews-overdue"), "value"));
        Assert.Equal("team", Js.Text(Js.Items(board, "rows").Last(), "kind"));
    }

    // ---- The reddest five (W8-05-9) and the side panel ----

    [Fact]
    public void TheReddestFiveRankRedFirstThenTheOldest()
    {
        McpHarness h = McpHarness.Create(Thresholds("{\"reviews-overdue\":{\"green\":0,\"red\":1},\"flags-open\":{\"green\":0,\"red\":10}}"));
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-10");
        SeedReview(h, "00000000-0000-4000-8000-000000000903", "2026-10-01");
        SeedFlag(h, "00000000-0000-4000-8000-000000000931", "2026-09-30T10:00:00Z");
        SeedFlag(h, "00000000-0000-4000-8000-000000000938", "2026-11-01T10:00:00Z");

        JsonTreeNode envelope = h.Ok(Reader, "get_health", "{}");
        IReadOnlyList<JsonTreeNode> reddest = Js.Items(McpHarness.Data(envelope), "reddest");
        Assert.True(reddest.Count >= 3 && reddest.Count <= 5);
        Assert.Equal(new[] { "00000000-0000-4000-8000-000000000903", "00000000-0000-4000-8000-000000000901" }, reddest.Take(2).Select(i => Js.Text(i, "id")));
        Assert.All(reddest.Take(2), i => Assert.Equal("red", Js.Text(i, "status")));
        Assert.Equal("Overdue reviews", McpHarness.Text(reddest[0], "signalLabel"));
        Assert.Equal(FinanceRow, McpHarness.Text(reddest[0], "row"));
        Assert.Equal("yellow", McpHarness.Text(reddest[2], "status"));
        Assert.Equal("00000000-0000-4000-8000-000000000938", McpHarness.Text(reddest[2], "id"));
        Assert.Contains("Reddest: REV-0903", Js.Text(envelope, "summary"), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePanelPagesOneCellAndRefusesAnUnknownRowOrSignal()
    {
        McpHarness h = McpHarness.Create();
        SeedReview(h, "00000000-0000-4000-8000-000000000901", "2026-11-10");
        SeedReview(h, "00000000-0000-4000-8000-000000000903", "2026-10-01");
        SeedReview(h, "00000000-0000-4000-8000-000000000904", "2026-11-12");

        JsonTreeNode first = Js.Member(Board(h, Reader, "{\"row\":\"" + FinanceRow + "\",\"signal\":\"reviews-overdue\",\"top\":2}"), "items")!;
        Assert.Equal("3", McpHarness.Text(first, "totalCount"));
        Assert.Equal(2, Js.Items(first, "items").Count);
        Assert.Equal("00000000-0000-4000-8000-000000000903", McpHarness.Text(Js.Items(first, "items")[0], "id"));
        string token = Js.Text(first, "skipToken")!;
        JsonTreeNode second = Js.Member(Board(h, Reader, "{\"row\":\"" + FinanceRow + "\",\"signal\":\"reviews-overdue\",\"top\":2,\"skipToken\":\"" + token + "\"}"), "items")!;
        Assert.Equal("00000000-0000-4000-8000-000000000904", McpHarness.Text(Assert.Single(Js.Items(second, "items")), "id"));
        Assert.Equal("null", McpHarness.Text(Board(h), "items"));

        h.Fails(Reader, "get_health", "{\"row\":\"portfolio:nope\",\"signal\":\"reviews-overdue\"}", McpErrorCodes.Validation);
        h.Fails(Reader, "get_health", "{\"row\":\"estate\"}", McpErrorCodes.Validation);
        h.Fails(Reader, "get_health", "{\"row\":\"estate\",\"signal\":\"no-such-signal\"}", McpErrorCodes.Validation);
        h.Fails(Reader, "get_health", "{\"portfolio\":\"00000000-0000-4000-8000-0000000009ff\"}", McpErrorCodes.NotFound);
    }

    // The side panel honours the portfolio filter as the grid does (wave 8 security review S8-06, W8-05-20): under portfolio P
    // the panel opens P's rows and the estate, and another portfolio's row is refused as not a row of the board. Without
    // the filter the same row opens.
    [Fact]
    public void ThePanelHonoursThePortfolioFilter()
    {
        McpHarness h = McpHarness.Create();
        const string Other = "00000000-0000-4000-8000-000000000905";
        h.Store.Seed("portfolio", "{\"name\":\"Fixture other portfolio\",\"level\":\"department\",\"isActive\":true}", id: Other);
        string otherRow = "portfolio:" + Other;
        string filter = "\"portfolio\":\"" + McpHarness.Portfolio + "\"";

        Assert.Contains(Js.Items(Board(h), "rows"), r => Js.Text(r, "id") == otherRow);
        Assert.Equal(otherRow, McpHarness.Text(Js.Member(Board(h, Reader, "{\"row\":\"" + otherRow + "\",\"signal\":\"owner-coverage\"}"), "items")!, "row"));
        Assert.Equal(FinanceRow, McpHarness.Text(Js.Member(Board(h, Reader, "{" + filter + ",\"row\":\"" + FinanceRow + "\",\"signal\":\"owner-coverage\"}"), "items")!, "row"));
        Assert.Equal("estate", McpHarness.Text(Js.Member(Board(h, Reader, "{" + filter + ",\"row\":\"estate\",\"signal\":\"owner-coverage\"}"), "items")!, "row"));
        h.Fails(Reader, "get_health", "{" + filter + ",\"row\":\"" + otherRow + "\",\"signal\":\"owner-coverage\"}", McpErrorCodes.Validation);
    }

    // A fix proposed already is not a fix (critique fix 13): the item shows the decision waiting for approval in place of
    // its fix, and the cell does not change until the decision is accepted.
    [Fact]
    public void AProposedOwnerChangeShowsAsWaitingForApproval()
    {
        McpHarness h = McpHarness.Create();
        JsonTreeNode before = Assert.Single(Items(h, "estate", "deputies"), i => Js.Text(i, "applicationId") == McpHarness.Travel);
        Assert.Equal("null", McpHarness.Text(before, "pending"));
        JsonTreeNode action = Js.Items(Js.Member(before, "fix"), "actions")[0];
        Assert.Equal("name-deputy", McpHarness.Text(action, "key"));
        Assert.Equal("true", McpHarness.Text(action, "args.isDeputy"));
        string value = McpHarness.Text(Cell(Board(h), "estate", "deputies"), "value");

        h.Ok(McpHarness.TokenOwner, "propose_owner_change", "{\"businessApplicationId\":\"" + McpHarness.Travel + "\",\"changes\":[{\"ownerRoleKey\":\"" + McpHarness.Text(action, "args.ownerRoleKey")
            + "\",\"addObjectId\":\"" + McpHarness.Deputy + "\",\"isDeputy\":true}],\"reason\":\"Name a deputy\"}");
        JsonTreeNode after = Items(h, "estate", "deputies").Single(i => Js.Text(i, "applicationId") == McpHarness.Travel);
        Assert.EndsWith("proposed, waiting for approval", McpHarness.Text(after, "pending.words"), StringComparison.Ordinal);
        Assert.Equal(value, McpHarness.Text(Cell(Board(h), "estate", "deputies"), "value"));
    }

    // ---- The change since the window before (W8-05-14) ----

    [Fact]
    public void TheEstateAndPortfolioOwnerCoverageShowTheirChangeFromTheSnapshot()
    {
        McpHarness h = McpHarness.Create();
        h.Store.Seed("state-snapshot", "{\"key\":\"state-snapshot:2026-10-23\",\"snapshotDay\":\"2026-10-23\",\"takenOn\":\"2026-10-23T06:05:00Z\",\"trigger\":\"seed\",\"configurationVersion\":1,\"figuresVersion\":1,"
            + "\"registeredApplications\":2,\"ownerCoverage\":{\"covered\":0,\"all\":2},\"documentsCurrent\":{\"current\":0,\"all\":2},\"shareRegistered\":null,\"reviewsOpen\":3,\"reviewsOverdue\":3,"
            + "\"approvalsOpen\":0,\"approvalsOverdue\":0,\"aiDraftsWaiting\":0,\"byTierStage\":[],\"byPortfolio\":[{\"portfolio\":\"" + McpHarness.Portfolio + "\",\"count\":2,\"ownerGaps\":2}]}", key: "state-snapshot:2026-10-23");
        JsonTreeNode board = Board(h);
        JsonTreeNode estate = Cell(board, "estate", "owner-coverage");
        decimal now = decimal.Parse(McpHarness.Text(estate, "value"), System.Globalization.CultureInfo.InvariantCulture);
        if (now > 0)
        {
            Assert.Equal("up", McpHarness.Text(estate, "change.direction"));
            Assert.Equal("true", McpHarness.Text(estate, "change.better"));
            Assert.Contains("since the window before", McpHarness.Text(estate, "change.words"), StringComparison.Ordinal);
        }

        Assert.Equal("down", McpHarness.Text(Cell(board, "estate", "reviews-overdue"), "change.direction"));
        Assert.Equal("count", McpHarness.Text(Cell(board, "estate", "reviews-overdue"), "change.unit"));
        Assert.NotEqual("null", McpHarness.Text(Cell(board, FinanceRow, "owner-coverage"), "change"));
        Assert.Equal("null", McpHarness.Text(Cell(board, FinanceRow, "reviews-overdue"), "change"));
        Assert.Equal("null", McpHarness.Text(Cell(board, FinanceRow, "documents-current"), "change"));
    }

    // ---- whoami (W8-05-12) ----

    [Fact]
    public void WhoamiNamesThePortfoliosThePersonIsAccountableFor()
    {
        McpHarness h = McpHarness.Create();
        StoredRow portfolio = h.Store.Get("portfolio", McpHarness.Portfolio)!;
        h.Store.Tamper("portfolio", McpHarness.Portfolio, Js.With(portfolio.Columns, ("accountablePrincipal", JsonTreeNode.FromString(McpHarness.Owner))));
        Assert.Equal(new[] { McpHarness.Portfolio }, Js.Strings(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "whoami")), "accountablePortfolioIds"));
        Assert.Empty(Js.Strings(McpHarness.Data(h.Ok(Reader, "whoami")), "accountablePortfolioIds"));
        Assert.Contains("get_health", Js.Strings(McpHarness.Data(h.Ok(Reader, "whoami")), "tools"));
    }

    // Every preset ships health-thresholds as {}: a store seeded from a bundle has the row and no bound.
    [Fact]
    public void EveryPresetShipsTheSettingEmpty()
    {
        // Reads the preset sources, not config/build: the built bundles are build output that a fresh checkout does not
        // have when the tests run (public CI, wave 8). Balanced declares the row and the other presets build on it, so
        // balanced must ship it empty and no preset may override it with a value.
        string presets = System.IO.Path.Combine(McpHarness.Root, "config", "presets");
        string balanced = System.IO.Path.Combine(presets, "balanced", "setting.json");
        JsonTreeNode? declared = FindSetting(Js.Parse(System.IO.File.ReadAllText(balanced)), "health-thresholds");
        Assert.True(declared != null, "balanced ships no health-thresholds row");
        Assert.Equal("{}", Js.Write(Js.Member(declared, "value")!));
        foreach (string file in System.IO.Directory.GetFiles(presets, "*.json", System.IO.SearchOption.AllDirectories))
        {
            JsonTreeNode? row = FindSetting(Js.Parse(System.IO.File.ReadAllText(file)), "health-thresholds");
            if (row != null)
            {
                Assert.True(Js.Write(Js.Member(row, "value")!) == "{}", file + " sets health-thresholds to a value");
            }
        }

        static JsonTreeNode? FindSetting(JsonTreeNode node, string key)
        {
            if (node.Kind == JsonTreeKind.Object)
            {
                if (Js.Text(node, "key") == key && Js.Has(node, "valueType"))
                {
                    return node;
                }

                return node.Members.Select(m => FindSetting(m.Value, key)).FirstOrDefault(n => n != null);
            }

            return node.Kind == JsonTreeKind.Array ? node.Items.Select(i => FindSetting(i, key)).FirstOrDefault(n => n != null) : null;
        }
    }
}
